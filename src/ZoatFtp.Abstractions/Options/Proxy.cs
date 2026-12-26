using System.Net;

namespace ZoatFtp;

/// <summary>
/// Opens outbound TCP connections. Protocol code never opens a socket itself, so a proxy dialer can be swapped in.
/// </summary>
public interface IConnectionDialer
{
    /// <summary>Connects to <paramref name="target"/> and returns the connected stream.</summary>
    ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default);
}

/// <summary>SOCKS5 proxy settings (RFC 1928, RFC 1929).</summary>
/// <param name="Host">Proxy host name or address.</param>
/// <param name="Port">Proxy port.</param>
public sealed record Socks5ProxyOptions(string Host, int Port = 1080)
{
    /// <summary>Username and password for RFC 1929 authentication; null offers no authentication.</summary>
    public NetworkCredential? Credentials { get; init; }

    /// <summary>Where target names are resolved.</summary>
    public ProxyDnsMode Dns { get; init; } = ProxyDnsMode.Remote;
}
