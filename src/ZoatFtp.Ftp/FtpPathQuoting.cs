using System.Text;

namespace ZoatFtp.Ftp;

/// <summary>Extracts the path from a <c>257</c> reply.</summary>
/// <remarks>RFC 959 Appendix II: the path is in double quotes, and a double quote inside it is doubled.</remarks>
internal static class FtpPathQuoting
{
    /// <summary>Reads the quoted path at the start of the reply text, for example <c>"/a/b" is the current directory</c>.</summary>
    /// <exception cref="ProtocolViolationException">The text does not start with a well-formed quoted path.</exception>
    public static string ParseQuotedPath(string replyText)
    {
        ArgumentNullException.ThrowIfNull(replyText);
        if (replyText.Length == 0 || replyText[0] != '"')
        {
            throw new ProtocolViolationException("A 257 reply did not start with a quoted path.", TransferProtocol.Ftp);
        }

        var path = new StringBuilder();
        for (var i = 1; i < replyText.Length; i++)
        {
            if (replyText[i] != '"')
            {
                path.Append(replyText[i]);
            }
            else if (i + 1 < replyText.Length && replyText[i + 1] == '"')
            {
                path.Append('"');
                i++;
            }
            else
            {
                return path.ToString();
            }
        }

        throw new ProtocolViolationException("A 257 reply had an unterminated quoted path.", TransferProtocol.Ftp);
    }
}
