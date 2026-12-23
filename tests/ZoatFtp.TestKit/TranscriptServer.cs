using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ZoatFtp.TestKit;

/// <summary>
/// An in-process FTP control-channel server that replays a <see cref="Transcript"/> to one client on the loopback
/// interface, and fails on any command that is not the next expected one.
/// </summary>
/// <remarks>
/// Failures surface through <see cref="Completion"/> and <see cref="DisposeAsync"/>, never only on the server's
/// background loop, so a test cannot pass by accident. Command lines are capped at <see cref="MaxLineLength"/> bytes.
/// </remarks>
public sealed class TranscriptServer : IAsyncDisposable
{
    /// <summary>The longest client line the server accepts, terminator included.</summary>
    public const int MaxLineLength = 8192;

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _run;
    private Exception? _trailingFailure;

    private TranscriptServer(Transcript transcript, TimeSpan timeout, TimeProvider timeProvider)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(1);
        EndPoint = (IPEndPoint)_listener.LocalEndpoint;
        _cts = new CancellationTokenSource(timeout, timeProvider);
        _run = RunAsync(transcript, _cts.Token);
    }

    /// <summary>The loopback endpoint the client connects to.</summary>
    public IPEndPoint EndPoint { get; }

    /// <summary>
    /// Completes when every step has been played. Faults with <see cref="TranscriptMismatchException"/> if the client
    /// sends the wrong line, disconnects early, or the server times out.
    /// </summary>
    public Task Completion => _completion.Task;

    /// <summary>Starts a server on a free loopback port.</summary>
    /// <param name="transcript">The conversation.</param>
    /// <param name="timeout">Upper bound for the whole conversation; 30 s by default.</param>
    /// <param name="timeProvider">Clock for the timeout.</param>
    public static TranscriptServer Start(Transcript transcript, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        return new TranscriptServer(transcript, timeout ?? DefaultTimeout, timeProvider ?? TimeProvider.System);
    }

    /// <summary>Starts a server from transcript text.</summary>
    public static TranscriptServer Start(string transcript, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
        => Start(Transcript.Parse(transcript), timeout, timeProvider);

    /// <summary>
    /// Stops the server. Throws <see cref="TranscriptMismatchException"/> if the client sent anything after the
    /// transcript ended.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _run.ConfigureAwait(false);
        }
        finally
        {
            _listener.Stop();
            _cts.Dispose();
        }

        if (_trailingFailure is not null)
        {
            throw _trailingFailure;
        }
    }

    private async Task RunAsync(Transcript transcript, CancellationToken ct)
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            var stream = client.GetStream();
            var reader = new LineReader(stream);

            var index = 0;
            foreach (var step in transcript.Steps)
            {
                index++;
                switch (step.Kind)
                {
                    case TranscriptStepKind.ServerSends:
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(step.Text + "\r\n"), ct).ConfigureAwait(false);
                        break;

                    case TranscriptStepKind.ClientSends:
                        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false)
                            ?? throw new TranscriptMismatchException($"Step {index}: expected client line '{step.Text}' but the client disconnected.");
                        if (line != step.Text)
                        {
                            throw new TranscriptMismatchException($"Step {index}: expected client line '{step.Text}' but received '{line}'.");
                        }

                        break;

                    case TranscriptStepKind.ServerCloses:
                        client.Close();
                        _completion.TrySetResult();
                        return;
                }
            }

            _completion.TrySetResult();

            // Anything the client sends after the transcript has ended is an unexpected command.
            var extra = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (extra is not null)
            {
                _trailingFailure = new TranscriptMismatchException($"Transcript ended but the client sent '{extra}'.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _completion.TrySetException(new TranscriptMismatchException("Transcript did not finish before the server was disposed or timed out."));
        }
        catch (Exception ex)
        {
            _completion.TrySetException(ex);
        }
    }

    /// <summary>Reads CRLF-terminated lines, rejecting bare LF and lines over <see cref="MaxLineLength"/>.</summary>
    private sealed class LineReader(NetworkStream stream)
    {
        private readonly byte[] _buffer = new byte[MaxLineLength];
        private int _start;
        private int _end;

        public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                var span = _buffer.AsSpan(_start, _end - _start);
                var lf = span.IndexOf((byte)'\n');
                if (lf >= 0)
                {
                    if (lf == 0 || span[lf - 1] != (byte)'\r')
                    {
                        throw new TranscriptMismatchException("Client line was not terminated by CRLF.");
                    }

                    var text = Encoding.UTF8.GetString(span[..(lf - 1)]);
                    _start += lf + 1;
                    return text;
                }

                if (_end - _start >= MaxLineLength)
                {
                    throw new TranscriptMismatchException($"Client line exceeded {MaxLineLength} bytes.");
                }

                if (_start > 0)
                {
                    Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }

                var read = await stream.ReadAsync(_buffer.AsMemory(_end), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return _end == _start
                        ? null
                        : throw new TranscriptMismatchException("Client disconnected in the middle of a line.");
                }

                _end += read;
            }
        }
    }
}
