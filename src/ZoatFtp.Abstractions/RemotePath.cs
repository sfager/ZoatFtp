namespace ZoatFtp;

/// <summary>
/// Pure string helpers for remote paths, which always use '/' as the separator.
/// The library never routes remote paths through <see cref="System.IO.Path"/>, which depends on the OS.
/// </summary>
public static class RemotePath
{
    private const char Separator = '/';

    /// <summary>True if the path starts with '/'.</summary>
    public static bool IsRooted(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Length > 0 && path[0] == Separator;
    }

    /// <summary>
    /// Joins segments with a single '/'. A rooted segment discards everything before it; empty segments are skipped.
    /// The result is not normalized.
    /// </summary>
    public static string Combine(string path1, string path2) => Combine([path1, path2]);

    /// <inheritdoc cref="Combine(string, string)"/>
    public static string Combine(params ReadOnlySpan<string> paths)
    {
        var result = string.Empty;
        foreach (var segment in paths)
        {
            ArgumentNullException.ThrowIfNull(segment);
            if (segment.Length == 0)
            {
                continue;
            }

            if (result.Length == 0 || segment[0] == Separator)
            {
                result = segment;
            }
            else if (result[^1] == Separator)
            {
                result += segment;
            }
            else
            {
                result = result + Separator + segment;
            }
        }

        return result;
    }

    /// <summary>
    /// Everything before the last '/', like <see cref="System.IO.Path.GetDirectoryName(string?)"/>:
    /// "/a/b" gives "/a", "/a" gives "/", "a" gives "", and "/" or "" give null.
    /// </summary>
    public static string? GetDirectoryName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0 || path == "/")
        {
            return null;
        }

        var index = path.LastIndexOf(Separator);
        return index switch
        {
            < 0 => string.Empty,
            0 => "/",
            _ => path[..index],
        };
    }

    /// <summary>Everything after the last '/'. A path ending in '/' gives an empty string.</summary>
    public static string GetFileName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path[(path.LastIndexOf(Separator) + 1)..];
    }

    /// <summary>
    /// Collapses repeated '/', drops '.' segments, resolves '..' and removes a trailing '/'.
    /// '..' above the root of a rooted path is dropped; leading '..' in a relative path is kept.
    /// A relative path that reduces to nothing, and the empty string, give ".".
    /// </summary>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var rooted = IsRooted(path);
        var stack = new List<string>();
        foreach (var segment in path.Split(Separator, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (segment)
            {
                case ".":
                    break;
                case "..":
                    if (stack.Count > 0 && stack[^1] != "..")
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                    else if (!rooted)
                    {
                        stack.Add(segment);
                    }

                    break;
                default:
                    stack.Add(segment);
                    break;
            }
        }

        var joined = string.Join(Separator, stack);
        if (rooted)
        {
            return Separator + joined;
        }

        return joined.Length == 0 ? "." : joined;
    }
}
