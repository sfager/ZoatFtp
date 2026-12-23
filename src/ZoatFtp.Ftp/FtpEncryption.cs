namespace ZoatFtp.Ftp;

/// <summary>How the control connection is protected.</summary>
public enum FtpEncryption
{
    /// <summary>Plain FTP. Credentials travel in clear text (RFC 2577 §7), so connect logs a warning unless suppressed.</summary>
    None,
}
