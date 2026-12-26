namespace ZoatFtp.IntegrationTests;

/// <summary>Phase 2 acceptance: a download resumed after the connection was killed matches the original.</summary>
/// <remarks>RFC 959 §4.1.3 REST, RFC 3659 §5.</remarks>
[TestFixture(FtpServerKind.Vsftpd, false)]
[TestFixture(FtpServerKind.Vsftpd, true)]
[TestFixture(FtpServerKind.PureFtpd, false)]
[TestFixture(FtpServerKind.PureFtpd, true)]
[Category("Integration")]
public class FtpResumeAcceptanceTests(FtpServerKind kind, bool viaProxy)
{
    private const long FileSize = 64L * 1024 * 1024;
    private const int CutAfter = 20 * 1024 * 1024;

    [Test]
    public async Task OpenReadAsync_ResumedAfterTheConnectionWasKilled_MatchesTheOriginal()
    {
        var env = await FtpServerEnvironments.GetAsync(kind, viaProxy).ConfigureAwait(false);
        var name = $"resume-{Guid.NewGuid():N}.bin";
        byte[] expected;
        await using (var uploader = await TestData.ConnectAsync(env).ConfigureAwait(false))
        {
            using var source = new PatternStream(FileSize, 42);
            await uploader.UploadAsync(source, name).ConfigureAwait(false);
            expected = source.Hash;
        }

        using var sink = new HashingSink();
        var killed = await TestData.ConnectAsync(env).ConfigureAwait(false);
        Assert.That(killed.Capabilities.HasFlag(ClientCapabilities.Resume), Is.True, "The server must advertise REST STREAM.");
        var stream = await killed.OpenReadAsync(name).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        while (sink.Count < CutAfter)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            await sink.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
        }

        // Kill the connection without ABOR or QUIT: a synchronous dispose abandons the transfer, then the client is disposed.
        stream.Dispose();
        await killed.DisposeAsync().ConfigureAwait(false);

        await using var resumed = await TestData.ConnectAsync(env).ConfigureAwait(false);
        var tail = await resumed.OpenReadAsync(name, offset: sink.Count).ConfigureAwait(false);
        await using (tail.ConfigureAwait(false))
        {
            int read;
            while ((read = await tail.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await sink.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
            }
        }

        await resumed.DeleteFileAsync(name).ConfigureAwait(false);
        Assert.Multiple(() =>
        {
            Assert.That(sink.Count, Is.EqualTo(FileSize));
            Assert.That(sink.Hash, Is.EqualTo(expected));
        });
    }
}
