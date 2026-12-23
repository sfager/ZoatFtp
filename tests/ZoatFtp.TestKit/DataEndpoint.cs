using System.Net;
using System.Net.Sockets;

namespace ZoatFtp.TestKit;

/// <summary>
/// An in-process listener standing in for an FTP server's passive data port. Put <see cref="Port"/> in the transcript's
/// <c>227</c> or <c>229</c> reply, and the client connects to it.
/// </summary>
public sealed class DataEndpoint : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(30));
    private readonly Task<byte[]> _run;

    private DataEndpoint(Func<NetworkStream, CancellationToken, Task<byte[]>> behavior)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(1);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _run = RunAsync(behavior);
    }

    /// <summary>The loopback port to advertise.</summary>
    public int Port { get; }

    /// <summary>Accepts one connection, sends <paramref name="payload"/>, and closes it, like a server finishing a download or a listing.</summary>
    public static DataEndpoint Serving(byte[] payload) => new(async (stream, ct) =>
    {
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        return [];
    });

    /// <summary>Accepts one connection and reads until the client closes it, like a server receiving an upload. The bytes are the result of <see cref="ReceivedAsync"/>.</summary>
    public static DataEndpoint Receiving() => new(async (stream, ct) =>
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        return buffer.ToArray();
    });

    /// <summary>Accepts one connection, sends <paramref name="first"/>, then keeps it open until the client closes it or the endpoint is disposed.</summary>
    public static DataEndpoint Stalling(byte[] first) => new(async (stream, ct) =>
    {
        await stream.WriteAsync(first, ct).ConfigureAwait(false);
        var scratch = new byte[1];
        while (await stream.ReadAsync(scratch, ct).ConfigureAwait(false) > 0)
        {
        }

        return [];
    });

    /// <summary>The bytes the client sent (for <see cref="Receiving"/>), once the client has closed the connection.</summary>
    public Task<byte[]> ReceivedAsync() => _run;

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _run.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The test finished without the client ever connecting or closing.
        }
        catch (IOException)
        {
        }
        finally
        {
            _listener.Stop();
            _cts.Dispose();
        }
    }

    private async Task<byte[]> RunAsync(Func<NetworkStream, CancellationToken, Task<byte[]>> behavior)
    {
        using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
        await using var stream = client.GetStream();
        return await behavior(stream, _cts.Token).ConfigureAwait(false);
    }
}
