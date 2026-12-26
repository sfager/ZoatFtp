using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace ZoatFtp.Ftp;

public sealed partial class FtpClient
{
    private const int MaxListingLineBytes = 64 * 1024;
    private const int MaxTreeDepth = 128;

    private static readonly UnixListParser UnixParser = new();
    private static readonly DosListParser DosParser = new();

    /// <inheritdoc/>
    /// <remarks>
    /// Uses <c>MLSD</c> when the server advertises <c>MLST</c> (RFC 3659 §7), and <c>LIST</c> otherwise. Entries named <c>.</c>
    /// and <c>..</c> and the <c>cdir</c> and <c>pdir</c> facts are skipped. A <c>LIST</c> line no parser accepts is returned as
    /// <see cref="RemoteItemKind.Other"/> with <see cref="RemoteItem.RawListing"/> set. The enumeration holds the client's gate until it is disposed.
    /// An empty <paramref name="path"/> lists the working directory.
    /// </remarks>
    public async IAsyncEnumerable<RemoteItem> ListAsync(string path, [EnumeratorCancellation] CancellationToken ct = default)
    {
        RequireArgument(path);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        FtpControlConnection? connection = null;
        try
        {
            connection = RequireUsableConnection();
            await foreach (var item in ListCoreAsync(connection, path, ct).ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            if (connection is not null)
            {
                SyncFaultState(connection);
            }

            _gate.Release();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Tries <c>MLST</c> (RFC 3659 §7), then <c>SIZE</c> and <c>MDTM</c>, then a <c>LIST</c> of the parent filtered by name.
    /// Returns null when the item does not exist.
    /// </remarks>
    public ValueTask<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default)
    {
        RequireArgument(path);
        return RunAsync("MLST", (c, token) => GetItemCoreAsync(c, path, token), ct);
    }

    /// <inheritdoc/>
    public async ValueTask<bool> ExistsAsync(string path, CancellationToken ct = default) =>
        await GetItemAsync(path, ct).ConfigureAwait(false) is not null;

    private async IAsyncEnumerable<RemoteItem> ListCoreAsync(FtpControlConnection c, string path, [EnumeratorCancellation] CancellationToken ct)
    {
        var useMlsd = _features.Has("MLST");
        TransferStream stream;
        while (true)
        {
            var verb = useMlsd ? "MLSD" : "LIST";
            var command = path.Length == 0 ? verb : $"{verb} {path}";
            var opened = await TryOpenListingAsync(c, command, useMlsd, ct).ConfigureAwait(false);
            if (opened is not null)
            {
                stream = opened;
                break;
            }

            useMlsd = false; // MLSD answered 500 or 502: fall back to LIST
        }

        await using (stream.ConfigureAwait(false))
        {
            var now = _options.TimeProvider.GetUtcNow();
            IFtpListParser? sticky = null;
            var lines = new ListingLineReader(stream, c.Encoding);
            string? line;
            while ((line = await lines.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                RemoteItem? item;
                if (useMlsd)
                {
                    item = MlsxParser.Parse(line, path, out var skip);
                    if (skip)
                    {
                        continue;
                    }

                    if (item is null)
                    {
                        if (line.Trim().Length > 0)
                        {
                            FtpLog.UnrecognizedListing(_logger, line);
                        }

                        continue;
                    }
                }
                else
                {
                    if (line.Trim().Length == 0 || line.StartsWith("total ", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    item = ParseListLine(line, path, now, ref sticky);
                }

                if (item.Name is "." or "..")
                {
                    continue;
                }

                yield return item;
            }
        }
    }

    /// <summary>Opens the listing, or returns null if MLSD is unimplemented (500 or 502) so the caller can fall back to LIST.</summary>
    private async ValueTask<TransferStream?> TryOpenListingAsync(FtpControlConnection c, string command, bool isMlsd, CancellationToken ct)
    {
        try
        {
            return await OpenTransferCoreAsync(c, command, 0, forRead: true, FtpTransferType.Binary, null, ct).ConfigureAwait(false);
        }
        catch (FtpCommandException ex) when (isMlsd && ex.ReplyCode is 500 or 502)
        {
            return null;
        }
    }

    private RemoteItem ParseListLine(string line, string directory, DateTimeOffset now, ref IFtpListParser? sticky)
    {
        if (sticky is not null && sticky.TryParse(line, directory, now) is { } fast)
        {
            return fast;
        }

        foreach (var parser in EnumerateParsers())
        {
            if (parser.TryParse(line, directory, now) is { } item)
            {
                sticky = parser;
                return item;
            }
        }

        FtpLog.UnrecognizedListing(_logger, line);
        var name = line.Trim();
        return new RemoteItem { Name = name, FullPath = RemotePath.Combine(directory, name), Kind = RemoteItemKind.Other, RawListing = line };
    }

    private IEnumerable<IFtpListParser> EnumerateParsers()
    {
        foreach (var custom in _options.CustomListParsers)
        {
            yield return custom;
        }

        yield return UnixParser;
        yield return DosParser;
    }

    private async ValueTask<RemoteItem?> GetItemCoreAsync(FtpControlConnection c, string path, CancellationToken ct)
    {
        var normalized = path.Length == 0 ? "." : path;
        if (_features.Has("MLST"))
        {
            var reply = await c.ExecuteAsync("MLST " + normalized, ct).ConfigureAwait(false);
            if (reply.Code == 250)
            {
                return ParseMlstReply(reply, path);
            }

            if (reply.Code is 550 or 450)
            {
                return null;
            }

            if (reply.Code is not (500 or 501 or 502))
            {
                throw Failure(reply, "MLST");
            }
        }

        var parent = RemotePath.GetDirectoryName(RemotePath.Normalize(normalized));
        if (parent is null)
        {
            // "/" or the working directory itself: nothing to look up in a parent listing.
            return new RemoteItem { Name = RemotePath.GetFileName(normalized), FullPath = path, Kind = RemoteItemKind.Directory };
        }

        var size = await TrySizeAsync(c, path, required: false, ct).ConfigureAwait(false);
        if (size is { } fileSize)
        {
            DateTimeOffset? modified = null;
            var mdtm = await c.ExecuteAsync("MDTM " + path, ct).ConfigureAwait(false);
            if (mdtm.Code == 213)
            {
                modified = ParseModifyTime(mdtm.Text.Trim());
            }

            return new RemoteItem { Name = RemotePath.GetFileName(normalized), FullPath = path, Kind = RemoteItemKind.File, Size = fileSize, Modified = modified };
        }

        // Read the whole listing rather than stopping at the match, so no ABOR is needed.
        var name = RemotePath.GetFileName(normalized);
        RemoteItem? found = null;
        await foreach (var item in ListCoreAsync(c, parent, ct).ConfigureAwait(false))
        {
            if (found is null && item.Name == name)
            {
                found = item with { FullPath = path };
            }
        }

        return found;
    }

    private RemoteItem? ParseMlstReply(FtpReply reply, string path)
    {
        // 250-Listing x / " facts; name" / 250 End. The fact line is any inner line containing '='.
        for (var i = 1; i < reply.Lines.Count - 1; i++)
        {
            var fact = reply.Lines[i].TrimStart(' ');
            if (fact.Contains('=', StringComparison.Ordinal) && MlsxParser.Parse(fact, string.Empty, out _) is { } item)
            {
                return item with { Name = RemotePath.GetFileName(item.Name), FullPath = path };
            }
        }

        FtpLog.UnrecognizedListing(_logger, reply.FullText);
        return null;
    }

    private async ValueTask DeleteTreeAsync(FtpControlConnection c, string path, int depth, CancellationToken ct)
    {
        if (depth > MaxTreeDepth)
        {
            throw ProtocolViolation(c, $"The directory tree under {path} is deeper than {MaxTreeDepth} levels.");
        }

        // Collect first: a data transfer owns the control channel until it ends.
        var children = new List<RemoteItem>();
        await foreach (var item in ListCoreAsync(c, path, ct).ConfigureAwait(false))
        {
            if (item.Name.IndexOfAny(['/', '\\', '\r', '\n']) >= 0 || item.Name is "." or "..")
            {
                throw ProtocolViolation(c, "The server listed an entry name that is not a plain file name.");
            }

            children.Add(item);
        }

        foreach (var child in children)
        {
            if (child.Kind == RemoteItemKind.Directory)
            {
                await DeleteTreeAsync(c, child.FullPath, depth + 1, ct).ConfigureAwait(false);
            }
            else
            {
                Expect(await c.ExecuteAsync("DELE " + child.FullPath, ct).ConfigureAwait(false), "DELE", 250);
            }
        }

        Expect(await c.ExecuteAsync("RMD " + path, ct).ConfigureAwait(false), "RMD", 250);
    }

    /// <summary>Reads text lines from a data stream, refusing lines longer than <see cref="MaxListingLineBytes"/> (S10).</summary>
    private sealed class ListingLineReader(Stream stream, Encoding encoding)
    {
        private readonly byte[] _buffer = new byte[8192];
        private readonly List<byte> _line = [];
        private int _start;
        private int _end;
        private bool _eof;

        public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            _line.Clear();
            while (true)
            {
                if (_start == _end)
                {
                    if (_eof)
                    {
                        return _line.Count > 0 ? Decode() : null;
                    }

                    _start = 0;
                    _end = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                    if (_end == 0)
                    {
                        _eof = true;
                        continue;
                    }
                }

                var b = _buffer[_start++];
                if (b == (byte)'\n')
                {
                    if (_line.Count > 0 && _line[^1] == (byte)'\r')
                    {
                        _line.RemoveAt(_line.Count - 1);
                    }

                    return Decode();
                }

                if (_line.Count >= MaxListingLineBytes)
                {
                    throw new ProtocolViolationException($"A listing line exceeded {MaxListingLineBytes} bytes.", TransferProtocol.Ftp);
                }

                _line.Add(b);
            }
        }

        private string Decode() => encoding.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_line));
    }
}
