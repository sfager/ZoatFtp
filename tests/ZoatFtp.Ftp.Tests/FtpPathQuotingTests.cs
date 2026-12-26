namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpPathQuotingTests
{
    [TestCase("\"/home/user\" is the current directory", "/home/user")]
    [TestCase("\"/\" is current", "/")]
    [TestCase("\"/with space/dir\"", "/with space/dir")]
    [TestCase("\"\"\"quoted\"\" name\" created", "\"quoted\" name")]
    [TestCase("\"a\"\"\"", "a\"")]
    public void ParseQuotedPath_WellFormed_UnescapesDoubledQuotes(string text, string expected)
    {
        var path = FtpPathQuoting.ParseQuotedPath(text);

        Assert.That(path, Is.EqualTo(expected));
    }

    [TestCase("/no/quotes here")]
    [TestCase("")]
    [TestCase("\"unterminated")]
    [TestCase("\"ends with doubled\"\"")]
    public void ParseQuotedPath_Malformed_ThrowsProtocolViolation(string text)
    {
        Assert.Throws<ProtocolViolationException>(() => FtpPathQuoting.ParseQuotedPath(text));
    }
}
