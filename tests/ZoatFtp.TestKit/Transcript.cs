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
}

/// <summary>One step of a transcript.</summary>
/// <param name="Kind">What happens.</param>
/// <param name="Text">The line without its CRLF; empty for <see cref="TranscriptStepKind.ServerCloses"/>.</param>
public sealed record TranscriptStep(TranscriptStepKind Kind, string Text);

/// <summary>
/// A scripted FTP control-channel conversation. Lines start with <c>C: </c>, <c>S: </c> or <c>X: close</c>.
/// Blank lines and lines starting with <c>#</c> are ignored. Line endings in the source text do not matter;
/// the server always puts CRLF on the wire.
/// </summary>
public sealed class Transcript
{
    private Transcript(IReadOnlyList<TranscriptStep> steps) => Steps = steps;

    /// <summary>The steps in order.</summary>
    public IReadOnlyList<TranscriptStep> Steps { get; }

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
            else if (trimmed == "X: close")
            {
                steps.Add(new TranscriptStep(TranscriptStepKind.ServerCloses, string.Empty));
            }
            else
            {
                throw new FormatException($"Transcript line {lineNumber} must start with 'C: ', 'S: ' or be 'X: close': {line}");
            }
        }

        return new Transcript(steps);
    }
}
