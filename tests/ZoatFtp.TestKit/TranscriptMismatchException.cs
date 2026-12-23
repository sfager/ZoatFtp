namespace ZoatFtp.TestKit;

/// <summary>The client did not follow the transcript.</summary>
public sealed class TranscriptMismatchException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TranscriptMismatchException(string message)
        : base(message)
    {
    }
}
