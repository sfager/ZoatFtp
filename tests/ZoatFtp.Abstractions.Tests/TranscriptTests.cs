using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using ZoatFtp.TestKit;

namespace ZoatFtp.Abstractions.Tests;

[TestFixture]
[Category("Unit")]
public class TranscriptTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);

    private static async Task<(TcpClient Client, StreamReader Reader, Stream Stream)> ConnectAsync(TranscriptServer server)
    {
        var client = new TcpClient();
        await client.ConnectAsync(server.EndPoint);
        var stream = client.GetStream();
        return (client, new StreamReader(stream, Encoding.UTF8), stream);
    }

    private static Task SendAsync(Stream stream, string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

    [Test]
    public void Parse_MixedLines_ReturnsStepsAndSkipsCommentsAndBlanks()
    {
        const string text = "# greeting\nS: 220 Ready\r\n\nC: USER bob\nX: close\n";

        var transcript = Transcript.Parse(text);

        Assert.That(transcript.Steps, Is.EqualTo(new[]
        {
            new TranscriptStep(TranscriptStepKind.ServerSends, "220 Ready"),
            new TranscriptStep(TranscriptStepKind.ClientSends, "USER bob"),
            new TranscriptStep(TranscriptStepKind.ServerCloses, string.Empty),
        }));
    }

    [Test]
    public void Parse_UnknownPrefix_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => Transcript.Parse("Z: nope"));
    }

    [Test]
    public async Task Server_MatchingConversation_CompletesAndReplaysReplies()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: USER bob\nS: 331 Password please\nC: QUIT\nS: 221 Bye\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        var greeting = await reader.ReadLineAsync();
        await SendAsync(stream, "USER bob\r\n");
        var password = await reader.ReadLineAsync();
        await SendAsync(stream, "QUIT\r\n");
        var bye = await reader.ReadLineAsync();
        await server.Completion;

        Assert.That(new[] { greeting, password, bye }, Is.EqualTo(new[] { "220 Ready", "331 Password please", "221 Bye" }));
    }

    [Test]
    public void Parse_PatternLine_ReturnsAPatternStep()
    {
        var transcript = Transcript.Parse("P: PORT (?<addr>[0-9,]+)\n");

        Assert.That(transcript.Steps, Is.EqualTo(new[] { new TranscriptStep(TranscriptStepKind.ClientSendsPattern, "PORT (?<addr>[0-9,]+)") }));
    }

    [Test]
    public async Task Server_PatternStep_MatchesAndCapturesNamedGroups()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nP: PORT (?<addr>[0-9,]+)\nS: 200 OK\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, "PORT 127,0,0,1,200,10\r\n");
        var reply = await reader.ReadLineAsync();
        var captured = await server.WaitForCaptureAsync("addr");
        await server.Completion;

        Assert.Multiple(() =>
        {
            Assert.That(reply, Is.EqualTo("200 OK"));
            Assert.That(captured, Is.EqualTo("127,0,0,1,200,10"));
        });
    }

    [Test]
    public async Task Server_PatternStepThatDoesNotMatch_Faults()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nP: PORT [0-9,]+\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, "NOOP\r\n");

        Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
    }

    [Test]
    public async Task Server_MultiLineReply_SendsEveryLine()
    {
        await using var server = TranscriptServer.Start("S: 211-Features:\nS:  UTF8\nS: 211 End\n", TestTimeout);
        var (client, reader, _) = await ConnectAsync(server);
        using var _c = client;

        var lines = new[] { await reader.ReadLineAsync(), await reader.ReadLineAsync(), await reader.ReadLineAsync() };
        await server.Completion;

        Assert.That(lines, Is.EqualTo(new[] { "211-Features:", " UTF8", "211 End" }));
    }

    [Test]
    public async Task Server_CommandSentInOnePacketWithNext_StillMatchesInOrder()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: USER bob\nC: PASS x\nS: 230 In\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, "USER bob\r\nPASS x\r\n");
        var reply = await reader.ReadLineAsync();
        await server.Completion;

        Assert.That(reply, Is.EqualTo("230 In"));
    }

    [Test]
    public async Task Server_WrongCommand_FaultsCompletionNamingBothLines()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: USER bob\nS: 331 ok\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, "USER alice\r\n");

        var ex = Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
        Assert.That(ex!.Message, Does.Contain("USER bob").And.Contain("USER alice"));
    }

    [Test]
    public async Task Server_BareLfCommand_Faults()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: NOOP\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, "NOOP\n");

        var ex = Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
        Assert.That(ex!.Message, Does.Contain("CRLF"));
    }

    [Test]
    public async Task Server_OverlongCommand_Faults()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: NOOP\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await SendAsync(stream, new string('A', TranscriptServer.MaxLineLength + 1));

        var ex = Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
        Assert.That(ex!.Message, Does.Contain("exceeded"));
    }

    [Test]
    public async Task Server_ClientDisconnectsEarly_Faults()
    {
        await using var server = TranscriptServer.Start("S: 220 Ready\nC: NOOP\nS: 200 ok\n", TestTimeout);
        var (client, reader, _) = await ConnectAsync(server);

        await reader.ReadLineAsync();
        client.Dispose();

        var ex = Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
        Assert.That(ex!.Message, Does.Contain("disconnected"));
    }

    [Test]
    public async Task Server_CloseStep_ClosesConnectionAfterReply()
    {
        await using var server = TranscriptServer.Start("S: 421 Timeout\nX: close\n", TestTimeout);
        var (client, reader, _) = await ConnectAsync(server);
        using var _c = client;

        var reply = await reader.ReadLineAsync();
        var afterClose = await reader.ReadLineAsync();
        await server.Completion;

        Assert.Multiple(() =>
        {
            Assert.That(reply, Is.EqualTo("421 Timeout"));
            Assert.That(afterClose, Is.Null);
        });
    }

    [Test]
    public async Task Dispose_ClientSentCommandAfterTranscriptEnded_Throws()
    {
        var server = TranscriptServer.Start("S: 220 Ready\n", TestTimeout);
        var (client, reader, stream) = await ConnectAsync(server);
        using var _ = client;

        await reader.ReadLineAsync();
        await server.Completion;
        await SendAsync(stream, "NOOP\r\n");
        client.Client.Shutdown(SocketShutdown.Send);
        // The server closes its end only after it has read the stray line, so this wait is event-driven.
        await reader.ReadToEndAsync();

        var ex = Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.DisposeAsync());
        Assert.That(ex!.Message, Does.Contain("NOOP"));
    }

    [Test]
    public async Task Server_NoClientBeforeTimeout_FaultsWhenFakeClockAdvances()
    {
        var time = new FakeTimeProvider();
        await using var server = TranscriptServer.Start("S: 220 Ready\n", TimeSpan.FromSeconds(5), time);

        time.Advance(TimeSpan.FromSeconds(6));

        Assert.ThrowsAsync<TranscriptMismatchException>(async () => await server.Completion);
    }
}
