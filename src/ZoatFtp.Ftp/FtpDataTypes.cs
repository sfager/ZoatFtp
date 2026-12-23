namespace ZoatFtp.Ftp;

/// <summary>How the client opens FTP data connections.</summary>
/// <remarks>RFC 959 §3.2 (PASV, PORT), RFC 2428 §2 and §3 (EPRT, EPSV).</remarks>
public enum FtpDataConnectionMode
{
    /// <summary>Try <c>EPSV</c>, fall back to <c>PASV</c> when the server answers 500 or 502, and remember the result for the session.</summary>
    Auto,

    /// <summary>Passive mode with <c>EPSV</c> only.</summary>
    ExtendedPassive,

    /// <summary>Passive mode with <c>PASV</c> only (IPv4 only).</summary>
    Passive,

    /// <summary>Active mode with <c>EPRT</c>. Needs <see cref="FtpClientOptions.ActiveAddress"/>; not available through a proxy.</summary>
    ExtendedActive,

    /// <summary>Active mode with <c>PORT</c> (IPv4 only). Needs <see cref="FtpClientOptions.ActiveAddress"/>; not available through a proxy.</summary>
    Active,
}

/// <summary>Which address the client connects to after a <c>PASV</c> reply.</summary>
/// <remarks>RFC 2577 §3: the address in a <c>227</c> reply is often a private NAT address, and trusting it enables PASV redirection.</remarks>
public enum PassiveAddressPolicy
{
    /// <summary>Ignore the address in the reply and connect to the control server's host. The default.</summary>
    IgnoreReplyAddress,

    /// <summary>Connect to the address in the reply.</summary>
    UseReplyAddress,
}

/// <summary>The representation type of a transfer.</summary>
/// <remarks>RFC 959 §3.1.1: <c>TYPE I</c> (image) and <c>TYPE A</c> (ASCII).</remarks>
public enum FtpTransferType
{
    /// <summary>Binary (<c>TYPE I</c>). The default.</summary>
    Binary,

    /// <summary>
    /// ASCII (<c>TYPE A</c>). Line endings are converted between CRLF on the wire and <see cref="Environment.NewLine"/> locally
    /// (RFC 959 §3.1.1.1).
    /// </summary>
    Ascii,
}

/// <summary>An inclusive range of TCP ports.</summary>
/// <param name="Min">The lowest port, 1 to 65535.</param>
/// <param name="Max">The highest port, at least <paramref name="Min"/>.</param>
public readonly record struct FtpPortRange(int Min, int Max);

/// <summary>Parses one line of a <c>LIST</c> reply. Supply custom parsers with <see cref="FtpClientOptions.CustomListParsers"/>.</summary>
public interface IFtpListParser
{
    /// <summary>
    /// Parses <paramref name="line"/>, or returns null if this parser does not recognize the format.
    /// </summary>
    /// <param name="line">One line of the listing, without the line terminator.</param>
    /// <param name="directory">The directory that was listed; used for <see cref="RemoteItem.FullPath"/>.</param>
    /// <param name="now">The current UTC time, for listings that omit the year.</param>
    RemoteItem? TryParse(string line, string directory, DateTimeOffset now);
}
