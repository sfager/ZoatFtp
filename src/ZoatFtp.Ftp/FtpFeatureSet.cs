namespace ZoatFtp.Ftp;

/// <summary>The features a server lists in its reply to <c>FEAT</c>.</summary>
/// <remarks>RFC 2389 §3. Feature names are case-insensitive. MLST facts are RFC 3659 §7.9, HASH algorithms draft-bryan-ftpext-hash.</remarks>
internal sealed class FtpFeatureSet
{
    private readonly Dictionary<string, string> _features;

    private FtpFeatureSet(Dictionary<string, string> features)
    {
        _features = features;
        MlstFacts = ParseList(GetArguments("MLST"));
        HashAlgorithms = ParseList(GetArguments("HASH")).Select(a => a.ToUpperInvariant()).ToArray();
    }

    /// <summary>A server that advertises nothing, such as one that answered 500 or 502 to FEAT.</summary>
    public static FtpFeatureSet Empty { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>The fact names after <c>MLST</c>, lower case, with the selection marker removed.</summary>
    public IReadOnlyList<string> MlstFacts { get; }

    /// <summary>The algorithm names after <c>HASH</c>, upper case.</summary>
    public IReadOnlyList<string> HashAlgorithms { get; }

    /// <summary>True if the server advertises <c>UTF8</c>.</summary>
    public bool Utf8 => Has("UTF8");

    /// <summary>True if the server advertises <c>REST STREAM</c> (RFC 3659 §5).</summary>
    public bool RestStream => GetArguments("REST") is { } args && args.Contains("STREAM", StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the feature is listed.</summary>
    public bool Has(string name) => _features.ContainsKey(name);

    /// <summary>The text after the feature name, or null if the feature is absent. Empty when it has no arguments.</summary>
    public string? GetArguments(string name) => _features.TryGetValue(name, out var args) ? args : null;

    /// <summary>Parses the reply to <c>FEAT</c>: the lines between the first and last line of a 211 reply.</summary>
    public static FtpFeatureSet Parse(FtpReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var features = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (reply.Code == 211 && reply.Lines.Count > 2)
        {
            for (var i = 1; i < reply.Lines.Count - 1; i++)
            {
                var line = reply.Lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                var space = line.IndexOf(' ', StringComparison.Ordinal);
                var name = space < 0 ? line : line[..space];
                var args = space < 0 ? string.Empty : line[(space + 1)..].Trim();
                features[name] = args;
            }
        }

        return new FtpFeatureSet(features);
    }

    private static string[] ParseList(string? arguments) =>
        arguments is null
            ? []
            : arguments.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(item => item.TrimEnd('*').ToLowerInvariant())
                .Where(item => item.Length > 0)
                .ToArray();
}
