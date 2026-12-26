namespace ZoatFtp.Ftp.Tests;

[TestFixture]
[Category("Unit")]
public class ListParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly UnixListParser _unix = new();
    private readonly DosListParser _dos = new();

    [Test]
    public void UnixParse_FileWithYear_ReturnsAllFields()
    {
        var item = _unix.TryParse("-rw-r--r--    1 alice    staff        1234 Jan 02  2020 seed.bin", "/data", Now);

        Assert.That(item, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(item!.Name, Is.EqualTo("seed.bin"));
            Assert.That(item.FullPath, Is.EqualTo("/data/seed.bin"));
            Assert.That(item.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(1234));
            Assert.That(item.Modified, Is.EqualTo(new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(item.Owner, Is.EqualTo("alice"));
            Assert.That(item.Group, Is.EqualTo("staff"));
            Assert.That(item.Permissions, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
        });
    }

    [Test]
    public void UnixParse_Directory_HasNoSize()
    {
        var item = _unix.TryParse("drwxr-xr-x    2 1000     1000         4096 Dec 22 06:35 docs", "", Now);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.Directory));
            Assert.That(item.Size, Is.Null);
            Assert.That(item.FullPath, Is.EqualTo("docs"));
        });
    }

    [Test]
    public void UnixParse_SymbolicLink_SplitsTarget()
    {
        var item = _unix.TryParse("lrwxrwxrwx    1 0        0              11 Mar 03 12:00 latest -> release-1.2", "/", Now);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.SymbolicLink));
            Assert.That(item.Name, Is.EqualTo("latest"));
            Assert.That(item.LinkTarget, Is.EqualTo("release-1.2"));
        });
    }

    [Test]
    public void UnixParse_NameWithSpaces_KeepsThemAll()
    {
        var item = _unix.TryParse("-rw-r--r--    1 ftp      ftp             0 Feb 29  2020 name with  two spaces.txt", "/", Now);

        Assert.That(item!.Name, Is.EqualTo("name with  two spaces.txt"));
    }

    [Test]
    public void UnixParse_NoGroupColumn_ReturnsNullGroup()
    {
        var item = _unix.TryParse("-rw-r--r--   1 owner        1234 Jan  2  2020 seed.bin", "/", Now);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Name, Is.EqualTo("seed.bin"));
            Assert.That(item.Owner, Is.EqualTo("owner"));
            Assert.That(item.Group, Is.Null);
            Assert.That(item.Size, Is.EqualTo(1234));
        });
    }

    [Test]
    public void UnixParse_SetuidGroupAndSticky_ReportsSpecialBits()
    {
        var item = _unix.TryParse("-rwsr-sr-t    1 root     wheel     1048576 Sep 30  1999 special", "/", Now);

        Assert.That(item!.Permissions, Is.EqualTo(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.SetUser
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.SetGroup
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.StickyBit));
    }

    [TestCase("Dec 22 06:35", 2026)]
    [TestCase("Dec 25 06:35", 2025)]
    [TestCase("Dec 24 06:35", 2026)]
    public void UnixParse_TimeWithoutYear_UsesCurrentYearUnlessMoreThanADayAhead(string stamp, int expectedYear)
    {
        var item = _unix.TryParse($"-rw-r--r-- 1 a b 1 {stamp} f", "/", Now);

        Assert.That(item!.Modified!.Value.Year, Is.EqualTo(expectedYear));
    }

    [TestCase("")]
    [TestCase("total 12")]
    [TestCase("not a listing line at all")]
    [TestCase("-rw-r--r-- 1 a b notanumber Jan 2 2020 f")]
    [TestCase("-rw-r--r-- 1 a b 1 Foo 2 2020 f")]
    [TestCase("-rw-r--r-- 1 a b 1 Feb 30 2020 f")]
    [TestCase("-rw-r--r-- 1 a b 1 Jan 2 2020")]
    [TestCase("-rw-r--r--")]
    [TestCase("01-02-20  03:04AM                 1234 seed.bin")]
    public void UnixParse_NotAUnixLine_ReturnsNull(string line) =>
        Assert.That(_unix.TryParse(line, "/", Now), Is.Null);

    [Test]
    public void DosParse_File_ReturnsSizeAndTime()
    {
        var item = _dos.TryParse("01-02-20  03:04AM                 1234 seed.bin", "/", Now);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(1234));
            Assert.That(item.Name, Is.EqualTo("seed.bin"));
            Assert.That(item.Modified, Is.EqualTo(new DateTimeOffset(2020, 1, 2, 3, 4, 0, TimeSpan.Zero)));
        });
    }

    [Test]
    public void DosParse_DirectoryWithFourDigitYearAndSpaces_ReturnsDirectory()
    {
        var item = _dos.TryParse("12-31-2020  11:59PM       <DIR>          year four digits", "/x", Now);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.Directory));
            Assert.That(item.Name, Is.EqualTo("year four digits"));
            Assert.That(item.FullPath, Is.EqualTo("/x/year four digits"));
            Assert.That(item.Modified, Is.EqualTo(new DateTimeOffset(2020, 12, 31, 23, 59, 0, TimeSpan.Zero)));
        });
    }

    [TestCase("")]
    [TestCase("-rw-r--r--    1 1000     1000         1234 Jan 02  2020 seed.bin")]
    [TestCase("13-45-20  03:04AM                 1234 seed.bin")]
    [TestCase("01-02-20  03:04AM                 12x4 seed.bin")]
    [TestCase("01-02-20  03:04AM")]
    public void DosParse_NotADosLine_ReturnsNull(string line) =>
        Assert.That(_dos.TryParse(line, "/", Now), Is.Null);

    [Test]
    public void Parse_RandomText_NeverThrows()
    {
        var random = new Random(777);
        const string alphabet = "-drwxlst0123456789 :<>DIRAMP,JanFebMar\t";
        for (var i = 0; i < 5000; i++)
        {
            var line = new string(Enumerable.Range(0, random.Next(0, 70)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

            Assert.DoesNotThrow(() =>
            {
                _unix.TryParse(line, "/", Now);
                _dos.TryParse(line, "/", Now);
            });
        }
    }

    [Test]
    public void MlsxParse_FileLine_ReturnsFacts()
    {
        var item = MlsxParser.Parse("type=file;size=1234;modify=20200102030405;unix.mode=0644;unix.owner=bob;unix.group=staff; seed.bin", "/d", out var skip);

        Assert.Multiple(() =>
        {
            Assert.That(skip, Is.False);
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(1234));
            Assert.That(item.Modified, Is.EqualTo(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero)));
            Assert.That(item.Permissions, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
            Assert.That(item.Owner, Is.EqualTo("bob"));
            Assert.That(item.Group, Is.EqualTo("staff"));
            Assert.That(item.FullPath, Is.EqualTo("/d/seed.bin"));
        });
    }

    [Test]
    public void MlsxParse_FactNamesInAnyCase_AreRecognized()
    {
        var item = MlsxParser.Parse("Type=File;SIZE=7;Modify=20200229000000.123; Mixed Case.txt", "", out _);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(7));
            Assert.That(item.Name, Is.EqualTo("Mixed Case.txt"));
            Assert.That(item.Modified, Is.Not.Null);
        });
    }

    [TestCase("type=cdir;modify=20200102030405; .")]
    [TestCase("type=pdir;modify=20200102030405; ..")]
    public void MlsxParse_CurrentAndParentDirectory_AreFlaggedForSkipping(string line)
    {
        MlsxParser.Parse(line, "/", out var skip);

        Assert.That(skip, Is.True);
    }

    [Test]
    public void MlsxParse_SymbolicLink_ReturnsTarget()
    {
        var item = MlsxParser.Parse("type=OS.unix=slink:release-1.2;size=11; latest", "/", out _);

        Assert.Multiple(() =>
        {
            Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.SymbolicLink));
            Assert.That(item.LinkTarget, Is.EqualTo("release-1.2"));
        });
    }

    [Test]
    public void MlsxParse_DirectoryUsesSizdNotSize()
    {
        var item = MlsxParser.Parse("type=dir;sizd=4096; docs", "/", out _);

        Assert.That(item!.Size, Is.Null);
    }

    [TestCase("")]
    [TestCase("nofacts")]
    [TestCase("type=file;size=1;")]
    [TestCase("garbage here")]
    public void MlsxParse_NotAFactLine_ReturnsNull(string line) =>
        Assert.That(MlsxParser.Parse(line, "/", out _), Is.Null);

    [Test]
    public void MlsxParse_RandomText_NeverThrows()
    {
        var random = new Random(4242);
        const string alphabet = "type=filsz;0123456789.OS unix:modify ";
        for (var i = 0; i < 5000; i++)
        {
            var line = new string(Enumerable.Range(0, random.Next(0, 60)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());

            Assert.DoesNotThrow(() => MlsxParser.Parse(line, "/", out _));
        }
    }
}
