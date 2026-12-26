namespace ZoatFtp.TestKit;

/// <summary>The kind of one transcript line.</summary>
public enum TranscriptStepKind
{
    /// <summary>The server sends the line, ended with CRLF (<c>S: 220 Ready</c>).</summary>
    ServerSends,

    /// <summary>The client must send exactly this line, ended with CRLF (<c>C: USER bob</c>).</summary>
    ClientSends,

    /// <summary>The server closes the connection (<c>X: close</c>), for example after a 421 reply.</summary>
    ServerCloses,

    /// <summary>The server sends the hex bytes as given, with no CRLF added (<c>R: 32 32 30 FF F1</c>).</summary>
    ServerSendsRaw,

    /// <summary>The client must send exactly these hex bytes next (<c>B: 53 54 4F 52 20 FF FF</c>).</summary>
    ClientSendsRaw,

    /// <summary>The server sends the line plus CRLF one byte per write (<c>F: 220 Ready</c>), to exercise fragmented reads.</summary>
    ServerSendsFragmented,

    /// <summary>Switches the text encoding for later lines in both directions (<c>E: utf-8</c> or <c>E: latin1</c>).</summary>
    SetEncoding,

    /// <summary>The client sends a line matching a regular expression; named groups are captured (<c>P: pattern</c>).</summary>
    ClientSendsPattern,
}

/// <summary>One step of a transcript.</summary>
/// <param name="Kind">What happens.</param>
/// <param name="Text">The line without its CRLF; empty for <see cref="TranscriptStepKind.ServerCloses"/>.</param>
public sealed record TranscriptStep(TranscriptStepKind Kind, string Text);

/// <summary>
/// A scripted FTP control-channel conversation. Lines start with <c>C: </c>, <c>S: </c>, <c>R: </c>, <c>B: </c>,
/// <c>F: </c>, <c>E: </c> or are <c>X: close</c>. The encoding starts as UTF-8.
/// Blank lines and lines starting with <c>#</c> are ignored. Line endings in the source text do not matter;
/// the server always puts CRLF on the wire.
/// </summary>
public sealed class Transcript
{
    private Transcript(IReadOnlyList<TranscriptStep> steps) => Steps = steps;

    /// <summary>The steps in order.</summary>
    public IReadOnlyList<TranscriptStep> Steps { get; }

    /// <summary>Converts a hex string such as <c>32 32 30 FF</c> to bytes.</summary>
    public static byte[] ParseHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        return Convert.FromHexString(string.Concat(hex.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>Maps <c>utf-8</c> or <c>latin1</c> to an encoding.</summary>
    public static System.Text.Encoding ParseEncoding(string name) => name.ToLowerInvariant() switch
    {
        "utf-8" or "utf8" => new System.Text.UTF8Encoding(false),
        "latin1" or "iso-8859-1" => System.Text.Encoding.Latin1,
        _ => throw new FormatException($"Unknown transcript encoding '{name}'."),
    };

    /// <summary>Parses transcript text.</summary>
    /// <exception cref="FormatException">A line has no recognised prefix.</exception>
    public static Transcript Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var steps = new List<TranscriptStep>();
        var lineNumber = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("C: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ClientSends, trimmed[3..]));
            }
            else if (trimmed.StartsWith("S: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ServerSends, trimmed[3..]));
            }
            else if (trimmed.StartsWith("R: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ServerSendsRaw, trimmed[3..]));
            }
            else if (trimmed.StartsWith("B: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ClientSendsRaw, trimmed[3..]));
            }
            else if (trimmed.StartsWith("F: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ServerSendsFragmented, trimmed[3..]));
            }
            else if (trimmed.StartsWith("P: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ClientSendsPattern, trimmed[3..]));
            }
            else if (trimmed.StartsWith("E: ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.SetEncoding, trimmed[3..].Trim()));
            }
            else if (trimmed == "X: close")
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ServerCloses, string.Empty));
            }
            else
            {
                throw new FormatException($"Transcript line {lineNumber} must start with 'C: ', 'S: ', 'R: ', 'B: ', 'F: ', 'P: ', 'E: ' or be 'X: close': {line}");
            }
        }

        return new Transcript(steps);
    }
}
