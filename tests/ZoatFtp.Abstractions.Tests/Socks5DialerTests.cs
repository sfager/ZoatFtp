using System.Net;
using System.Net.Sockets;
using System.Text;
using ZoatFtp.TestKit;

namespace ZoatFtp.Abstractions.Tests;

[TestFixture]
[Category("Unit")]
public class Socks5DialerTests
{
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);

    private static readonly byte[] HelloNoAuth = [5, 1, 0];
    private static readonly byte[] HelloWithAuth = [5, 2, 0, 2];
    private static readonly byte[] ChooseNone = [5, 0];
    private static readonly byte[] ChooseUserPass = [5, 2];
    private static readonly byte[] SuccessIPv4 = [5, 0, 0, 1, 10, 0, 0, 1, 0x1F, 0x90];

    private static Socks5Dialer DialerFor(ScriptedByteServer server, Socks5ProxyOptions? template = null) =>
        new((template ?? new Socks5ProxyOptions("127.0.0.1")) with { Host = "127.0.0.1", Port = server.EndPoint.Port });

    private static byte[] DomainRequest(string host, ushort port) =>
        [5, 1, 0, 3, (byte)host.Length, .. Encoding.ASCII.GetBytes(host), (byte)(port >> 8), (byte)(port & 0xFF)];

    private static ByteStep[] Script(byte[] reply, params ByteStep[] after) =>
        [ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone), ByteStep.Expect(DomainRequest("ftp.example.com", 21)), ByteStep.Send(reply), .. after];

    [Test]
    public async Task ConnectAsync_NoAuthDomainTarget_SendsDomainRequest()
    {
        await using var server = ScriptedByteServer.Start(Script(SuccessIPv4), ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_GreetingInSamePacketAsReply_LeavesTheGreetingUnread()
    {
        var greeting = Encoding.ASCII.GetBytes("220 Hello\r\n");
        await using var server = ScriptedByteServer.Start(Script([.. SuccessIPv4, .. greeting]), ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));
        var received = new byte[greeting.Length];
        await stream.ReadExactlyAsync(received);

        Assert.That(received, Is.EqualTo(greeting));
    }

    [Test]
    public async Task ConnectAsync_ReplyArrivingOneByteAtATime_IsReassembled()
    {
        var greeting = Encoding.ASCII.GetBytes("220 Hi\r\n");
        var steps = new[]
        {
            ByteStep.Expect(HelloNoAuth),
            ByteStep.SendFragmented(1, ChooseNone),
            ByteStep.Expect(DomainRequest("ftp.example.com", 21)),
            ByteStep.SendFragmented(1, [.. SuccessIPv4, .. greeting]),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));
        var received = new byte[greeting.Length];
        await stream.ReadExactlyAsync(received);

        Assert.That(received, Is.EqualTo(greeting));
    }

    [Test]
    public async Task ConnectAsync_BoundAddressIsADomain_ConsumesItCompletely()
    {
        var bound = new byte[] { 5, 0, 0, 3, 5, (byte)'a', (byte)'.', (byte)'b', (byte)'.', (byte)'c', 0, 80 };
        var greeting = Encoding.ASCII.GetBytes("220 x\r\n");
        await using var server = ScriptedByteServer.Start(Script([.. bound, .. greeting]), ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));
        var received = new byte[greeting.Length];
        await stream.ReadExactlyAsync(received);

        Assert.That(received, Is.EqualTo(greeting));
    }

    [Test]
    public async Task ConnectAsync_BoundAddressIsIPv6_ConsumesItCompletely()
    {
        var bound = new byte[] { 5, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 80 };
        var greeting = Encoding.ASCII.GetBytes("220 x\r\n");
        await using var server = ScriptedByteServer.Start(Script([.. bound, .. greeting]), ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));
        var received = new byte[greeting.Length];
        await stream.ReadExactlyAsync(received);

        Assert.That(received, Is.EqualTo(greeting));
    }

    [Test]
    public async Task ConnectAsync_IPv4Literal_SendsAddressType1()
    {
        var steps = new[]
        {
            ByteStep.Expect(HelloNoAuth),
            ByteStep.Send(ChooseNone),
            ByteStep.Expect(5, 1, 0, 1, 192, 0, 2, 10, 0, 21),
            ByteStep.Send(SuccessIPv4),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("192.0.2.10", 21));

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_IPv6Literal_SendsAddressType4()
    {
        var request = new byte[] { 5, 1, 0, 4, 0x20, 0x01, 0x0D, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0x01, 0xBB };
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone), ByteStep.Expect(request), ByteStep.Send(SuccessIPv4) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("2001:db8::1", 443));

        await server.Completion;
    }

    [TestCase(1, true)]
    [TestCase(2, false)]
    [TestCase(3, true)]
    [TestCase(4, true)]
    [TestCase(5, true)]
    [TestCase(6, true)]
    [TestCase(7, false)]
    [TestCase(8, false)]
    public async Task ConnectAsync_ProxyReplyCode_RaisesProxyConnectionExceptionWithTransientFlag(int code, bool transient)
    {
        var failure = new byte[] { 5, (byte)code, 0, 1, 0, 0, 0, 0, 0, 0 };
        await using var server = ScriptedByteServer.Start(Script(failure), ServerTimeout);

        var ex = Assert.ThrowsAsync<ProxyConnectionException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.ReplyCode, Is.EqualTo(code));
            Assert.That(ex.ProxyHost, Is.EqualTo("127.0.0.1"));
            Assert.That(ex.IsTransient, Is.EqualTo(transient));
            Assert.That(ex.CredentialsRejected, Is.False);
        });
    }

    [Test]
    public async Task ConnectAsync_WithCredentials_OffersUserPassAndSendsRfc1929Request()
    {
        var steps = new[]
        {
            ByteStep.Expect(HelloWithAuth),
            ByteStep.Send(ChooseUserPass),
            ByteStep.Expect([1, 3, .. "bob"u8, 6, .. "secret"u8]),
            ByteStep.Send(1, 0),
            ByteStep.Expect(DomainRequest("ftp.example.com", 21)),
            ByteStep.Send(SuccessIPv4),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);
        var options = new Socks5ProxyOptions("127.0.0.1") { Credentials = new NetworkCredential("bob", "secret") };

        await using var stream = await DialerFor(server, options).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_CredentialsEncodedAsUtf8_UsesByteLengths()
    {
        var steps = new[]
        {
            ByteStep.Expect(HelloWithAuth),
            ByteStep.Send(ChooseUserPass),
            ByteStep.Expect([1, 2, 0xC3, 0xA4, 1, (byte)'x']),
            ByteStep.Send(1, 0),
            ByteStep.Expect(DomainRequest("ftp.example.com", 21)),
            ByteStep.Send(SuccessIPv4),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);
        var options = new Socks5ProxyOptions("127.0.0.1") { Credentials = new NetworkCredential("\u00E4", "x") };

        await using var stream = await DialerFor(server, options).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_ProxyRejectsCredentials_RaisesNonTransientProxyConnectionException()
    {
        var steps = new[]
        {
            ByteStep.Expect(HelloWithAuth),
            ByteStep.Send(ChooseUserPass),
            ByteStep.Expect([1, 3, .. "bob"u8, 3, .. "bad"u8]),
            ByteStep.Send(1, 1),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);
        var options = new Socks5ProxyOptions("127.0.0.1") { Credentials = new NetworkCredential("bob", "bad") };

        var ex = Assert.ThrowsAsync<ProxyConnectionException>(async () => await DialerFor(server, options).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.CredentialsRejected, Is.True);
            Assert.That(ex.IsTransient, Is.False);
            Assert.That(ex.Message, Does.Not.Contain("bad"));
        });
    }

    [Test]
    public async Task ConnectAsync_NoCredentials_NeverOffersUserPassMethod()
    {
        // The proxy only accepts the exact hello for "no credentials" (05 01 00).
        await using var server = ScriptedByteServer.Start(Script(SuccessIPv4), ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));

        await server.Completion;
    }

    [Test]
    public async Task ConnectAsync_ProxyAcceptsNoMethod_RaisesProxyConnectionException()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(5, 0xFF) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        var ex = Assert.ThrowsAsync<ProxyConnectionException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));

        Assert.That(ex!.IsTransient, Is.False);
    }

    [Test]
    public async Task ConnectAsync_ProxySelectsUserPassWithoutBeingOffered_RaisesProtocolViolation()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseUserPass) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));
    }

    [Test]
    public async Task ConnectAsync_ProxyAnswersWithWrongVersion_RaisesProtocolViolation()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(4, 0) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));
    }

    [Test]
    public async Task ConnectAsync_UnknownBoundAddressType_RaisesProtocolViolation()
    {
        await using var server = ScriptedByteServer.Start(Script([5, 0, 0, 9, 0, 0, 0, 0]), ServerTimeout);

        Assert.ThrowsAsync<ProtocolViolationException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));
    }

    [Test]
    public async Task ConnectAsync_ProxyClosesDuringHandshake_RaisesConnectionLost()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Close() };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        var ex = Assert.ThrowsAsync<ConnectionLostException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));

        Assert.That(ex!.IsTransient, Is.True);
    }

    [Test]
    public async Task ConnectAsync_ProxyReplyTruncated_RaisesConnectionLost()
    {
        var steps = new[]
        {
            ByteStep.Expect(HelloNoAuth),
            ByteStep.Send(ChooseNone),
            ByteStep.Expect(DomainRequest("ftp.example.com", 21)),
            ByteStep.Send(5, 0, 0, 1, 10),
            ByteStep.Close(),
        };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        Assert.ThrowsAsync<ConnectionLostException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));
    }

    [Test]
    public void ConnectAsync_ProxyNotListening_RaisesConnectionLostAndNeverConnectsDirectly()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var dialer = new Socks5Dialer(new Socks5ProxyOptions("127.0.0.1", port));

        Assert.ThrowsAsync<ConnectionLostException>(async () => await dialer.ConnectAsync(new DnsEndPoint("ftp.example.com", 21)));
    }

    [Test]
    public async Task ConnectAsync_LocalDnsMode_SendsAnIpAddressNotTheName()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone), ByteStep.Capture(4), ByteStep.Send(SuccessIPv4) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);
        var options = new Socks5ProxyOptions("127.0.0.1") { Dns = ProxyDnsMode.Local };

        await using var stream = await DialerFor(server, options).ConnectAsync(new DnsEndPoint("localhost", 21));

        Assert.That(server.Captured[0][3], Is.AnyOf((byte)1, (byte)4), "address type must be IPv4 or IPv6, never a domain name");
    }

    [Test]
    public async Task ConnectAsync_RemoteDnsMode_SendsTheNameToTheProxy()
    {
        var steps = new[] { ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone), ByteStep.Capture(4), ByteStep.Send(SuccessIPv4) };
        await using var server = ScriptedByteServer.Start(steps, ServerTimeout);

        await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("localhost", 21));

        Assert.That(server.Captured[0][3], Is.EqualTo((byte)3));
    }

    [Test]
    public async Task ConnectAsync_LocalDnsModeTwiceInOneSession_SendsTheSameAddressBothTimes()
    {
        ByteStep[] Steps() => [ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone), ByteStep.Capture(10), ByteStep.Send(SuccessIPv4)];
        await using var first = ScriptedByteServer.Start(Steps(), ServerTimeout);
        await using var second = ScriptedByteServer.Start(Steps(), ServerTimeout);
        var dialer = new Socks5Dialer(new Socks5ProxyOptions("proxy.invalid") { Dns = ProxyDnsMode.Local }, new SequenceDialer(first, second));

        await using var one = await dialer.ConnectAsync(new DnsEndPoint("localhost", 21));
        await using var two = await dialer.ConnectAsync(new DnsEndPoint("localhost", 2121));

        // Bytes 4 to 7 hold the first address bytes (an IPv4 address, or the start of an IPv6 one). The ports differ, the address does not.
        Assert.That(second.Captured[0][..8], Is.EqualTo(first.Captured[0][..8]));
    }

    [Test]
    public async Task ConnectAsync_HostNameLongerThan255Bytes_Throws()
    {
        await using var server = ScriptedByteServer.Start([ByteStep.Expect(HelloNoAuth), ByteStep.Send(ChooseNone)], ServerTimeout);

        Assert.ThrowsAsync<ArgumentException>(async () => await DialerFor(server).ConnectAsync(new DnsEndPoint(new string('a', 256), 21)));
    }

    [Test]
    public async Task ConnectAsync_RandomBytesFromProxy_OnlyRaisesLibraryExceptions()
    {
        var random = new Random(77);
        for (var iteration = 0; iteration < 25; iteration++)
        {
            var junk = new byte[random.Next(1, 40)];
            random.NextBytes(junk);
            await using var server = ScriptedByteServer.Start([ByteStep.Expect(HelloNoAuth), ByteStep.Send(junk), ByteStep.Close()], ServerTimeout);

            try
            {
                await using var stream = await DialerFor(server).ConnectAsync(new DnsEndPoint("ftp.example.com", 21));
            }
            catch (Exception ex) when (ex is ProtocolViolationException or ProxyConnectionException or ConnectionLostException)
            {
                // Expected for hostile or broken input.
            }
        }
    }

    [Test]
    public async Task TcpDialer_ListeningServer_ConnectsAndReadsTheGreeting()
    {
        await using var server = TranscriptServer.Start("S: 220 Hello\n", ServerTimeout);

        await using var stream = await new TcpDialer().ConnectAsync(new DnsEndPoint("127.0.0.1", server.EndPoint.Port));
        var greeting = new byte[11];
        await stream.ReadExactlyAsync(greeting);

        Assert.That(Encoding.ASCII.GetString(greeting), Is.EqualTo("220 Hello\r\n"));
    }

    [Test]
    public void TcpDialer_NothingListening_RaisesConnectionLost()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.ThrowsAsync<ConnectionLostException>(async () => await new TcpDialer().ConnectAsync(new DnsEndPoint("127.0.0.1", port)));
    }

    private sealed class SequenceDialer(params ScriptedByteServer[] servers) : IConnectionDialer
    {
        private int _next;

        public async ValueTask<Stream> ConnectAsync(DnsEndPoint target, CancellationToken ct = default) =>
            await new TcpDialer().ConnectAsync(new DnsEndPoint("127.0.0.1", servers[_next++].EndPoint.Port), ct);
    }
}
