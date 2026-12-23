namespace ZoatFtp.Ftp;

/// <summary>Turns reply lines into <see cref="FtpReply"/> values, handling multi-line replies.</summary>
/// <remarks>
/// RFC 959 §4.2: a multi-line reply starts with "ddd-" and ends at the first line that starts with the same
/// code followed by a space. RFC 1123 §4.1.2.4: a bare "ddd" line is accepted as a final line. Intermediate lines
/// may start with digits and do not end the reply early. Caps (S10): 1,000 lines and 64 KiB per reply.
/// </remarks>
internal sealed class FtpReplyParser
{
    /// <summary>Most lines in one reply.</summary>
    public const int MaxLines = 1000;

    /// <summary>Most characters in one reply, line breaks included.</summary>
    public const int MaxChars = 64 * 1024;

    private List<string>? _lines;
    private int _code;
    private int _chars;

    /// <summary>True while a multi-line reply is open.</summary>
    public bool InReply => _lines is not null;

    /// <summary>Feeds one line (without CRLF). Returns the reply when this line completes it, otherwise null.</summary>
    /// <exception cref="ProtocolViolationException">The line is malformed or a cap was exceeded.</exception>
    public FtpReply? AddLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _chars += line.Length + 2;
        if (_chars > MaxChars)
        {
            Reset();
            throw new ProtocolViolationException($"FTP reply exceeded {MaxChars} characters.", TransferProtocol.Ftp);
        }

        if (_lines is null)
        {
            return StartReply(line);
        }

        if (_lines.Count >= MaxLines)
        {
            Reset();
            throw new ProtocolViolationException($"FTP reply exceeded {MaxLines} lines.", TransferProtocol.Ftp);
        }

        if (StartsWithCode(line, _code) && (line.Length == 3 || line[3] == ' '))
        {
            _lines.Add(line.Length > 4 ? line[4..] : string.Empty);
            return Complete();
        }

        _lines.Add(line);
        return null;
    }

    /// <summary>Discards any partly read reply.</summary>
    public void Reset()
    {
        _lines = null;
        _code = 0;
        _chars = 0;
    }

    private FtpReply? StartReply(string line)
    {
        if (line.Length < 3 || !IsReplyCode(line))
        {
            var shown = line.Length > 40 ? line[..40] : line;
            Reset();
            throw new ProtocolViolationException($"Malformed FTP reply line: '{shown}'.", TransferProtocol.Ftp);
        }

        var code = ((line[0] - '0') * 100) + ((line[1] - '0') * 10) + (line[2] - '0');
        var text = line.Length > 4 ? line[4..] : string.Empty;
        if (line.Length == 3 || line[3] == ' ')
        {
            _chars = 0;
            return new FtpReply(code, [text]);
        }

        if (line[3] == '-')
        {
            _code = code;
            _lines = [text];
            return null;
        }

        var snippet = line.Length > 40 ? line[..40] : line;
        Reset();
        throw new ProtocolViolationException($"Malformed FTP reply line: '{snippet}'.", TransferProtocol.Ftp);
    }

    private FtpReply Complete()
    {
        var reply = new FtpReply(_code, _lines!);
        Reset();
        return reply;
    }

    private static bool IsReplyCode(string line) =>
        line[0] is >= '1' and <= '5' && char.IsAsciiDigit(line[1]) && char.IsAsciiDigit(line[2]);

    private static bool StartsWithCode(string line, int code) =>
        line.Length >= 3
        && line[0] - '0' == code / 100
        && line[1] - '0' == code / 10 % 10
        && line[2] - '0' == code % 10;
}
