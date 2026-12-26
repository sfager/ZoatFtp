using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ZoatFtp.Ftp;

/// <summary>
/// The FTP control connection: line framing, command send and reply read.
/// </summary>
/// <remarks>
/// RFC 959 §4 (commands and replies, CRLF framing), RFC 1123 §4.1.2.10 (be liberal: accept a bare LF),
/// RFC 854 (Telnet): IAC sequences in replies are stripped, and a 0xFF byte in an argument is doubled when sent.
/// Any I/O error, timeout, cancellation or protocol violation marks the connection faulted, because the reply
/// stream can no longer be trusted. A reply 421 closes the session (RFC 959 §4.2.1).
/// </remarks>
internal sealed class FtpControlConnection : IAsyncDisposable
{
    private const byte Iac = 255;
    private const byte LineFeed = (byte)'\n';
    private const byte CarriageReturn = (byte)'\r';

    private readonly Stream _stream;
    private readonly FtpClientOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly FtpReplyParser _parser = new();
    private readonly byte[] _buffer = new byte[8192];
    private readonly List<byte> _line = [];
    private int _bufferStart;
    private int _bufferEnd;
    private int _telnetState;
    private int _replyBytes;

    public FtpControlConnection(Stream stream, FtpClientOptions options, ILogger logger, Encoding encoding)
    {
        _stream = stream;
        _options = options;
        _logger = logger;
        _timeProvider = options.TimeProvider;
        Encoding = encoding;
        LastActivity = _timeProvider.GetTimestamp();
    }

    /// <summary>The encoding for commands and replies. Switches to UTF-8 after <c>OPTS UTF8 ON</c>.</summary>
    public Encoding Encoding { get; set; }

    /// <summary>True once the stream can no longer be trusted.</summary>
    public bool IsFaulted { get; private set; }

    /// <summary>Why the connection faulted.</summary>
    public string? FaultReason { get; private set; }

    /// <summary>The <see cref="TimeProvider"/> timestamp of the last command sent or reply read.</summary>
    public long LastActivity { get; private set; }

    /// <summary>Bytes received but not yet consumed. Phase 3 checks this is 0 before starting TLS.</summary>
    public int BufferedByteCount => _bufferEnd - _bufferStart;

    /// <summary>Marks the connection unusable.</summary>
    public void MarkFaulted(string reason)
    {
        if (!IsFaulted)
        {
            IsFaulted = true;
            FaultReason = reason;
        }
    }

    /// <summary>Sends a command and reads the reply.</summary>
    public async ValueTask<FtpReply> ExecuteAsync(string command, CancellationToken ct)
    {
        await SendCommandAsync(command, ct).ConfigureAwait(false);
        return await ReadReplyAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sends one command line. <paramref name="command"/> must not contain CR or LF (S8).</summary>
    public async ValueTask SendCommandAsync(string command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ArgumentException("A command must not contain CR or LF.", nameof(command));
        }

        ThrowIfFaulted();
        var encoded = Encoding.GetBytes(command);
        var doubled = encoded.Count(b => b == Iac);
        var wire = new byte[encoded.Length + doubled + 2];
        var position = 0;
        foreach (var b in encoded)
        {
            wire[position++] = b;
            if (b == Iac)
            {
                wire[position++] = Iac;
            }
        }

        wire[position++] = CarriageReturn;
        wire[position] = LineFeed;

        var loggable = Redact(command);
        FtpLog.Command(_logger, loggable);

        await RunWithTimeoutAsync(
            _options.ResponseTimeout,
            async token =>
            {
                await _stream.WriteAsync(wire, token).ConfigureAwait(false);
                await _stream.FlushAsync(token).ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
        FtpTelemetry.BytesSent.Add(wire.Length);
        LastActivity = _timeProvider.GetTimestamp();
    }

    /// <summary>Reads one complete reply within <see cref="FileTransferClientOptions.ResponseTimeout"/>.</summary>
    /// <exception cref="ConnectionLostException">The server sent 421 or closed the connection.</exception>
    /// <exception cref="TimeoutException">No complete reply arrived in time.</exception>
    public ValueTask<FtpReply> ReadReplyAsync(CancellationToken ct) => ReadReplyAsync(_options.ResponseTimeout, ct);

    /// <summary>Reads one complete reply within <paramref name="timeout"/>.</summary>
    public async ValueTask<FtpReply> ReadReplyAsync(TimeSpan timeout, CancellationToken ct)
    {
        ThrowIfFaulted();
        var reply = await RunWithTimeoutAsync(timeout, ReadReplyCoreAsync, ct).ConfigureAwait(false);
        LastActivity = _timeProvider.GetTimestamp();
        if (reply.Code == 421)
        {
            MarkFaulted("the server sent 421");
            throw new ConnectionLostException($"The server closed the session: 421 {reply.Text}", TransferProtocol.Ftp, _options.Host);
        }

        return reply;
    }

    public ValueTask DisposeAsync()
    {
        MarkFaulted("disposed");
        return _stream.DisposeAsync();
    }

    private static string Redact(string command) =>
        command.StartsWith("PASS ", StringComparison.OrdinalIgnoreCase) || command.StartsWith("ACCT ", StringComparison.OrdinalIgnoreCase)
            ? string.Concat(command.AsSpan(0, 5), "****")
            : command;

    private void ThrowIfFaulted()
    {
        if (IsFaulted)
        {
            throw new ConnectionLostException($"The control connection is unusable ({FaultReason}).", TransferProtocol.Ftp, _options.Host);
        }
    }

    private async ValueTask<FtpReply> ReadReplyCoreAsync(CancellationToken ct)
    {
        _replyBytes = 0;
        while (true)
        {
            var line = await ReadLineAsync(ct).ConfigureAwait(false);
            FtpLog.ReplyLine(_logger, line);
            var reply = _parser.AddLine(line);
            if (reply is not null)
            {
                return reply;
            }
        }
    }

    /// <summary>Reads bytes up to LF, strips Telnet IAC sequences, and decodes the line.</summary>
    private async ValueTask<string> ReadLineAsync(CancellationToken ct)
    {
        _line.Clear();
        while (true)
        {
            if (_bufferStart == _bufferEnd)
            {
                var read = await _stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new ConnectionLostException("The server closed the control connection.", TransferProtocol.Ftp, _options.Host);
                }

                FtpTelemetry.BytesReceived.Add(read);
                _bufferStart = 0;
                _bufferEnd = read;
            }

            while (_bufferStart < _bufferEnd)
            {
                var b = _buffer[_bufferStart++];
                switch (_telnetState)
                {
                    case 1:
                        // After IAC: IAC IAC is a literal 0xFF; WILL/WONT/DO/DONT (251..254) take one more byte; others are dropped.
                        if (b == Iac)
                        {
                            _telnetState = 0;
                            AppendLineByte(b);
                        }
                        else
                        {
                            _telnetState = b is >= 251 and <= 254 ? 2 : 0;
                        }

                        break;
                    case 2:
                        _telnetState = 0;
                        break;
                    default:
                        if (b == Iac)
                        {
                            _telnetState = 1;
                        }
                        else if (b == LineFeed)
                        {
                            if (_line.Count > 0 && _line[^1] == CarriageReturn)
                            {
                                _line.RemoveAt(_line.Count - 1);
                            }

                            return Encoding.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_line));
                        }
                        else
                        {
                            AppendLineByte(b);
                        }

                        break;
                }
            }
        }
    }

    private void AppendLineByte(byte b)
    {
        // S10: bound what a hostile server can make us buffer before the parser sees the line.
        if (++_replyBytes > FtpReplyParser.MaxChars)
        {
            throw new ProtocolViolationException($"FTP reply exceeded {FtpReplyParser.MaxChars} bytes.", TransferProtocol.Ftp, _options.Host);
        }

        _line.Add(b);
    }

    private async ValueTask RunWithTimeoutAsync(TimeSpan timeout, Func<CancellationToken, ValueTask> operation, CancellationToken ct)
    {
        await RunWithTimeoutAsync<object?>(
            timeout,
            async token =>
            {
                await operation(token).ConfigureAwait(false);
                return null;
            },
            ct).ConfigureAwait(false);
    }

    private async ValueTask<T> RunWithTimeoutAsync<T>(TimeSpan timeout, Func<CancellationToken, ValueTask<T>> operation, CancellationToken ct)
    {
        using var timeoutSource = new CancellationTokenSource(timeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
        try
        {
            return await operation(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            MarkFaulted("a response timed out");
            throw new TimeoutException($"The server did not respond within {timeout.TotalSeconds:0.#} s.");
        }
        catch (OperationCanceledException)
        {
            MarkFaulted("an operation was cancelled and the reply stream is out of step");
            throw;
        }
        catch (IOException ex)
        {
            MarkFaulted("an I/O error occurred");
            throw new ConnectionLostException($"The control connection failed: {ex.Message}", TransferProtocol.Ftp, _options.Host, ex);
        }
        catch (FileTransferException ex)
        {
            MarkFaulted(ex.GetType().Name);
            throw;
        }
    }
}
