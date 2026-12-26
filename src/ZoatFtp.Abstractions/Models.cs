namespace ZoatFtp;

/// <summary>A file, directory or link on the server. Null members were not reported by the server; they are never guessed.</summary>
public sealed record RemoteItem
{
    /// <summary>The entry name without its directory.</summary>
    public required string Name { get; init; }

    /// <summary>The full remote path.</summary>
    public required string FullPath { get; init; }

    /// <summary>The entry kind.</summary>
    public RemoteItemKind Kind { get; init; } = RemoteItemKind.Other;

    /// <summary>Size in bytes.</summary>
    public long? Size { get; init; }

    /// <summary>Last modification time.</summary>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>Creation time.</summary>
    public DateTimeOffset? Created { get; init; }

    /// <summary>Unix permission bits.</summary>
    public UnixFileMode? Permissions { get; init; }

    /// <summary>Owner name or id.</summary>
    public string? Owner { get; init; }

    /// <summary>Group name or id.</summary>
    public string? Group { get; init; }

    /// <summary>Target of a symbolic link.</summary>
    public string? LinkTarget { get; init; }

    /// <summary>The unparsed listing line, when the entry came from a text listing.</summary>
    public string? RawListing { get; init; }
}

/// <summary>A progress report for a running transfer.</summary>
/// <param name="BytesTransferred">Bytes moved so far.</param>
/// <param name="TotalBytes">Total size when known.</param>
public readonly record struct TransferProgress(long BytesTransferred, long? TotalBytes);

/// <summary>Per-transfer settings.</summary>
public sealed record TransferOptions
{
    /// <summary>Default buffer size, 128 KiB.</summary>
    public const int DefaultBufferSize = 128 * 1024;

    /// <summary>Receives progress reports.</summary>
    public IProgress<TransferProgress>? Progress { get; init; }

    /// <summary>Copy buffer size in bytes. Must be positive.</summary>
    public int BufferSize { get; init; } = DefaultBufferSize;

    /// <summary>Compare the transferred byte count with the remote size.</summary>
    public bool VerifySize { get; init; }

    /// <summary>Verify with a server-side checksum. Used only when the server offers one.</summary>
    public ChecksumAlgorithm? Verify { get; init; }
}

/// <summary>The outcome of a completed transfer.</summary>
/// <param name="BytesTransferred">Bytes moved.</param>
/// <param name="Elapsed">Wall-clock duration.</param>
/// <param name="Resumed">True if the transfer continued from a non-zero offset.</param>
/// <param name="Verified">True if size or checksum verification ran and passed.</param>
public sealed record TransferResult(long BytesTransferred, TimeSpan Elapsed, bool Resumed, bool Verified);
