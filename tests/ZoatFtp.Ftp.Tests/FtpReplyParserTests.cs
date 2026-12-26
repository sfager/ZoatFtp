namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpReplyParserTests
{
    [TestCase("125 Data connection already open", 125, 1)]
    [TestCase("226 Transfer complete", 226, 2)]
    [TestCase("331 Password required", 331, 3)]
    [TestCase("450 File busy", 450, 4)]
    [TestCase("550 No such file", 550, 5)]
    public void AddLine_SingleLineReply_ReturnsCodeAndClass(string line, int code, int expectedClass)
    {
        var parser = new FtpReplyParser();

        var reply = parser.AddLine(line);

        Assert.Multiple(() =>
        {
            Assert.That(reply, Is.Not.Null);
            Assert.That(reply!.Code, Is.EqualTo(code));
            Assert.That(reply.Class, Is.EqualTo((FtpReplyClass)expectedClass));
            Assert.That(reply.IsMultiLine, Is.False);
        });
    }

    [Test]
    public void AddLine_SingleLineReply_StripsCodeAndSpaceFromText()
    {
        var parser = new FtpReplyParser();

        var reply = parser.AddLine("230 User logged in");

        Assert.That(reply!.Text, Is.EqualTo("User logged in"));
    }

    [Test]
    public void AddLine_BareCodeWithNoText_IsAFinalReply()
    {
        var parser = new FtpReplyParser();

        var reply = parser.AddLine("220");

        Assert.Multiple(() =>
        {
            Assert.That(reply!.Code, Is.EqualTo(220));
            Assert.That(reply.Text, Is.Empty);
        });
    }

    [Test]
    public void AddLine_FirstLineOfMultiLineReply_ReturnsNullAndStaysOpen()
    {
        var parser = new FtpReplyParser();

        var reply = parser.AddLine("211-Features:");

        Assert.Multiple(() =>
        {
            Assert.That(reply, Is.Null);
            Assert.That(parser.InReply, Is.True);
        });
    }

    [Test]
    public void AddLine_MultiLineReply_CompletesOnSameCodeAndSpace()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("211-Features:");
        parser.AddLine(" UTF8");
        parser.AddLine(" MLST type*;size*;");

        var reply = parser.AddLine("211 End");

        Assert.Multiple(() =>
        {
            Assert.That(reply!.Code, Is.EqualTo(211));
            Assert.That(reply.Lines, Is.EqualTo(new[] { "Features:", " UTF8", " MLST type*;size*;", "End" }));
            Assert.That(parser.InReply, Is.False);
        });
    }

    [Test]
    public void AddLine_InnerLineStartingWithDigits_DoesNotEndTheReply()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("214-The following commands are recognized:");

        var inner = parser.AddLine("250 is not the end");
        var innerSameCodeDash = parser.AddLine("214-still going");
        var last = parser.AddLine("214 Help OK.");

        Assert.Multiple(() =>
        {
            Assert.That(inner, Is.Null);
            Assert.That(innerSameCodeDash, Is.Null);
            Assert.That(last!.Lines, Has.Count.EqualTo(4));
        });
    }

    [Test]
    public void AddLine_MultiLineReplyEndingWithBareCode_Completes()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("220-Welcome");

        var reply = parser.AddLine("220");

        Assert.That(reply!.Code, Is.EqualTo(220));
    }

    [Test]
    public void AddLine_TwoRepliesInARow_ParsesBothIndependently()
    {
        var parser = new FtpReplyParser();

        var first = parser.AddLine("200 ok");
        var second = parser.AddLine("257 \"/\" is the current directory");

        Assert.Multiple(() =>
        {
            Assert.That(first!.Code, Is.EqualTo(200));
            Assert.That(second!.Code, Is.EqualTo(257));
        });
    }

    [TestCase("")]
    [TestCase("20")]
    [TestCase("abc def")]
    [TestCase("099 low code")]
    [TestCase("600 high code")]
    [TestCase("220x text")]
    [TestCase("2200 text")]
    public void AddLine_MalformedFirstLine_ThrowsProtocolViolation(string line)
    {
        var parser = new FtpReplyParser();

        Assert.Throws<ProtocolViolationException>(() => parser.AddLine(line));
    }

    [Test]
    public void AddLine_MoreThan1000Lines_ThrowsProtocolViolation()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("211-start");
        for (var i = 1; i < FtpReplyParser.MaxLines; i++)
        {
            parser.AddLine("x");
        }

        Assert.Throws<ProtocolViolationException>(() => parser.AddLine("x"));
    }

    [Test]
    public void AddLine_Exactly1000Lines_IsAccepted()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("211-start");
        for (var i = 1; i < FtpReplyParser.MaxLines - 1; i++)
        {
            parser.AddLine("x");
        }

        var reply = parser.AddLine("211 end");

        Assert.That(reply!.Lines, Has.Count.EqualTo(FtpReplyParser.MaxLines));
    }

    [Test]
    public void AddLine_ReplyOver64KiB_ThrowsProtocolViolation()
    {
        var parser = new FtpReplyParser();
        parser.AddLine("211-start");
        var chunk = new string('a', 8000);

        Assert.Throws<ProtocolViolationException>(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                parser.AddLine(chunk);
            }
        });
    }

    [Test]
    public void AddLine_AfterViolation_StartsFreshOnNextReply()
    {
        var parser = new FtpReplyParser();
        Assert.Throws<ProtocolViolationException>(() => parser.AddLine("garbage"));

        var reply = parser.AddLine("200 ok");

        Assert.That(reply!.Code, Is.EqualTo(200));
    }

    [Test]
    public void AddLine_RandomLines_OnlyEverRaiseProtocolViolation()
    {
        var random = new Random(12345);
        var parser = new FtpReplyParser();
        for (var i = 0; i < 20_000; i++)
        {
            var chars = new char[random.Next(0, 12)];
            for (var c = 0; c < chars.Length; c++)
            {
                chars[c] = random.Next(4) == 0 ? (char)('0' + random.Next(10)) : (char)random.Next(32, 127);
            }

            try
            {
                parser.AddLine(new string(chars));
            }
            catch (ProtocolViolationException)
            {
                // The only exception a parser may raise for bad input.
            }
        }
    }
}
