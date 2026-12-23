using System.Security.Cryptography;

namespace ZoatFtp.IntegrationTests;

/// <summary>Deterministic data of any size without holding it in memory, plus SHA-256 hashing streams.</summary>
internal static class TestData
{
    /// <summary>1 GiB, the Phase 2 acceptance size. Set <c>ZOATFTP_TRANSFER_BYTES</c> to run smaller or larger transfers.</summary>
    public static long TransferBytes { get; } =
        long.TryParse(Environment.GetEnvironmentVariable("ZOATFTP_TRANSFER_BYTES"), out var value) && value > 0 ? value : 1L << 30;

    public static FtpClientOptions Options(FtpServerEnvironment env, FtpDataConnectionMode mode = FtpDataConnectionMode.Auto)
    {
        return new FtpClientOptions
        {
            Host = env.FtpHost,
            Port = env.FtpPort,
            Proxy = env.Proxy,
            Credentials = new FtpCredentials(FtpServerEnvironment.UserName, FtpServerEnvironment.Password),
            SuppressPlaintextWarning = true,
            DataConnectionMode = mode,
            ActiveAddress = mode is FtpDataConnectionMode.Active or FtpDataConnectionMode.ExtendedActive ? env.HostAddressFromServer : null,
            // On Linux the server connects from its own container address, which is not the control peer (127.0.0.1).
            ActiveAllowedPeers = mode is FtpDataConnectionMode.Active or FtpDataConnectionMode.ExtendedActive ? [env.ServerAddress] : [],
            TransferStallTimeout = TimeSpan.FromSeconds(120),
        };
    }

    public static async Task<FtpClient> ConnectAsync(FtpServerEnvironment env, FtpDataConnectionMode mode = FtpDataConnectionMode.Auto)
    {
        var client = new FtpClient(Options(env, mode));
        await client.ConnectAsync().ConfigureAwait(false);
        return client;
    }
}

/// <summary>A read-only stream of pseudo-random bytes from a seed, hashed as it is read.</summary>
internal sealed class PatternStream(long length, ulong seed) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _position;
    private ulong _state = seed | 1;

    public byte[] Hash => _hash.GetCurrentHash();

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = (int)Math.Min(buffer.Length, length - _position);
        var span = buffer.Span[..count];
        var i = 0;
        for (; i + 8 <= count; i += 8)
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            BitConverter.TryWriteBytes(span[i..], _state);
        }

        for (; i < count; i++)
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            span[i] = (byte)_state;
        }

        _hash.AppendData(span);
        _position += count;
        return ValueTask.FromResult(count);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>A write-only stream that hashes and counts what it receives.</summary>
internal sealed class HashingSink : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public long Count { get; private set; }

    public byte[] Hash => _hash.GetCurrentHash();

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => Count;

    public override long Position
    {
        get => Count;
        set => throw new NotSupportedException();
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _hash.AppendData(buffer.Span);
        Count += buffer.Length;
        return ValueTask.CompletedTask;
    }

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hash.Dispose();
        }

        base.Dispose(disposing);
    }
}
