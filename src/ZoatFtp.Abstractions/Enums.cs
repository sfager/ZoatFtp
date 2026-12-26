namespace ZoatFtp;

/// <summary>The wire protocol a client speaks.</summary>
public enum TransferProtocol
{
    /// <summary>Plain FTP (RFC 959).</summary>
    Ftp,

    /// <summary>FTP over TLS, explicit or implicit (RFC 4217).</summary>
    Ftps,

    /// <summary>SSH File Transfer Protocol.</summary>
    Sftp,
}

/// <summary>Lifecycle state of a client.</summary>
public enum ConnectionState
{
    /// <summary>Not connected.</summary>
    Disconnected,

    /// <summary>A connect is in progress.</summary>
    Connecting,

    /// <summary>Connected and authenticated.</summary>
    Connected,

    /// <summary>The connection was lost or violated the protocol. Call ConnectAsync again to recover.</summary>
    Faulted,
}

/// <summary>The kind of a remote directory entry.</summary>
public enum RemoteItemKind
{
    /// <summary>A regular file.</summary>
    File,

    /// <summary>A directory.</summary>
    Directory,

    /// <summary>A symbolic link.</summary>
    SymbolicLink,

    /// <summary>Anything else, or a kind the server did not report.</summary>
    Other,
}

/// <summary>How an upload treats an existing remote file.</summary>
public enum WriteMode
{
    /// <summary>Fail if the file exists.</summary>
    Create,

    /// <summary>Replace the file.</summary>
    Overwrite,

    /// <summary>Append to the file.</summary>
    Append,

    /// <summary>Read the remote size and continue from it.</summary>
    Resume,
}

/// <summary>Checksum algorithms a server may compute for verification.</summary>
public enum ChecksumAlgorithm
{
    /// <summary>CRC-32.</summary>
    Crc32,

    /// <summary>MD5.</summary>
    Md5,

    /// <summary>SHA-1.</summary>
    Sha1,

    /// <summary>SHA-256.</summary>
    Sha256,

    /// <summary>SHA-512.</summary>
    Sha512,
}

/// <summary>Features a connected client supports. Check before relying on one.</summary>
[Flags]
public enum ClientCapabilities
{
    /// <summary>No optional features.</summary>
    None = 0,

    /// <summary>Transfers can resume from an offset.</summary>
    Resume = 1 << 0,

    /// <summary>The server offers machine-readable listings (MLSD/MLST).</summary>
    MachineListing = 1 << 1,

    /// <summary>The modification time can be set.</summary>
    SetModifiedTime = 1 << 2,

    /// <summary>Rename can replace an existing target atomically.</summary>
    AtomicRename = 1 << 3,

    /// <summary>The server can compute checksums.</summary>
    Checksum = 1 << 4,

    /// <summary>Paths are exchanged as UTF-8.</summary>
    Utf8Paths = 1 << 5,

    /// <summary>Several operations can be in flight at once.</summary>
    ConcurrentOperations = 1 << 6,
}

/// <summary>How SOCKS5 target host names are resolved.</summary>
public enum ProxyDnsMode
{
    /// <summary>The proxy resolves the name; no DNS query leaves the client.</summary>
    Remote,

    /// <summary>The client resolves the name once per session and sends the IP address.</summary>
    Local,
}
