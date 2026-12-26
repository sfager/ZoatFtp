using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ZoatFtp.Ftp;

/// <summary>
/// An FTP client over one control connection.
/// </summary>
/// <remarks>
/// RFC 959 as corrected by RFC 1123; RFC 2389 FEAT and OPTS; RFC 3659 SIZE and MDTM; RFC 7151 HOST;
/// draft-somers-ftp-mfxx MFMT; RFC 2640 UTF-8. The client runs one command at a time (a <see cref="SemaphoreSlim"/>
/// gate acquired with the caller's token). An open read or write stream, and an enumeration of <see cref="ListAsync"/>,
/// holds the gate until it is disposed. Data connections follow RFC 959 §3.2 and RFC 2428; listings use RFC 3659 <c>MLSD</c>
/// with a <c>LIST</c> fallback; cancelling a transfer sends <c>ABOR</c> (RFC 959 §4.1.3).
/// After <see cref="ConnectionLostException"/>, a protocol violation, a timeout or a cancelled command the
/// state is <see cref="ConnectionState.Faulted"/> and every call throws until <see cref="ConnectAsync"/> succeeds.
/// </remarks>
public sealed partial class FtpClient : IFileTransferClient
{
    private readonly FtpClientOptions _options;
    private readonly ILogger _logger;
    private readonly IConnectionDialer _dialer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FtpControlConnection? _connection;
    private FtpFeatureSet _features = FtpFeatureSet.Empty;
    private ITimer? _keepAliveTimer;
    private int _state = (int)ConnectionState.Disconnected;
    private int _capabilities;
    private bool _disposed;

    /// <summary>Creates a client. The options are validated now.</summary>
    /// <exception cref="ValidationException">An option is invalid; the exception names the property.</exception>
    public FtpClient(FtpClientOptions options, ILogger<FtpClient>? logger = null)
        : this(options, logger, null)
    {
    }

    internal FtpClient(FtpClientOptions options, ILogger? logger, IConnectionDialer? dialer)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _logger = logger ?? NullLogger.Instance;
        _dialer = dialer ?? (options.Proxy is { } proxy ? new Socks5Dialer(proxy) : new TcpDialer());
    }

    /// <inheritdoc/>
    public TransferProtocol Protocol => TransferProtocol.Ftp;

    /// <inheritdoc/>
    public ConnectionState State => (ConnectionState)Volatile.Read(ref _state);

    /// <inheritdoc/>
    public ClientCapabilities Capabilities => (ClientCapabilities)Volatile.Read(ref _capabilities);

    /// <summary>The features the server listed in its reply to <c>FEAT</c>; empty before connecting.</summary>
    internal FtpFeatureSet Features => _features;

    // ---- connect and disconnect ----

    /// <inheritdoc/>
    public async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (State == ConnectionState.Connected)
            {
                throw new InvalidOperationException("The client is already connected.");
            }

            await CloseConnectionAsync().ConfigureAwait(false);
            SetState(ConnectionState.Connecting);
            using var activity = FtpTelemetry.ActivitySource.StartActivity("zoatftp.connect");
            activity?.SetTag("zoatftp.protocol", "ftp");
            activity?.SetTag("server.address", _options.Host);

            using var timeoutSource = new CancellationTokenSource(_options.ConnectTimeout, _options.TimeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
            try
            {
                await ConnectCoreAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutSource.IsCancellationRequested)
            {
                await FailConnectAsync("connect timed out").ConfigureAwait(false);
                throw new TimeoutException($"Connecting to {_options.Host} did not finish within {_options.ConnectTimeout.TotalSeconds:0.#} s.");
            }
            catch (Exception ex)
            {
                await FailConnectAsync(ex.GetType().Name).ConfigureAwait(false);
                activity?.SetStatus(ActivityStatusCode.Error);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask ConnectCoreAsync(CancellationToken ct)
    {
        if (_options.Encryption == FtpEncryption.None && !_options.SuppressPlaintextWarning)
        {
            FtpLog.PlaintextWarning(_logger, _options.Host); // S1
        }

        if (_options.Proxy is { Credentials: not null } proxy && !IsLoopback(proxy.Host))
        {
            FtpLog.ProxyCredentialsWarning(_logger, proxy.Host);
        }

        if (_options.IsActive)
        {
            foreach (var peer in _options.ActiveAllowedPeers)
            {
                FtpLog.ActivePeerAllowed(_logger, peer.ToString());
            }
        }

        FtpLog.Connecting(_logger, _options.Host, _options.EffectivePort);
        var stream = await _dialer.ConnectAsync(new DnsEndPoint(_options.Host, _options.EffectivePort), ct).ConfigureAwait(false);
        var connection = new FtpControlConnection(stream, _options, _logger, _options.FallbackEncoding);
        _connection = connection;
        FtpTelemetry.ActiveConnections.Add(1);

        // RFC 959 §5.2: 120 means "ready in a moment", and a 220 follows.
        var greeting = await connection.ReadReplyAsync(ct).ConfigureAwait(false);
        while (greeting.Code == 120)
        {
            greeting = await connection.ReadReplyAsync(ct).ConfigureAwait(false);
        }

        if (greeting.Code != 220)
        {
            throw Failure(greeting, "connect");
        }

        if (_options.SendHost is { } virtualHost)
        {
            var host = await connection.ExecuteAsync("HOST " + virtualHost, ct).ConfigureAwait(false);
            if (host.Code is 500 or 502)
            {
                FtpLog.HostNotSupported(_logger, _options.Host, host.Code); // RFC 7151 §3.3
            }
            else if (host.Code != 220)
            {
                throw Failure(host, "HOST");
            }
        }

        await LoginAsync(connection, ct).ConfigureAwait(false);

        var feat = await connection.ExecuteAsync("FEAT", ct).ConfigureAwait(false);
        _features = feat.Code == 211 ? FtpFeatureSet.Parse(feat) : FtpFeatureSet.Empty; // 500/502: no extensions

        var utf8 = false;
        if (_features.Utf8)
        {
            var opts = await connection.ExecuteAsync("OPTS UTF8 ON", ct).ConfigureAwait(false);
            if (opts.Code == 200)
            {
                connection.Encoding = new UTF8Encoding(false);
                utf8 = true;
            }
            else
            {
                FtpLog.OptionalCommandRejected(_logger, "OPTS UTF8 ON", opts.Code);
            }
        }

        if (_features.Has("MLST"))
        {
            var mlst = await connection.ExecuteAsync("OPTS MLST type;size;modify;perm;unix.mode;unix.owner;unix.group;", ct).ConfigureAwait(false);
            if (mlst.Code != 200)
            {
                FtpLog.OptionalCommandRejected(_logger, "OPTS MLST", mlst.Code);
            }
        }

        Expect(await connection.ExecuteAsync("TYPE I", ct).ConfigureAwait(false), "TYPE", 200);
        var pwd = Expect(await connection.ExecuteAsync("PWD", ct).ConfigureAwait(false), "PWD", 257);
        _ = FtpPathQuoting.ParseQuotedPath(pwd.Text);

        var capabilities = ClientCapabilities.None;
        if (_features.RestStream)
        {
            capabilities |= ClientCapabilities.Resume;
        }

        if (_features.Has("MLST"))
        {
            capabilities |= ClientCapabilities.MachineListing;
        }

        if (_features.Has("MFMT") || _options.AllowMdtmWrite)
        {
            capabilities |= ClientCapabilities.SetModifiedTime;
        }

        if (_features.Has("HASH"))
        {
            capabilities |= ClientCapabilities.Checksum;
        }

        if (utf8)
        {
            capabilities |= ClientCapabilities.Utf8Paths;
        }

        Volatile.Write(ref _capabilities, (int)capabilities);
        SetState(ConnectionState.Connected);
        StartKeepAlive();
        FtpLog.Connected(_logger, _options.Host);
    }

    private async ValueTask LoginAsync(FtpControlConnection connection, CancellationToken ct)
    {
        var reply = await connection.ExecuteAsync("USER " + _options.Credentials.UserName, ct).ConfigureAwait(false);
        if (reply.Code == 331)
        {
            var password = await _options.Credentials.GetPasswordAsync().ConfigureAwait(false);
            if (password.AsSpan().ContainsAny('\r', '\n'))
            {
                throw new InvalidOperationException("The password from FtpCredentials must not contain CR or LF.");
            }

            reply = await connection.ExecuteAsync("PASS " + password, ct).ConfigureAwait(false);
        }

        if (reply.Code == 332)
        {
            if (_options.Account is not { } account)
            {
                throw new AuthenticationFailedException("The server requires an account (332) but FtpClientOptions.Account is not set.", Protocol, _options.Host);
            }

            reply = await connection.ExecuteAsync("ACCT " + account, ct).ConfigureAwait(false);
        }

        if (reply.Code is 230 or 202)
        {
            return;
        }

        if (reply.Code == 530)
        {
            throw new AuthenticationFailedException($"Login failed: 530 {reply.Text}", Protocol, _options.Host);
        }

        throw Failure(reply, "login");
    }

    /// <inheritdoc/>
    public async ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await QuitAndCloseAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        // A stream or listing the caller never disposed holds the gate. Disposal must not hang on it, so after
        // DisconnectTimeout the connection is closed without a QUIT.
        bool gateHeld;
        using (var waitSource = new CancellationTokenSource(_options.DisconnectTimeout, _options.TimeProvider))
        {
            try
            {
                await _gate.WaitAsync(waitSource.Token).ConfigureAwait(false);
                gateHeld = true;
            }
            catch (OperationCanceledException)
            {
                gateHeld = false;
            }
        }

        if (!gateHeld)
        {
            _disposed = true;
            await CloseConnectionAsync().ConfigureAwait(false);
            SetState(ConnectionState.Disconnected);
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await QuitAndCloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask QuitAndCloseAsync(CancellationToken ct)
    {
        var connection = _connection;
        if (connection is not null && State == ConnectionState.Connected && !connection.IsFaulted)
        {
            // Best effort within DisconnectTimeout (RFC 959 §4.1.1 QUIT); the caller never sees a failure here.
            using var timeoutSource = new CancellationTokenSource(_options.DisconnectTimeout, _options.TimeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
            try
            {
                await connection.ExecuteAsync("QUIT", linked.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or FileTransferException or IOException)
            {
                if (ct.IsCancellationRequested)
                {
                    await CloseConnectionAsync().ConfigureAwait(false);
                    SetState(ConnectionState.Disconnected);
                    throw;
                }
            }
        }

        await CloseConnectionAsync().ConfigureAwait(false);
        SetState(ConnectionState.Disconnected);
        FtpLog.Disconnected(_logger, _options.Host);
    }

    private async ValueTask FailConnectAsync(string reason)
    {
        FtpLog.Faulted(_logger, _options.Host, reason);
        await CloseConnectionAsync().ConfigureAwait(false);
        SetState(ConnectionState.Faulted);
    }

    private async ValueTask CloseConnectionAsync()
    {
        _keepAliveTimer?.Dispose();
        _keepAliveTimer = null;
        var connection = Interlocked.Exchange(ref _connection, null);
        if (connection is not null)
        {
            FtpTelemetry.ActiveConnections.Add(-1);
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _features = FtpFeatureSet.Empty;
        _epsvUnsupported = false;
        Volatile.Write(ref _capabilities, 0);
    }

    // ---- metadata commands ----

    /// <inheritdoc/>
    public ValueTask<string> GetWorkingDirectoryAsync(CancellationToken ct = default) =>
        RunAsync("PWD", async (c, token) =>
        {
            var reply = Expect(await c.ExecuteAsync("PWD", token).ConfigureAwait(false), "PWD", 257);
            return FtpPathQuoting.ParseQuotedPath(reply.Text);
        }, ct);

    /// <inheritdoc/>
    public ValueTask SetWorkingDirectoryAsync(string path, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("CWD", async (c, token) =>
        {
            Expect(await c.ExecuteAsync("CWD " + path, token).ConfigureAwait(false), "CWD", 250, 200);
            return 0;
        }, ct).AsValueTask();
    }

    /// <inheritdoc/>
    public ValueTask DeleteFileAsync(string path, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("DELE", async (c, token) =>
        {
            Expect(await c.ExecuteAsync("DELE " + path, token).ConfigureAwait(false), "DELE", 250);
            return 0;
        }, ct).AsValueTask();
    }

    /// <inheritdoc/>
    public ValueTask CreateDirectoryAsync(string path, bool createParents = false, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("MKD", async (c, token) =>
        {
            if (!createParents)
            {
                Expect(await c.ExecuteAsync("MKD " + path, token).ConfigureAwait(false), "MKD", 257);
                return 0;
            }

            await MakeDirectoriesAsync(c, path, token).ConfigureAwait(false);
            return 0;
        }, ct).AsValueTask();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Recursive deletion runs client-side: it lists each directory, deletes the files (and symbolic links, without following them),
    /// recurses into subdirectories, and finishes with <c>RMD</c> (RFC 959 §4.1.3).
    /// </remarks>
    public ValueTask DeleteDirectoryAsync(string path, bool recursive = false, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("RMD", async (c, token) =>
        {
            if (recursive)
            {
                await DeleteTreeAsync(c, path, 0, token).ConfigureAwait(false);
            }
            else
            {
                Expect(await c.ExecuteAsync("RMD " + path, token).ConfigureAwait(false), "RMD", 250);
            }

            return 0;
        }, ct).AsValueTask();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// With <paramref name="overwrite"/>, an existing target is deleted only when <c>RNTO</c> fails with 550 and
    /// <c>SIZE</c> confirms a file is there. Directory targets are never replaced.
    /// </remarks>
    public ValueTask RenameAsync(string from, string to, bool overwrite = false, CancellationToken ct = default)
    {
        RequireArgument(from);
        RequireArgument(to);
        return RunAsync("RENAME", async (c, token) =>
        {
            Expect(await c.ExecuteAsync("RNFR " + from, token).ConfigureAwait(false), "RNFR", 350);
            var rnto = await c.ExecuteAsync("RNTO " + to, token).ConfigureAwait(false);
            if (rnto.Code == 550 && overwrite)
            {
                var size = await c.ExecuteAsync("SIZE " + to, token).ConfigureAwait(false);
                if (size.Code == 213)
                {
                    Expect(await c.ExecuteAsync("DELE " + to, token).ConfigureAwait(false), "DELE", 250);
                    Expect(await c.ExecuteAsync("RNFR " + from, token).ConfigureAwait(false), "RNFR", 350);
                    rnto = await c.ExecuteAsync("RNTO " + to, token).ConfigureAwait(false);
                }
            }

            Expect(rnto, "RNTO", 250);
            return 0;
        }, ct).AsValueTask();
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">The server lacks <c>MFMT</c> and <see cref="FtpClientOptions.AllowMdtmWrite"/> is off.</exception>
    public ValueTask SetModifiedTimeAsync(string path, DateTimeOffset time, CancellationToken ct = default)
    {
        RequireArgument(path);
        var stamp = time.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return RunAsync("MFMT", async (c, token) =>
        {
            if (_features.Has("MFMT"))
            {
                Expect(await c.ExecuteAsync($"MFMT {stamp} {path}", token).ConfigureAwait(false), "MFMT", 213);
            }
            else if (_options.AllowMdtmWrite)
            {
                Expect(await c.ExecuteAsync($"MDTM {stamp} {path}", token).ConfigureAwait(false), "MDTM", 213, 250);
            }
            else
            {
                throw new NotSupportedException("The server does not advertise MFMT. Set FtpClientOptions.AllowMdtmWrite to try the non-standard MDTM form.");
            }

            return 0;
        }, ct).AsValueTask();
    }

    /// <summary>Gets a file's size with <c>SIZE</c>. The control connection is always in TYPE I, where SIZE is reliable (RFC 3659 §4).</summary>
    public ValueTask<long> GetFileSizeAsync(string path, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("SIZE", async (c, token) =>
        {
            var reply = await c.ExecuteAsync("SIZE " + path, token).ConfigureAwait(false);
            ThrowIfUnimplemented(reply, "SIZE");
            Expect(reply, "SIZE", 213);
            return long.TryParse(reply.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                ? size
                : throw ProtocolViolation(c, "SIZE reply was not a number.");
        }, ct);
    }

    /// <summary>Gets a file's modification time with <c>MDTM</c>, as UTC (RFC 3659 §3: <c>YYYYMMDDHHMMSS[.sss]</c>).</summary>
    public ValueTask<DateTimeOffset> GetModifiedTimeAsync(string path, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("MDTM", async (c, token) =>
        {
            var reply = await c.ExecuteAsync("MDTM " + path, token).ConfigureAwait(false);
            ThrowIfUnimplemented(reply, "MDTM");
            Expect(reply, "MDTM", 213);
            return ParseModifyTime(reply.Text.Trim()) ?? throw ProtocolViolation(c, "MDTM reply was not a timestamp.");
        }, ct);
    }

    /// <summary>Sends <c>NOOP</c> (RFC 959 §4.1.3), which keeps the control connection alive and checks it still works.</summary>
    public ValueTask NoopAsync(CancellationToken ct = default) =>
        RunAsync("NOOP", async (c, token) =>
        {
            Expect(await c.ExecuteAsync("NOOP", token).ConfigureAwait(false), "NOOP", 200);
            return 0;
        }, ct).AsValueTask();

    private async ValueTask MakeDirectoriesAsync(FtpControlConnection c, string path, CancellationToken ct)
    {
        var original = FtpPathQuoting.ParseQuotedPath(Expect(await c.ExecuteAsync("PWD", ct).ConfigureAwait(false), "PWD", 257).Text);
        var normalized = RemotePath.Normalize(path);

        // Probing with CWD changes the working directory, so relative paths are resolved against the starting directory
        // once, up front; otherwise a successful probe would shift where every later segment is looked up.
        var current = RemotePath.IsRooted(normalized) ? "/" : original;
        try
        {
            foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current = RemotePath.Combine(current, segment);
                var probe = await c.ExecuteAsync("CWD " + current, ct).ConfigureAwait(false);
                if (probe.Code is 250 or 200)
                {
                    continue; // already there
                }

                if (!probe.IsError)
                {
                    throw ProtocolViolation(c, $"CWD answered {probe.Code}.");
                }

                Expect(await c.ExecuteAsync("MKD " + current, ct).ConfigureAwait(false), "MKD", 257);
            }
        }
        finally
        {
            if (!c.IsFaulted)
            {
                // Leave the working directory as the caller had it. A failure here must not hide the original one.
                try
                {
                    await c.ExecuteAsync("CWD " + original, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is FileTransferException or TimeoutException or OperationCanceledException)
                {
                    FtpLog.KeepAliveFailed(_logger, "could not restore the working directory");
                }
            }
        }
    }

    internal static DateTimeOffset? ParseModifyTime(string text)
    {
        // RFC 3659 §2.3: YYYYMMDDHHMMSS with an optional fraction, always UTC.
        string[] formats = ["yyyyMMddHHmmss", "yyyyMMddHHmmss.f", "yyyyMMddHHmmss.ff", "yyyyMMddHHmmss.fff", "yyyyMMddHHmmss.ffff", "yyyyMMddHHmmss.fffff", "yyyyMMddHHmmss.ffffff"];
        return DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : null;
    }

    // ---- plumbing ----

    private async ValueTask<T> RunAsync<T>(string operation, Func<FtpControlConnection, CancellationToken, ValueTask<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var connection = RequireUsableConnection();
            var started = _options.TimeProvider.GetTimestamp();
            try
            {
                return await body(connection, ct).ConfigureAwait(false);
            }
            finally
            {
                FtpTelemetry.OperationDuration.Record(_options.TimeProvider.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("zoatftp.operation", operation));
                if (connection.IsFaulted)
                {
                    FtpLog.Faulted(_logger, _options.Host, connection.FaultReason ?? "unknown");
                    SetState(ConnectionState.Faulted);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private FtpControlConnection RequireUsableConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State == ConnectionState.Faulted)
        {
            throw new ConnectionLostException("The connection is faulted. Call ConnectAsync to start a new session.", Protocol, _options.Host);
        }

        return State == ConnectionState.Connected && _connection is { } connection
            ? connection
            : throw new InvalidOperationException("The client is not connected. Call ConnectAsync first.");
    }

    private void StartKeepAlive()
    {
        if (_options.KeepAliveInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        // RFC 959 §4.1.3 NOOP when the control connection has been idle for KeepAliveInterval.
        _keepAliveTimer = _options.TimeProvider.CreateTimer(
            _ => _ = KeepAliveTickAsync(),
            null,
            _options.KeepAliveInterval,
            _options.KeepAliveInterval);
    }

    private async Task KeepAliveTickAsync()
    {
        // Never wait for the gate: if a command is running, the connection is not idle.
        if (!_gate.Wait(0, CancellationToken.None))
        {
            return;
        }

        try
        {
            var connection = _connection;
            if (_disposed || State != ConnectionState.Connected || connection is null || connection.IsFaulted)
            {
                return;
            }

            if (_options.TimeProvider.GetElapsedTime(connection.LastActivity) < _options.KeepAliveInterval)
            {
                return;
            }

            var reply = await connection.ExecuteAsync("NOOP", CancellationToken.None).ConfigureAwait(false);
            if (reply.Code != 200)
            {
                connection.MarkFaulted($"NOOP answered {reply.Code}");
            }
        }
        catch (Exception ex) when (ex is FileTransferException or TimeoutException or IOException)
        {
            var reason = ex.GetType().Name;
            FtpLog.KeepAliveFailed(_logger, reason);
        }
        finally
        {
            if (_connection is { IsFaulted: true })
            {
                SetState(ConnectionState.Faulted);
            }

            _gate.Release();
        }
    }

    private void SetState(ConnectionState state) => Volatile.Write(ref _state, (int)state);

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));

    private static void RequireArgument(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // S8: CR or LF in an argument would inject commands on the control channel.
        if (path.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ArgumentException("A remote path must not contain CR or LF.", nameof(path));
        }
    }

    private FtpReply Expect(FtpReply reply, string command, params int[] accepted)
    {
        if (accepted.Contains(reply.Code))
        {
            return reply;
        }

        throw Failure(reply, command);
    }

    private static void ThrowIfUnimplemented(FtpReply reply, string command)
    {
        if (reply.Code is 500 or 502)
        {
            throw new NotSupportedException($"The server does not implement {command}.");
        }
    }

    /// <summary>Maps a failure reply to the shared exception hierarchy.</summary>
    private Exception Failure(FtpReply reply, string command)
    {
        var message = $"{command} failed: {reply.Code} {reply.Text}";
        if (!reply.IsError)
        {
            if (_connection is { } connection)
            {
                connection.MarkFaulted($"unexpected {reply.Code} reply to {command}");
            }

            return new ProtocolViolationException($"Unexpected reply to {command}: {reply.Code} {reply.Text}", Protocol, _options.Host);
        }

        return reply.Code switch
        {
            530 or 532 => new RemoteAccessDeniedException(message, Protocol, _options.Host),
            550 => new RemoteUnavailableException(message, Protocol, _options.Host),
            450 => new RemoteUnavailableException(message, Protocol, _options.Host, isTransient: true),
            _ => new FtpCommandException(message, reply.Code, _options.Host),
        };
    }

    private ProtocolViolationException ProtocolViolation(FtpControlConnection connection, string message)
    {
        connection.MarkFaulted(message);
        return new ProtocolViolationException(message, Protocol, _options.Host);
    }
}

internal static class ValueTaskExtensions
{
    public static async ValueTask AsValueTask<T>(this ValueTask<T> task) => _ = await task.ConfigureAwait(false);
}
