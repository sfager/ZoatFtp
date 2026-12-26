using System.Text;

namespace ZoatFtp;

/// <summary>Settings shared by every client: target, timeouts and proxy.</summary>
public abstract class FileTransferClientOptions
{
    /// <summary>Server host name or address. Required.</summary>
    public string Host { get; init; } = string.Empty;

    /// <summary>Server port; 0 selects the protocol default.</summary>
    public int Port { get; init; }

    /// <summary>TCP connect, proxy handshake, and TLS or SSH handshake together. Default 15 s.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Each FTP reply and each SSH or SFTP response. Default 30 s.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Opening or accepting an FTP data connection. Default 15 s.</summary>
    public TimeSpan DataConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>No bytes moved on an open transfer. Default 60 s.</summary>
    public TimeSpan TransferStallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Replies after ABOR. Default 10 s.</summary>
    public TimeSpan AbortTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Best-effort QUIT or SSH disconnect in DisposeAsync. Default 2 s.</summary>
    public TimeSpan DisconnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>SOCKS5 proxy for every outbound connection; null connects directly. Never read from the environment.</summary>
    public Socks5ProxyOptions? Proxy { get; init; }

    /// <summary>Clock for timeouts; tests supply a fake.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Checks the options and throws <see cref="ValidationException"/> naming the first bad property.
    /// Clients call this from their constructors. Overrides must call the base method.
    /// </summary>
    public virtual void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ValidationException(nameof(Host), "Host is required.");
        }

        if (Port is < 0 or > 65535)
        {
            throw new ValidationException(nameof(Port), "Port must be between 0 and 65535.");
        }

        RequireTimeout(ConnectTimeout, nameof(ConnectTimeout));
        RequireTimeout(ResponseTimeout, nameof(ResponseTimeout));
        RequireTimeout(DataConnectTimeout, nameof(DataConnectTimeout));
        RequireTimeout(TransferStallTimeout, nameof(TransferStallTimeout));
        RequireTimeout(AbortTimeout, nameof(AbortTimeout));
        RequireTimeout(DisconnectTimeout, nameof(DisconnectTimeout));
        ArgumentNullException.ThrowIfNull(TimeProvider);

        if (Proxy is { } proxy)
        {
            ValidateProxy(proxy);
        }
    }

    private static void RequireTimeout(TimeSpan value, string name)
    {
        if (value != Timeout.InfiniteTimeSpan && value <= TimeSpan.Zero)
        {
            throw new ValidationException(name, $"{name} must be positive or Timeout.InfiniteTimeSpan.");
        }
    }

    private static void ValidateProxy(Socks5ProxyOptions proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy.Host))
        {
            throw new ValidationException(nameof(Proxy), "Proxy host is required.");
        }

        if (proxy.Port is < 1 or > 65535)
        {
            throw new ValidationException(nameof(Proxy), "Proxy port must be between 1 and 65535.");
        }

        if (proxy.Credentials is { } credentials)
        {
            // RFC 1929 §2: UNAME and PASSWD are 1 to 255 bytes each.
            if (Utf8Length(credentials.UserName) is < 1 or > 255)
            {
                throw new ValidationException(nameof(Proxy), "Proxy user name must be 1 to 255 UTF-8 bytes.");
            }

            if (Utf8Length(credentials.Password) is < 1 or > 255)
            {
                throw new ValidationException(nameof(Proxy), "Proxy password must be 1 to 255 UTF-8 bytes.");
            }
        }
    }

    private static int Utf8Length(string? value) => value is null ? 0 : Encoding.UTF8.GetByteCount(value);
}
