using ZoatFtp.Ftp;

namespace ZoatFtp.IntegrationTests;

/// <summary>
/// Phase 1 acceptance: log in and run every metadata command against real servers, directly and through SOCKS5.
/// </summary>
/// <remarks>RFC 959 §4, RFC 2389 §3, RFC 3659 §3, §4 and §5.2, RFC 1928, RFC 1929.</remarks>
[TestFixture(FtpServerKind.Vsftpd, false)]
[TestFixture(FtpServerKind.Vsftpd, true)]
[TestFixture(FtpServerKind.PureFtpd, false)]
[TestFixture(FtpServerKind.PureFtpd, true)]
[Category("Integration")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The client is disposed in TearDown, once per test.")]
public class FtpControlChannelIntegrationTests(FtpServerKind kind, bool viaProxy)
{
    private FtpServerEnvironment _env = null!;
    private FtpClient _client = null!;

    [OneTimeSetUp]
    public async Task StartServer()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _env = await FtpServerEnvironment.StartAsync(kind, viaProxy, cts.Token).ConfigureAwait(false);
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (_env is not null)
        {
            await _env.DisposeAsync().ConfigureAwait(false);
        }
    }

    [SetUp]
    public async Task Connect()
    {
        _client = new FtpClient(new FtpClientOptions
        {
            Host = _env.FtpHost,
            Port = _env.FtpPort,
            Proxy = _env.Proxy,
            Credentials = new FtpCredentials(FtpServerEnvironment.UserName, FtpServerEnvironment.Password),
            SuppressPlaintextWarning = true,
        });
        await _client.ConnectAsync().ConfigureAwait(false);
    }

    [TearDown]
    public async Task Disconnect() => await _client.DisposeAsync().ConfigureAwait(false);

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    [Test]
    public void ConnectAsync_ValidLogin_BecomesConnected() =>
        Assert.That(_client.State, Is.EqualTo(ConnectionState.Connected));

    [Test]
    public async Task ConnectAsync_WrongPassword_ThrowsAuthenticationFailed()
    {
        await using var bad = new FtpClient(new FtpClientOptions
        {
            Host = _env.FtpHost,
            Port = _env.FtpPort,
            Proxy = _env.Proxy,
            Credentials = new FtpCredentials(FtpServerEnvironment.UserName, "wrong"),
            SuppressPlaintextWarning = true,
        });

        Assert.ThrowsAsync<AuthenticationFailedException>(async () => await bad.ConnectAsync().ConfigureAwait(false));
    }

    [Test]
    public async Task GetWorkingDirectoryAsync_AfterLogin_ReturnsTheHomeDirectory()
    {
        var directory = await _client.GetWorkingDirectoryAsync().ConfigureAwait(false);

        Assert.That(directory, Is.EqualTo("/").Or.EqualTo("/home/ftpuser"));
    }

    [Test]
    public async Task SetWorkingDirectoryAsync_ExistingDirectory_ChangesIt()
    {
        var name = Unique("cwd");
        await _client.CreateDirectoryAsync(name).ConfigureAwait(false);

        await _client.SetWorkingDirectoryAsync(name).ConfigureAwait(false);
        var directory = await _client.GetWorkingDirectoryAsync().ConfigureAwait(false);

        Assert.That(directory, Does.EndWith("/" + name));
    }

    [Test]
    public void SetWorkingDirectoryAsync_MissingDirectory_ThrowsAndStaysConnected()
    {
        Assert.ThrowsAsync<RemoteUnavailableException>(
            async () => await _client.SetWorkingDirectoryAsync(Unique("missing")).ConfigureAwait(false));
        Assert.That(_client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task CreateDirectoryAsync_ThenDeleteDirectoryAsync_RoundTrips()
    {
        var name = Unique("dir");

        await _client.CreateDirectoryAsync(name).ConfigureAwait(false);
        await _client.DeleteDirectoryAsync(name).ConfigureAwait(false);

        Assert.ThrowsAsync<RemoteUnavailableException>(
            async () => await _client.SetWorkingDirectoryAsync(name).ConfigureAwait(false));
    }

    [Test]
    public async Task CreateDirectoryAsync_WithParents_CreatesTheWholePath()
    {
        var root = Unique("tree");

        await _client.CreateDirectoryAsync($"{root}/a/b", createParents: true).ConfigureAwait(false);

        await _client.SetWorkingDirectoryAsync($"{root}/a/b").ConfigureAwait(false);
        await _client.SetWorkingDirectoryAsync("/").ConfigureAwait(false);
    }

    [Test]
    public async Task GetFileSizeAsync_SeedFile_ReturnsItsSize()
    {
        var size = await _client.GetFileSizeAsync(FtpServerEnvironment.SeedFile).ConfigureAwait(false);

        Assert.That(size, Is.EqualTo(FtpServerEnvironment.SeedSize));
    }

    [Test]
    public async Task GetModifiedTimeAsync_SeedFile_ReturnsItsUtcTime()
    {
        var time = await _client.GetModifiedTimeAsync(FtpServerEnvironment.SeedFile).ConfigureAwait(false);

        Assert.That(time, Is.EqualTo(FtpServerEnvironment.SeedModified));
    }

    [Test]
    public async Task SetModifiedTimeAsync_ThenGetModifiedTimeAsync_RoundTripsWhenMfmtIsAdvertised()
    {
        var name = Unique("mfmt") + ".bin";
        var wanted = new DateTimeOffset(2021, 6, 7, 8, 9, 10, TimeSpan.Zero);
        await _client.RenameAsync(FtpServerEnvironment.SeedFile, name).ConfigureAwait(false);
        try
        {
            if ((_client.Capabilities & ClientCapabilities.SetModifiedTime) == 0)
            {
                Assert.ThrowsAsync<NotSupportedException>(
                    async () => await _client.SetModifiedTimeAsync(name, wanted).ConfigureAwait(false));
                return;
            }

            await _client.SetModifiedTimeAsync(name, wanted).ConfigureAwait(false);
            var actual = await _client.GetModifiedTimeAsync(name).ConfigureAwait(false);

            Assert.That(actual, Is.EqualTo(wanted));
        }
        finally
        {
            await _client.RenameAsync(name, FtpServerEnvironment.SeedFile, overwrite: true).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task RenameAsync_ExistingFile_MovesIt()
    {
        var from = Unique("from");
        var to = Unique("to");
        await _client.CreateDirectoryAsync(from).ConfigureAwait(false);

        await _client.RenameAsync(from, to).ConfigureAwait(false);

        await _client.SetWorkingDirectoryAsync(to).ConfigureAwait(false);
        await _client.SetWorkingDirectoryAsync("/").ConfigureAwait(false);
    }

    [Test]
    public void DeleteFileAsync_MissingFile_ThrowsRemoteUnavailable() =>
        Assert.ThrowsAsync<RemoteUnavailableException>(
            async () => await _client.DeleteFileAsync(Unique("missing")).ConfigureAwait(false));

    [Test]
    public async Task NoopAsync_Connected_Succeeds()
    {
        await _client.NoopAsync().ConfigureAwait(false);

        Assert.That(_client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task ConnectAsync_Server_AdvertisesUtf8()
    {
        Assume.That(kind, Is.EqualTo(FtpServerKind.Vsftpd), "Debian's Pure-FTPd build has no charset options and does not advertise UTF8.");
        Assert.That(_client.Capabilities.HasFlag(ClientCapabilities.Utf8Paths), Is.True);
        await _client.NoopAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task DisconnectAsync_Connected_SendsQuitAndDisconnects()
    {
        await _client.DisconnectAsync().ConfigureAwait(false);

        Assert.That(_client.State, Is.EqualTo(ConnectionState.Disconnected));
    }
}
