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
    }

    private static void RejectLineBreaks(string? value, string property)
    {
        // S8: a CR or LF in a command argument would let the caller inject extra commands.
        if (value is not null && value.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ValidationException(property, $"{property} must not contain CR or LF.");
        }
    }
}
