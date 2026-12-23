using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ZoatFtp;

/// <summary>
/// Connects through a SOCKS5 proxy using the <c>CONNECT</c> command.
/// </summary>
/// <remarks>
/// RFC 1928 §3 method selection, §4 requests, §5 addressing, §6 replies; RFC 1929 §2 username and password.
/// The handshake reads exact byte counts, so nothing past the proxy's reply is consumed: the next bytes on the
/// returned stream may be the target server's greeting. A failed proxy never falls back to a direct connection.
/// Create one dialer per session so <see cref="ProxyDnsMode.Local"/> resolves each name only once.
/// </remarks>
public sealed class Socks5Dialer : IConnectionDialer
{
    private const byte Version = 5;
    private const byte AuthVersion = 1;
    private const byte MethodNone = 0x00;
    private const byte MethodUserPass = 0x02;
    private const byte MethodNoAcceptable = 0xFF;
    private const byte CommandConnect = 0x01;
    private const byte AddressIPv4 = 0x01;
    private const byte AddressDomain = 0x03;
    private const byte AddressIPv6 = 0x04;

    private readonly Socks5ProxyOptions _options;
    private readonly IConnectionDialer _proxyDialer;
    private readonly Dictionary<string, IPAddress> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _resolvedLock = new();

    /// <summary>Creates a dialer for one proxy.</summary>
    /// <param name="options">Proxy settings.</param>
    /// <param name="proxyDialer">How to reach the proxy itself; defaults to <see cref="TcpDialer"/>.</param>
    public Socks5Dialer(Socks5ProxyOptions options, IConnectionDialer? proxyDialer = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _proxyDialer = proxyDialer ?? new TcpDialer();
    }

    /// <inheritdoc/>
    public async ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var stream = await _proxyDialer.ConnectAsync(new DnsEndPoint(_options.Host, _options.Port), ct).ConfigureAwait(false);
        try
        {
            await HandshakeAsync(stream, target, ct).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask HandshakeAsync(Stream stream, DnsEndPoint target, CancellationToken ct)
    {
        try
        {
            var credentials = _options.Credentials;
            await NegotiateMethodAsync(stream, credentials is not null, ct).ConfigureAwait(false);
            var address = await ResolveTargetAsync(target, ct).ConfigureAwait(false);
            await SendConnectAsync(stream, address, target, ct).ConfigureAwait(false);
            await ReadConnectReplyAsync(stream, target, ct).ConfigureAwait(false);
        }
        catch (EndOfStreamException ex)
        {
            throw new ConnectionLostException("The SOCKS5 proxy closed the connection during the handshake.", host: target.Host, innerException: ex);
        }
    }

    private async ValueTask NegotiateMethodAsync(Stream stream, bool offerUserPass, CancellationToken ct)
    {
        // RFC 1928 §3: VER, NMETHODS, METHODS. Offer 0x02 only when credentials are set.
        byte[] hello = offerUserPass ? [Version, 2, MethodNone, MethodUserPass] : [Version, 1, MethodNone];
        await stream.WriteAsync(hello, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var choice = new byte[2];
        await stream.ReadExactlyAsync(choice, ct).ConfigureAwait(false);
        if (choice[0] != Version)
        {
            throw new ProtocolViolationException($"SOCKS5 proxy answered with protocol version {choice[0]}.");
        }

        switch (choice[1])
        {
            case MethodNone:
                return;
            case MethodUserPass when offerUserPass:
                await AuthenticateAsync(stream, ct).ConfigureAwait(false);
                return;
            case MethodNoAcceptable:
                throw new ProxyConnectionException("The SOCKS5 proxy accepts none of the offered authentication methods.", _options.Host, MethodNoAcceptable);
            default:
                throw new ProtocolViolationException($"SOCKS5 proxy selected method 0x{choice[1]:X2}, which was not offered.");
        }
    }

    private async ValueTask AuthenticateAsync(Stream stream, CancellationToken ct)
    {
        // RFC 1929 §2: VER=1, ULEN, UNAME, PLEN, PASSWD. Both are UTF-8, 1 to 255 bytes (checked by options validation).
        var credentials = _options.Credentials!;
        var user = Encoding.UTF8.GetBytes(credentials.UserName);
        var password = Encoding.UTF8.GetBytes(credentials.Password);
        if (user.Length is < 1 or > 255 || password.Length is < 1 or > 255)
        {
            throw new ValidationException("Proxy", "Proxy user name and password must be 1 to 255 UTF-8 bytes.");
        }

        var request = new byte[3 + user.Length + password.Length];
        request[0] = AuthVersion;
        request[1] = (byte)user.Length;
        user.CopyTo(request.AsSpan(2));
        request[2 + user.Length] = (byte)password.Length;
        password.CopyTo(request.AsSpan(3 + user.Length));
        try
        {
            await stream.WriteAsync(request, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(request);
            Array.Clear(password);
        }

        var status = new byte[2];
        await stream.ReadExactlyAsync(status, ct).ConfigureAwait(false);
        if (status[0] != AuthVersion)
        {
            throw new ProtocolViolationException($"SOCKS5 proxy answered the authentication with version {status[0]}.");
        }

        if (status[1] != 0)
        {
            throw new ProxyConnectionException("The SOCKS5 proxy rejected the user name or password.", _options.Host, status[1], credentialsRejected: true);
        }
    }

    private async ValueTask<IPAddress?> ResolveTargetAsync(DnsEndPoint target, CancellationToken ct)
    {
        if (IPAddress.TryParse(target.Host, out var literal))
        {
            return literal;
        }

        if (_options.Dns == ProxyDnsMode.Remote)
        {
            return null;
        }

        lock (_resolvedLock)
        {
            if (_resolved.TryGetValue(target.Host, out var cached))
            {
                return cached;
            }
        }

        var addresses = await Dns.GetHostAddressesAsync(target.Host, ct).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new ConnectionLostException($"Could not resolve {target.Host}.", host: target.Host);
        }

        lock (_resolvedLock)
        {
            // The first answer wins and is reused for every later connection in this session.
            return _resolved.TryAdd(target.Host, addresses[0]) ? addresses[0] : _resolved[target.Host];
        }
    }

    private static async ValueTask SendConnectAsync(Stream stream, IPAddress? address, DnsEndPoint target, CancellationToken ct)
    {
        // RFC 1928 §4: VER, CMD, RSV, ATYP, DST.ADDR, DST.PORT (network order).
        byte[] request;
        if (address is null)
        {
            var name = Encoding.UTF8.GetBytes(target.Host);
            if (name.Length is < 1 or > 255)
            {
                throw new ArgumentException("A SOCKS5 domain name must be 1 to 255 UTF-8 bytes.", nameof(target));
            }

            request = new byte[7 + name.Length];
            request[3] = AddressDomain;
            request[4] = (byte)name.Length;
            name.CopyTo(request.AsSpan(5));
        }
        else if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            request = new byte[10];
            request[3] = AddressIPv4;
            address.TryWriteBytes(request.AsSpan(4), out _);
        }
        else
        {
            request = new byte[22];
            request[3] = AddressIPv6;
            address.TryWriteBytes(request.AsSpan(4), out _);
        }

        request[0] = Version;
        request[1] = CommandConnect;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(request.Length - 2), (ushort)target.Port);
        await stream.WriteAsync(request, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async ValueTask ReadConnectReplyAsync(Stream stream, DnsEndPoint target, CancellationToken ct)
    {
        // RFC 1928 §6: VER, REP, RSV, ATYP, BND.ADDR, BND.PORT. Read the whole reply and not one byte more.
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (header[0] != Version)
        {
            throw new ProtocolViolationException($"SOCKS5 proxy answered the request with protocol version {header[0]}.");
        }

        if (header[1] != 0)
        {
            throw new ProxyConnectionException($"The SOCKS5 proxy could not connect to {target.Host}:{target.Port} (reply {header[1]}).", _options.Host, header[1], host: target.Host);
        }

        int remaining;
        switch (header[3])
        {
            case AddressIPv4:
                remaining = 4;
                break;
            case AddressIPv6:
                remaining = 16;
                break;
            case AddressDomain:
                var length = new byte[1];
                await stream.ReadExactlyAsync(length, ct).ConfigureAwait(false);
                remaining = length[0];
                break;
            default:
                throw new ProtocolViolationException($"SOCKS5 proxy sent unknown address type 0x{header[3]:X2}.");
        }

        // The bound address is not used, but it must be consumed. Length is at most 255 + 2 bytes.
        var rest = new byte[remaining + 2];
        await stream.ReadExactlyAsync(rest, ct).ConfigureAwait(false);
    }
}
