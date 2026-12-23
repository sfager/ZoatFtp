namespace ZoatFtp;

/// <summary>Base class for every library failure. Callers handle FTP and SFTP failures the same way.</summary>
public abstract class FileTransferException : Exception
{
    /// <summary>Creates the exception.</summary>
    protected FileTransferException(string message, TransferProtocol? protocol, string? host, Exception? innerException)
        : base(message, innerException)
    {
        Protocol = protocol;
        Host = host;
    }

    /// <summary>The protocol in use, when known.</summary>
    public TransferProtocol? Protocol { get; }

    /// <summary>The server host name, when known.</summary>
    public string? Host { get; }

    /// <summary>True if retrying the operation may succeed. The library never retries on its own.</summary>
    public abstract bool IsTransient { get; }
}
