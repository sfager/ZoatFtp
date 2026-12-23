namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class FtpFeatureSetTests
{
    private static FtpFeatureSet Parse(params string[] lines)
    {
        var parser = new FtpReplyParser();
        FtpReply? reply = null;
        foreach (var line in lines)
        {
            reply = parser.AddLine(line);
        }

        return FtpFeatureSet.Parse(reply!);
    }

    [Test]
    public void Parse_TypicalReply_ListsFeaturesCaseInsensitively()
    {
        var features = Parse("211-Extensions supported:", " UTF8", " mlst type*;size*;modify*;", " SIZE", "211 End");

        Assert.Multiple(() =>
        {
            Assert.That(features.Has("UTF8"), Is.True);
            Assert.That(features.Has("utf8"), Is.True);
            Assert.That(features.Has("MLST"), Is.True);
            Assert.That(features.Has("SIZE"), Is.True);
            Assert.That(features.Has("HASH"), Is.False);
        });
    }

    [Test]
    public void Parse_Utf8Line_SetsUtf8()
    {
        Assert.That(Parse("211-F", " UTF8", "211 End").Utf8, Is.True);
    }

    [Test]
    public void Parse_NoUtf8Line_LeavesUtf8False()
    {
        Assert.That(Parse("211-F", " SIZE", "211 End").Utf8, Is.False);
    }

    [TestCase(" REST STREAM", true)]
    [TestCase(" REST stream", true)]
    [TestCase(" REST", false)]
    public void Parse_RestLine_SetsRestStreamOnlyWhenStreamIsListed(string line, bool expected)
    {
        Assert.That(Parse("211-F", line, "211 End").RestStream, Is.EqualTo(expected));
    }

    [Test]
    public void Parse_MlstFacts_AreLowerCaseWithoutSelectionMarkers()
    {
        var features = Parse("211-F", " MLST Type*;Size*;Modify*;Perm;UNIX.mode;", "211 End");

        Assert.That(features.MlstFacts, Is.EqualTo(new[] { "type", "size", "modify", "perm", "unix.mode" }));
    }

    [Test]
    public void Parse_HashAlgorithms_AreUpperCaseWithoutSelectionMarkers()
    {
        var features = Parse("211-F", " HASH SHA-256*;SHA-1;MD5", "211 End");

        Assert.That(features.HashAlgorithms, Is.EqualTo(new[] { "SHA-256", "SHA-1", "MD5" }));
    }

    [Test]
    public void GetArguments_FeatureWithoutArguments_ReturnsEmptyString()
    {
        Assert.That(Parse("211-F", " SIZE", "211 End").GetArguments("SIZE"), Is.Empty);
    }

    [Test]
    public void GetArguments_MissingFeature_ReturnsNull()
    {
        Assert.That(Parse("211-F", " SIZE", "211 End").GetArguments("MDTM"), Is.Null);
    }

    [Test]
    public void Parse_SingleLine211_IsEmpty()
    {
        var features = Parse("211 no features");

        Assert.That(features.Has("UTF8"), Is.False);
    }

    [Test]
    public void Parse_BlankLinesInside_AreSkipped()
    {
        var features = Parse("211-F", " ", " SIZE", "211 End");

        Assert.That(features.Has("SIZE"), Is.True);
    }

    [Test]
    public void Empty_HasNoFeatures()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FtpFeatureSet.Empty.Has("UTF8"), Is.False);
            Assert.That(FtpFeatureSet.Empty.MlstFacts, Is.Empty);
        });
    }
}
