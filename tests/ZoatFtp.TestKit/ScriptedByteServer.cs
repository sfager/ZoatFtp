using System.Net;
using System.Net.Sockets;

namespace ZoatFtp.TestKit;

/// <summary>One step of a binary conversation.</summary>
public abstract record ByteStep
{
    /// <summary>The client must send exactly these bytes next.</summary>
    public static ByteStep Expect(params byte[] bytes) => new ExpectStep(bytes);

    /// <summary>The server sends these bytes in one write.</summary>
    public static ByteStep Send(params byte[] bytes) => new SendStep(bytes, 0);

    /// <summary>The server sends these bytes in writes of <paramref name="chunkSize"/> bytes, flushing after each.</summary>
    public static ByteStep SendFragmented(int chunkSize, params byte[] bytes) => new SendStep(bytes, chunkSize);

    /// <summary>The server reads <paramref name="count"/> bytes without checking them and records them in <see cref="ScriptedByteServer.Captured"/>.</summary>
    public static ByteStep Capture(int count) => new CaptureStep(count);

    /// <summary>The server closes the connection.</summary>
    public static ByteStep Close() => new CloseStep();

    internal sealed record ExpectStep(byte[] Bytes) : ByteStep;

    internal sealed record CaptureStep(int Count) : ByteStep;

    internal sealed record SendStep(byte[] Bytes, int ChunkSize) : ByteStep;

    internal sealed record CloseStep : ByteStep;
}

/// <summary>
/// A loopback server that plays a binary script to one client, such as a fake SOCKS5 proxy. After the script it can
/// keep the connection open and echo what the client sends, so tests can read data that follows the handshake.
/// </summary>
public sealed class ScriptedByteServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _run;
    private readonly List<byte[]> _captured = [];

    private ScriptedByteServer(IReadOnlyList<ByteStep> steps, TimeSpan timeout, TimeProvider timeProvider)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(1);
        EndPoint = (IPEndPoint)_listener.LocalEndpoint;
        _cts = new CancellationTokenSource(timeout, timeProvider);
        _run = RunAsync(steps, _cts.Token);
    }

    /// <summary>The loopback endpoint the client connects to.</summary>
    public IPEndPoint EndPoint { get; }

    /// <summary>Bytes recorded by <see cref="ByteStep.Capture"/> steps, in order.</summary>
    public IReadOnlyList<byte[]> Captured => _captured;

    /// <summary>Completes when the script is done; faults with <see cref="TranscriptMismatchException"/> if the client deviates.</summary>
    public Task Completion => _completion.Task;

    /// <summary>Starts a server. The connection stays open after the script until the server is disposed.</summary>
    public static ScriptedByteServer Start(IReadOnlyList<ByteStep> steps, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return new ScriptedByteServer(steps, timeout ?? TimeSpan.FromSeconds(30), timeProvider ?? TimeProvider.System);
    }

    /// <summary>Stops the server.</summary>
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        await _run.ConfigureAwait(false);
        _listener.Stop();
        _cts.Dispose();
    }

    private async Task RunAsync(IReadOnlyList<ByteStep> steps, CancellationToken ct)
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            client.NoDelay = true;
            var stream = client.GetStream();
            var index = 0;
            foreach (var step in steps)
            {
                index++;
                switch (step)
                {
                    case ByteStep.SendStep send when send.ChunkSize <= 0:
                        await stream.WriteAsync(send.Bytes, ct).ConfigureAwait(false);
                        break;
                    case ByteStep.SendStep send:
                        for (var offset = 0; offset < send.Bytes.Length; offset += send.ChunkSize)
                        {
                            var length = Math.Min(send.ChunkSize, send.Bytes.Length - offset);
                            await stream.WriteAsync(send.Bytes.AsMemory(offset, length), ct).ConfigureAwait(false);
                            await stream.FlushAsync(ct).ConfigureAwait(false);
                        }

                        break;
                    case ByteStep.ExpectStep expect:
                        var actual = new byte[expect.Bytes.Length];
                        try
                        {
                            await stream.ReadExactlyAsync(actual, ct).ConfigureAwait(false);
                        }
                        catch (EndOfStreamException)
                        {
                            throw new TranscriptMismatchException($"Step {index}: expected {Convert.ToHexString(expect.Bytes)} but the client disconnected.");
                        }

                        if (!actual.AsSpan().SequenceEqual(expect.Bytes))
                        {
                            throw new TranscriptMismatchException($"Step {index}: expected {Convert.ToHexString(expect.Bytes)} but received {Convert.ToHexString(actual)}.");
                        }

                        break;
                    case ByteStep.CaptureStep capture:
                        var bytes = new byte[capture.Count];
                        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                        _captured.Add(bytes);
                        break;
                    case ByteStep.CloseStep:
                        client.Close();
                        _completion.TrySetResult();
                        return;
                }
            }

            _completion.TrySetResult();

            // Keep the connection open (so the client can read what follows) until the server is disposed.
            var sink = new byte[256];
            while (await stream.ReadAsync(sink, ct).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _completion.TrySetException(new TranscriptMismatchException("Script did not finish before the server was disposed or timed out."));
        }
        catch (Exception ex)
        {
            _completion.TrySetException(ex);
        }
    }
}
