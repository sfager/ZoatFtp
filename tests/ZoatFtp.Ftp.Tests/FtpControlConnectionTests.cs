using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ZoatFtp.TestKit;

namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpControlConnectionTests
{
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);

    private static FtpClientOptions Options(FakeTimeProvider? time = null) => new()
    {
        Host = "127.0.0.1",
        TimeProvider = time ?? TimeProvider.System,
        KeepAliveInterval = Timeout.InfiniteTimeSpan,
    };

    private static async Task<(FtpControlConnection Connection, TcpClient Client)> OpenAsync(System.Net.IPEndPoint endPoint, FtpClientOptions options, Encoding? encoding = null)
    {
        var client = new TcpClient();
        await client.ConnectAsync(endPoint);
        return (new FtpControlConnection(client.GetStream(), options, NullLogger.Instance, encoding ?? Encoding.Latin1), client);
    }

    [Test]
    public async Task ReadReplyAsync_SingleLine_ReturnsReply()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reply.Code, Is.EqualTo(220));
            Assert.That(reply.Text, Is.EqualTo("Ready"));
        });
    }

    [Test]
    public async Task ReadReplyAsync_MultiLine_ReturnsOneReplyWithAllLines()
    {
        await using var server = TranscriptServer.Start("S: 214-Help\nS:  USER PASS\nS: 214 Done\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.That(reply.Lines, Is.EqualTo(new[] { "Help", " USER PASS", "Done" }));
    }

    [Test]
    public async Task ReadReplyAsync_ReplyDeliveredOneByteAtATime_IsReassembled()
    {
        await using var server = TranscriptServer.Start("F: 220 Ready\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.That(reply.Text, Is.EqualTo("Ready"));
    }

    [Test]
    public async Task ReadReplyAsync_BareLineFeed_IsAccepted()
    {
        await using var server = TranscriptServer.Start("R: 32 32 30 20 68 69 0A\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.That(reply.Text, Is.EqualTo("hi"));
    }

    [Test]
    public async Task ReadReplyAsync_TelnetNegotiationInsideReply_IsStripped()
    {
        // "220 " IAC WILL 1, "hi", IAC IAC (a literal 0xFF), CRLF
        await using var server = TranscriptServer.Start("R: 32 32 30 20 FF FB 01 68 69 FF FF 0D 0A\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.That(reply.Text, Is.EqualTo("hi\u00FF"));
    }

    [Test]
    public async Task ReadReplyAsync_TelnetSequenceSplitAcrossReads_IsStripped()
    {
        await using var server = TranscriptServer.Start("R: 32 32 30 20 FF\nR: FD\nR: 01 68 69 0D 0A\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var reply = await connection.ReadReplyAsync(CancellationToken.None);

        Assert.That(reply.Text, Is.EqualTo("hi"));
    }

    [Test]
    public async Task ReadReplyAsync_Reply421_ThrowsConnectionLostAndFaults()
    {
        await using var server = TranscriptServer.Start("S: 421 Timeout, closing\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var ex = Assert.ThrowsAsync<ConnectionLostException>(async () => await connection.ReadReplyAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.IsTransient, Is.True);
            Assert.That(connection.IsFaulted, Is.True);
        });
    }

    [Test]
    public async Task ReadReplyAsync_ServerClosesConnection_ThrowsConnectionLost()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nX: close\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;
        await connection.ReadReplyAsync(CancellationToken.None);

        Assert.ThrowsAsync<ConnectionLostException>(async () => await connection.ReadReplyAsync(CancellationToken.None));
    }

    [Test]
    public async Task ReadReplyAsync_NoReplyBeforeTimeout_ThrowsTimeoutExceptionNotCancellation()
    {
        var time = new FakeTimeProvider();
        await using var server = TranscriptServer.Start("C: NOOP\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options(time));
        using var _ = client;
        await using var __ = connection;
        await connection.SendCommandAsync("NOOP", CancellationToken.None);

        var read = connection.ReadReplyAsync(CancellationToken.None).AsTask();
        await time.AdvanceUntilCompletedAsync(read, TimeSpan.FromSeconds(31));

        Assert.ThrowsAsync<TimeoutException>(async () => await read);
        Assert.That(connection.IsFaulted, Is.True);
    }

    [Test]
    public async Task ReadReplyAsync_CallerCancels_ThrowsOperationCanceledAndFaults()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: NOOP\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;
        await connection.ReadReplyAsync(CancellationToken.None);
        using var cts = new CancellationTokenSource();

        var read = connection.ReadReplyAsync(cts.Token).AsTask();
        await cts.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await read);
        Assert.That(connection.IsFaulted, Is.True);
    }

    [Test]
    public async Task SendCommandAsync_ArgumentWithZeroFF_IsDoubledOnTheWire()
    {
        // Latin-1 'ÿ' is 0xFF, which Telnet (RFC 854) requires to be sent as IAC IAC.
        await using var server = TranscriptServer.Start("B: 53 54 4F 52 20 FF FF 0D 0A\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        await connection.SendCommandAsync("STOR \u00FF", CancellationToken.None);

        await server.Completion;
    }

    [Test]
    public async Task SendCommandAsync_Utf8Encoding_SendsMultiByteCharacters()
    {
        await using var server = TranscriptServer.Start("B: 43 57 44 20 C3 A4 0D 0A\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options(), new UTF8Encoding(false));
        using var _ = client;
        await using var __ = connection;

        await connection.SendCommandAsync("CWD \u00E4", CancellationToken.None);

        await server.Completion;
    }

    [TestCase("DELE a\r\nDELE b")]
    [TestCase("DELE a\nQUIT")]
    [TestCase("DELE a\rQUIT")]
    public async Task SendCommandAsync_CommandWithLineBreak_ThrowsArgumentExceptionAndSendsNothing(string command)
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        Assert.ThrowsAsync<ArgumentException>(async () => await connection.SendCommandAsync(command, CancellationToken.None));

        Assert.That(connection.IsFaulted, Is.False);
    }

    [Test]
    public async Task ExecuteAsync_AfterFault_ThrowsConnectionLost()
    {
        await using var server = TranscriptServer.Start("S: 421 bye\n", ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;
        Assert.ThrowsAsync<ConnectionLostException>(async () => await connection.ReadReplyAsync(CancellationToken.None));

        Assert.ThrowsAsync<ConnectionLostException>(async () => await connection.ExecuteAsync("NOOP", CancellationToken.None));
    }

    [Test]
    public async Task ReadReplyAsync_LineLongerThan64KiBWithoutLineFeed_ThrowsProtocolViolation()
    {
        await using var server = ScriptedByteServer.Start([ByteStep.Send(Enumerable.Repeat((byte)'A', 70_000).ToArray())], ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        var ex = Assert.ThrowsAsync<ProtocolViolationException>(async () => await connection.ReadReplyAsync(CancellationToken.None));

        Assert.That(ex!.IsTransient, Is.False);
    }

    [Test]
    public async Task ReadReplyAsync_MoreThan1000Lines_ThrowsProtocolViolation()
    {
        var payload = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("123-x\r\n", 1100)));
        await using var server = ScriptedByteServer.Start([ByteStep.Send(payload)], ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await connection.ReadReplyAsync(CancellationToken.None));
    }

    [Test]
    public async Task ReadReplyAsync_RandomBytesFromServer_OnlyRaisesLibraryExceptions()
    {
        var random = new Random(2024);
        for (var iteration = 0; iteration < 25; iteration++)
        {
            var junk = new byte[random.Next(1, 3000)];
            random.NextBytes(junk);
            await using var server = ScriptedByteServer.Start([ByteStep.Send(junk), ByteStep.Close()], ServerTimeout);
            var (connection, client) = await OpenAsync(server.EndPoint, Options());
            using var _ = client;
            await using var __ = connection;

            try
            {
                await connection.ReadReplyAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is ProtocolViolationException or ConnectionLostException)
            {
                // Expected: malformed input or the connection ending.
            }
        }
    }

    [Test]
    public async Task ReadReplyAsync_TruncatedReplyThenClose_ThrowsConnectionLost()
    {
        await using var server = ScriptedByteServer.Start([ByteStep.Send(Encoding.ASCII.GetBytes("211-Features\r\n UTF8")), ByteStep.Close()], ServerTimeout);
        var (connection, client) = await OpenAsync(server.EndPoint, Options());
        using var _ = client;
        await using var __ = connection;

        Assert.ThrowsAsync<ConnectionLostException>(async () => await connection.ReadReplyAsync(CancellationToken.None));
    }
}
