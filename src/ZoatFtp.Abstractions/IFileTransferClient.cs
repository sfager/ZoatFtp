namespace ZoatFtp;

/// <summary>One async API over FTP, FTPS and SFTP.</summary>
public interface IFileTransferClient : IAsyncDisposable
{
    /// <summary>The protocol in use.</summary>
    TransferProtocol Protocol { get; }

    /// <summary>The connection state.</summary>
    ConnectionState State { get; }

    /// <summary>Features supported by the server; filled after <see cref="ConnectAsync"/>.</summary>
    ClientCapabilities Capabilities { get; }

    /// <summary>Connects and authenticates.</summary>
    ValueTask ConnectAsync(CancellationToken ct = default);

    /// <summary>Ends the session (QUIT or SSH disconnect).</summary>
    ValueTask DisconnectAsync(CancellationToken ct = default);

    /// <summary>Lists a directory.</summary>
    IAsyncEnumerable<RemoteItem> ListAsync(string path, CancellationToken ct = default);

    /// <summary>Gets one entry, or null if it does not exist.</summary>
    ValueTask<RemoteItem?> GetItemAsync(string path, CancellationToken ct = default);

    /// <summary>Tests whether a path exists.</summary>
    ValueTask<bool> ExistsAsync(string path, CancellationToken ct = default);

    /// <summary>Opens a remote file for reading from <paramref name="offset"/>.</summary>
    ValueTask<Stream> OpenReadAsync(string path, long offset = 0, CancellationToken ct = default);

    /// <summary>Opens a remote file for writing.</summary>
    ValueTask<Stream> OpenWriteAsync(string path, WriteMode mode = WriteMode.Create, long offset = 0, CancellationToken ct = default);

    /// <summary>Downloads a remote file to a stream.</summary>
    ValueTask<TransferResult> DownloadAsync(string remotePath, Stream destination, TransferOptions? options = null, CancellationToken ct = default);

    /// <summary>Uploads a stream to a remote file.</summary>
    ValueTask<TransferResult> UploadAsync(Stream source, string remotePath, TransferOptions? options = null, CancellationToken ct = default);

    /// <summary>Deletes a file.</summary>
    ValueTask DeleteFileAsync(string path, CancellationToken ct = default);

    /// <summary>Creates a directory, and its parents when asked.</summary>
    ValueTask CreateDirectoryAsync(string path, bool createParents = false, CancellationToken ct = default);

    /// <summary>Deletes a directory, and its contents when <paramref name="recursive"/> is set.</summary>
    ValueTask DeleteDirectoryAsync(string path, bool recursive = false, CancellationToken ct = default);

    /// <summary>Renames or moves an entry.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Parameter names are fixed by the guide's public API.")]
    ValueTask RenameAsync(string from, string to, bool overwrite = false, CancellationToken ct = default);

    /// <summary>Sets the modification time.</summary>
    ValueTask SetModifiedTimeAsync(string path, DateTimeOffset time, CancellationToken ct = default);

    /// <summary>Gets the working directory.</summary>
    ValueTask<string> GetWorkingDirectoryAsync(CancellationToken ct = default);

    /// <summary>Sets the working directory.</summary>
    ValueTask SetWorkingDirectoryAsync(string path, CancellationToken ct = default);
}
