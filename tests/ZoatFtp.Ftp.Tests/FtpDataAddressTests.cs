using System.Net;

namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpDataAddressTests
{
    [TestCase("227 Entering Passive Mode (192,168,1,2,19,136)", "192.168.1.2", 5000)]
    [TestCase("Entering Passive Mode (10,0,0,1,0,21)", "10.0.0.1", 21)]
    [TestCase("Entering Passive Mode 10,0,0,1,195,80", "10.0.0.1", 50000)]
    [TestCase("Entering Passive Mode ( 10, 0, 0, 1, 195, 80 )", "10.0.0.1", 50000)]
    public void TryParsePasv_WellFormed_ReturnsAddressAndPort(string text, string address, int port)
    {
        var parsed = FtpDataAddress.TryParsePasv(text, out var actualAddress, out var actualPort);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(actualAddress, Is.EqualTo(IPAddress.Parse(address)));
            Assert.That(actualPort, Is.EqualTo(port));
        });
    }

    [TestCase("Entering Passive Mode (1,2,3,4,5)")]
    [TestCase("Entering Passive Mode (1,2,3,4,5,6,7)")]
    [TestCase("Entering Passive Mode (1,2,3,256,5,6)")]
    [TestCase("Entering Passive Mode (1,2,3,4,0,0)")]
    [TestCase("Entering Passive Mode (a,b,c,d,e,f)")]
    [TestCase("Entering Passive Mode")]
    [TestCase("")]
    public void TryParsePasv_Malformed_ReturnsFalse(string text) =>
        Assert.That(FtpDataAddress.TryParsePasv(text, out _, out _), Is.False);

    [TestCase("229 Entering Extended Passive Mode (|||6446|)", 6446)]
    [TestCase("Extended Passive Mode OK (|||1|)", 1)]
    [TestCase("Extended Passive Mode OK (|||65535|)", 65535)]
    [TestCase("Extended Passive Mode OK (!!!2121!)", 2121)]
    public void TryParseEpsv_WellFormed_ReturnsPort(string text, int port)
    {
        var parsed = FtpDataAddress.TryParseEpsv(text, out var actual);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(actual, Is.EqualTo(port));
        });
    }

    [TestCase("Extended Passive Mode OK (|||0|)")]
    [TestCase("Extended Passive Mode OK (|||65536|)")]
    [TestCase("Extended Passive Mode OK (|||-5|)")]
    [TestCase("Extended Passive Mode OK (|1.2.3.4|21|)")]
    [TestCase("Extended Passive Mode OK (|||abc|)")]
    [TestCase("Extended Passive Mode OK (|||80)")]
    [TestCase("Extended Passive Mode OK (5555555)")]
    [TestCase("Extended Passive Mode OK ()")]
    [TestCase("no parentheses")]
    public void TryParseEpsv_Malformed_ReturnsFalse(string text) =>
        Assert.That(FtpDataAddress.TryParseEpsv(text, out _), Is.False);

    [Test]
    public void TryParse_RandomText_NeverThrows()
    {
        var random = new Random(12345);
        const string alphabet = "0123456789,|()! .:abc";
        for (var i = 0; i < 2000; i++)
        {
            var text = new string(Enumerable.Range(0, random.Next(0, 40)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

            Assert.DoesNotThrow(() =>
            {
                _ = FtpDataAddress.TryParsePasv(text, out _, out _);
                _ = FtpDataAddress.TryParseEpsv(text, out _);
            });
        }
    }
}
