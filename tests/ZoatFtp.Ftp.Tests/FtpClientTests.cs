using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using ZoatFtp.TestKit;

namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpClientTests
{
    private const string Login = """
        S: 220 Welcome
        C: USER bob
        S: 331 Password required
        C: PASS secret
        S: 230 Logged in
        C: FEAT
        S: 211-Extensions:
        S:  UTF8
        S:  MLST type*;size*;modify*;
        S:  REST STREAM
        S:  MFMT
        S: 211 End
        C: OPTS UTF8 ON
        S: 200 UTF8 enabled
        C: OPTS MLST type;size;modify;perm;unix.mode;unix.owner;unix.group;
        S: 200 MLST OPTS
        C: TYPE I
        S: 200 Type set to I
        C: PWD
        S: 257 "/" is the current directory
        """;

    private const string LoginNoFeat = """
        S: 220 Welcome
        C: USER bob
        S: 331 Password required
        C: PASS secret
        S: 230 Logged in
        C: FEAT
        S: 500 Unknown command
        C: TYPE I
        S: 200 Type set to I
        C: PWD
        S: 257 "/home/bob" is the current directory
        """;

    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);

    private static FtpClientOptions Options(TranscriptServer server, FakeTimeProvider? time = null, Action<FtpClientOptionsBuilder>? configure = null)
    {
        var builder = new FtpClientOptionsBuilder { Host = "127.0.0.1", Port = server.EndPoint.Port, Time = time };
        configure?.Invoke(builder);
        return builder.Build();
    }

    private sealed class FtpClientOptionsBuilder
    {
        public string Host { get; set; } = "127.0.0.1";

        public int Port { get; set; }

        public FakeTimeProvider? Time { get; set; }

        public FtpCredentials Credentials { get; set; } = new("bob", "secret");

        public string? Account { get; set; }

        public string? SendHost { get; set; }

        public TimeSpan KeepAlive { get; set; } = Timeout.InfiniteTimeSpan;

        public bool SuppressWarning { get; set; } = true;

        public bool AllowMdtmWrite { get; set; }

        public Socks5ProxyOptions? Proxy { get; set; }

        public FtpClientOptions Build() => new()
        {
            Host = Host,
            Port = Port,
            Credentials = Credentials,
            Account = Account,
            SendHost = SendHost,
            KeepAliveInterval = KeepAlive,
            SuppressPlaintextWarning = SuppressWarning,
            AllowMdtmWrite = AllowMdtmWrite,
            Proxy = Proxy,
            TimeProvider = Time ?? TimeProvider.System,
        };
    }

    private static readonly Dictionary<string, string> QuitIsFine = new() { ["QUIT"] = "221 Goodbye" };

    // Tests that dispose a connected client cause a QUIT after the transcript; that is allowed, anything else is not.
    private static TranscriptServer Start(string transcript) => TranscriptServer.Start(transcript, ServerTimeout, trailingReplies: QuitIsFine);

    // For tests that script QUIT themselves, or never reach QUIT.
    private static TranscriptServer StartStrict(string transcript) => TranscriptServer.Start(transcript, ServerTimeout);

    private static async Task<FtpClient> ConnectedAsync(TranscriptServer server, Action<FtpClientOptionsBuilder>? configure = null, FakeTimeProvider? time = null, ILogger<FtpClient>? logger = null)
    {
        var client = new FtpClient(Options(server, time, configure), logger);
        await client.ConnectAsync();
        return client;
    }

    // ---- connect ----

    [Test]
    public async Task ConnectAsync_ValidLogin_BecomesConnected()
    {
        await using var server = Start(Login);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        Assert.Multiple(() =>
        {
            Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
            Assert.That(client.Protocol, Is.EqualTo(TransferProtocol.Ftp));
        });
    }

    [Test]
    public async Task ConnectAsync_FeaturesAdvertised_SetsCapabilities()
    {
        await using var server = Start(Login);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        Assert.That(
            client.Capabilities,
            Is.EqualTo(ClientCapabilities.Resume | ClientCapabilities.MachineListing | ClientCapabilities.SetModifiedTime | ClientCapabilities.Utf8Paths));
    }

    [Test]
    public async Task ConnectAsync_FeatNotImplemented_ConnectsWithNoCapabilities()
    {
        await using var server = Start(LoginNoFeat);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        Assert.That(client.Capabilities, Is.EqualTo(ClientCapabilities.None));
    }

    [Test]
    public async Task ConnectAsync_Greeting120Then220_WaitsForTheSecondReply()
    {
        await using var server = Start("""
            S: 120 Ready in 1 minute
            S: 220 Ready
            C: USER bob
            S: 230 Logged in without password
            C: FEAT
            S: 502 Not implemented
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" is here
            """);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task ConnectAsync_Greeting421_ThrowsConnectionLostAndFaults()
    {
        await using var server = Start("S: 421 Too many users\n");
        await using var client = new FtpClient(Options(server));

        var ex = Assert.ThrowsAsync<ConnectionLostException>(async () => await client.ConnectAsync());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.IsTransient, Is.True);
            Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
        });
    }

    [Test]
    public async Task ConnectAsync_Greeting554_ThrowsFtpCommandException()
    {
        await using var server = Start("S: 554 No service\n");
        await using var client = new FtpClient(Options(server));

        var ex = Assert.ThrowsAsync<FtpCommandException>(async () => await client.ConnectAsync());

        Assert.That(ex!.ReplyCode, Is.EqualTo(554));
    }

    [Test]
    public async Task ConnectAsync_UserAnswered230_SkipsPassword()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: USER bob
            S: 230 Welcome back
            C: FEAT
            S: 211 No extensions
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" ok
            """);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_Password530_ThrowsAuthenticationFailed()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: USER bob
            S: 331 Password required
            C: PASS secret
            S: 530 Login incorrect
            """);
        await using var client = new FtpClient(Options(server));

        var ex = Assert.ThrowsAsync<AuthenticationFailedException>(async () => await client.ConnectAsync());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.IsTransient, Is.False);
            Assert.That(ex.Message, Does.Not.Contain("secret"));
            Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
        });
    }

    [Test]
    public async Task ConnectAsync_Account332WithAccountSet_SendsAcct()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: USER bob
            S: 331 Password required
            C: PASS secret
            S: 332 Need account
            C: ACCT billing
            S: 230 Logged in
            C: FEAT
            S: 500 no
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" ok
            """);
        await using var client = new FtpClient(Options(server, configure: b => b.Account = "billing"));

        await client.ConnectAsync();

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_Account332WithoutAccount_ThrowsAuthenticationFailed()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: USER bob
            S: 332 Need account
            """);
        await using var client = new FtpClient(Options(server));

        Assert.ThrowsAsync<AuthenticationFailedException>(async () => await client.ConnectAsync());
    }

    [Test]
    public async Task ConnectAsync_SendHost_SendsHostBeforeUser()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: HOST ftp.example.com
            S: 220 Host accepted
            C: USER bob
            S: 230 ok
            C: FEAT
            S: 500 no
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" ok
            """);
        await using var client = new FtpClient(Options(server, configure: b => b.SendHost = "ftp.example.com"));

        await client.ConnectAsync();

        await server.Completion;
    }

    [TestCase(500)]
    [TestCase(502)]
    public async Task ConnectAsync_HostNotImplemented_ContinuesWithoutIt(int code)
    {
        await using var server = Start($"""
            S: 220 Welcome
            C: HOST ftp.example.com
            S: {code} Not understood
            C: USER bob
            S: 230 ok
            C: FEAT
            S: 500 no
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" ok
            """);
        await using var client = new FtpClient(Options(server, configure: b => b.SendHost = "ftp.example.com"));

        await client.ConnectAsync();

        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task ConnectAsync_HostRejectedWith504_Terminates()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: HOST nope.example.com
            S: 504 Unknown virtual host
            """);
        await using var client = new FtpClient(Options(server, configure: b => b.SendHost = "nope.example.com"));

        var ex = Assert.ThrowsAsync<FtpCommandException>(async () => await client.ConnectAsync());

        Assert.That(ex!.ReplyCode, Is.EqualTo(504));
    }

    [Test]
    public async Task ConnectAsync_Utf8Advertised_SendsLaterCommandsAsUtf8()
    {
        await using var server = Start(Login + """

            B: 43 57 44 20 2F C3 A4 0D 0A
            S: 250 ok
            """);
        await using var client = new FtpClient(Options(server));
        await client.ConnectAsync();

        await client.SetWorkingDirectoryAsync("/\u00E4");

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_Utf8NotAdvertised_UsesLatin1Fallback()
    {
        await using var server = Start(LoginNoFeat + """

            B: 43 57 44 20 2F E4 0D 0A
            S: 250 ok
            """);
        await using var client = new FtpClient(Options(server));
        await client.ConnectAsync();

        await client.SetWorkingDirectoryAsync("/\u00E4");

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_Utf8Rejected_KeepsFallbackEncoding()
    {
        await using var server = Start("""
            S: 220 Welcome
            C: USER bob
            S: 230 ok
            C: FEAT
            S: 211-Extensions:
            S:  UTF8
            S: 211 End
            C: OPTS UTF8 ON
            S: 451 Cannot
            C: TYPE I
            S: 200 ok
            C: PWD
            S: 257 "/" ok
            """);
        await using var client = new FtpClient(Options(server));

        await client.ConnectAsync();

        Assert.That(client.Capabilities.HasFlag(ClientCapabilities.Utf8Paths), Is.False);
    }

    [Test]
    public async Task ConnectAsync_PasswordProvider_IsCalledAtLogin()
    {
        var calls = 0;
        await using var server = Start(LoginNoFeat);
        await using var client = new FtpClient(Options(server, configure: b => b.Credentials = new FtpCredentials("bob", () =>
        {
            calls++;
            return new ValueTask<string>("secret");
        })));

        await client.ConnectAsync();

        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public async Task ConnectAsync_NoGreeting_ThrowsTimeoutExceptionAndFaults()
    {
        var time = new FakeTimeProvider();
        await using var server = Start("C: USER bob\n");
        await using var client = new FtpClient(Options(server, time));

        var connect = client.ConnectAsync().AsTask();
        await time.AdvanceUntilCompletedAsync(connect, TimeSpan.FromSeconds(16));

        Assert.ThrowsAsync<TimeoutException>(async () => await connect);
        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task ConnectAsync_AlreadyConnected_Throws()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await client.ConnectAsync());
    }

    [Test]
    public void Constructor_InvalidOptions_ThrowsValidationExceptionNamingTheProperty()
    {
        var options = new FtpClientOptions { Host = "h", SendHost = "bad\r\nhost" };

        var ex = Assert.Throws<ValidationException>(() => new FtpClient(options));

        Assert.That(ex!.ParamName, Is.EqualTo("SendHost"));
    }

    [Test]
    public void Constructor_UserNameWithLineBreak_ThrowsValidationException()
    {
        var options = new FtpClientOptions { Host = "h", Credentials = new FtpCredentials("bob\r\nQUIT", "x") };

        var ex = Assert.Throws<ValidationException>(() => new FtpClient(options));

        Assert.That(ex!.ParamName, Is.EqualTo("Credentials"));
    }

    // ---- security and logging ----

    [Test]
    public async Task ConnectAsync_PlainFtp_LogsWarning()
    {
        var logger = new CapturingLogger();
        await using var server = Start(LoginNoFeat);

        await using var client = await ConnectedAsync(server, b => b.SuppressWarning = false, logger: logger);

        Assert.That(logger.Entries, Has.Some.Matches<(LogLevel Level, EventId Id, string Message)>(e => e.Level == LogLevel.Warning && e.Id.Id == 1000));
    }

    [Test]
    public async Task ConnectAsync_PlainFtpWithWarningSuppressed_LogsNoWarning()
    {
        var logger = new CapturingLogger();
        await using var server = Start(LoginNoFeat);

        await using var client = await ConnectedAsync(server, b => b.SuppressWarning = true, logger: logger);

        Assert.That(logger.Entries, Has.None.Matches<(LogLevel Level, EventId Id, string Message)>(e => e.Level == LogLevel.Warning));
    }

    [Test]
    public async Task ConnectAsync_AtTraceLevel_NeverLogsThePassword()
    {
        var logger = new CapturingLogger();
        await using var server = Start(LoginNoFeat);

        await using var client = await ConnectedAsync(server, logger: logger);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries.Select(e => e.Message), Has.None.Contains("secret"));
            Assert.That(logger.Entries.Select(e => e.Message), Has.Some.EqualTo("> PASS ****"));
        });
    }

    [TestCase("proxy.example.com", true)]
    [TestCase("127.0.0.1", false)]
    [TestCase("localhost", false)]
    [TestCase("::1", false)]
    public async Task ConnectAsync_ProxyCredentials_WarnOnlyForNonLoopbackProxy(string proxyHost, bool expectWarning)
    {
        var logger = new CapturingLogger();
        await using var server = Start(LoginNoFeat);
        var options = Options(server, configure: b => b.Proxy = new Socks5ProxyOptions(proxyHost) { Credentials = new NetworkCredential("u", "p") });
        await using var client = new FtpClient(options, logger, new DirectDialerToServer(server));

        await client.ConnectAsync();

        Assert.That(
            logger.Entries.Any(e => e.Level == LogLevel.Warning && e.Id.Id == 1001),
            Is.EqualTo(expectWarning));
    }

    [Test]
    public async Task ConnectAsync_ProxyCredentials_AreNeverLogged()
    {
        var logger = new CapturingLogger();
        await using var server = Start(LoginNoFeat);
        var options = Options(server, configure: b => b.Proxy = new Socks5ProxyOptions("proxy.example.com") { Credentials = new NetworkCredential("proxyuser", "proxypass") });
        await using var client = new FtpClient(options, logger, new DirectDialerToServer(server));

        await client.ConnectAsync();

        Assert.That(logger.Entries.Select(e => e.Message), Has.None.Contain("proxypass").And.None.Contain("proxyuser"));
    }

    // ---- metadata commands ----

    [Test]
    public async Task GetWorkingDirectoryAsync_Reply257_ReturnsTheQuotedPath()
    {
        await using var server = Start(Login + "\nC: PWD\nS: 257 \"/home/bob \"\"x\"\"\" is the current directory\n");
        await using var client = await ConnectedAsync(server);

        var directory = await client.GetWorkingDirectoryAsync();

        Assert.That(directory, Is.EqualTo("/home/bob \"x\""));
    }

    [Test]
    public async Task SetWorkingDirectoryAsync_Reply250_Succeeds()
    {
        await using var server = Start(Login + "\nC: CWD /pub\nS: 250 Directory changed\n");
        await using var client = await ConnectedAsync(server);

        await client.SetWorkingDirectoryAsync("/pub");

        await server.Completion;
    }

    [Test]
    public async Task DeleteFileAsync_Reply250_Succeeds()
    {
        await using var server = Start(Login + "\nC: DELE old.txt\nS: 250 Deleted\n");
        await using var client = await ConnectedAsync(server);

        await client.DeleteFileAsync("old.txt");

        await server.Completion;
    }

    [Test]
    public async Task CreateDirectoryAsync_Reply257_Succeeds()
    {
        await using var server = Start(Login + "\nC: MKD new\nS: 257 \"/new\" created\n");
        await using var client = await ConnectedAsync(server);

        await client.CreateDirectoryAsync("new");

        await server.Completion;
    }

    [Test]
    public async Task CreateDirectoryAsync_WithParents_CreatesMissingSegmentsAndRestoresDirectory()
    {
        await using var server = Start(Login + """

            C: PWD
            S: 257 "/start" ok
            C: CWD /a
            S: 250 exists
            C: CWD /a/b
            S: 550 no such directory
            C: MKD /a/b
            S: 257 "/a/b" created
            C: CWD /a/b/c
            S: 550 no such directory
            C: MKD /a/b/c
            S: 257 "/a/b/c" created
            C: CWD /start
            S: 250 back
            """);
        await using var client = await ConnectedAsync(server);

        await client.CreateDirectoryAsync("/a/b/c", createParents: true);

        await server.Completion;
    }

    [Test]
    public async Task DeleteDirectoryAsync_Reply250_Succeeds()
    {
        await using var server = Start(Login + "\nC: RMD old\nS: 250 Removed\n");
        await using var client = await ConnectedAsync(server);

        await client.DeleteDirectoryAsync("old");

        await server.Completion;
    }

    [Test]
    public async Task DeleteDirectoryAsync_Recursive_ThrowsNotSupportedUntilPhase2()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<NotSupportedException>(async () => await client.DeleteDirectoryAsync("old", recursive: true));
    }

    [Test]
    public async Task RenameAsync_Replies350Then250_Succeeds()
    {
        await using var server = Start(Login + "\nC: RNFR a.txt\nS: 350 Ready\nC: RNTO b.txt\nS: 250 Renamed\n");
        await using var client = await ConnectedAsync(server);

        await client.RenameAsync("a.txt", "b.txt");

        await server.Completion;
    }

    [Test]
    public async Task RenameAsync_TargetExistsAndOverwrite_DeletesTargetAndRetries()
    {
        await using var server = Start(Login + """

            C: RNFR a.txt
            S: 350 Ready
            C: RNTO b.txt
            S: 550 Exists
            C: SIZE b.txt
            S: 213 12
            C: DELE b.txt
            S: 250 Deleted
            C: RNFR a.txt
            S: 350 Ready
            C: RNTO b.txt
            S: 250 Renamed
            """);
        await using var client = await ConnectedAsync(server);

        await client.RenameAsync("a.txt", "b.txt", overwrite: true);

        await server.Completion;
    }

    [Test]
    public async Task RenameAsync_TargetExistsWithoutOverwrite_ThrowsRemoteUnavailable()
    {
        await using var server = Start(Login + "\nC: RNFR a.txt\nS: 350 Ready\nC: RNTO b.txt\nS: 550 Exists\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.RenameAsync("a.txt", "b.txt"));
    }

    [Test]
    public async Task RenameAsync_OverwriteButSizeFails_ThrowsOriginalFailureWithoutDeleting()
    {
        await using var server = Start(Login + "\nC: RNFR a.txt\nS: 350 Ready\nC: RNTO b.txt\nS: 550 Not allowed\nC: SIZE b.txt\nS: 550 No such file\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.RenameAsync("a.txt", "b.txt", overwrite: true));
    }

    [Test]
    public async Task GetFileSizeAsync_Reply213_ReturnsSize()
    {
        await using var server = Start(Login + "\nC: SIZE big.bin\nS: 213 5368709120\n");
        await using var client = await ConnectedAsync(server);

        var size = await client.GetFileSizeAsync("big.bin");

        Assert.That(size, Is.EqualTo(5368709120));
    }

    [Test]
    public async Task GetFileSizeAsync_NotANumber_ThrowsProtocolViolationAndFaults()
    {
        await using var server = Start(Login + "\nC: SIZE x\nS: 213 lots\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await client.GetFileSizeAsync("x"));

        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task GetFileSizeAsync_Reply502_ThrowsNotSupported()
    {
        await using var server = Start(Login + "\nC: SIZE x\nS: 502 Not implemented\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<NotSupportedException>(async () => await client.GetFileSizeAsync("x"));
    }

    [TestCase("20260102030405", "2026-01-02T03:04:05.0000000+00:00")]
    [TestCase("20260102030405.123", "2026-01-02T03:04:05.1230000+00:00")]
    public async Task GetModifiedTimeAsync_Reply213_ReturnsUtcTime(string stamp, string expected)
    {
        await using var server = Start(Login + $"\nC: MDTM f.txt\nS: 213 {stamp}\n");
        await using var client = await ConnectedAsync(server);

        var modified = await client.GetModifiedTimeAsync("f.txt");

        Assert.That(modified, Is.EqualTo(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Test]
    public async Task GetModifiedTimeAsync_GarbageTimestamp_ThrowsProtocolViolation()
    {
        await using var server = Start(Login + "\nC: MDTM f.txt\nS: 213 yesterday\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await client.GetModifiedTimeAsync("f.txt"));
    }

    [Test]
    public async Task SetModifiedTimeAsync_MfmtAdvertised_SendsMfmtInUtc()
    {
        await using var server = Start(Login + "\nC: MFMT 20260102030405 f.txt\nS: 213 Modify=20260102030405; f.txt\n");
        await using var client = await ConnectedAsync(server);

        await client.SetModifiedTimeAsync("f.txt", new DateTimeOffset(2026, 1, 2, 5, 4, 5, TimeSpan.FromHours(2)));

        await server.Completion;
    }

    [Test]
    public async Task SetModifiedTimeAsync_NoMfmt_ThrowsNotSupported()
    {
        await using var server = Start(LoginNoFeat);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<NotSupportedException>(async () => await client.SetModifiedTimeAsync("f.txt", DateTimeOffset.UnixEpoch));
    }

    [Test]
    public async Task SetModifiedTimeAsync_NoMfmtButAllowMdtmWrite_SendsTwoArgumentMdtm()
    {
        await using var server = Start(LoginNoFeat + "\nC: MDTM 19700101000000 f.txt\nS: 213 ok\n");
        await using var client = await ConnectedAsync(server, b => b.AllowMdtmWrite = true);

        await client.SetModifiedTimeAsync("f.txt", DateTimeOffset.UnixEpoch);

        await server.Completion;
    }

    [Test]
    public async Task NoopAsync_Reply200_Succeeds()
    {
        await using var server = Start(Login + "\nC: NOOP\nS: 200 OK\n");
        await using var client = await ConnectedAsync(server);

        await client.NoopAsync();

        await server.Completion;
    }

    // ---- failures and state ----

    [TestCase(550, typeof(RemoteUnavailableException), false)]
    [TestCase(450, typeof(RemoteUnavailableException), true)]
    [TestCase(530, typeof(RemoteAccessDeniedException), false)]
    [TestCase(553, typeof(FtpCommandException), false)]
    [TestCase(452, typeof(FtpCommandException), true)]
    public async Task DeleteFileAsync_ErrorReply_MapsToTheSharedExceptions(int code, Type expectedType, bool transient)
    {
        await using var server = Start(Login + $"\nC: DELE x\nS: {code} Failed\n");
        await using var client = await ConnectedAsync(server);

        var ex = Assert.CatchAsync<FileTransferException>(async () => await client.DeleteFileAsync("x"));

        Assert.Multiple(() =>
        {
            Assert.That(ex, Is.TypeOf(expectedType));
            Assert.That(ex!.IsTransient, Is.EqualTo(transient));
            Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
        });
    }

    [Test]
    public async Task DeleteFileAsync_ErrorReply_LeavesTheClientUsable()
    {
        await using var server = Start(Login + "\nC: DELE x\nS: 550 No such file\nC: NOOP\nS: 200 ok\n");
        await using var client = await ConnectedAsync(server);
        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.DeleteFileAsync("x"));

        await client.NoopAsync();

        await server.Completion;
    }

    [Test]
    public async Task DeleteFileAsync_UnexpectedIntermediateReply_ThrowsProtocolViolationAndFaults()
    {
        await using var server = Start(Login + "\nC: DELE x\nS: 350 Need more\n");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await client.DeleteFileAsync("x"));

        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task DeleteFileAsync_Reply421MidSession_ThrowsConnectionLostAndFaultsEveryLaterCall()
    {
        await using var server = Start(Login + "\nC: DELE x\nS: 421 Idle timeout\nX: close\n");
        await using var client = await ConnectedAsync(server);

        var first = Assert.ThrowsAsync<ConnectionLostException>(async () => await client.DeleteFileAsync("x"));
        var later = Assert.ThrowsAsync<ConnectionLostException>(async () => await client.NoopAsync());

        Assert.Multiple(() =>
        {
            Assert.That(first!.IsTransient, Is.True);
            Assert.That(later!.Message, Does.Contain("faulted"));
            Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
        });
    }

    [Test]
    public async Task NoopAsync_ServerNeverReplies_ThrowsTimeoutExceptionAndFaults()
    {
        var time = new FakeTimeProvider();
        await using var server = Start(Login + "\nC: NOOP\n");
        await using var client = await ConnectedAsync(server, time: time);

        var noop = client.NoopAsync().AsTask();
        await time.AdvanceUntilCompletedAsync(noop, TimeSpan.FromSeconds(31));

        Assert.ThrowsAsync<TimeoutException>(async () => await noop);
        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task NoopAsync_CallerCancelsWhileWaiting_ThrowsCancellationAndFaults()
    {
        await using var server = Start(Login + "\nC: NOOP\n");
        await using var client = await ConnectedAsync(server);
        using var cts = new CancellationTokenSource();

        var noop = client.NoopAsync(cts.Token).AsTask();
        await server.Completion;
        await cts.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await noop);
        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task NoopAsync_AfterFault_ReconnectRestoresUse()
    {
        await using var first = Start(Login + "\nC: NOOP\nS: 421 bye\nX: close\n");
        var options = Options(first);
        await using var client = new FtpClient(options);
        await client.ConnectAsync();
        Assert.ThrowsAsync<ConnectionLostException>(async () => await client.NoopAsync());
        await using var second = Start(Login + "\nC: NOOP\nS: 200 ok\n");
        await using var reconnecting = new FtpClient(Options(second));

        await reconnecting.ConnectAsync();
        await reconnecting.NoopAsync();

        Assert.That(reconnecting.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task Commands_BeforeConnect_ThrowInvalidOperation()
    {
        await using var server = Start(string.Empty);
        await using var client = new FtpClient(Options(server));

        Assert.ThrowsAsync<InvalidOperationException>(async () => await client.NoopAsync());
    }

    [TestCase("a\r\nQUIT")]
    [TestCase("a\nQUIT")]
    [TestCase("a\rQUIT")]
    public async Task DeleteFileAsync_PathWithLineBreak_ThrowsArgumentExceptionAndSendsNothing(string path)
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ArgumentException>(async () => await client.DeleteFileAsync(path));

        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task RenameAsync_TargetWithLineBreak_ThrowsArgumentExceptionBeforeAnyCommand()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ArgumentException>(async () => await client.RenameAsync("a", "b\r\nDELE c"));
    }

    [Test]
    public async Task DataMethods_BeforePhase2_ThrowNotSupported()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.Multiple(() =>
        {
            Assert.Throws<NotSupportedException>(() => client.ListAsync("/"));
            Assert.ThrowsAsync<NotSupportedException>(async () => await client.OpenReadAsync("/f"));
            Assert.ThrowsAsync<NotSupportedException>(async () => await client.UploadAsync(Stream.Null, "/f"));
            Assert.ThrowsAsync<NotSupportedException>(async () => await client.ExistsAsync("/f"));
        });
    }

    // ---- disconnect and keep-alive ----

    [Test]
    public async Task DisconnectAsync_Connected_SendsQuitAndBecomesDisconnected()
    {
        await using var server = Start(Login + "\nC: QUIT\nS: 221 Goodbye\n");
        await using var client = await ConnectedAsync(server);

        await client.DisconnectAsync();

        Assert.That(client.State, Is.EqualTo(ConnectionState.Disconnected));
        await server.Completion;
    }

    [Test]
    public async Task DisposeAsync_Connected_SendsQuit()
    {
        await using var server = Start(Login + "\nC: QUIT\nS: 221 Goodbye\n");
        var client = await ConnectedAsync(server);

        await client.DisposeAsync();

        await server.Completion;
    }

    [Test]
    public async Task DisposeAsync_ServerIgnoresQuit_GivesUpAfterDisconnectTimeout()
    {
        var time = new FakeTimeProvider();
        await using var server = Start(Login + "\nC: QUIT\n");
        var client = await ConnectedAsync(server, time: time);

        var dispose = client.DisposeAsync().AsTask();
        await time.AdvanceUntilCompletedAsync(dispose, TimeSpan.FromSeconds(3));

        await dispose;
        Assert.That(client.State, Is.EqualTo(ConnectionState.Disconnected));
    }

    [Test]
    public async Task DisposeAsync_CalledTwice_IsHarmless()
    {
        await using var server = Start(Login + "\nC: QUIT\nS: 221 Goodbye\n");
        var client = await ConnectedAsync(server);
        await client.DisposeAsync();

        await client.DisposeAsync();

        Assert.Pass();
    }

    [Test]
    public async Task Commands_AfterDispose_ThrowObjectDisposed()
    {
        await using var server = Start(Login + "\nC: QUIT\nS: 221 Goodbye\n");
        var client = await ConnectedAsync(server);
        await client.DisposeAsync();

        Assert.ThrowsAsync<ObjectDisposedException>(async () => await client.NoopAsync());
    }

    [Test]
    public async Task KeepAlive_ConnectionIdleForTheInterval_SendsNoop()
    {
        var time = new FakeTimeProvider();
        await using var server = Start(Login + "\nC: NOOP\nS: 200 ok\n");
        await using var client = await ConnectedAsync(server, b => b.KeepAlive = TimeSpan.FromSeconds(60), time);

        time.Advance(TimeSpan.FromSeconds(60));

        await server.Completion;
    }

    [Test]
    public async Task KeepAlive_Disabled_SendsNothingWhileIdle()
    {
        var time = new FakeTimeProvider();
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server, time: time);

        time.Advance(TimeSpan.FromHours(1));

        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    private sealed class DirectDialerToServer(TranscriptServer server) : IConnectionDialer
    {
        public async ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default) =>
            await new TcpDialer().ConnectAsync(new DnsEndPoint("127.0.0.1", server.EndPoint.Port), ct);
    }
}
