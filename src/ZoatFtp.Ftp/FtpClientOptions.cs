using System.Net;
using System.Text;

namespace ZoatFtp.Ftp;

/// <summary>Settings for <see cref="FtpClient"/>.</summary>
public sealed class FtpClientOptions : FileTransferClientOptions
{
    /// <summary>The default FTP control port, 21.</summary>
    public const int DefaultPort = 21;

    /// <summary>Login credentials. Defaults to anonymous.</summary>
    public FtpCredentials Credentials { get; init; } = FtpCredentials.Anonymous;

    /// <summary>Sent with <c>ACCT</c> if the server answers the login with 332.</summary>
    public string? Account { get; init; }

    /// <summary>If set, sent as <c>HOST</c> before login to pick a virtual host (RFC 7151).</summary>
    public string? SendHost { get; init; }

    /// <summary>Control channel encoding used until the server accepts <c>OPTS UTF8 ON</c>. Default Latin-1.</summary>
    public Encoding FallbackEncoding { get; init; } = Encoding.Latin1;

    /// <summary>Send <c>NOOP</c> when the control connection has been idle this long. Default 60 s; <see cref="Timeout.InfiniteTimeSpan"/> turns it off.</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Control channel protection.</summary>
    public FtpEncryption Encryption { get; init; } = FtpEncryption.None;

    /// <summary>Do not log the plain-text warning (S1) when <see cref="Encryption"/> is <see cref="FtpEncryption.None"/>.</summary>
    public bool SuppressPlaintextWarning { get; init; }

    /// <summary>Allow the non-standard two-argument <c>MDTM</c> to set a modification time when the server lacks <c>MFMT</c>.</summary>
    public bool AllowMdtmWrite { get; init; }

    /// <summary>How data connections are opened. Default <see cref="FtpDataConnectionMode.Auto"/>.</summary>
    public FtpDataConnectionMode DataConnectionMode { get; init; } = FtpDataConnectionMode.Auto;

    /// <summary>Whether to trust the address in a <c>PASV</c> reply. Default ignores it (RFC 2577 §3).</summary>
    public PassiveAddressPolicy PassiveAddressPolicy { get; init; } = PassiveAddressPolicy.IgnoreReplyAddress;

    /// <summary>Local ports to listen on in active mode; null lets the OS choose.</summary>
    public FtpPortRange? ActivePortRange { get; init; }

    /// <summary>
    /// The address the server should connect back to in active mode. Required for the active modes, because the library
    /// cannot tell which of this machine's addresses the server can reach.
    /// </summary>
    public IPAddress? ActiveAddress { get; init; }

    /// <summary>
    /// Extra source addresses accepted for active-mode data connections, besides the control server's own address.
    /// Empty by default (RFC 2577 §4). Use it only when NAT or a container network changes the server's address.
    /// </summary>
    public IReadOnlyList<IPAddress> ActiveAllowedPeers { get; init; } = [];

    /// <summary>Parsers tried before the built-in Unix and DOS parsers when a server has no <c>MLSD</c>.</summary>
    public IReadOnlyList<IFtpListParser> CustomListParsers { get; init; } = [];

    /// <summary>The port to connect to: <see cref="FileTransferClientOptions.Port"/>, or 21 when that is 0.</summary>
    public int EffectivePort => Port == 0 ? DefaultPort : Port;

    /// <inheritdoc/>
    public override void Validate()
    {
        base.Validate();
        if (Credentials is null)
        {
            throw new ValidationException(nameof(Credentials), "Credentials are required.");
        }

        RejectLineBreaks(Credentials.UserName, nameof(Credentials));
        RejectLineBreaks(Account, nameof(Account));
        RejectLineBreaks(SendHost, nameof(SendHost));
        if (SendHost is { Length: 0 })
        {
            throw new ValidationException(nameof(SendHost), "SendHost must not be empty.");
        }

        if (FallbackEncoding is null)
        {
            throw new ValidationException(nameof(FallbackEncoding), "FallbackEncoding is required.");
        }

        if (KeepAliveInterval != Timeout.InfiniteTimeSpan && KeepAliveInterval <= TimeSpan.Zero)
        {
            throw new ValidationException(nameof(KeepAliveInterval), "KeepAliveInterval must be positive or Timeout.InfiniteTimeSpan.");
        }

        if (!Enum.IsDefined(Encryption))
        {
            throw new ValidationException(nameof(Encryption), "Unknown encryption mode.");
        }

        if (!Enum.IsDefined(DataConnectionMode))
        {
            throw new ValidationException(nameof(DataConnectionMode), "Unknown data connection mode.");
        }

        if (!Enum.IsDefined(PassiveAddressPolicy))
        {
            throw new ValidationException(nameof(PassiveAddressPolicy), "Unknown passive address policy.");
        }

        if (IsActive)
        {
            if (Proxy is not null)
            {
                throw new ValidationException(nameof(DataConnectionMode), "Active mode cannot run through a SOCKS5 proxy, because it would need BIND.");
            }

            if (ActiveAddress is null)
            {
                throw new ValidationException(nameof(ActiveAddress), "ActiveAddress is required in active mode.");
            }

            if (DataConnectionMode == FtpDataConnectionMode.Active && ActiveAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                throw new ValidationException(nameof(ActiveAddress), "PORT only carries IPv4 addresses; use ExtendedActive for IPv6.");
            }
        }

        if (ActivePortRange is { } range && (range.Min is < 1 or > 65535 || range.Max is < 1 or > 65535 || range.Min > range.Max))
        {
            throw new ValidationException(nameof(ActivePortRange), "ActivePortRange must lie within 1 to 65535 and Min must not exceed Max.");
        }

        if (ActiveAllowedPeers is null)
        {
            throw new ValidationException(nameof(ActiveAllowedPeers), "ActiveAllowedPeers must not be null.");
        }

        if (CustomListParsers is null || CustomListParsers.Any(p => p is null))
        {
            throw new ValidationException(nameof(CustomListParsers), "CustomListParsers must not be null or contain null.");
        }
    }

    internal bool IsActive => DataConnectionMode is FtpDataConnectionMode.Active or FtpDataConnectionMode.ExtendedActive;

    private static void RejectLineBreaks(string? value, string property)
    {
        // S8: a CR or LF in a command argument would let the caller inject extra commands.
        if (value is not null && value.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ValidationException(property, $"{property} must not contain CR or LF.");
        }
    }
}
