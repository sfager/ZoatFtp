using System.Globalization;

namespace ZoatFtp.Ftp;

/// <summary>Parses the DOS format used by IIS and some Windows servers: <c>MM-dd-yy  hh:mmtt  &lt;DIR&gt;|size  name</c>.</summary>
/// <remarks>De facto format; RFC 959 §4.1.3 leaves <c>LIST</c> output system-specific. Times carry no zone and are reported as UTC.</remarks>
public sealed class DosListParser : IFtpListParser
{
    /// <inheritdoc/>
    public RemoteItem? TryParse(string line, string directory, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(directory);
        var span = line.AsSpan();
        var cursor = 0;
        if (!Next(span, ref cursor, out var date) || !Next(span, ref cursor, out var time) || !Next(span, ref cursor, out var sizeOrDir))
        {
            return null;
        }

        // The time may be split from AM/PM by a space on some servers.
        var timeText = line[time.Start..time.End];
        if (!timeText.EndsWith("AM", StringComparison.OrdinalIgnoreCase) && !timeText.EndsWith("PM", StringComparison.OrdinalIgnoreCase))
        {
            if (!(sizeOrDir.End - sizeOrDir.Start == 2 && (line.AsSpan(sizeOrDir.Start, 2).Equals("AM", StringComparison.OrdinalIgnoreCase)
                || line.AsSpan(sizeOrDir.Start, 2).Equals("PM", StringComparison.OrdinalIgnoreCase))))
            {
                // Might be a 24-hour time.
                if (!timeText.Contains(':', StringComparison.Ordinal))
                {
                    return null;
                }
            }
            else
            {
                timeText += line.Substring(sizeOrDir.Start, 2);
                if (!Next(span, ref cursor, out sizeOrDir))
                {
                    return null;
                }
            }
        }

        var dateText = line[date.Start..date.End];
        string[] dateFormats = ["MM-dd-yy", "MM-dd-yyyy", "MM/dd/yy", "MM/dd/yyyy"];
        string[] timeFormats = ["hh:mmtt", "h:mmtt", "HH:mm"];
        if (!DateTime.TryParseExact(dateText, dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var datePart)
            || !DateTime.TryParseExact(timeText, timeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timePart))
        {
            return null;
        }

        var sizeText = line[sizeOrDir.Start..sizeOrDir.End];
        var isDirectory = sizeText.Equals("<DIR>", StringComparison.OrdinalIgnoreCase);
        long size = 0;
        if (!isDirectory && !long.TryParse(sizeText, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out size))
        {
            return null;
        }

        while (cursor < span.Length && span[cursor] == ' ')
        {
            cursor++;
        }

        if (cursor >= span.Length)
        {
            return null;
        }

        var name = line[cursor..];
        return new RemoteItem
        {
            Name = name,
            FullPath = RemotePath.Combine(directory, name),
            Kind = isDirectory ? RemoteItemKind.Directory : RemoteItemKind.File,
            Size = isDirectory ? null : size,
            Modified = new DateTimeOffset(datePart.Year, datePart.Month, datePart.Day, timePart.Hour, timePart.Minute, 0, TimeSpan.Zero),
            RawListing = line,
        };
    }

    private static bool Next(ReadOnlySpan<char> span, ref int cursor, out (int Start, int End) token)
    {
        while (cursor < span.Length && span[cursor] == ' ')
        {
            cursor++;
        }

        if (cursor >= span.Length)
        {
            token = default;
            return false;
        }

        var start = cursor;
        while (cursor < span.Length && span[cursor] != ' ')
        {
            cursor++;
        }

        token = (start, cursor);
        return true;
    }
}
