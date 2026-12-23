using System.Globalization;
using System.Net;

namespace ZoatFtp.Ftp;

/// <summary>Parses the <c>227</c> and <c>229</c> replies that announce a passive data port.</summary>
/// <remarks>RFC 959 §4.1.2 (PASV, 227), RFC 2428 §3 (EPSV, 229).</remarks>
internal static class FtpDataAddress
{
    /// <summary>Parses <c>Entering Passive Mode (h1,h2,h3,h4,p1,p2)</c>. The parentheses are optional, because some servers omit them.</summary>
    public static bool TryParsePasv(string text, out IPAddress address, out int port)
    {
        address = IPAddress.None;
        port = 0;
        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.IndexOf(')', open < 0 ? 0 : open);
        var numbers = open >= 0 && close > open ? text[(open + 1)..close] : ExtractNumberRun(text);
        if (numbers is null)
        {
            return false;
        }

        var parts = numbers.Split(',');
        if (parts.Length != 6)
        {
            return false;
        }

        Span<byte> octets = stackalloc byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out octets[i]))
            {
                return false;
            }
        }

        port = (octets[4] << 8) | octets[5];
        if (port == 0)
        {
            return false;
        }

        address = new IPAddress(octets[..4]);
        return true;
    }

    /// <summary>Parses <c>Entering Extended Passive Mode (|||port|)</c>. The delimiter may be any printable character other than a digit.</summary>
    public static bool TryParseEpsv(string text, out int port)
    {
        port = 0;
        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.LastIndexOf(')');
        if (open < 0 || close < open + 6)
        {
            return false;
        }

        var inner = text[(open + 1)..close];
        var delimiter = inner[0];
        if (char.IsAsciiDigit(delimiter) || delimiter is < '!' or > '~')
        {
            return false;
        }

        var fields = inner.Split(delimiter);
        // |||6446| splits into: "", "", "", "6446", "".
        return fields.Length == 5
            && fields[0].Length == 0 && fields[1].Length == 0 && fields[2].Length == 0 && fields[4].Length == 0
            && int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port is >= 1 and <= 65535;
    }

    private static string? ExtractNumberRun(string text)
    {
        // Find the first digit that starts "n,n,n,n,n,n".
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]) || (i > 0 && (char.IsAsciiDigit(text[i - 1]) || text[i - 1] == ',')))
            {
                continue;
            }

            var end = i;
            while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == ','))
            {
                end++;
            }

            var candidate = text[i..end];
            if (candidate.Count(c => c == ',') == 5)
            {
                return candidate;
            }
        }

        return null;
    }
}
