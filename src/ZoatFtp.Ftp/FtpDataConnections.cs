using System.Net;
using System.Net.Sockets;

namespace ZoatFtp.Ftp;

/// <summary>A data connection that has been negotiated on the control channel but not yet used.</summary>
/// <remarks>
/// Passive connections are opened before the transfer command is sent; active connections are accepted after the
/// server's 125 or 150 reply (RFC 959 §3.2, transfer sequence in the guide).
/// </remarks>
internal abstract class PendingDataConnection : IAsyncDisposable
{
    /// <summary>True for passive mode: connect first, then send the transfer command.</summary>
    public abstract bool ConnectsBeforeCommand { get; }

    /// <summary>Connects (passive) or accepts (active) the data socket and returns its stream.</summary>
    public abstract ValueTask<Stream> OpenAsync(CancellationToken ct);

    public abstract ValueTask DisposeAsync();
}

/// <summary>Passive mode (RFC 959 §4.1.2 PASV, RFC 2428 §3 EPSV): dial the server's data port through the connection dialer.</summary>
internal sealed class PassiveDataConnection(IConnectionDialer dialer, DnsEndPoint target, FtpClientOptions options) : PendingDataConnection
{
    public override bool ConnectsBeforeCommand => true;

    public override async ValueTask<Stream> OpenAsync(CancellationToken ct)
    {
        using var timeoutSource = new CancellationTokenSource(options.DataConnectTimeout, options.TimeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
        try
        {
            return await dialer.ConnectAsync(target, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            throw new TimeoutException($"The data connection to {target.Host}:{target.Port} was not open within {options.DataConnectTimeout.TotalSeconds:0.#} s.");
        }
    }

    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Active mode (RFC 959 §3.2 PORT, RFC 2428 §2 EPRT): listen locally and accept the server's connection.
/// Connections from addresses other than the control peer are closed and ignored (RFC 2577 §4, security requirement S9).
/// </summary>
internal sealed class ActiveDataConnection : PendingDataConnection
{
    private readonly TcpListener _listener;
    private readonly IReadOnlyList<IPAddress> _allowedPeers;
    private readonly FtpClientOptions _options;
    private readonly Action<IPAddress> _onRejected;

    public ActiveDataConnection(TcpListener listener, IReadOnlyList<IPAddress> allowedPeers, FtpClientOptions options, Action<IPAddress> onRejected)
    {
        _listener = listener;
        _allowedPeers = allowedPeers;
        _options = options;
        _onRejected = onRejected;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public override bool ConnectsBeforeCommand => false;

    public override async ValueTask<Stream> OpenAsync(CancellationToken ct)
    {
        using var timeoutSource = new CancellationTokenSource(_options.DataConnectTimeout, _options.TimeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
        try
        {
            while (true)
            {
                var socket = await _listener.AcceptSocketAsync(linked.Token).ConfigureAwait(false);
                var peer = ((IPEndPoint)socket.RemoteEndPoint!).Address;
                if (IsAllowed(peer))
                {
                    socket.NoDelay = true;
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    return new NetworkStream(socket, ownsSocket: true);
                }

                _onRejected(peer);
                socket.Dispose();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            throw new TimeoutException($"The server did not open the data connection within {_options.DataConnectTimeout.TotalSeconds:0.#} s.");
        }
    }

    public override ValueTask DisposeAsync()
    {
        _listener.Stop();
        return ValueTask.CompletedTask;
    }

    private bool IsAllowed(IPAddress peer)
    {
        var normalized = peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer;
        foreach (var allowed in _allowedPeers)
        {
            if ((allowed.IsIPv4MappedToIPv6 ? allowed.MapToIPv4() : allowed).Equals(normalized))
            {
                return true;
            }
        }

        return false;
    }
}
