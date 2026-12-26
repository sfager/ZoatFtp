using System.Globalization;

namespace ZoatFtp.Ftp;

/// <summary>Parses the Unix <c>ls -l</c> format that most servers use for <c>LIST</c>.</summary>
/// <remarks>
/// De facto format; there is no standard (RFC 959 §4.1.3 leaves <c>LIST</c> output system-specific).
/// Handles <c>total</c> lines, symbolic links (<c>name -> target</c>), names with spaces, and listings without a group column.
/// A time without a year means the current year, or the previous year if that would put the file more than a day in the future.
/// Times carry no zone in a listing, so they are reported as UTC.
/// </remarks>
public sealed class UnixListParser : IFtpListParser
{
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <inheritdoc/>
    public RemoteItem? TryParse(string line, string directory, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(directory);
        var span = line.AsSpan();
        if (span.Length < 11 || !IsKindChar(span[0]) || !IsPermissionTriplet(span.Slice(1, 9)))
        {
            return null;
        }

        var position = 10;
        // Some servers append "+" or "." to the permissions for ACLs or SELinux.
        if (position < span.Length && span[position] is '+' or '.' or '@')
        {
            position++;
        }

        // links, owner, group, size, month, day, year-or-time. The group column is missing on some servers.
        var tokens = new List<(int Start, int End)>(8);
        var cursor = position;
        while (tokens.Count < 8 && TryNextToken(span, ref cursor, out var token))
        {
            tokens.Add(token);
        }

        // With a group: links owner group size month day year-or-time name...; without: links owner size month day year-or-time name...
        bool hasGroup;
        if (tokens.Count >= 8 && IsNumber(Slice(span, tokens[3])) && IsMonth(Slice(span, tokens[4])))
        {
            hasGroup = true;
        }
        else if (tokens.Count >= 7 && IsNumber(Slice(span, tokens[2])) && IsMonth(Slice(span, tokens[3])))
        {
            hasGroup = false;
        }
        else
        {
            return null;
        }

        var offset = hasGroup ? 0 : -1;
        var ownerToken = tokens[1];
        var groupToken = hasGroup ? tokens[2] : default;
        var sizeToken = tokens[3 + offset];
        var monthToken = tokens[4 + offset];
        var dayToken = tokens[5 + offset];
        var yearOrTimeToken = tokens[6 + offset];
        var nameStart = tokens[7 + offset].Start;

        var modified = ParseDate(Slice(span, monthToken), Slice(span, dayToken), Slice(span, yearOrTimeToken), now);
        if (modified is null || !long.TryParse(Slice(span, sizeToken), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        {
            return null;
        }

        var name = line[nameStart..];
        string? linkTarget = null;
        var kind = span[0] switch
        {
            'd' => RemoteItemKind.Directory,
            '-' => RemoteItemKind.File,
            'l' => RemoteItemKind.SymbolicLink,
            _ => RemoteItemKind.Other,
        };

        if (kind == RemoteItemKind.SymbolicLink && name.Contains(" -> ", StringComparison.Ordinal))
        {
            var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
            linkTarget = name[(arrow + 4)..];
            name = name[..arrow];
        }

        return new RemoteItem
        {
            Name = name,
            FullPath = RemotePath.Combine(directory, name),
            Kind = kind,
            Size = kind == RemoteItemKind.Directory ? null : size,
            Modified = modified,
            Permissions = ParsePermissions(span.Slice(1, 9)),
            Owner = line[ownerToken.Start..ownerToken.End],
            Group = hasGroup ? line[groupToken.Start..groupToken.End] : null,
            LinkTarget = linkTarget,
            RawListing = line,
        };
    }

    private static ReadOnlySpan<char> Slice(ReadOnlySpan<char> span, (int Start, int End) token) => span[token.Start..token.End];

    private static bool IsKindChar(char c) => c is '-' or 'd' or 'l' or 'b' or 'c' or 'p' or 's';

    private static bool IsPermissionTriplet(ReadOnlySpan<char> chars)
    {
        foreach (var c in chars)
        {
            if (c is not ('r' or 'w' or 'x' or '-' or 's' or 'S' or 't' or 'T'))
            {
                return false;
            }
        }

        return true;
    }

    private static UnixFileMode ParsePermissions(ReadOnlySpan<char> chars)
    {
        var mode = UnixFileMode.None;
        UnixFileMode[] bits =
        [
            UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute,
            UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute,
            UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute,
        ];
        for (var i = 0; i < 9; i++)
        {
            var c = chars[i];
            if (c is 'r' or 'w' or 'x' or 's' or 't')
            {
                mode |= bits[i];
            }
        }

        if (chars[2] is 's' or 'S')
        {
            mode |= UnixFileMode.SetUser;
        }

        if (chars[5] is 's' or 'S')
        {
            mode |= UnixFileMode.SetGroup;
        }

        if (chars[8] is 't' or 'T')
        {
            mode |= UnixFileMode.StickyBit;
        }

        return mode;
    }

    private static bool TryNextToken(ReadOnlySpan<char> span, ref int cursor, out (int Start, int End) token)
    {
        cursor = SkipSpaces(span, cursor);
        if (cursor >= span.Length)
        {
            token = default;
            return false;
        }

        var start = cursor;
        while (cursor < span.Length && span[cursor] != ' ' && span[cursor] != '\t')
        {
            cursor++;
        }

        token = (start, cursor);
        return true;
    }

    private static int SkipSpaces(ReadOnlySpan<char> span, int index)
    {
        while (index < span.Length && (span[index] == ' ' || span[index] == '\t'))
        {
            index++;
        }

        return index;
    }

    private static bool IsNumber(ReadOnlySpan<char> text) => text.Length > 0 && text.IndexOfAnyExceptInRange('0', '9') < 0;

    private static bool IsMonth(ReadOnlySpan<char> text) => MonthIndex(text) >= 0;

    private static int MonthIndex(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < Months.Length; i++)
        {
            if (text.Equals(Months[i], StringComparison.OrdinalIgnoreCase))
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static DateTimeOffset? ParseDate(ReadOnlySpan<char> month, ReadOnlySpan<char> day, ReadOnlySpan<char> yearOrTime, DateTimeOffset now)
    {
        var m = MonthIndex(month);
        if (m < 0 || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d is < 1 or > 31)
        {
            return null;
        }

        try
        {
            var colon = yearOrTime.IndexOf(':');
            if (colon < 0)
            {
                return int.TryParse(yearOrTime, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1 and <= 9999
                    ? new DateTimeOffset(year, m, d, 0, 0, 0, TimeSpan.Zero)
                    : null;
            }

            if (!int.TryParse(yearOrTime[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
                || !int.TryParse(yearOrTime[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
                || hour > 23 || minute > 59)
            {
                return null;
            }

            var candidate = new DateTimeOffset(now.UtcDateTime.Year, m, d, hour, minute, 0, TimeSpan.Zero);
            return candidate > now.AddDays(1) ? candidate.AddYears(-1) : candidate;
        }
        catch (ArgumentOutOfRangeException)
        {
            // 31 February, or 29 February in a non-leap year.
            return null;
        }
    }
}
