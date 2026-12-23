using System.Collections.Concurrent;
using System.Net;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;

namespace ZoatFtp.IntegrationTests;

/// <summary>
/// One FTP server container, plus a Dante SOCKS5 proxy on the same Docker network when <c>viaProxy</c> is set.
/// The server home directory holds <c>seed.bin</c>: 1234 bytes, modified 2020-01-02 03:04:05 UTC.
/// </summary>
/// <remarks>
/// Direct runs publish the server's passive port range on the same host ports, because an <c>EPSV</c> reply carries only a port.
/// Runs through the proxy stay inside the Docker network, so the client dials the server by its network alias.
/// Active mode needs the server to reach this machine, so the environment finds the address <c>host.docker.internal</c> has inside the container.
/// </remarks>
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

    private FtpServerEnvironment(INetwork network, IContainer server, IContainer? proxy, IPAddress hostAddressFromServer)
    {
        _network = network;
        _server = server;
        _proxy = proxy;
        HostAddressFromServer = hostAddressFromServer;
    }

    /// <summary>Host the client dials for the FTP server (directly or as the SOCKS5 target).</summary>
    public string FtpHost => _proxy is null ? _server.Hostname : FtpAlias;

    public int FtpPort => _proxy is null ? _server.GetMappedPublicPort(21) : 21;

    /// <summary>The SOCKS5 proxy as seen from the test process, or null for direct connections.</summary>
    public Socks5ProxyOptions? Proxy => _proxy is null ? null : new Socks5ProxyOptions(_proxy.Hostname, _proxy.GetMappedPublicPort(1080));

    /// <summary>The address of this machine as the server container sees it, for active-mode <c>PORT</c> and <c>EPRT</c>.</summary>
    public IPAddress HostAddressFromServer { get; }

    /// <summary>The server container's own address; on Linux, active-mode data connections arrive from it.</summary>
    public IPAddress ServerAddress => IPAddress.Parse(_server.IpAddress);

    public static async Task<FtpServerEnvironment> StartAsync(FtpServerKind kind, bool viaProxy, CancellationToken ct)
    {
        var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct).ConfigureAwait(false);

        var passiveStart = kind == FtpServerKind.Vsftpd ? 31000 : 31100;
        var builder = new ContainerBuilder(await BuildImageAsync(kind.ToString().ToLowerInvariant(), ct).ConfigureAwait(false))
            .WithNetwork(network)
            .WithNetworkAliases(FtpAlias)
            .WithExtraHost("host.docker.internal", "host-gateway")
            .WithPortBinding(21, true)
            .WithCreateParameterModifier(parameters =>
            {
                // Run the server under a minimal init (docker --init) instead of as PID 1.
                parameters.HostConfig!.Init = true;
                if (kind == FtpServerKind.PureFtpd)
                {
                    // Pure-FTPd keeps these capabilities after dropping root and exits with
                    // "Unable to switch capabilities" if Docker's default set lacks them.
                    parameters.HostConfig!.CapAdd = ["SYS_NICE", "DAC_READ_SEARCH", "SYS_RESOURCE"];
                }
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(21));
        if (!viaProxy)
        {
            for (var port = passiveStart; port < passiveStart + 10; port++)
            {
                builder = builder.WithPortBinding(port, port);
            }
        }

        var server = builder.Build();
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

        // Docker Desktop resolves host.docker.internal to an IPv6 address first; PORT needs IPv4, so ask for IPv4 explicitly.
        var hosts = await server.ExecAsync(["getent", "ahostsv4", "host.docker.internal"], ct).ConfigureAwait(false);
        var hostAddress = IPAddress.Parse(hosts.Stdout.Split(' ', '\n', StringSplitOptions.RemoveEmptyEntries)[0]);
        return new FtpServerEnvironment(network, server, proxy, hostAddress);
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

    /// <summary>Server and proxy container logs, for test output when something fails.</summary>
    public async Task<string> GetLogsAsync()
    {
        var text = new System.Text.StringBuilder();
        foreach (var (name, container) in new[] { ("ftp server", _server), ("socks5 proxy", _proxy) })
        {
            if (container is null)
            {
                continue;
            }

            text.AppendLine(string.Concat("--- ", name, " container ", container.Id[..12], ", state ", container.State.ToString(), " ---"));
            try
            {
                var (stdout, stderr) = await container.GetLogsAsync().ConfigureAwait(false);
                text.AppendLine(stdout).AppendLine(stderr);
            }
            catch (Exception ex)
            {
                text.AppendLine("(could not read the logs: " + ex.Message + ")");
            }

            try
            {
                // 137 is SIGKILL (for example out of memory), 139 SIGSEGV, 159 SIGSYS (seccomp).
                // GetExitCodeAsync waits for a running container to stop, so give it a few seconds and treat a timeout as "still running".
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var exit = container.GetExitCodeAsync(timeout.Token);
                text.AppendLine(await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) == exit && exit.IsCompletedSuccessfully
                    ? "exit code: " + exit.Result
                    : "exit code: none within 5 s (the container is still running)");
            }
            catch (Exception ex)
            {
                text.AppendLine("(no exit code: " + ex.Message + ")");
            }

            try
            {
                var inside = await container.ExecAsync(["sh", "-c", "ps; netstat -ltn 2>&1 | head -20; echo --- vsftpd.log; tail -n 150 /var/log/vsftpd/none 2>&1"]).ConfigureAwait(false);
                text.AppendLine("--- processes and listening sockets (exec exit code " + inside.ExitCode + ") ---").AppendLine(inside.Stdout).AppendLine(inside.Stderr);
            }
            catch (Exception ex)
            {
                text.AppendLine("(the container cannot run commands, so it is not running: " + ex.Message + ")");
            }
        }

        return text.ToString();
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

/// <summary>Starts each environment once and shares it between fixtures; <see cref="IntegrationAssemblySetup"/> disposes them all.</summary>
internal static class FtpServerEnvironments
{
    private static readonly ConcurrentDictionary<(FtpServerKind, bool), Lazy<Task<FtpServerEnvironment>>> Cache = new();

    public static Task<FtpServerEnvironment> GetAsync(FtpServerKind kind, bool viaProxy) =>
        Cache.GetOrAdd(
            (kind, viaProxy),
            key => new Lazy<Task<FtpServerEnvironment>>(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                return await FtpServerEnvironment.StartAsync(key.Item1, key.Item2, cts.Token).ConfigureAwait(false);
            })).Value;

    public static async Task DisposeAllAsync()
    {
        var index = 0;
        foreach (var entry in Cache.Values)
        {
            if (entry.IsValueCreated && entry.Value.IsCompletedSuccessfully)
            {
                if (Environment.GetEnvironmentVariable("ZOATFTP_LOG_DIR") is { Length: > 0 } logDirectory)
                {
                    // The test logger does not show output from assembly teardown, so the logs go to files that CI prints and uploads.
                    Directory.CreateDirectory(logDirectory);
                    var logs = await entry.Value.Result.GetLogsAsync().ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(logDirectory, $"containers-{++index}.log"), logs).ConfigureAwait(false);
                }

                await entry.Value.Result.DisposeAsync().ConfigureAwait(false);
            }
        }

        Cache.Clear();
    }
}

[SetUpFixture]
public class IntegrationAssemblySetup
{
    [OneTimeTearDown]
    public async Task StopEnvironments() => await FtpServerEnvironments.DisposeAllAsync().ConfigureAwait(false);
}
