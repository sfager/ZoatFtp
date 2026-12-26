namespace ZoatFtp;

/// <summary>The remote path is unavailable: FTP 550 or 450, or an SFTP failure on the path.</summary>
public class RemoteUnavailableException : FileTransferException
{
    private readonly bool _isTransient;

    /// <summary>Creates the exception. Pass <paramref name="isTransient"/> true for FTP 450 only.</summary>
    public RemoteUnavailableException(string message, TransferProtocol? protocol = null, string? host = null, bool isTransient = false, Exception? innerException = null)
        : base(message, protocol, host, innerException) => _isTransient = isTransient;

    /// <inheritdoc/>
    public override bool IsTransient => _isTransient;
}

/// <summary>The remote path does not exist: SFTP NO_SUCH_FILE, or FTP when MLST or SIZE confirms absence.</summary>
public sealed class RemoteNotFoundException : RemoteUnavailableException
{
    /// <summary>Creates the exception.</summary>
    public RemoteNotFoundException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, false, innerException)
    {
    }
}

/// <summary>The server denied access: SFTP PERMISSION_DENIED, or FTP 530 or 532 after login.</summary>
public sealed class RemoteAccessDeniedException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public RemoteAccessDeniedException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
    }

    /// <inheritdoc/>
    public override bool IsTransient => false;
}

/// <summary>Login failed: FTP 530 at login, or every SSH authentication method was exhausted.</summary>
public sealed class AuthenticationFailedException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public AuthenticationFailedException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
    }

    /// <inheritdoc/>
    public override bool IsTransient => false;
}

/// <summary>TLS handshake or certificate failure, AUTH TLS refused, host key rejected, or no common SSH algorithm.</summary>
public sealed class SecurityNegotiationException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public SecurityNegotiationException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
    }

    /// <inheritdoc/>
    public override bool IsTransient => false;
}

/// <summary>The connection dropped: socket reset, FTP 421, SSH disconnect, or channel closed.</summary>
public sealed class ConnectionLostException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public ConnectionLostException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
    }

    /// <inheritdoc/>
    public override bool IsTransient => true;
}

/// <summary>A malformed reply or packet, an exceeded size cap, or a MAC failure.</summary>
public sealed class ProtocolViolationException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public ProtocolViolationException(string message, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
    }

    /// <inheritdoc/>
    public override bool IsTransient => false;
}

/// <summary>The byte count differs from the known remote size.</summary>
public sealed class TransferIncompleteException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public TransferIncompleteException(string message, long expectedBytes, long actualBytes, TransferProtocol? protocol = null, string? host = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
        ExpectedBytes = expectedBytes;
        ActualBytes = actualBytes;
    }

    /// <summary>The remote size.</summary>
    public long ExpectedBytes { get; }

    /// <summary>The bytes actually moved.</summary>
    public long ActualBytes { get; }

    /// <inheritdoc/>
    public override bool IsTransient => true;
}

/// <summary>An FTP reply the library has no more specific exception for.</summary>
public sealed class FtpCommandException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public FtpCommandException(string message, int replyCode, string? host = null, TransferProtocol protocol = TransferProtocol.Ftp, Exception? innerException = null)
        : base(message, protocol, host, innerException) => ReplyCode = replyCode;

    /// <summary>The three-digit FTP reply code.</summary>
    public int ReplyCode { get; }

    /// <summary>True for 4xx transient negative completion replies (RFC 959 §4.2).</summary>
    public override bool IsTransient => ReplyCode is >= 400 and < 500;
}

/// <summary>An SFTP status the library has no more specific exception for.</summary>
public sealed class SftpStatusException : FileTransferException
{
    /// <summary>SSH_FX_NO_CONNECTION.</summary>
    public const uint NoConnection = 6;

    /// <summary>SSH_FX_CONNECTION_LOST.</summary>
    public const uint ConnectionLost = 7;

    /// <summary>Creates the exception.</summary>
    public SftpStatusException(string message, uint statusCode, string? host = null, Exception? innerException = null)
        : base(message, TransferProtocol.Sftp, host, innerException) => StatusCode = statusCode;

    /// <summary>The SSH_FX status code.</summary>
    public uint StatusCode { get; }

    /// <inheritdoc/>
    public override bool IsTransient => StatusCode is NoConnection or ConnectionLost;
}

/// <summary>The SSH peer sent SSH_MSG_DISCONNECT.</summary>
public sealed class SshDisconnectedException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public SshDisconnectedException(string message, uint reasonCode, string? host = null, Exception? innerException = null)
        : base(message, TransferProtocol.Sftp, host, innerException) => ReasonCode = reasonCode;

    /// <summary>The disconnect reason code (RFC 4253 §11.1).</summary>
    public uint ReasonCode { get; }

    /// <summary>True for service not available (7), connection lost (10) and too many connections (12).</summary>
    public override bool IsTransient => ReasonCode is 7 or 10 or 12;
}

/// <summary>The SOCKS5 proxy refused or failed the connection. A failed proxy never falls back to a direct connection.</summary>
public sealed class ProxyConnectionException : FileTransferException
{
    /// <summary>Creates the exception.</summary>
    public ProxyConnectionException(string message, string proxyHost, int replyCode, bool credentialsRejected = false, string? host = null, TransferProtocol? protocol = null, Exception? innerException = null)
        : base(message, protocol, host, innerException)
    {
        ProxyHost = proxyHost;
        ReplyCode = replyCode;
        CredentialsRejected = credentialsRejected;
    }

    /// <summary>The proxy host name.</summary>
    public string ProxyHost { get; }

    /// <summary>The RFC 1928 §6 reply code.</summary>
    public int ReplyCode { get; }

    /// <summary>True if the RFC 1929 username and password were rejected.</summary>
    public bool CredentialsRejected { get; }

    /// <summary>True for reply codes 1, 3, 4, 5 and 6, unless the credentials were rejected.</summary>
    public override bool IsTransient => !CredentialsRejected && ReplyCode is 1 or 3 or 4 or 5 or 6;
}

/// <summary>An options object failed validation; <see cref="ArgumentException.ParamName"/> names the property.</summary>
public sealed class ValidationException : ArgumentException
{
    /// <summary>Creates the exception.</summary>
    public ValidationException(string propertyName, string message)
        : base(message, propertyName)
    {
    }
}
