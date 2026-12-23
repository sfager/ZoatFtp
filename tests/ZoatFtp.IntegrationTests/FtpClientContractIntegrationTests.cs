using ZoatFtp.TestKit;

namespace ZoatFtp.IntegrationTests;

/// <summary>The shared <see cref="IFileTransferClient"/> contract, run against FTP on both servers, directly and through SOCKS5.</summary>
[TestFixture(FtpServerKind.Vsftpd, false)]
[TestFixture(FtpServerKind.Vsftpd, true)]
[TestFixture(FtpServerKind.PureFtpd, false)]
[TestFixture(FtpServerKind.PureFtpd, true)]
[Category("Integration")]
public class FtpClientContractIntegrationTests(FtpServerKind kind, bool viaProxy) : FileTransferClientContractTests
{
    protected override async ValueTask<IFileTransferClient> CreateClientAsync()
    {
        var env = await FtpServerEnvironments.GetAsync(kind, viaProxy).ConfigureAwait(false);
        return await TestData.ConnectAsync(env).ConfigureAwait(false);
    }
}
