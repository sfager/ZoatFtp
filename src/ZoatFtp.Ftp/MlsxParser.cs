using System.Globalization;

namespace ZoatFtp.Ftp;

/// <summary>Parses <c>MLSD</c> and <c>MLST</c> fact lines into <see cref="RemoteItem"/>.</summary>
/// <remarks>
/// RFC 3659 §7: <c>fact=value;fact=value; name</c>. Fact names are case-insensitive (§7.5.1). <c>modify</c> and
/// <c>create</c> are UTC <c>YYYYMMDDHHMMSS[.sss]</c> (§2.3). The <c>cdir</c> and <c>pdir</c> entries describe the
/// directory itself and its parent, and are reported through <c>isSelfOrParent</c> so the caller can skip them.
/// </remarks>
internal static class MlsxParser
{
    /// <summary>Parses one fact line, or returns null if it has no name or is not in fact format.</summary>
    public static RemoteItem? Parse(string line, string directory, out bool isSelfOrParent)
    {
        isSelfOrParent = false;
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            return null;
        }

        var facts = line[..space];
        var name = line[(space + 1)..];
        if (name.Length == 0 || (facts.Length > 0 && !facts.Contains('=', StringComparison.Ordinal)))
        {
            return null;
        }

        var kind = RemoteItemKind.Other;
        long? size = null;
        DateTimeOffset? modified = null;
        DateTimeOffset? created = null;
        UnixFileMode? mode = null;
        string? owner = null;
        string? group = null;
        string? linkTarget = null;

        foreach (var fact in facts.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = fact.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var key = fact[..equals];
            var value = fact[(equals + 1)..];
            if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Equals("file", StringComparison.OrdinalIgnoreCase))
                {
                    kind = RemoteItemKind.File;
                }
                else if (value.Equals("dir", StringComparison.OrdinalIgnoreCase))
                {
                    kind = RemoteItemKind.Directory;
                }
                else if (value.Equals("cdir", StringComparison.OrdinalIgnoreCase) || value.Equals("pdir", StringComparison.OrdinalIgnoreCase))
                {
                    isSelfOrParent = true;
                    kind = RemoteItemKind.Directory;
                }
                else if (value.StartsWith("OS.unix=slink", StringComparison.OrdinalIgnoreCase) || value.StartsWith("OS.unix=symlink", StringComparison.OrdinalIgnoreCase))
                {
                    kind = RemoteItemKind.SymbolicLink;
                    var colon = value.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0 && colon + 1 < value.Length)
                    {
                        linkTarget = value[(colon + 1)..];
                    }
                }
            }
            else if (key.Equals("size", StringComparison.OrdinalIgnoreCase) || key.Equals("sizd", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && (key.Equals("size", StringComparison.OrdinalIgnoreCase) || size is null))
                {
                    size = parsed;
                }
            }
            else if (key.Equals("modify", StringComparison.OrdinalIgnoreCase))
            {
                modified = FtpClient.ParseModifyTime(value);
            }
            else if (key.Equals("create", StringComparison.OrdinalIgnoreCase))
            {
                created = FtpClient.ParseModifyTime(value);
            }
            else if (key.Equals("unix.mode", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseOctal(value, out var bits))
                {
                    mode = (UnixFileMode)(bits & 0xFFF);
                }
            }
            else if (key.Equals("unix.owner", StringComparison.OrdinalIgnoreCase))
            {
                owner = value;
            }
            else if (key.Equals("unix.group", StringComparison.OrdinalIgnoreCase))
            {
                group = value;
            }
        }

        return new RemoteItem
        {
            Name = name,
            FullPath = RemotePath.Combine(directory, name),
            Kind = kind,
            Size = kind == RemoteItemKind.Directory ? null : size,
            Modified = modified,
            Created = created,
            Permissions = mode,
            Owner = owner,
            Group = group,
            LinkTarget = linkTarget,
            RawListing = line,
        };
    }

    private static bool TryParseOctal(string text, out int value)
    {
        value = 0;
        if (text.Length is 0 or > 6)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '7')
            {
                return false;
            }

            value = (value << 3) | (c - '0');
        }

        return true;
    }
}
