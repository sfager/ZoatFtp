using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;

namespace ZoatFtp.IntegrationTests;

/// <summary>
/// One FTP server container, plus a Dante SOCKS5 proxy on the same Docker network when <c>viaProxy</c> is set.
/// The server home directory holds <c>seed.bin</c>: 1234 bytes, modified 2020-01-02 03:04:05 UTC.
/// </summary>
internal sealed class FtpServerEnvironment : IAsyncDisposable
{
    public const string UserName = "ftpuser";
    public const string Password = "ftp-pass-1";
    public const string SeedFile = "seed.bin";
    public const long SeedSize = 1234;
    public static readonly DateTimeOffset SeedModified = new(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private const string FtpAlias = "ftp-server";

    private readonly INetwork _network;
    private readonly IContainer _server;
    private readonly IContainer? _proxy;

    private FtpServerEnvironment(INetwork network, IContainer server, IContainer? proxy)
    {
        _network = network;
        _server = server;
        _proxy = proxy;
    }

    /// <summary>Host and port the client dials for the FTP server (directly or as the SOCKS5 target).</summary>
    public string FtpHost => _proxy is null ? _server.Hostname : FtpAlias;

    public int FtpPort => _proxy is null ? _server.GetMappedPublicPort(21) : 21;

    /// <summary>The SOCKS5 proxy as seen from the test process, or null for direct connections.</summary>
    public Socks5ProxyOptions? Proxy => _proxy is null ? null : new Socks5ProxyOptions(_proxy.Hostname, _proxy.GetMappedPublicPort(1080));

    public static async Task<FtpServerEnvironment> StartAsync(FtpServerKind kind, bool viaProxy, CancellationToken ct)
    {
        var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct).ConfigureAwait(false);

        var server = new ContainerBuilder(await BuildImageAsync(kind.ToString().ToLowerInvariant(), ct).ConfigureAwait(false))
            .WithNetwork(network)
            .WithNetworkAliases(FtpAlias)
            .WithPortBinding(21, true)
            .WithCreateParameterModifier(parameters =>
            {
                if (kind == FtpServerKind.PureFtpd)
                {
                    // Pure-FTPd keeps these capabilities after dropping root and exits with
                    // "Unable to switch capabilities" if Docker's default set lacks them.
                    parameters.HostConfig!.CapAdd = ["SYS_NICE", "DAC_READ_SEARCH", "SYS_RESOURCE"];
                }
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(21))
            .Build();
        await server.StartAsync(ct).ConfigureAwait(false);

        IContainer? proxy = null;
        if (viaProxy)
        {
            proxy = new ContainerBuilder(await BuildImageAsync("dante", ct).ConfigureAwait(false))
                .WithNetwork(network)
                .WithPortBinding(1080, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1080))
                .Build();
            await proxy.StartAsync(ct).ConfigureAwait(false);
        }

        return new FtpServerEnvironment(network, server, proxy);
    }

    private static async Task<IImage> BuildImageAsync(string directory, CancellationToken ct)
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(AppContext.BaseDirectory, "Docker", directory))
            .WithDockerfile("Dockerfile")
            .WithDeleteIfExists(false)
            .Build();
        await image.CreateAsync(ct).ConfigureAwait(false);
        return image;
    }

    public async ValueTask DisposeAsync()
    {
        if (_proxy is not null)
        {
            await _proxy.DisposeAsync().ConfigureAwait(false);
        }

        await _server.DisposeAsync().ConfigureAwait(false);
        await _network.DisposeAsync().ConfigureAwait(false);
    }
}
