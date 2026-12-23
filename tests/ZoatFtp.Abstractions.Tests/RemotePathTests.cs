namespace ZoatFtp.Abstractions.Tests;

[TestFixture]
[Category("Unit")]
public class RemotePathTests
{
    [TestCase("/a", "b", "/a/b")]
    [TestCase("/a/", "b", "/a/b")]
    [TestCase("a", "b", "a/b")]
    [TestCase("", "b", "b")]
    [TestCase("/a", "", "/a")]
    [TestCase("/a", "/b", "/b")]
    [TestCase("/", "b", "/b")]
    [TestCase("a", "../b", "a/../b")]
    public void Combine_TwoSegments_JoinsWithSingleSlash(string first, string second, string expected)
    {
        var result = RemotePath.Combine(first, second);

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void Combine_ManySegments_JoinsAll()
    {
        var result = RemotePath.Combine("/a", "b/", "c", "d");

        Assert.That(result, Is.EqualTo("/a/b/c/d"));
    }

    [Test]
    public void Combine_RootedLaterSegment_DiscardsEarlierOnes()
    {
        var result = RemotePath.Combine("/a", "b", "/c", "d");

        Assert.That(result, Is.EqualTo("/c/d"));
    }

    [Test]
    public void Combine_BackslashSegment_IsKeptAsOrdinaryCharacter()
    {
        var result = RemotePath.Combine("/a", "b\\c");

        Assert.That(result, Is.EqualTo("/a/b\\c"));
    }

    [Test]
    public void Combine_NullSegment_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => RemotePath.Combine("/a", null!));
    }

    [TestCase("/a/b", "/a")]
    [TestCase("/a", "/")]
    [TestCase("a/b", "a")]
    [TestCase("a", "")]
    [TestCase("/a/b/", "/a/b")]
    public void GetDirectoryName_Path_ReturnsParent(string path, string expected)
    {
        var result = RemotePath.GetDirectoryName(path);

        Assert.That(result, Is.EqualTo(expected));
    }

    [TestCase("/")]
    [TestCase("")]
    public void GetDirectoryName_RootOrEmpty_ReturnsNull(string path)
    {
        var result = RemotePath.GetDirectoryName(path);

        Assert.That(result, Is.Null);
    }

    [TestCase("/a/b.txt", "b.txt")]
    [TestCase("b.txt", "b.txt")]
    [TestCase("/a/b/", "")]
    [TestCase("/", "")]
    [TestCase("", "")]
    [TestCase("/a\\b", "a\\b")]
    public void GetFileName_Path_ReturnsLastSegment(string path, string expected)
    {
        var result = RemotePath.GetFileName(path);

        Assert.That(result, Is.EqualTo(expected));
    }

    [TestCase("/a//b", "/a/b")]
    [TestCase("/a/./b", "/a/b")]
    [TestCase("/a/b/../c", "/a/c")]
    [TestCase("/a/b/", "/a/b")]
    [TestCase("/", "/")]
    [TestCase("/..", "/")]
    [TestCase("/../../a", "/a")]
    [TestCase("a/b/../..", ".")]
    [TestCase("../a", "../a")]
    [TestCase("a/../../b", "../b")]
    [TestCase("", ".")]
    [TestCase(".", ".")]
    [TestCase("a/./b//c/", "a/b/c")]
    public void Normalize_Path_ReturnsCanonicalForm(string path, string expected)
    {
        var result = RemotePath.Normalize(path);

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void Normalize_AlreadyNormalized_IsIdempotent()
    {
        var once = RemotePath.Normalize("/a/../b//c/.");

        var twice = RemotePath.Normalize(once);

        Assert.That(twice, Is.EqualTo(once));
    }

    [TestCase("/a", true)]
    [TestCase("a", false)]
    [TestCase("", false)]
    public void IsRooted_Path_ReportsLeadingSlash(string path, bool expected)
    {
        var result = RemotePath.IsRooted(path);

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void Normalize_NullPath_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => RemotePath.Normalize(null!));
    }
}
