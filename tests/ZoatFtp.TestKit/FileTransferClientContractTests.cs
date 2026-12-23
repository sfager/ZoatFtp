using System.Security.Cryptography;
using NUnit.Framework;
using System.Text;

namespace ZoatFtp.TestKit;

/// <summary>
/// Behavior every <see cref="IFileTransferClient"/> must satisfy, whatever the protocol. A subclass supplies a connected
/// client; each test works in its own fresh remote directory and removes it afterwards.
/// </summary>
/// <remarks>
/// Run against <c>FtpClient</c> in Phase 2, and against the SFTP clients with no test changed in Phases 4 and 6.
/// Tests for optional features check <see cref="IFileTransferClient.Capabilities"/> first and skip when the feature is absent.
/// </remarks>
public abstract class FileTransferClientContractTests
{
    private IFileTransferClient _client = null!;
    private string _root = null!;

    /// <summary>The client under test. It is connected and idle before each test.</summary>
    protected IFileTransferClient Client => _client;

    /// <summary>The remote directory the current test owns.</summary>
    protected string Root => _root;

    /// <summary>Creates and connects a new client. The fixture disposes it after the test.</summary>
    protected abstract ValueTask<IFileTransferClient> CreateClientAsync();

    [SetUp]
    public async Task ConnectAndCreateWorkDirectory()
    {
        _client = await CreateClientAsync().ConfigureAwait(false);
        _root = "contract-" + Guid.NewGuid().ToString("N");
        await _client.CreateDirectoryAsync(_root).ConfigureAwait(false);
    }

    [TearDown]
    public async Task RemoveWorkDirectoryAndDisconnect()
    {
        if (_client is null)
        {
            return;
        }

        try
        {
            if (_client.State == ConnectionState.Connected)
            {
                await _client.DeleteDirectoryAsync(_root, recursive: true).ConfigureAwait(false);
            }
        }
        finally
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private string P(string name) => RemotePath.Combine(_root, name);

    private static byte[] Random(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private async Task UploadBytesAsync(string path, byte[] data, WriteMode mode = WriteMode.Overwrite)
    {
        var stream = await _client.OpenWriteAsync(path, mode).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(data).ConfigureAwait(false);
        }
    }

    private async Task<byte[]> DownloadBytesAsync(string path, long offset = 0)
    {
        var stream = await _client.OpenReadAsync(path, offset).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer).ConfigureAwait(false);
            return buffer.ToArray();
        }
    }

    // ---- transfers ----

    [Test]
    public async Task UploadAsync_ThenDownloadAsync_RoundTripsTheBytes()
    {
        var data = Random(300_000, 1);

        var up = await _client.UploadAsync(new MemoryStream(data), P("round.bin"), new TransferOptions { VerifySize = true });
        using var received = new MemoryStream();
        var down = await _client.DownloadAsync(P("round.bin"), received, new TransferOptions { VerifySize = true });

        Assert.Multiple(() =>
        {
            Assert.That(up.BytesTransferred, Is.EqualTo(data.Length));
            Assert.That(down.BytesTransferred, Is.EqualTo(data.Length));
            Assert.That(SHA256.HashData(received.ToArray()), Is.EqualTo(SHA256.HashData(data)));
        });
    }

    [Test]
    public async Task UploadAsync_EmptyStream_CreatesAnEmptyFile()
    {
        await _client.UploadAsync(new MemoryStream(), P("empty.bin"));

        var item = await _client.GetItemAsync(P("empty.bin"));

        Assert.That(item!.Size, Is.EqualTo(0));
    }

    [Test]
    public async Task DownloadAsync_ReportsProgressUpToTheFileSize()
    {
        await UploadBytesAsync(P("p.bin"), Random(200_000, 2));
        var reports = new List<TransferProgress>();
        var progress = new InlineProgress(reports.Add);

        await _client.DownloadAsync(P("p.bin"), Stream.Null, new TransferOptions { Progress = progress, BufferSize = 16 * 1024 });

        Assert.Multiple(() =>
        {
            Assert.That(reports, Is.Not.Empty);
            Assert.That(reports.Last().BytesTransferred, Is.EqualTo(200_000));
            Assert.That(reports.Select(r => r.BytesTransferred), Is.Ordered);
        });
    }

    [Test]
    public void DownloadAsync_MissingFile_ThrowsRemoteUnavailable() =>
        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await _client.DownloadAsync(P("missing.bin"), Stream.Null));

    [Test]
    public async Task OpenWriteAsync_CreateOnExistingFile_Throws()
    {
        await UploadBytesAsync(P("exists.txt"), "x"u8.ToArray());

        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await _client.OpenWriteAsync(P("exists.txt"), WriteMode.Create));
        Assert.That(await DownloadBytesAsync(P("exists.txt")), Is.EqualTo("x"u8.ToArray()));
    }

    [Test]
    public async Task OpenWriteAsync_CreateOnNewFile_Succeeds()
    {
        await UploadBytesAsync(P("new.txt"), "hello"u8.ToArray(), WriteMode.Create);

        Assert.That(await DownloadBytesAsync(P("new.txt")), Is.EqualTo("hello"u8.ToArray()));
    }

    [Test]
    public async Task OpenWriteAsync_Overwrite_ReplacesTheContent()
    {
        await UploadBytesAsync(P("o.txt"), "a long first version"u8.ToArray());

        await UploadBytesAsync(P("o.txt"), "short"u8.ToArray(), WriteMode.Overwrite);

        Assert.That(await DownloadBytesAsync(P("o.txt")), Is.EqualTo("short"u8.ToArray()));
    }

    [Test]
    public async Task OpenWriteAsync_Append_AddsToTheEnd()
    {
        await UploadBytesAsync(P("a.txt"), "one-"u8.ToArray());

        await UploadBytesAsync(P("a.txt"), "two"u8.ToArray(), WriteMode.Append);

        Assert.That(await DownloadBytesAsync(P("a.txt")), Is.EqualTo("one-two"u8.ToArray()));
    }

    [Test]
    public async Task OpenWriteAsync_Resume_ContinuesFromTheRemoteSize()
    {
        Assume.That(_client.Capabilities.HasFlag(ClientCapabilities.Resume), "The server does not support resuming.");
        var data = Random(100_000, 3);
        await UploadBytesAsync(P("r.bin"), data[..40_000]);

        await UploadBytesAsync(P("r.bin"), data[40_000..], WriteMode.Resume);

        Assert.That(SHA256.HashData(await DownloadBytesAsync(P("r.bin"))), Is.EqualTo(SHA256.HashData(data)));
    }

    [Test]
    public async Task OpenReadAsync_WithOffset_ReturnsTheTail()
    {
        Assume.That(_client.Capabilities.HasFlag(ClientCapabilities.Resume), "The server does not support resuming.");
        var data = Random(50_000, 4);
        await UploadBytesAsync(P("t.bin"), data);

        var tail = await DownloadBytesAsync(P("t.bin"), offset: 12_345);

        Assert.That(tail, Is.EqualTo(data[12_345..]));
    }

    [Test]
    public async Task DownloadAsync_CancelledMidTransfer_LeavesTheClientUsable()
    {
        await UploadBytesAsync(P("big.bin"), Random(8 * 1024 * 1024, 5));
        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress(p =>
        {
            if (p.BytesTransferred > 64 * 1024)
            {
                cts.Cancel();
            }
        });

        Assert.CatchAsync<OperationCanceledException>(
            async () => await _client.DownloadAsync(P("big.bin"), Stream.Null, new TransferOptions { Progress = progress, BufferSize = 16 * 1024 }, cts.Token));

        Assert.That(_client.State, Is.EqualTo(ConnectionState.Connected));
        var item = await _client.GetItemAsync(P("big.bin"));
        Assert.That(item!.Size, Is.EqualTo(8 * 1024 * 1024));
        Assert.That(await DownloadBytesAsync(P("big.bin")), Has.Length.EqualTo(8 * 1024 * 1024));
    }

    [Test]
    public async Task OpenReadAsync_DisposedBeforeTheEnd_LeavesTheClientUsable()
    {
        await UploadBytesAsync(P("early.bin"), Random(4 * 1024 * 1024, 6));
        var stream = await _client.OpenReadAsync(P("early.bin"));
        var first = new byte[1024];
        await stream.ReadExactlyAsync(first);

        await stream.DisposeAsync();

        Assert.That(_client.State, Is.EqualTo(ConnectionState.Connected));
        Assert.That(await _client.ExistsAsync(P("early.bin")), Is.True);
    }

    // ---- listing and metadata ----

    [Test]
    public async Task ListAsync_ReturnsFilesAndDirectoriesWithSizes()
    {
        await UploadBytesAsync(P("one.txt"), new byte[123]);
        await UploadBytesAsync(P("name with spaces.txt"), new byte[7]);
        await _client.CreateDirectoryAsync(P("sub"));

        var items = await _client.ListAsync(_root).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(items.Select(i => i.Name), Is.EquivalentTo(new[] { "one.txt", "name with spaces.txt", "sub" }));
            Assert.That(items.Single(i => i.Name == "one.txt").Size, Is.EqualTo(123));
            Assert.That(items.Single(i => i.Name == "one.txt").Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(items.Single(i => i.Name == "sub").Kind, Is.EqualTo(RemoteItemKind.Directory));
            Assert.That(items.Single(i => i.Name == "one.txt").FullPath, Is.EqualTo(P("one.txt")));
        });
    }

    [Test]
    public async Task ListAsync_EmptyDirectory_ReturnsNothing()
    {
        var items = await _client.ListAsync(_root).ToListAsync();

        Assert.That(items, Is.Empty);
    }

    [Test]
    public async Task ListAsync_BreakingOutEarly_LeavesTheClientUsable()
    {
        for (var i = 0; i < 20; i++)
        {
            await _client.CreateDirectoryAsync(P($"d{i:D2}"));
        }

        await foreach (var item in _client.ListAsync(_root))
        {
            break;
        }

        Assert.That(await _client.ExistsAsync(P("d05")), Is.True);
    }

    [Test]
    public async Task GetItemAsync_File_ReturnsSizeAndKind()
    {
        await UploadBytesAsync(P("g.bin"), new byte[4321]);

        var item = await _client.GetItemAsync(P("g.bin"));

        Assert.Multiple(() =>
        {
            Assert.That(item, Is.Not.Null);
            Assert.That(item!.Name, Is.EqualTo("g.bin"));
            Assert.That(item.Kind, Is.EqualTo(RemoteItemKind.File));
            Assert.That(item.Size, Is.EqualTo(4321));
        });
    }

    [Test]
    public async Task GetItemAsync_Directory_ReturnsDirectoryKind()
    {
        await _client.CreateDirectoryAsync(P("dir"));

        var item = await _client.GetItemAsync(P("dir"));

        Assert.That(item!.Kind, Is.EqualTo(RemoteItemKind.Directory));
    }

    [Test]
    public async Task GetItemAsync_Missing_ReturnsNull() =>
        Assert.That(await _client.GetItemAsync(P("missing")), Is.Null);

    [Test]
    public async Task ExistsAsync_ReflectsTheFileSystem()
    {
        await UploadBytesAsync(P("e.txt"), "x"u8.ToArray());

        Assert.Multiple(async () =>
        {
            Assert.That(await _client.ExistsAsync(P("e.txt")), Is.True);
            Assert.That(await _client.ExistsAsync(P("nope.txt")), Is.False);
        });
    }

    [Test]
    public async Task SetModifiedTimeAsync_ThenGetItemAsync_RoundTripsTheTime()
    {
        Assume.That(_client.Capabilities.HasFlag(ClientCapabilities.SetModifiedTime), "The server cannot set modification times.");
        await UploadBytesAsync(P("m.txt"), "x"u8.ToArray());
        var wanted = new DateTimeOffset(2021, 6, 7, 8, 9, 10, TimeSpan.Zero);

        await _client.SetModifiedTimeAsync(P("m.txt"), wanted);
        var item = await _client.GetItemAsync(P("m.txt"));

        Assert.That(item!.Modified, Is.EqualTo(wanted));
    }

    // ---- namespace changes ----

    [Test]
    public async Task DeleteFileAsync_RemovesTheFile()
    {
        await UploadBytesAsync(P("d.txt"), "x"u8.ToArray());

        await _client.DeleteFileAsync(P("d.txt"));

        Assert.That(await _client.ExistsAsync(P("d.txt")), Is.False);
    }

    [Test]
    public void DeleteFileAsync_Missing_ThrowsRemoteUnavailable() =>
        Assert.ThrowsAsync<RemoteUnavailableException>(async () => await _client.DeleteFileAsync(P("missing.txt")));

    [Test]
    public async Task RenameAsync_MovesTheFile()
    {
        await UploadBytesAsync(P("from.txt"), "payload"u8.ToArray());

        await _client.RenameAsync(P("from.txt"), P("to.txt"));

        Assert.Multiple(async () =>
        {
            Assert.That(await _client.ExistsAsync(P("from.txt")), Is.False);
            Assert.That(await DownloadBytesAsync(P("to.txt")), Is.EqualTo("payload"u8.ToArray()));
        });
    }

    [Test]
    public async Task RenameAsync_OverwriteReplacesAnExistingFile()
    {
        await UploadBytesAsync(P("src.txt"), "new"u8.ToArray());
        await UploadBytesAsync(P("dst.txt"), "old content"u8.ToArray());

        await _client.RenameAsync(P("src.txt"), P("dst.txt"), overwrite: true);

        Assert.That(await DownloadBytesAsync(P("dst.txt")), Is.EqualTo("new"u8.ToArray()));
    }

    [Test]
    public async Task CreateDirectoryAsync_WithParents_CreatesTheWholePath()
    {
        await _client.CreateDirectoryAsync(P("a/b/c"), createParents: true);

        Assert.That(await _client.ExistsAsync(P("a/b/c")), Is.True);
    }

    [Test]
    public async Task DeleteDirectoryAsync_Recursive_RemovesTheWholeTree()
    {
        await _client.CreateDirectoryAsync(P("tree/inner"), createParents: true);
        await UploadBytesAsync(P("tree/a.txt"), "a"u8.ToArray());
        await UploadBytesAsync(P("tree/inner/b.txt"), "b"u8.ToArray());

        await _client.DeleteDirectoryAsync(P("tree"), recursive: true);

        Assert.That(await _client.ExistsAsync(P("tree")), Is.False);
    }

    [Test]
    public async Task DeleteDirectoryAsync_NotRecursiveOnANonEmptyDirectory_Throws()
    {
        await _client.CreateDirectoryAsync(P("full"));
        await UploadBytesAsync(P("full/a.txt"), "a"u8.ToArray());

        Assert.CatchAsync<FileTransferException>(async () => await _client.DeleteDirectoryAsync(P("full")));
        Assert.That(await _client.ExistsAsync(P("full/a.txt")), Is.True);
    }

    [Test]
    public async Task SetWorkingDirectoryAsync_ThenRelativePaths_ResolveAgainstIt()
    {
        await UploadBytesAsync(P("cwd.txt"), "x"u8.ToArray());
        var before = await _client.GetWorkingDirectoryAsync();

        await _client.SetWorkingDirectoryAsync(_root);
        var exists = await _client.ExistsAsync("cwd.txt");
        await _client.SetWorkingDirectoryAsync(before);

        Assert.That(exists, Is.True);
    }

    [Test]
    public async Task OpenWriteAsync_Utf8FileName_RoundTrips()
    {
        Assume.That(_client.Capabilities.HasFlag(ClientCapabilities.Utf8Paths), "The server does not use UTF-8 paths.");
        var name = "ünï-cödé-日本.txt";
        await UploadBytesAsync(P(name), Encoding.UTF8.GetBytes("x"));

        var items = await _client.ListAsync(_root).ToListAsync();

        Assert.That(items.Select(i => i.Name), Does.Contain(name));
    }

    private sealed class InlineProgress(Action<TransferProgress> report) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value) => report(value);
    }
}
