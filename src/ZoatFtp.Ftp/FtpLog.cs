using Microsoft.Extensions.Logging;

namespace ZoatFtp.Ftp;

/// <summary>Source-generated log messages. FTP event IDs are 1000 to 1999. Secrets are never passed to these methods.</summary>
internal static partial class FtpLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Warning, Message = "Plain FTP to {Host} sends the user name and password in clear text. Use FTPS, or set SuppressPlaintextWarning.")]
    public static partial void PlaintextWarning(ILogger logger, string host);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "SOCKS5 proxy {ProxyHost} is not on a loopback address and receives the proxy user name and password in clear text (RFC 1929).")]
    public static partial void ProxyCredentialsWarning(ILogger logger, string proxyHost);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug, Message = "Connecting to {Host}:{Port}")]
    public static partial void Connecting(ILogger logger, string host, int port);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Connected to {Host}")]
    public static partial void Connected(ILogger logger, string host);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Trace, Message = "> {Command}")]
    public static partial void Command(ILogger logger, string command);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Trace, Message = "< {Line}")]
    public static partial void ReplyLine(ILogger logger, string line);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Information, Message = "{Host} does not implement HOST (reply {Code}); continuing without it (RFC 7151 §3.3)")]
    public static partial void HostNotSupported(ILogger logger, string host, int code);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Debug, Message = "Keep-alive NOOP failed: {Reason}")]
    public static partial void KeepAliveFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Debug, Message = "Disconnected from {Host}")]
    public static partial void Disconnected(ILogger logger, string host);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Debug, Message = "Server did not accept {Command} (reply {Code}); continuing")]
    public static partial void OptionalCommandRejected(ILogger logger, string command, int code);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Warning, Message = "Connection to {Host} is faulted: {Reason}")]
    public static partial void Faulted(ILogger logger, string host, string reason);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Warning, Message = "Refused an active-mode data connection from {Peer}, which is not the control server (RFC 2577 §4)")]
    public static partial void DataPeerRejected(ILogger logger, string peer);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Debug, Message = "Unrecognized listing line: {Line}")]
    public static partial void UnrecognizedListing(ILogger logger, string line);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Warning, Message = "Active-mode data connections from {Peer} are allowed by ActiveAllowedPeers although it is not the control server")]
    public static partial void ActivePeerAllowed(ILogger logger, string peer);
}
