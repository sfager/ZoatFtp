using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using ZoatFtp.TestKit;

namespace ZoatFtp.Ftp.Tests;

/// <summary>Data connections, transfers, listings and abort, against scripted servers.</summary>
/// <remarks>RFC 959 §3.2 and §4.1.3, RFC 2428, RFC 3659 §5 and §7.</remarks>
[TestFixture]
[Category("Unit")]
public class FtpClientDataTests
{
    private const string LoginHeader = """
        S: 220 Welcome
        C: USER bob
        S: 331 Password required
        C: PASS secret
        S: 230 Logged in
        C: FEAT
        """;

    private const string LoginTail = """
        C: TYPE I
        S: 200 Type set to I
        C: PWD
        S: 257 "/" is the current directory
        """;

    // FEAT with UTF8, MLST and REST STREAM.
    private static readonly string Login = LoginHeader + """

        S: 211-Extensions:
        S:  UTF8
        S:  MLST type*;size*;modify*;
        S:  REST STREAM
        S: 211 End
        C: OPTS UTF8 ON
        S: 200 UTF8 enabled
        C: OPTS MLST type;size;modify;perm;unix.mode;unix.owner;unix.group;
        S: 200 MLST OPTS
        """ + "\n" + LoginTail;

    // FEAT with REST STREAM only: no MLST, so listings use LIST.
    private static readonly string LoginNoMlst = LoginHeader + """

        S: 211-Extensions:
        S:  REST STREAM
        S: 211 End
        """ + "\n" + LoginTail;

    // FEAT with nothing useful: no MLST and no REST STREAM.
    private static readonly string LoginNothing = LoginHeader + """

        S: 500 Unknown command
        """ + "\n" + LoginTail;

    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);
    private static readonly Dictionary<string, string> QuitIsFine = new() { ["QUIT"] = "221 Goodbye" };

    private static TranscriptServer Start(string transcript) => TranscriptServer.Start(transcript, ServerTimeout, trailingReplies: QuitIsFine);

    private static FtpClientOptions Options(TranscriptServer server, Action<Builder>? configure = null)
    {
        var builder = new Builder { Port = server.EndPoint.Port };
        configure?.Invoke(builder);
        return builder.Build();
    }

    private static async Task<FtpClient> ConnectedAsync(TranscriptServer server, Action<Builder>? configure = null, IConnectionDialer? dialer = null)
    {
        var options = Options(server, configure);
        var client = dialer is null ? new FtpClient(options) : new FtpClient(options, null, dialer);
        await client.ConnectAsync();
        return client;
    }

    private sealed class Builder
    {
        public int Port { get; set; }

        public FakeTimeProvider? Time { get; set; }

        public FtpDataConnectionMode Mode { get; set; } = FtpDataConnectionMode.Auto;

        public PassiveAddressPolicy Policy { get; set; }

        public IPAddress? ActiveAddress { get; set; }

        public TimeSpan TransferStall { get; set; } = TimeSpan.FromSeconds(60);

        public TimeSpan AbortTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public FtpClientOptions Build() => new()
        {
            Host = "127.0.0.1",
            Port = Port,
            Credentials = new FtpCredentials("bob", "secret"),
            KeepAliveInterval = Timeout.InfiniteTimeSpan,
            SuppressPlaintextWarning = true,
            DataConnectionMode = Mode,
            PassiveAddressPolicy = Policy,
            ActiveAddress = ActiveAddress,
            TransferStallTimeout = TransferStall,
            AbortTimeout = AbortTimeout,
            TimeProvider = Time ?? TimeProvider.System,
        };
    }

    private static string Epsv(int port) => $"C: EPSV\nS: 229 Entering Extended Passive Mode (|||{port}|)";

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    // ---- passive downloads ----

    [Test]
    public async Task OpenReadAsync_ExtendedPassive_ReturnsTheFileAndChecksTheFinalReply()
    {
        await using var data = DataEndpoint.Serving("hello"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        string text;
        await using (var stream = await client.OpenReadAsync("/f"))
        {
            text = Encoding.UTF8.GetString(await ReadAllAsync(stream));
        }

        await client.NoopAsync();

        Assert.That(text, Is.EqualTo("hello"));
    }

    [Test]
    public async Task OpenReadAsync_EpsvUnimplemented_FallsBackToPasvAndRemembersIt()
    {
        await using var data1 = DataEndpoint.Serving("one"u8.ToArray());
        await using var data2 = DataEndpoint.Serving("two"u8.ToArray());
        var pasv1 = $"227 Entering Passive Mode (10,255,255,1,{data1.Port >> 8},{data1.Port & 255})";
        var pasv2 = $"227 Entering Passive Mode (10,255,255,1,{data2.Port >> 8},{data2.Port & 255})";
        await using var server = Start($"{Login}\nC: EPSV\nS: 500 Unknown command\nC: PASV\nS: {pasv1}\nC: RETR a\nS: 150 x\nS: 226 y\nC: PASV\nS: {pasv2}\nC: RETR b\nS: 150 x\nS: 226 y");
        await using var client = await ConnectedAsync(server);

        string first, second;
        await using (var s1 = await client.OpenReadAsync("a"))
        {
            first = Encoding.UTF8.GetString(await ReadAllAsync(s1));
        }

        await using (var s2 = await client.OpenReadAsync("b"))
        {
            second = Encoding.UTF8.GetString(await ReadAllAsync(s2));
        }

        Assert.That((first, second), Is.EqualTo(("one", "two")));
    }

    [Test]
    public async Task OpenReadAsync_PassiveReplyAddress_IsIgnoredByDefault()
    {
        // 10.255.255.1 would never connect; the client must use the control server's host (RFC 2577 §3).
        await using var data = DataEndpoint.Serving("x"u8.ToArray());
        var pasv = $"227 Entering Passive Mode (10,255,255,1,{data.Port >> 8},{data.Port & 255})";
        await using var server = Start($"{Login}\nC: PASV\nS: {pasv}\nC: RETR a\nS: 150 x\nS: 226 y");
        await using var client = await ConnectedAsync(server, b => b.Mode = FtpDataConnectionMode.Passive);

        await using var stream = await client.OpenReadAsync("a");

        Assert.That(Encoding.UTF8.GetString(await ReadAllAsync(stream)), Is.EqualTo("x"));
    }

    [Test]
    public async Task OpenReadAsync_UseReplyAddressPolicy_DialsTheReplyAddress()
    {
        var dialer = new RecordingDialer();
        await using var data = DataEndpoint.Serving("x"u8.ToArray());
        var pasv = $"227 Entering Passive Mode (127,0,0,1,{data.Port >> 8},{data.Port & 255})";
        await using var server = Start($"{Login}\nC: PASV\nS: {pasv}\nC: RETR a\nS: 150 x\nS: 226 y");
        await using var client = await ConnectedAsync(server, b => { b.Mode = FtpDataConnectionMode.Passive; b.Policy = PassiveAddressPolicy.UseReplyAddress; }, dialer);

        await using var stream = await client.OpenReadAsync("a");
        await ReadAllAsync(stream);

        Assert.That(dialer.Targets.Last(), Is.EqualTo(new DnsEndPoint("127.0.0.1", data.Port)));
    }

    [Test]
    public async Task OpenReadAsync_Passive_DialsTheControlHostNotThePeerAddress()
    {
        // Behind a proxy the control socket's peer is the proxy, so the data connection must be a second CONNECT to the same target.
        var dialer = new RecordingDialer { Alias = "ftp.example.test" };
        await using var data = DataEndpoint.Serving("x"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR a\nS: 150 x\nS: 226 y");
        var options = new FtpClientOptions
        {
            Host = "ftp.example.test",
            Port = server.EndPoint.Port,
            Credentials = new FtpCredentials("bob", "secret"),
            KeepAliveInterval = Timeout.InfiniteTimeSpan,
            SuppressPlaintextWarning = true,
        };
        await using var client = new FtpClient(options, null, dialer);
        await client.ConnectAsync();

        await using var stream = await client.OpenReadAsync("a");
        await ReadAllAsync(stream);

        Assert.That(dialer.Targets, Is.EqualTo(new[] { new DnsEndPoint("ftp.example.test", server.EndPoint.Port), new DnsEndPoint("ftp.example.test", data.Port) }));
    }

    [Test]
    public async Task OpenReadAsync_Offset_SendsRestBeforeRetr()
    {
        await using var data = DataEndpoint.Serving("tail"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: REST 100\nS: 350 Restarting\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using var stream = await client.OpenReadAsync("/f", offset: 100);

        Assert.That(Encoding.UTF8.GetString(await ReadAllAsync(stream)), Is.EqualTo("tail"));
    }

    [Test]
    public async Task OpenReadAsync_OffsetWithoutRestStream_ThrowsNotSupportedAndStaysUsable()
    {
        await using var server = Start($"{LoginNothing}\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<NotSupportedException>(async () => await client.OpenReadAsync("/f", offset: 5));
        await client.NoopAsync();
    }

    [Test]
    public async Task OpenReadAsync_RetrFails550_ThrowsRemoteUnavailableAndStaysUsable()
    {
        await using var data = DataEndpoint.Serving([]);
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /missing\nS: 550 No such file\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.OpenReadAsync("/missing"));
        await client.NoopAsync();
        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task OpenReadAsync_EndsWith426_ThrowsWhenTheEndIsReached()
    {
        await using var data = DataEndpoint.Serving("partial"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 426 Connection closed; transfer aborted");
        await using var client = await ConnectedAsync(server);
        await using var stream = await client.OpenReadAsync("/f");

        Assert.ThrowsAsync<FtpCommandException>(async () => await ReadAllAsync(stream));
    }

    [Test]
    public async Task OpenReadAsync_SecondCallWhileStreamOpen_WaitsForTheGate()
    {
        await using var data = DataEndpoint.Serving("abc"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenReadAsync("/f");

        var noop = client.NoopAsync().AsTask();

        Assert.That(noop.IsCompleted, Is.False);
        await ReadAllAsync(stream);
        await stream.DisposeAsync();
        await noop;
    }

    [Test]
    public async Task OpenReadAsync_DisposedBeforeTheEnd_SendsAborAndTheClientStaysUsable()
    {
        await using var data = DataEndpoint.Stalling("first chunk"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nC: ABOR\nC: NOOP\nS: 426 Aborted\nS: 226 Abort successful\nS: 200 OK\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenReadAsync("/f");
        var buffer = new byte[5];
        await stream.ReadExactlyAsync(buffer);

        await stream.DisposeAsync();

        await client.NoopAsync();
        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task OpenReadAsync_ServerAnswersAborWithSingle226_StillResynchronizes()
    {
        await using var data = DataEndpoint.Stalling("x"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nC: ABOR\nC: NOOP\nS: 226 Abort successful\nS: 200 OK\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenReadAsync("/f");

        await stream.DisposeAsync();

        await client.NoopAsync();
    }

    [Test]
    public async Task OpenReadAsync_CancelledWhileReading_AbortsAndTheClientStaysUsable()
    {
        await using var data = DataEndpoint.Stalling([]);
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nC: ABOR\nC: NOOP\nS: 426 Aborted\nS: 226 Abort successful\nS: 200 OK\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenReadAsync("/f");
        using var cts = new CancellationTokenSource();
        var read = stream.ReadAsync(new byte[10], cts.Token).AsTask();

        await cts.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await read);
        await stream.DisposeAsync();
        await client.NoopAsync();
        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task OpenReadAsync_AbortNeverAnswered_FaultsTheClient()
    {
        var time = new FakeTimeProvider();
        await using var data = DataEndpoint.Stalling([]);
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nC: ABOR\nC: NOOP");
        await using var client = await ConnectedAsync(server, b => b.Time = time);
        var stream = await client.OpenReadAsync("/f");

        var dispose = stream.DisposeAsync().AsTask();
        await time.AdvanceUntilCompletedAsync(dispose, TimeSpan.FromSeconds(11));
        await dispose;

        Assert.That(client.State, Is.EqualTo(ConnectionState.Faulted));
    }

    [Test]
    public async Task OpenReadAsync_NoBytesForTheStallTimeout_ThrowsTimeoutAndAborts()
    {
        var time = new FakeTimeProvider();
        await using var data = DataEndpoint.Stalling([]);
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nC: ABOR\nC: NOOP\nS: 426 Aborted\nS: 226 Abort successful\nS: 200 OK\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server, b => { b.Time = time; b.TransferStall = TimeSpan.FromSeconds(60); b.AbortTimeout = TimeSpan.FromDays(7); });
        var stream = await client.OpenReadAsync("/f");

        // The abort that follows the stall must not itself time out, so its timeout is longer than the 200,000 one-second steps the loop can advance.
        var read = stream.ReadAsync(new byte[10]).AsTask();
        await time.AdvanceUntilCompletedAsync(read, TimeSpan.FromSeconds(1));

        Assert.ThrowsAsync<TimeoutException>(async () => await read);
        await stream.DisposeAsync();
        await client.NoopAsync();
    }

    [Test]
    public async Task OpenReadAsync_AfterDisposal_ThrowsObjectDisposed()
    {
        await using var data = DataEndpoint.Serving([]);
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenReadAsync("/f");
        await ReadAllAsync(stream);
        await stream.DisposeAsync();

        Assert.ThrowsAsync<ObjectDisposedException>(async () => await stream.ReadExactlyAsync(new byte[1]));
    }

    // ---- uploads ----

    [Test]
    public async Task OpenWriteAsync_Create_ChecksTheFileIsAbsentThenStores()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\nC: MLST /f\nS: 550 No such file\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f"))
        {
            await stream.WriteAsync("payload"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("payload"));
    }

    [Test]
    public async Task OpenWriteAsync_CreateWhenTheFileExists_ThrowsBeforeAnyTransfer()
    {
        await using var server = Start($"{Login}\nC: MLST /f\nS: 250-Listing /f\nS:  type=file;size=3;modify=20200102030405; /f\nS: 250 End\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.OpenWriteAsync("/f", WriteMode.Create));
        await client.NoopAsync();
    }

    [Test]
    public async Task OpenWriteAsync_Overwrite_StoresWithoutAnExistenceCheck()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f", WriteMode.Overwrite))
        {
            await stream.WriteAsync("new"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("new"));
    }

    [Test]
    public async Task OpenWriteAsync_OverwriteWithOffset_SendsRestThenStor()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: REST 7\nS: 350 Restarting\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f", WriteMode.Overwrite, offset: 7))
        {
            await stream.WriteAsync("x"u8.ToArray());
        }

        Assert.That(await data.ReceivedAsync(), Is.EqualTo("x"u8.ToArray()));
    }

    [Test]
    public async Task OpenWriteAsync_Append_UsesAppe()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: APPE /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f", WriteMode.Append))
        {
            await stream.WriteAsync("more"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("more"));
    }

    [Test]
    public async Task OpenWriteAsync_ResumeOfAPartialFile_ReadsTheSizeThenAppends()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\nC: SIZE /f\nS: 213 5\n{Epsv(data.Port)}\nC: APPE /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f", WriteMode.Resume))
        {
            await stream.WriteAsync("rest"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("rest"));
    }

    [Test]
    public async Task OpenWriteAsync_ResumeOfAMissingFile_StoresFromTheStart()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\nC: SIZE /f\nS: 550 No such file\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenWriteAsync("/f", WriteMode.Resume))
        {
            await stream.WriteAsync("all"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("all"));
    }

    [Test]
    public async Task OpenWriteAsync_ServerRefusesTheUploadAtTheEnd_DisposeThrows()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 552 Disk full");
        await using var client = await ConnectedAsync(server);
        var stream = await client.OpenWriteAsync("/f", WriteMode.Overwrite);
        await stream.WriteAsync("x"u8.ToArray());

        Assert.ThrowsAsync<FtpCommandException>(async () => await stream.DisposeAsync());
    }

    [Test]
    public async Task OpenWriteAsync_OffsetWithAnotherMode_ThrowsArgumentException()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ArgumentException>(async () => await client.OpenWriteAsync("/f", WriteMode.Append, offset: 3));
    }

    // ---- download and upload helpers ----

    [Test]
    public async Task DownloadAsync_Binary_CopiesAndReportsProgress()
    {
        await using var data = DataEndpoint.Serving(new byte[300_000]);
        await using var server = Start($"{Login}\nC: SIZE /f\nS: 213 300000\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server);
        var progress = new SyncProgress();
        using var destination = new MemoryStream();

        var result = await client.DownloadAsync("/f", destination, new TransferOptions { VerifySize = true, Progress = progress, BufferSize = 64 * 1024 });

        Assert.Multiple(() =>
        {
            Assert.That(result.BytesTransferred, Is.EqualTo(300_000));
            Assert.That(result.Verified, Is.True);
            Assert.That(result.Resumed, Is.False);
            Assert.That(destination.Length, Is.EqualTo(300_000));
            Assert.That(progress.Reports.Last(), Is.EqualTo(new TransferProgress(300_000, 300_000)));
            Assert.That(progress.Reports.Select(r => r.BytesTransferred), Is.Ordered);
        });
    }

    [Test]
    public async Task DownloadAsync_ServerSizeDiffersFromBytesReceived_ThrowsTransferIncomplete()
    {
        await using var data = DataEndpoint.Serving(new byte[10]);
        await using var server = Start($"{Login}\nC: SIZE /f\nS: 213 20\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var ex = Assert.ThrowsAsync<TransferIncompleteException>(async () => await client.DownloadAsync("/f", Stream.Null, new TransferOptions { VerifySize = true }));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.ExpectedBytes, Is.EqualTo(20));
            Assert.That(ex.ActualBytes, Is.EqualTo(10));
        });
    }

    [Test]
    public async Task DownloadAsync_ChecksumVerification_ThrowsNotSupported()
    {
        await using var server = Start(Login);
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<NotSupportedException>(async () => await client.DownloadAsync("/f", Stream.Null, new TransferOptions { Verify = ChecksumAlgorithm.Sha256 }));
    }

    [Test]
    public async Task UploadAsync_Stream_SendsAllBytesAndVerifiesTheRemoteSize()
    {
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done\nC: SIZE /f\nS: 213 5");
        await using var client = await ConnectedAsync(server);

        var result = await client.UploadAsync(new MemoryStream("12345"u8.ToArray()), "/f", new TransferOptions { VerifySize = true });

        Assert.Multiple(async () =>
        {
            Assert.That(result.BytesTransferred, Is.EqualTo(5));
            Assert.That(result.Verified, Is.True);
            Assert.That(await data.ReceivedAsync(), Is.EqualTo("12345"u8.ToArray()));
        });
    }

    // ---- ASCII mode ----

    [Test]
    public async Task OpenAsciiReadAsync_SetsTypeAAndRestoresTypeI()
    {
        Assume.That(Environment.NewLine, Is.EqualTo("\n"));
        await using var data = DataEndpoint.Serving("a\r\nb\r\nc"u8.ToArray());
        await using var server = Start($"{Login}\nC: TYPE A\nS: 200 Type set to A\n{Epsv(data.Port)}\nC: RETR /f\nS: 150 Opening\nS: 226 Done\nC: TYPE I\nS: 200 Type set to I");
        await using var client = await ConnectedAsync(server);

        string text;
        await using (var stream = await client.OpenAsciiReadAsync("/f"))
        {
            text = Encoding.UTF8.GetString(await ReadAllAsync(stream));
        }

        Assert.That(text, Is.EqualTo("a\nb\nc"));
    }

    [Test]
    public async Task OpenAsciiWriteAsync_SendsCrLfOnTheWire()
    {
        Assume.That(Environment.NewLine, Is.EqualTo("\n"));
        await using var data = DataEndpoint.Receiving();
        await using var server = Start($"{Login}\nC: TYPE A\nS: 200 Type set to A\n{Epsv(data.Port)}\nC: STOR /f\nS: 150 Ok to send\nS: 226 Done\nC: TYPE I\nS: 200 Type set to I");
        await using var client = await ConnectedAsync(server);

        await using (var stream = await client.OpenAsciiWriteAsync("/f", WriteMode.Overwrite))
        {
            await stream.WriteAsync("a\nb\r\nc"u8.ToArray());
        }

        Assert.That(Encoding.UTF8.GetString(await data.ReceivedAsync()), Is.EqualTo("a\r\nb\r\nc"));
    }

    // ---- listings ----

    [Test]
    public async Task ListAsync_Mlsd_ReturnsEntriesAndSkipsCurrentAndParent()
    {
        var listing = "type=cdir;modify=20201222063500; .\r\ntype=pdir;modify=20201222063500; ..\r\ntype=file;size=1234;modify=20200102030405; seed.bin\r\ntype=dir;modify=20201222063500; docs\r\n";
        await using var data = DataEndpoint.Serving(Encoding.UTF8.GetBytes(listing));
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: MLSD /d\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var items = await client.ListAsync("/d").ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(items.Select(i => i.Name), Is.EqualTo(new[] { "seed.bin", "docs" }));
            Assert.That(items[0].FullPath, Is.EqualTo("/d/seed.bin"));
            Assert.That(items[0].Size, Is.EqualTo(1234));
            Assert.That(items[1].Kind, Is.EqualTo(RemoteItemKind.Directory));
        });
    }

    [Test]
    public async Task ListAsync_NoMlst_UsesListAndTheUnixParser()
    {
        var listing = "total 8\r\n-rw-r--r-- 1 a b 12 Jan  2  2020 one.txt\r\ndrwxr-xr-x 2 a b 4096 Jan  2  2020 .\r\ndrwxr-xr-x 2 a b 4096 Jan  2  2020 sub dir\r\n";
        await using var data = DataEndpoint.Serving(Encoding.UTF8.GetBytes(listing));
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var items = await client.ListAsync("/d").ToListAsync();

        Assert.That(items.Select(i => (i.Name, i.Kind)), Is.EqualTo(new[] { ("one.txt", RemoteItemKind.File), ("sub dir", RemoteItemKind.Directory) }));
    }

    [Test]
    public async Task ListAsync_DosFormat_UsesTheDosParser()
    {
        var listing = "01-02-20  03:04AM                 1234 seed.bin\r\n12-22-20  06:35PM       <DIR>          docs\r\n";
        await using var data = DataEndpoint.Serving(Encoding.UTF8.GetBytes(listing));
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var items = await client.ListAsync(string.Empty).ToListAsync();

        Assert.That(items.Select(i => (i.Name, i.Kind)), Is.EqualTo(new[] { ("seed.bin", RemoteItemKind.File), ("docs", RemoteItemKind.Directory) }));
    }

    [Test]
    public async Task ListAsync_MlsdUnimplemented_FallsBackToList()
    {
        await using var unused = DataEndpoint.Serving([]);
        await using var data = DataEndpoint.Serving("-rw-r--r-- 1 a b 12 Jan  2  2020 one.txt\r\n"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(unused.Port)}\nC: MLSD /d\nS: 500 Unknown command\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var items = await client.ListAsync("/d").ToListAsync();

        Assert.That(items.Select(i => i.Name), Is.EqualTo(new[] { "one.txt" }));
    }

    [Test]
    public async Task ListAsync_LineNoParserAccepts_IsReturnedAsOtherWithTheRawLine()
    {
        await using var data = DataEndpoint.Serving("what is this\r\n"u8.ToArray());
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var items = await client.ListAsync("/d").ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(items, Has.Count.EqualTo(1));
            Assert.That(items[0].Kind, Is.EqualTo(RemoteItemKind.Other));
            Assert.That(items[0].RawListing, Is.EqualTo("what is this"));
        });
    }

    [Test]
    public async Task ListAsync_CustomParser_IsTriedBeforeTheBuiltInOnes()
    {
        await using var data = DataEndpoint.Serving("FILE|seed.bin|99\r\n"u8.ToArray());
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nS: 226 Done");
        var custom = new FtpClientOptions
        {
            Host = "127.0.0.1",
            Port = server.EndPoint.Port,
            Credentials = new FtpCredentials("bob", "secret"),
            KeepAliveInterval = Timeout.InfiniteTimeSpan,
            SuppressPlaintextWarning = true,
            CustomListParsers = [new PipeParser()],
        };
        await using var client = new FtpClient(custom);
        await client.ConnectAsync();

        var items = await client.ListAsync("/d").ToListAsync();

        Assert.That(items.Select(i => (i.Name, i.Size)), Is.EqualTo(new[] { ("seed.bin", (long?)99) }));
    }

    [Test]
    public async Task ListAsync_AbandonedEarly_AbortsAndReleasesTheClient()
    {
        var listing = string.Concat(Enumerable.Range(0, 200).Select(i => $"type=file;size={i}; f{i}\r\n"));
        await using var data = DataEndpoint.Stalling(Encoding.UTF8.GetBytes(listing));
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: MLSD /d\nS: 150 Listing\nC: ABOR\nC: NOOP\nS: 426 Aborted\nS: 226 Abort successful\nS: 200 OK\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        await foreach (var item in client.ListAsync("/d"))
        {
            break;
        }

        await client.NoopAsync();
    }

    [Test]
    public async Task ListAsync_LineLongerThan64KiB_ThrowsProtocolViolation()
    {
        await using var data = DataEndpoint.Serving(new byte[70_000].Select(_ => (byte)'a').ToArray());
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nC: ABOR\nC: NOOP\nS: 426 Aborted\nS: 226 Abort successful\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await client.ListAsync("/d").ToListAsync());
    }

    [Test]
    public async Task ListAsync_ServerRefusesTheListing_ThrowsAndStaysUsable()
    {
        await using var data = DataEndpoint.Serving([]);
        await using var server = Start($"{LoginNoMlst}\n{Epsv(data.Port)}\nC: LIST /nope\nS: 550 No such directory\nC: NOOP\nS: 200 OK");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await client.ListAsync("/nope").ToListAsync());
        await client.NoopAsync();
    }

    // ---- GetItem and Exists ----

    [Test]
    public async Task GetItemAsync_Mlst_ReturnsTheItem()
    {
        await using var server = Start($"{Login}\nC: MLST /d/seed.bin\nS: 250-Listing /d/seed.bin\nS:  type=file;size=1234;modify=20200102030405; /d/seed.bin\nS: 250 End");
        await using var client = await ConnectedAsync(server);

        var item = await client.GetItemAsync("/d/seed.bin");

        Assert.Multiple(() =>
        {
            Assert.That(item!.Name, Is.EqualTo("seed.bin"));
            Assert.That(item.FullPath, Is.EqualTo("/d/seed.bin"));
            Assert.That(item.Size, Is.EqualTo(1234));
        });
    }

    [Test]
    public async Task GetItemAsync_Mlst550_ReturnsNull()
    {
        await using var server = Start($"{Login}\nC: MLST /nope\nS: 550 No such file");
        await using var client = await ConnectedAsync(server);

        Assert.That(await client.GetItemAsync("/nope"), Is.Null);
    }

    [Test]
    public async Task GetItemAsync_NoMlstButSize_UsesSizeAndMdtm()
    {
        await using var server = Start($"{LoginNothing}\nC: SIZE /d/f\nS: 213 77\nC: MDTM /d/f\nS: 213 20200102030405");
        await using var client = await ConnectedAsync(server);

        var item = await client.GetItemAsync("/d/f");

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(77));
            Assert.That(item.Modified, Is.EqualTo(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero)));
        });
    }

    [Test]
    public async Task GetItemAsync_NoMlstAndNoSize_FindsTheItemInTheParentListing()
    {
        await using var data = DataEndpoint.Serving("drwxr-xr-x 2 a b 4096 Jan  2  2020 sub\r\n-rw-r--r-- 1 a b 1 Jan  2  2020 other\r\n"u8.ToArray());
        await using var server = Start($"{LoginNoMlst}\nC: SIZE /d/sub\nS: 550 Not a plain file\n{Epsv(data.Port)}\nC: LIST /d\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        var item = await client.GetItemAsync("/d/sub");

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.Directory));
            Assert.That(item.FullPath, Is.EqualTo("/d/sub"));
        });
    }

    [Test]
    public async Task ExistsAsync_MissingItem_ReturnsFalse()
    {
        await using var server = Start($"{Login}\nC: MLST /nope\nS: 550 No such file");
        await using var client = await ConnectedAsync(server);

        Assert.That(await client.ExistsAsync("/nope"), Is.False);
    }

    // ---- recursive delete ----

    [Test]
    public async Task DeleteDirectoryAsync_Recursive_DeletesFilesThenSubdirectoriesThenTheDirectory()
    {
        await using var top = DataEndpoint.Serving("type=file;size=1; a.txt\r\ntype=dir; sub\r\n"u8.ToArray());
        await using var sub = DataEndpoint.Serving("type=file;size=1; b.txt\r\n"u8.ToArray());
        var script = $"""
            {Login}
            {Epsv(top.Port)}
            C: MLSD /old
            S: 150 Listing
            S: 226 Done
            C: DELE /old/a.txt
            S: 250 Deleted
            {Epsv(sub.Port)}
            C: MLSD /old/sub
            S: 150 Listing
            S: 226 Done
            C: DELE /old/sub/b.txt
            S: 250 Deleted
            C: RMD /old/sub
            S: 250 Removed
            C: RMD /old
            S: 250 Removed
            """;
        await using var server = Start(script);
        await using var client = await ConnectedAsync(server);

        await client.DeleteDirectoryAsync("/old", recursive: true);

        Assert.That(client.State, Is.EqualTo(ConnectionState.Connected));
    }

    [Test]
    public async Task DeleteDirectoryAsync_Recursive_RefusesEntryNamesWithSeparators()
    {
        await using var data = DataEndpoint.Serving("type=file;size=1; ../../etc/passwd\r\n"u8.ToArray());
        await using var server = Start($"{Login}\n{Epsv(data.Port)}\nC: MLSD /old\nS: 150 Listing\nS: 226 Done");
        await using var client = await ConnectedAsync(server);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await client.DeleteDirectoryAsync("/old", recursive: true));
    }

    // ---- active mode ----

    [Test]
    public async Task OpenReadAsync_ExtendedActive_SendsEprtAndAcceptsTheServersConnection()
    {
        await using var server = Start($"{Login}\nP: ^EPRT \\|1\\|127\\.0\\.0\\.1\\|(?<port>\\d+)\\|$\nS: 200 EPRT command successful\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server, b => { b.Mode = FtpDataConnectionMode.ExtendedActive; b.ActiveAddress = IPAddress.Loopback; });

        var open = client.OpenReadAsync("/f").AsTask();
        var port = int.Parse(await server.WaitForCaptureAsync("port"), System.Globalization.CultureInfo.InvariantCulture);
        using (var serverSide = new TcpClient())
        {
            await serverSide.ConnectAsync(IPAddress.Loopback, port);
            await serverSide.GetStream().WriteAsync("active data"u8.ToArray());
        }

        await using var stream = await open;

        Assert.That(Encoding.UTF8.GetString(await ReadAllAsync(stream)), Is.EqualTo("active data"));
    }

    [Test]
    public async Task OpenReadAsync_Active_SendsPortWithTheAddressAndSplitPort()
    {
        await using var server = Start($"{Login}\nP: ^PORT 127,0,0,1,(?<high>\\d+),(?<low>\\d+)$\nS: 200 PORT command successful\nC: RETR /f\nS: 150 Opening\nS: 226 Done");
        await using var client = await ConnectedAsync(server, b => { b.Mode = FtpDataConnectionMode.Active; b.ActiveAddress = IPAddress.Loopback; });

        var open = client.OpenReadAsync("/f").AsTask();
        var port = (int.Parse(await server.WaitForCaptureAsync("high"), System.Globalization.CultureInfo.InvariantCulture) << 8) | int.Parse(await server.WaitForCaptureAsync("low"), System.Globalization.CultureInfo.InvariantCulture);
        using (var serverSide = new TcpClient())
        {
            await serverSide.ConnectAsync(IPAddress.Loopback, port);
            await serverSide.GetStream().WriteAsync("via port"u8.ToArray());
        }

        await using var stream = await open;

        Assert.That(Encoding.UTF8.GetString(await ReadAllAsync(stream)), Is.EqualTo("via port"));
    }

    [Test]
    public async Task ActiveDataConnection_ConnectionFromAnUnexpectedAddress_IsRejectedAndTheAcceptContinuesUntilTimeout()
    {
        var time = new FakeTimeProvider();
        var options = new FtpClientOptions { Host = "127.0.0.1", Port = 21, TimeProvider = time, DataConnectTimeout = TimeSpan.FromSeconds(15) };
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var rejected = new TaskCompletionSource<IPAddress>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pending = new ActiveDataConnection(listener, [IPAddress.Parse("203.0.113.9")], options, peer => rejected.TrySetResult(peer));
        var accept = pending.OpenAsync(CancellationToken.None).AsTask();

        using var intruder = new TcpClient();
        await intruder.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var rejectedPeer = await rejected.Task;
        await time.AdvanceUntilCompletedAsync(accept, TimeSpan.FromSeconds(16));

        Assert.That(rejectedPeer, Is.EqualTo(IPAddress.Loopback));
        Assert.ThrowsAsync<TimeoutException>(async () => await accept);
    }

    [Test]
    public async Task ActiveDataConnection_ConnectionFromAnAllowedPeer_IsAccepted()
    {
        var options = new FtpClientOptions { Host = "127.0.0.1", Port = 21 };
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var pending = new ActiveDataConnection(listener, [IPAddress.Loopback], options, _ => { });
        var accept = pending.OpenAsync(CancellationToken.None).AsTask();

        using var peer = new TcpClient();
        await peer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var stream = await accept;

        Assert.That(stream.CanRead, Is.True);
    }

    // ---- options ----

    [Test]
    public void Validate_ActiveModeThroughProxy_Throws()
    {
        var options = new FtpClientOptions { Host = "h", DataConnectionMode = FtpDataConnectionMode.ExtendedActive, ActiveAddress = IPAddress.Loopback, Proxy = new Socks5ProxyOptions("p") };

        var ex = Assert.Throws<ValidationException>(() => options.Validate());

        Assert.That(ex!.ParamName, Is.EqualTo(nameof(FtpClientOptions.DataConnectionMode)));
    }

    [Test]
    public void Validate_ActiveModeWithoutAddress_Throws()
    {
        var options = new FtpClientOptions { Host = "h", DataConnectionMode = FtpDataConnectionMode.Active };

        var ex = Assert.Throws<ValidationException>(() => options.Validate());

        Assert.That(ex!.ParamName, Is.EqualTo(nameof(FtpClientOptions.ActiveAddress)));
    }

    [Test]
    public void Validate_PortWithAnIpv6Address_Throws()
    {
        var options = new FtpClientOptions { Host = "h", DataConnectionMode = FtpDataConnectionMode.Active, ActiveAddress = IPAddress.IPv6Loopback };

        Assert.Throws<ValidationException>(() => options.Validate());
    }

    [TestCase(0, 10)]
    [TestCase(10, 5)]
    [TestCase(1, 70000)]
    public void Validate_BadActivePortRange_Throws(int min, int max)
    {
        var options = new FtpClientOptions { Host = "h", ActivePortRange = new FtpPortRange(min, max) };

        var ex = Assert.Throws<ValidationException>(() => options.Validate());

        Assert.That(ex!.ParamName, Is.EqualTo(nameof(FtpClientOptions.ActivePortRange)));
    }

    // ---- helpers ----

    private sealed class SyncProgress : IProgress<TransferProgress>
    {
        public List<TransferProgress> Reports { get; } = [];

        public void Report(TransferProgress value) => Reports.Add(value);
    }

    private sealed class PipeParser : IFtpListParser
    {
        public RemoteItem? TryParse(string line, string directory, DateTimeOffset now)
        {
            var parts = line.Split('|');
            return parts.Length == 3 && parts[0] == "FILE"
                ? new RemoteItem { Name = parts[1], FullPath = RemotePath.Combine(directory, parts[1]), Kind = RemoteItemKind.File, Size = long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) }
                : null;
        }
    }

    private sealed class RecordingDialer : IConnectionDialer
    {
        private readonly TcpDialer _inner = new();

        public List<DnsEndPoint> Targets { get; } = [];

        public string? Alias { get; init; }

        public ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default)
        {
            lock (Targets)
            {
                Targets.Add(target);
            }

            var actual = Alias is not null && target.Host == Alias ? new DnsEndPoint("127.0.0.1", target.Port) : target;
            return _inner.ConnectAsync(actual, ct);
        }
    }
}
