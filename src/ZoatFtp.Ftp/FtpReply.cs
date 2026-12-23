namespace ZoatFtp.Ftp;

/// <summary>The first digit of an FTP reply code (RFC 959 §4.2).</summary>
internal enum FtpReplyClass
{
    /// <summary>1yz: the command started; another reply follows.</summary>
    PositivePreliminary = 1,

    /// <summary>2yz: the command completed.</summary>
    PositiveCompletion = 2,

    /// <summary>3yz: the command was accepted; more information is needed.</summary>
    PositiveIntermediate = 3,

    /// <summary>4yz: temporary failure; the command may be retried.</summary>
    TransientNegative = 4,

    /// <summary>5yz: permanent failure.</summary>
    PermanentNegative = 5,
}

/// <summary>A complete reply from the server.</summary>
/// <remarks>RFC 959 §4.2. <see cref="Lines"/> holds the text of each line; the code and the '-' or ' ' after it are removed from the first and last line.</remarks>
/// <param name="Code">The three-digit code, 100 to 599.</param>
/// <param name="Lines">One entry per line, at least one.</param>
internal sealed record FtpReply(int Code, IReadOnlyList<string> Lines)
{
    /// <summary>The class of the code.</summary>
    public FtpReplyClass Class => (FtpReplyClass)(Code / 100);

    /// <summary>True for a reply that spanned several lines.</summary>
    public bool IsMultiLine => Lines.Count > 1;

    /// <summary>The first line of text.</summary>
    public string Text => Lines[0];

    /// <summary>True for any 4yz or 5yz reply.</summary>
    public bool IsError => Class is FtpReplyClass.TransientNegative or FtpReplyClass.PermanentNegative;

    /// <summary>All lines joined with a line feed.</summary>
    public string FullText => string.Join('\n', Lines);
}
