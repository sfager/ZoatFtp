using System.Net;
using System.Net.Sockets;

namespace ZoatFtp;

/// <summary>Opens a direct TCP connection with Nagle disabled and TCP keep-alive on.</summary>
/// <remarks>RFC 9293 (TCP); keep-alive per RFC 1122 §4.2.3.6 and the FTP keep-alive section of the guide.</remarks>
public sealed class TcpDialer : IConnectionDialer
{
    /// <inheritdoc/>
    public async ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            await socket.ConnectAsync(target.Host, target.Port, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new ConnectionLostException($"Could not connect to {target.Host}:{target.Port}: {ex.SocketErrorCode}.", host: target.Host, innerException: ex);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
