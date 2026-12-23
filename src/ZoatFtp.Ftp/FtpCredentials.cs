namespace ZoatFtp.Ftp;

/// <summary>A user name and password for FTP login. The password is never logged or included in exception messages.</summary>
/// <remarks>RFC 959 §4.1.1 (USER, PASS). Security requirement S12: the password may come from a provider so callers can fetch it on demand.</remarks>
public sealed class FtpCredentials
{
    private readonly string? _password;
    private readonly Func<ValueTask<string>>? _passwordProvider;

    /// <summary>Creates credentials with a fixed password.</summary>
    public FtpCredentials(string userName, string password)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        UserName = userName;
        _password = password;
    }

    /// <summary>Creates credentials whose password is fetched, for example from a key vault, each time it is needed.</summary>
    public FtpCredentials(string userName, Func<ValueTask<string>> passwordProvider)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(passwordProvider);
        UserName = userName;
        _passwordProvider = passwordProvider;
    }

    /// <summary>The conventional anonymous login: user "anonymous" with an e-mail style password.</summary>
    public static FtpCredentials Anonymous { get; } = new("anonymous", "anonymous@");

    /// <summary>The user name.</summary>
    public string UserName { get; }

    internal ValueTask<string> GetPasswordAsync() => _passwordProvider is not null ? _passwordProvider() : new ValueTask<string>(_password!);

    /// <summary>Shows the user name only.</summary>
    public override string ToString() => $"{UserName} (password hidden)";
}
