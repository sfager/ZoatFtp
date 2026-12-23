namespace ZoatFtp.Ftp.Tests;

/// <summary>Every data line of every file under <c>tests/Fixtures/listings</c> must parse; the file name prefix picks the parser.</summary>
[TestFixture]
[Category("Unit")]
public class ListingCorpusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static string CorpusDirectory => Path.Combine(AppContext.BaseDirectory, "Fixtures", "listings");

    public static IEnumerable<TestCaseData> Files() =>
        Directory.EnumerateFiles(CorpusDirectory, "*.txt").Order(StringComparer.Ordinal)
            .Select(path => new TestCaseData(path).SetArgDisplayNames(Path.GetFileName(path)));

    [Test]
    public void Corpus_IsPresent() =>
        Assert.That(Files().Count(), Is.GreaterThanOrEqualTo(5));

    [TestCaseSource(nameof(Files))]
    public void Parse_EveryDataLine_IsRecognized(string path)
    {
        var name = Path.GetFileName(path);
        var lines = File.ReadAllLines(path)
            .Where(l => l.Trim().Length > 0 && !l.StartsWith('#') && !l.StartsWith("total ", StringComparison.Ordinal))
            .ToList();
        Assert.That(lines, Is.Not.Empty, "The fixture has no data lines.");

        var unrecognized = new List<string>();
        foreach (var line in lines)
        {
            RemoteItem? item = name.StartsWith("mlsd-", StringComparison.Ordinal)
                ? MlsxParser.Parse(line, "/", out _)
                : name.StartsWith("dos-", StringComparison.Ordinal)
                    ? new DosListParser().TryParse(line, "/", Now)
                    : new UnixListParser().TryParse(line, "/", Now);
            if (item is null || item.Kind == RemoteItemKind.Other)
            {
                unrecognized.Add(line);
            }
        }

        Assert.That(unrecognized, Is.Empty);
    }
}
