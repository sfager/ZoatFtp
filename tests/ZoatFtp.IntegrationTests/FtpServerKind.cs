namespace ZoatFtp.IntegrationTests;

/// <summary>The real FTP servers the integration tests run against.</summary>
public enum FtpServerKind
{
    /// <summary>vsftpd.</summary>
    Vsftpd,

    /// <summary>Pure-FTPd.</summary>
    PureFtpd,
}
