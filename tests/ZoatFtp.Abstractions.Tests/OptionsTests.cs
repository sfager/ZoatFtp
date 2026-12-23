using System.Net;

namespace ZoatFtp.Abstractions.Tests;

[TestFixture]
[Category("Unit")]
public class OptionsTests
{
    private sealed class TestOptions : FileTransferClientOptions;

    private static TestOptions Valid() => new() { Host = "example.com" };

    [Test]
    public void Defaults_Timeouts_MatchTheGuide()
    {
        var options = Valid();

        Assert.Multiple(() =>
        {
            Assert.That(options.ConnectTimeout, Is.EqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(options.ResponseTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(options.DataConnectTimeout, Is.EqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(options.TransferStallTimeout, Is.EqualTo(TimeSpan.FromSeconds(60)));
            Assert.That(options.AbortTimeout, Is.EqualTo(TimeSpan.FromSeconds(10)));
            Assert.That(options.DisconnectTimeout, Is.EqualTo(TimeSpan.FromSeconds(2)));
        });
    }

    [Test]
    public void Validate_ValidOptions_DoesNotThrow()
    {
        Assert.DoesNotThrow(Valid().Validate);
    }

    [Test]
    public void Validate_MissingHost_NamesHost()
    {
        var ex = Assert.Throws<ValidationException>(new TestOptions().Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("Host"));
    }

    [TestCase(-1)]
    [TestCase(65536)]
    public void Validate_PortOutOfRange_NamesPort(int port)
    {
        var options = new TestOptions { Host = "h", Port = port };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("Port"));
    }

    [Test]
    public void Validate_ZeroConnectTimeout_NamesConnectTimeout()
    {
        var options = new TestOptions { Host = "h", ConnectTimeout = TimeSpan.Zero };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("ConnectTimeout"));
    }

    [Test]
    public void Validate_NegativeDisconnectTimeout_NamesDisconnectTimeout()
    {
        var options = new TestOptions { Host = "h", DisconnectTimeout = TimeSpan.FromSeconds(-1) };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("DisconnectTimeout"));
    }

    [Test]
    public void Validate_InfiniteTimeout_IsAllowed()
    {
        var options = new TestOptions { Host = "h", TransferStallTimeout = Timeout.InfiniteTimeSpan };

        Assert.DoesNotThrow(options.Validate);
    }

    [Test]
    public void Validate_ProxyWithoutHost_NamesProxy()
    {
        var options = new TestOptions { Host = "h", Proxy = new Socks5ProxyOptions("") };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("Proxy"));
    }

    [Test]
    public void Validate_ProxyPortZero_NamesProxy()
    {
        var options = new TestOptions { Host = "h", Proxy = new Socks5ProxyOptions("p", 0) };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("Proxy"));
    }

    [Test]
    public void Validate_ProxyPasswordOver255Bytes_NamesProxy()
    {
        var proxy = new Socks5ProxyOptions("p") { Credentials = new NetworkCredential("user", new string('x', 256)) };
        var options = new TestOptions { Host = "h", Proxy = proxy };

        var ex = Assert.Throws<ValidationException>(options.Validate);

        Assert.That(ex!.ParamName, Is.EqualTo("Proxy"));
    }

    [Test]
    public void Validate_ProxyUserNameCountedInUtf8Bytes_RejectsMultiByteOverflow()
    {
        // 128 two-byte characters are 256 UTF-8 bytes but only 128 chars.
        var proxy = new Socks5ProxyOptions("p") { Credentials = new NetworkCredential(new string('é', 128), "pw") };
        var options = new TestOptions { Host = "h", Proxy = proxy };

        Assert.Throws<ValidationException>(options.Validate);
    }

    [Test]
    public void Validate_ProxyWithMaxLengthCredentials_DoesNotThrow()
    {
        var proxy = new Socks5ProxyOptions("p") { Credentials = new NetworkCredential(new string('u', 255), new string('p', 255)) };
        var options = new TestOptions { Host = "h", Proxy = proxy };

        Assert.DoesNotThrow(options.Validate);
    }

    [Test]
    public void Socks5ProxyOptions_Defaults_UsePort1080AndRemoteDns()
    {
        var proxy = new Socks5ProxyOptions("p");

        Assert.Multiple(() =>
        {
            Assert.That(proxy.Port, Is.EqualTo(1080));
            Assert.That(proxy.Dns, Is.EqualTo(ProxyDnsMode.Remote));
            Assert.That(proxy.Credentials, Is.Null);
        });
    }

    [Test]
    public void TransferOptions_Default_BufferSizeIs128KiB()
    {
        Assert.That(new TransferOptions().BufferSize, Is.EqualTo(128 * 1024));
    }
}
