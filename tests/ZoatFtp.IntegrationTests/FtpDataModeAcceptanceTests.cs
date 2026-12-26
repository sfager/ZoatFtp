using System.Diagnostics;

namespace ZoatFtp.IntegrationTests;

/// <summary>
/// Phase 2 acceptance: a round trip of <see cref="TestData.TransferBytes"/> (1 GiB by default) matches by SHA-256 in every data mode.
/// The data is generated and hashed on the fly, so nothing large is stored locally.
/// </summary>
/// <remarks>RFC 959 §3.2, RFC 2428.</remarks>
internal static class RoundTrip
{
    public static async Task RunAsync(FtpServerEnvironment env, FtpDataConnectionMode mode)
    {
        await using var client = await TestData.ConnectAsync(env, mode).ConfigureAwait(false);
        var name = $"roundtrip-{Guid.NewGuid():N}.bin";
        var size = TestData.TransferBytes;
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var source = new PatternStream(size, 0x9E3779B97F4A7C15UL);
            var up = await client.UploadAsync(source, name, new TransferOptions { VerifySize = true, BufferSize = 256 * 1024 }).ConfigureAwait(false);
            var expected = source.Hash;

            using var sink = new HashingSink();
            var down = await client.DownloadAsync(name, sink, new TransferOptions { VerifySize = true, BufferSize = 256 * 1024 }).ConfigureAwait(false);

            Assert.Multiple(() =>
            {
                Assert.That(up.BytesTransferred, Is.EqualTo(size), "uploaded bytes");
                Assert.That(down.BytesTransferred, Is.EqualTo(size), "downloaded bytes");
                Assert.That(sink.Count, Is.EqualTo(size));
                Assert.That(sink.Hash, Is.EqualTo(expected), "SHA-256 of the downloaded data");
            });
            TestContext.Out.WriteLine($"{mode}: {size / (1024 * 1024)} MiB each way in {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s");
        }
        finally
        {
            if (client.State == ConnectionState.Connected)
            {
                await client.DeleteFileAsync(name).ConfigureAwait(false);
            }
        }
    }
}

[TestFixture(FtpServerKind.Vsftpd)]
[TestFixture(FtpServerKind.PureFtpd)]
[Category("Integration")]
public class FtpDirectDataModeAcceptanceTests(FtpServerKind kind)
{
    [TestCase(FtpDataConnectionMode.ExtendedPassive)]
    [TestCase(FtpDataConnectionMode.Passive)]
    [TestCase(FtpDataConnectionMode.ExtendedActive)]
    [TestCase(FtpDataConnectionMode.Active)]
    public async Task RoundTrip_EveryDataMode_MatchesBySha256(FtpDataConnectionMode mode) =>
        await RoundTrip.RunAsync(await FtpServerEnvironments.GetAsync(kind, false).ConfigureAwait(false), mode).ConfigureAwait(false);
}

[TestFixture(FtpServerKind.Vsftpd)]
[TestFixture(FtpServerKind.PureFtpd)]
[Category("Integration")]
public class FtpProxiedDataModeAcceptanceTests(FtpServerKind kind)
{
    [TestCase(FtpDataConnectionMode.ExtendedPassive)]
    [TestCase(FtpDataConnectionMode.Passive)]
    public async Task RoundTrip_PassiveThroughSocks5_MatchesBySha256(FtpDataConnectionMode mode) =>
        await RoundTrip.RunAsync(await FtpServerEnvironments.GetAsync(kind, true).ConfigureAwait(false), mode).ConfigureAwait(false);
}
