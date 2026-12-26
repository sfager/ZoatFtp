namespace ZoatFtp.Abstractions.Tests;

[TestFixture]
[Category("Unit")]
public class ExceptionTests
{
    [TestCase(450, true)]
    [TestCase(421, true)]
    [TestCase(550, false)]
    [TestCase(530, false)]
    public void FtpCommandException_ReplyCode_IsTransientOnlyFor4xx(int code, bool expected)
    {
        var ex = new FtpCommandException("x", code);

        Assert.That(ex.IsTransient, Is.EqualTo(expected));
    }

    [TestCase(6u, true)]
    [TestCase(7u, true)]
    [TestCase(2u, false)]
    [TestCase(3u, false)]
    public void SftpStatusException_StatusCode_IsTransientOnlyForConnectionStatuses(uint code, bool expected)
    {
        var ex = new SftpStatusException("x", code);

        Assert.That(ex.IsTransient, Is.EqualTo(expected));
    }

    [TestCase(7u, true)]
    [TestCase(10u, true)]
    [TestCase(12u, true)]
    [TestCase(2u, false)]
    [TestCase(9u, false)]
    public void SshDisconnectedException_ReasonCode_IsTransientForServiceAndConnectionReasons(uint code, bool expected)
    {
        var ex = new SshDisconnectedException("x", code);

        Assert.That(ex.IsTransient, Is.EqualTo(expected));
    }

    [TestCase(1, true)]
    [TestCase(3, true)]
    [TestCase(4, true)]
    [TestCase(5, true)]
    [TestCase(6, true)]
    [TestCase(2, false)]
    [TestCase(7, false)]
    [TestCase(8, false)]
    public void ProxyConnectionException_ReplyCode_MatchesTransientSet(int code, bool expected)
    {
        var ex = new ProxyConnectionException("x", "proxy", code);

        Assert.That(ex.IsTransient, Is.EqualTo(expected));
    }

    [Test]
    public void ProxyConnectionException_RejectedCredentials_IsNotTransient()
    {
        var ex = new ProxyConnectionException("x", "proxy", 1, credentialsRejected: true);

        Assert.That(ex.IsTransient, Is.False);
    }

    [Test]
    public void ProxyConnectionException_Created_CarriesProxyHostAndCode()
    {
        var ex = new ProxyConnectionException("x", "proxy.local", 5);

        Assert.Multiple(() =>
        {
            Assert.That(ex.ProxyHost, Is.EqualTo("proxy.local"));
            Assert.That(ex.ReplyCode, Is.EqualTo(5));
        });
    }

    [Test]
    public void RemoteUnavailableException_Flagged_IsTransient()
    {
        Assert.That(new RemoteUnavailableException("x", isTransient: true).IsTransient, Is.True);
    }

    [Test]
    public void RemoteUnavailableException_Default_IsNotTransient()
    {
        Assert.That(new RemoteUnavailableException("x").IsTransient, Is.False);
    }

    [Test]
    public void RemoteNotFoundException_Created_IsRemoteUnavailableAndNotTransient()
    {
        var ex = new RemoteNotFoundException("x");

        Assert.Multiple(() =>
        {
            Assert.That(ex, Is.InstanceOf<RemoteUnavailableException>());
            Assert.That(ex.IsTransient, Is.False);
        });
    }

    [Test]
    public void ConnectionLostException_Created_IsTransient()
    {
        Assert.That(new ConnectionLostException("x").IsTransient, Is.True);
    }

    [Test]
    public void TransferIncompleteException_Created_IsTransientAndCarriesCounts()
    {
        var ex = new TransferIncompleteException("x", 10, 4);

        Assert.Multiple(() =>
        {
            Assert.That(ex.IsTransient, Is.True);
            Assert.That(ex.ExpectedBytes, Is.EqualTo(10));
            Assert.That(ex.ActualBytes, Is.EqualTo(4));
        });
    }

    [TestCaseSource(nameof(NonTransientExceptions))]
    public void NonTransientExceptions_Created_AreNotTransient(FileTransferException ex)
    {
        Assert.That(ex.IsTransient, Is.False);
    }

    private static IEnumerable<TestCaseData> NonTransientExceptions()
    {
        yield return new TestCaseData(new RemoteAccessDeniedException("x")).SetArgDisplayNames(nameof(RemoteAccessDeniedException));
        yield return new TestCaseData(new AuthenticationFailedException("x")).SetArgDisplayNames(nameof(AuthenticationFailedException));
        yield return new TestCaseData(new SecurityNegotiationException("x")).SetArgDisplayNames(nameof(SecurityNegotiationException));
        yield return new TestCaseData(new ProtocolViolationException("x")).SetArgDisplayNames(nameof(ProtocolViolationException));
    }

    [Test]
    public void FileTransferException_Created_CarriesProtocolAndHost()
    {
        var ex = new ConnectionLostException("x", TransferProtocol.Sftp, "host.example");

        Assert.Multiple(() =>
        {
            Assert.That(ex.Protocol, Is.EqualTo(TransferProtocol.Sftp));
            Assert.That(ex.Host, Is.EqualTo("host.example"));
        });
    }

    [Test]
    public void ValidationException_Created_NamesPropertyAsParamName()
    {
        var ex = new ValidationException("Host", "bad");

        Assert.That(ex.ParamName, Is.EqualTo("Host"));
    }
}
