using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ZoatFtp.Ftp;

public sealed partial class FtpClient
{
    private bool _epsvUnsupported;

    // ---- data connections (RFC 959 §3.2, RFC 2428) ----

    /// <summary>Negotiates a data connection on the control channel: <c>EPSV</c>, <c>PASV</c>, <c>EPRT</c> or <c>PORT</c>.</summary>
    private async ValueTask<PendingDataConnection> PrepareDataAsync(FtpControlConnection c, CancellationToken ct)
    {
        var ipv6Control = IPAddress.TryParse(_options.Host, out var controlAddress) && controlAddress.AddressFamily == AddressFamily.InterNetworkV6;
        switch (_options.DataConnectionMode)
        {
            case FtpDataConnectionMode.ExtendedActive:
            case FtpDataConnectionMode.Active:
                return await PrepareActiveAsync(c, extended: _options.DataConnectionMode == FtpDataConnectionMode.ExtendedActive, ct).ConfigureAwait(false);

            case FtpDataConnectionMode.Passive:
                if (ipv6Control)
                {
                    throw new NotSupportedException("PASV is IPv4 only; use ExtendedPassive or Auto for an IPv6 server.");
                }

                return await PreparePasvAsync(c, ct).ConfigureAwait(false);

            case FtpDataConnectionMode.ExtendedPassive:
                return await PrepareEpsvAsync(c, ct).ConfigureAwait(false);

            default:
                // Auto: EPSV first; remember a 500 or 502 so the session does not ask again (guide, "Data connections").
                if (!_epsvUnsupported)
                {
                    var reply = await c.ExecuteAsync("EPSV", ct).ConfigureAwait(false);
                    if (reply.Code == 229)
                    {
                        return EpsvConnection(c, reply);
                    }

                    if (reply.Code is not (500 or 502))
                    {
                        throw Failure(reply, "EPSV");
                    }

                    _epsvUnsupported = true;
                }

                if (ipv6Control)
                {
                    throw new NotSupportedException("The IPv6 server does not support EPSV, and PASV is IPv4 only.");
                }

                return await PreparePasvAsync(c, ct).ConfigureAwait(false);
        }
    }

    private async ValueTask<PendingDataConnection> PrepareEpsvAsync(FtpControlConnection c, CancellationToken ct)
    {
        var reply = await c.ExecuteAsync("EPSV", ct).ConfigureAwait(false);
        ThrowIfUnimplemented(reply, "EPSV");
        Expect(reply, "EPSV", 229);
        return EpsvConnection(c, reply);
    }

    private PassiveDataConnection EpsvConnection(FtpControlConnection c, FtpReply reply)
    {
        if (!FtpDataAddress.TryParseEpsv(reply.FullText, out var port))
        {
            throw ProtocolViolation(c, "The 229 reply to EPSV did not contain a port.");
        }

        // RFC 2428 §3: the address is the control server's. Behind a proxy that means a second CONNECT to the same target.
        return new PassiveDataConnection(_dialer, new DnsEndPoint(_options.Host, port), _options);
    }

    private async ValueTask<PendingDataConnection> PreparePasvAsync(FtpControlConnection c, CancellationToken ct)
    {
        var reply = await c.ExecuteAsync("PASV", ct).ConfigureAwait(false);
        ThrowIfUnimplemented(reply, "PASV");
        Expect(reply, "PASV", 227);
        if (!FtpDataAddress.TryParsePasv(reply.FullText, out var address, out var port))
        {
            throw ProtocolViolation(c, "The 227 reply to PASV did not contain an address and port.");
        }

        // RFC 2577 §3: the reply address is often private and trusting it enables redirection (S9).
        var host = _options.PassiveAddressPolicy == PassiveAddressPolicy.UseReplyAddress ? address.ToString() : _options.Host;
        return new PassiveDataConnection(_dialer, new DnsEndPoint(host, port), _options);
    }

    private async ValueTask<PendingDataConnection> PrepareActiveAsync(FtpControlConnection c, bool extended, CancellationToken ct)
    {
        var advertised = _options.ActiveAddress!;
        var listener = StartActiveListener(advertised.AddressFamily);
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var peers = await ResolveControlPeersAsync(ct).ConfigureAwait(false);
            string command;
            if (extended)
            {
                var family = advertised.AddressFamily == AddressFamily.InterNetworkV6 ? 2 : 1;
                command = string.Create(CultureInfo.InvariantCulture, $"EPRT |{family}|{advertised}|{port}|");
            }
            else
            {
                var bytes = advertised.GetAddressBytes();
                command = string.Create(CultureInfo.InvariantCulture, $"PORT {bytes[0]},{bytes[1]},{bytes[2]},{bytes[3]},{port >> 8},{port & 0xFF}");
            }

            var reply = await c.ExecuteAsync(command, ct).ConfigureAwait(false);
            ThrowIfUnimplemented(reply, extended ? "EPRT" : "PORT");
            Expect(reply, extended ? "EPRT" : "PORT", 200);
            return new ActiveDataConnection(listener, peers, _options, peer => FtpLog.DataPeerRejected(_logger, peer.ToString()));
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    private TcpListener StartActiveListener(AddressFamily family)
    {
        var any = family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        if (_options.ActivePortRange is not { } range)
        {
            var listener = new TcpListener(any, 0);
            listener.Start(1);
            return listener;
        }

        var count = range.Max - range.Min + 1;
        var first = Random.Shared.Next(count);
        for (var i = 0; i < count; i++)
        {
            var listener = new TcpListener(any, range.Min + ((first + i) % count));
            try
            {
                listener.Start(1);
                return listener;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                listener.Stop();
            }
        }

        throw new IOException($"No free port in the active port range {range.Min}-{range.Max}.");
    }

    /// <summary>The addresses an active-mode data connection may come from: the control server's, plus any the caller allowed.</summary>
    private async ValueTask<IReadOnlyList<IPAddress>> ResolveControlPeersAsync(CancellationToken ct)
    {
        var peers = new List<IPAddress>(_options.ActiveAllowedPeers);
        if (IPAddress.TryParse(_options.Host, out var literal))
        {
            peers.Add(literal);
        }
        else
        {
            peers.AddRange(await Dns.GetHostAddressesAsync(_options.Host, ct).ConfigureAwait(false));
        }

        return peers;
    }

    // ---- starting a transfer ----

    // Runs the transfer sequence from the guide: TYPE, data connection, REST, the transfer command and the 125 or 150 reply,
    // and returns a stream over the data connection. The caller must hold the gate. onClose runs when the stream is disposed,
    // after the transfer has finished; it is null for internal use under an outer gate hold.
    private async ValueTask<TransferStream> OpenTransferCoreAsync(
        FtpControlConnection c,
        string command,
        long restartOffset,
        bool forRead,
        FtpTransferType type,
        Action? onClose,
        CancellationToken ct)
    {
        var space = command.IndexOf(' ', StringComparison.Ordinal);
        var verb = space < 0 ? command : command[..space];
        if (type == FtpTransferType.Ascii)
        {
            Expect(await c.ExecuteAsync("TYPE A", ct).ConfigureAwait(false), "TYPE", 200);
        }

        Stream? data = null;
        try
        {
            var pending = await PrepareDataAsync(c, ct).ConfigureAwait(false);
            try
            {
            if (restartOffset > 0)
            {
                Expect(await c.ExecuteAsync("REST " + restartOffset.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false), "REST", 350);
            }

            if (pending.ConnectsBeforeCommand)
            {
                data = await pending.OpenAsync(ct).ConfigureAwait(false);
            }

            var reply = await c.ExecuteAsync(command, ct).ConfigureAwait(false);
            if (reply.Code is not (125 or 150))
            {
                throw Failure(reply, verb);
            }

            try
            {
                data ??= await pending.OpenAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // The server has started the transfer and will send a final reply we cannot match to anything.
                c.MarkFaulted("the data connection failed after the transfer started");
                throw;
            }
            }
            finally
            {
                await pending.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            if (data is not null)
            {
                await data.DisposeAsync().ConfigureAwait(false);
            }

            if (type == FtpTransferType.Ascii && !c.IsFaulted)
            {
                await RestoreBinaryAsync(c).ConfigureAwait(false);
            }

            throw;
        }

        var activity = FtpTelemetry.ActivitySource.StartActivity("zoatftp.transfer");
        activity?.SetTag("zoatftp.protocol", "ftp");
        activity?.SetTag("server.address", _options.Host);
        activity?.SetTag("zoatftp.command", verb);
        return new TransferStream(this, c, data, forRead, type == FtpTransferType.Ascii, onClose, activity);
    }

    private async ValueTask RestoreBinaryAsync(FtpControlConnection c)
    {
        try
        {
            await c.ExecuteAsync("TYPE I", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileTransferException or TimeoutException or IOException)
        {
            FtpLog.KeepAliveFailed(_logger, "could not restore TYPE I");
        }
    }

    /// <summary>Marks the client faulted if the control connection is, and logs it. Called when an operation or stream ends.</summary>
    private void SyncFaultState(FtpControlConnection connection)
    {
        if (connection.IsFaulted && State != ConnectionState.Faulted)
        {
            FtpLog.Faulted(_logger, _options.Host, connection.FaultReason ?? "unknown");
            SetState(ConnectionState.Faulted);
        }
    }

    /// <summary>
    /// A stream over one data connection. It owns the transfer: reaching the end of a download, or disposing an upload,
    /// reads the server's final reply; disposing a download early, cancelling or a data error sends <c>ABOR</c>
    /// (RFC 959 §4.1.3) so the control connection stays in step.
    /// </summary>
    private sealed class TransferStream : Stream
    {
        private readonly FtpClient _client;
        private readonly FtpControlConnection _control;
        private readonly Stream _data;
        private readonly bool _forRead;
        private readonly bool _ascii;
        private readonly Action? _onClose;
        private readonly Activity? _activity;
        private long _bytes;
        private bool _finished;
        private bool _dead;
        private bool _disposed;
        private Exception? _failure;

        public TransferStream(FtpClient client, FtpControlConnection control, Stream data, bool forRead, bool ascii, Action? onClose, Activity? activity)
        {
            _client = client;
            _control = control;
            _data = data;
            _forRead = forRead;
            _ascii = ascii;
            _onClose = onClose;
            _activity = activity;
        }

        public override bool CanRead => _forRead;

        public override bool CanSeek => false;

        public override bool CanWrite => !_forRead;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ThrowIfUnusable();
            if (!_forRead)
            {
                throw new NotSupportedException("This stream is write-only.");
            }

            if (_finished || buffer.Length == 0)
            {
                return 0;
            }

            int read;
            using (var stall = new CancellationTokenSource(_client._options.TransferStallTimeout, _client._options.TimeProvider))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token))
            {
                try
                {
                    read = await _data.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && stall.IsCancellationRequested)
                {
                    await FailAsync(new TimeoutException($"No data arrived for {_client._options.TransferStallTimeout.TotalSeconds:0.#} s.")).ConfigureAwait(false);
                    throw _failure!;
                }
                catch (OperationCanceledException)
                {
                    await AbortAsync().ConfigureAwait(false);
                    throw;
                }
                catch (IOException ex)
                {
                    await FailAsync(new ConnectionLostException($"The data connection failed: {ex.Message}", TransferProtocol.Ftp, _client._options.Host, ex)).ConfigureAwait(false);
                    throw _failure!;
                }
            }

            if (read == 0)
            {
                await FinishAsync().ConfigureAwait(false);
                return 0;
            }

            _bytes += read;
            FtpTelemetry.BytesReceived.Add(read);
            return read;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ThrowIfUnusable();
            if (_forRead)
            {
                throw new NotSupportedException("This stream is read-only.");
            }

            if (buffer.Length == 0)
            {
                return;
            }

            using var stall = new CancellationTokenSource(_client._options.TransferStallTimeout, _client._options.TimeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
            try
            {
                await _data.WriteAsync(buffer, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && stall.IsCancellationRequested)
            {
                await FailAsync(new TimeoutException($"No data was accepted for {_client._options.TransferStallTimeout.TotalSeconds:0.#} s.")).ConfigureAwait(false);
                throw _failure!;
            }
            catch (OperationCanceledException)
            {
                await AbortAsync().ConfigureAwait(false);
                throw;
            }
            catch (IOException ex)
            {
                await FailAsync(new ConnectionLostException($"The data connection failed: {ex.Message}", TransferProtocol.Ftp, _client._options.Host, ex)).ConfigureAwait(false);
                throw _failure!;
            }

            _bytes += buffer.Length;
            FtpTelemetry.BytesSent.Add(buffer.Length);
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => _forRead || _dead || _disposed ? Task.CompletedTask : _data.FlushAsync(cancellationToken);

        public override void Flush()
        {
        }

        /// <summary>Ends an upload and reads the server's final reply, throwing if it is not a success. A no-op after a download.</summary>
        public async ValueTask CompleteAsync()
        {
            if (!_finished && !_dead && !_disposed)
            {
                await FinishAsync().ConfigureAwait(false);
            }
        }

        public override async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (!_finished && !_dead)
                {
                    if (_forRead)
                    {
                        await AbortAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await FinishAsync().ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _activity?.SetTag("zoatftp.bytes", _bytes);
                _activity?.Dispose();
                _client.SyncFaultState(_control);
                _onClose?.Invoke();
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            // A synchronous dispose cannot read the final reply, so the control connection is abandoned.
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!_finished)
                {
                    _control.MarkFaulted("a transfer stream was disposed synchronously before it finished");
                }

                _data.Dispose();
                _activity?.Dispose();
                _client.SyncFaultState(_control);
                _onClose?.Invoke();
            }

            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use ReadAsync.");

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use WriteAsync.");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private void ThrowIfUnusable()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_dead)
            {
                throw _failure ?? new InvalidOperationException("The transfer was cancelled or has failed.");
            }
        }

        /// <summary>Closes the data connection, reads the final reply (RFC 959 §4.2: 226 or 250) and restores <c>TYPE I</c>.</summary>
        private async ValueTask FinishAsync()
        {
            _finished = true;
            await _data.DisposeAsync().ConfigureAwait(false);
            var reply = await _control.ReadReplyAsync(CancellationToken.None).ConfigureAwait(false);
            if (_ascii)
            {
                await _client.RestoreBinaryAsync(_control).ConfigureAwait(false);
            }

            if (reply.Code is not (226 or 250))
            {
                _activity?.SetStatus(ActivityStatusCode.Error);
                throw _client.Failure(reply, "transfer");
            }
        }

        private async ValueTask FailAsync(Exception failure)
        {
            _failure = failure;
            await AbortAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Sends <c>ABOR</c> and closes the data connection, then reads replies up to <see cref="FileTransferClientOptions.AbortTimeout"/>.
        /// A <c>NOOP</c> follows as a marker, because a 226 after <c>ABOR</c> may answer the transfer or the abort. If the
        /// marker's 200 does not arrive in time the control connection is closed and the client faults.
        /// </summary>
        private async ValueTask AbortAsync()
        {
            _dead = true;
            _activity?.SetStatus(ActivityStatusCode.Error);
            try
            {
                await _data.DisposeAsync().ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The socket is already gone.
            }

            if (_control.IsFaulted)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(_client._options.AbortTimeout, _client._options.TimeProvider);
            try
            {
                await _control.SendCommandAsync("ABOR", timeout.Token).ConfigureAwait(false);

                // The NOOP is sent only after the first reply to ABOR. A reply of 226 is ambiguous (the transfer may have
                // finished just before ABOR arrived), so NOOP's 200 marks where the replies end. Sending NOOP together with
                // ABOR is not safe: vsftpd discards a command that arrives with ABOR and the 200 never comes.
                var first = await _control.ReadReplyAsync(_client._options.AbortTimeout, timeout.Token).ConfigureAwait(false);
                await _control.SendCommandAsync("NOOP", timeout.Token).ConfigureAwait(false);
                var reply = first;
                for (var replies = 0; replies < 4; replies++)
                {
                    if (reply.Code == 200)
                    {
                        if (_ascii)
                        {
                            await _client.RestoreBinaryAsync(_control).ConfigureAwait(false);
                        }

                        return;
                    }

                    reply = await _control.ReadReplyAsync(_client._options.AbortTimeout, timeout.Token).ConfigureAwait(false);
                }

                _control.MarkFaulted("the server did not acknowledge ABOR");
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or FileTransferException or IOException)
            {
                _control.MarkFaulted("ABOR did not complete");
            }
        }
    }
}
