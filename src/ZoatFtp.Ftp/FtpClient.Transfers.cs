using System.Buffers;
using System.Globalization;

namespace ZoatFtp.Ftp;

public sealed partial class FtpClient
{
    /// <inheritdoc/>
    /// <remarks>
    /// The returned stream holds the client's gate until it is disposed; other calls wait. Reading to the end checks the
    /// server's final reply and throws if the transfer failed. Disposing early sends <c>ABOR</c>. A non-zero
    /// <paramref name="offset"/> uses <c>REST</c> and needs <c>REST STREAM</c> in <c>FEAT</c> (RFC 3659 §5).
    /// </remarks>
    public ValueTask<Stream> OpenReadAsync(string path, long offset = 0, CancellationToken ct = default) =>
        OpenReadCoreAsync(path, offset, FtpTransferType.Binary, ct);

    /// <summary>Like <see cref="OpenReadAsync(string, long, CancellationToken)"/> but in <c>TYPE A</c>: CRLF on the wire becomes <see cref="Environment.NewLine"/> (RFC 959 §3.1.1.1).</summary>
    public ValueTask<Stream> OpenAsciiReadAsync(string path, CancellationToken ct = default) =>
        OpenReadCoreAsync(path, 0, FtpTransferType.Ascii, ct);

    private async ValueTask<Stream> OpenReadCoreAsync(string path, long offset, FtpTransferType type, CancellationToken ct)
    {
        RequireArgument(path);
        ValidateTransferArguments(offset, type);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var handedOver = false;
        try
        {
            var connection = RequireUsableConnection();
            RequireRestart(offset);
            var stream = await OpenTransferCoreAsync(connection, "RETR " + path, offset, forRead: true, type, ReleaseGate, ct).ConfigureAwait(false);
            handedOver = true;
            return Wrap(stream, forRead: true, type);
        }
        finally
        {
            if (!handedOver)
            {
                SyncAfterFailure();
                _gate.Release();
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The returned stream holds the client's gate until it is disposed. Disposing it closes the data connection and reads
    /// the server's final reply, and throws if the upload failed, so dispose it with <c>await using</c>.
    /// <see cref="WriteMode.Create"/> fails if the file exists. <see cref="WriteMode.Overwrite"/> with a non-zero
    /// <paramref name="offset"/> uses <c>REST</c> and <c>STOR</c>. <see cref="WriteMode.Append"/> uses <c>APPE</c>.
    /// <see cref="WriteMode.Resume"/> reads the remote size with <c>SIZE</c> and appends with <c>APPE</c> (RFC 959 §4.1.3); the
    /// caller positions the source at <see cref="GetFileSizeAsync"/> first. <paramref name="offset"/> must be 0 for the other modes.
    /// </remarks>
    public ValueTask<Stream> OpenWriteAsync(string path, WriteMode mode = WriteMode.Create, long offset = 0, CancellationToken ct = default) =>
        OpenWriteCoreAsync(path, mode, offset, FtpTransferType.Binary, ct);

    /// <summary>Like <see cref="OpenWriteAsync(string, WriteMode, long, CancellationToken)"/> but in <c>TYPE A</c>: <see cref="Environment.NewLine"/> becomes CRLF on the wire (RFC 959 §3.1.1.1).</summary>
    public ValueTask<Stream> OpenAsciiWriteAsync(string path, WriteMode mode = WriteMode.Create, CancellationToken ct = default) =>
        OpenWriteCoreAsync(path, mode, 0, FtpTransferType.Ascii, ct);

    private async ValueTask<Stream> OpenWriteCoreAsync(string path, WriteMode mode, long offset, FtpTransferType type, CancellationToken ct)
    {
        RequireArgument(path);
        ValidateTransferArguments(offset, type);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (offset != 0 && mode != WriteMode.Overwrite)
        {
            throw new ArgumentException("offset applies to WriteMode.Overwrite only.", nameof(offset));
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var handedOver = false;
        try
        {
            var connection = RequireUsableConnection();
            var stream = await OpenWriteTransferAsync(connection, path, mode, offset, type, ReleaseGate, ct).ConfigureAwait(false);
            handedOver = true;
            return Wrap(stream, forRead: false, type);
        }
        finally
        {
            if (!handedOver)
            {
                SyncAfterFailure();
                _gate.Release();
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Copies the file into <paramref name="destination"/> without touching the local file system. With
    /// <see cref="TransferOptions.VerifySize"/>, the byte count must equal the server's <c>SIZE</c>, or
    /// <see cref="TransferIncompleteException"/> is thrown. <see cref="TransferOptions.Verify"/> needs <c>HASH</c>, which is
    /// not implemented yet, and throws <see cref="NotSupportedException"/>. To resume, use <see cref="OpenReadAsync(string, long, CancellationToken)"/> with an offset.
    /// </remarks>
    public async ValueTask<TransferResult> DownloadAsync(string remotePath, Stream destination, TransferOptions? options = null, CancellationToken ct = default)
    {
        RequireArgument(remotePath);
        ArgumentNullException.ThrowIfNull(destination);
        options ??= new TransferOptions();
        ValidateTransferOptions(options);
        return await RunAsync("RETR", async (c, token) =>
        {
            var started = _options.TimeProvider.GetTimestamp();
            long? total = null;
            if (options.VerifySize || options.Progress is not null)
            {
                total = await TrySizeAsync(c, remotePath, required: options.VerifySize, token).ConfigureAwait(false);
            }

            long copied;
            var stream = await OpenTransferCoreAsync(c, "RETR " + remotePath, 0, forRead: true, FtpTransferType.Binary, null, token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                copied = await CopyAsync(stream, destination, options, total, token).ConfigureAwait(false);
            }

            if (options.VerifySize && total is { } expected && expected != copied)
            {
                throw new TransferIncompleteException($"Downloaded {copied} bytes but the server reported {expected}.", expected, copied, Protocol, _options.Host);
            }

            return new TransferResult(copied, _options.TimeProvider.GetElapsedTime(started), Resumed: false, Verified: options.VerifySize);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Overwrites an existing file. With <see cref="TransferOptions.VerifySize"/>, the remote <c>SIZE</c> afterwards must equal
    /// the bytes sent. <see cref="TransferOptions.Verify"/> needs <c>HASH</c>, which is not implemented yet, and throws
    /// <see cref="NotSupportedException"/>. To append or resume, use <see cref="OpenWriteAsync(string, WriteMode, long, CancellationToken)"/>.
    /// </remarks>
    public async ValueTask<TransferResult> UploadAsync(Stream source, string remotePath, TransferOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireArgument(remotePath);
        options ??= new TransferOptions();
        ValidateTransferOptions(options);
        return await RunAsync("STOR", async (c, token) =>
        {
            var started = _options.TimeProvider.GetTimestamp();
            long? total = source.CanSeek ? source.Length - source.Position : null;
            long sent;
            var stream = await OpenWriteTransferAsync(c, remotePath, WriteMode.Overwrite, 0, FtpTransferType.Binary, null, token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                sent = await CopyAsync(source, stream, options, total, token).ConfigureAwait(false);
                await stream.CompleteAsync().ConfigureAwait(false);
            }

            if (options.VerifySize)
            {
                var remote = await TrySizeAsync(c, remotePath, required: true, token).ConfigureAwait(false);
                if (remote != sent)
                {
                    throw new TransferIncompleteException($"Uploaded {sent} bytes but the server reports {remote}.", sent, remote ?? 0, Protocol, _options.Host);
                }
            }

            return new TransferResult(sent, _options.TimeProvider.GetElapsedTime(started), Resumed: false, Verified: options.VerifySize);
        }, ct).ConfigureAwait(false);
    }

    private async ValueTask<TransferStream> OpenWriteTransferAsync(FtpControlConnection c, string path, WriteMode mode, long offset, FtpTransferType type, Action? onClose, CancellationToken ct)
    {
        var verb = "STOR";
        var restart = 0L;
        switch (mode)
        {
            case WriteMode.Create:
                if (await GetItemCoreAsync(c, path, ct).ConfigureAwait(false) is not null)
                {
                    throw new RemoteUnavailableException($"{path} already exists.", Protocol, _options.Host);
                }

                break;
            case WriteMode.Overwrite:
                RequireRestart(offset);
                restart = offset;
                break;
            case WriteMode.Append:
                verb = "APPE";
                break;
            case WriteMode.Resume:
                // The remote size is where the caller's source must continue; APPE adds to whatever is there.
                if (await TrySizeAsync(c, path, required: false, ct, missingIsZero: true).ConfigureAwait(false) is > 0)
                {
                    verb = "APPE";
                }

                break;
        }

        return await OpenTransferCoreAsync(c, $"{verb} {path}", restart, forRead: false, type, onClose, ct).ConfigureAwait(false);
    }

    /// <summary>Reads <c>SIZE</c>. A 550 means the file does not exist (null, or 0 with <paramref name="missingIsZero"/>); 500 or 502 means unsupported.</summary>
    private async ValueTask<long?> TrySizeAsync(FtpControlConnection c, string path, bool required, CancellationToken ct, bool missingIsZero = false)
    {
        var reply = await c.ExecuteAsync("SIZE " + path, ct).ConfigureAwait(false);
        if (reply.Code is 500 or 502)
        {
            return required ? throw new NotSupportedException("The server does not implement SIZE.") : null;
        }

        if (reply.Code == 550 && missingIsZero)
        {
            return 0;
        }

        if (reply.Code != 213)
        {
            if (required || reply.Code != 550)
            {
                throw Failure(reply, "SIZE");
            }

            return null;
        }

        return long.TryParse(reply.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
            ? size
            : throw ProtocolViolation(c, "SIZE reply was not a number.");
    }

    private static async ValueTask<long> CopyAsync(Stream source, Stream destination, TransferOptions options, long? total, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        long copied = 0;
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, options.BufferSize), ct).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                copied += read;
                options.Progress?.Report(new TransferProgress(copied, total));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return copied;
    }

    private static Stream Wrap(TransferStream stream, bool forRead, FtpTransferType type) =>
        type == FtpTransferType.Ascii ? (forRead ? new AsciiReadStream(stream) : new AsciiWriteStream(stream)) : stream;

    private static void ValidateTransferArguments(long offset, FtpTransferType type)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type));
        }

        if (offset > 0 && type == FtpTransferType.Ascii)
        {
            throw new ArgumentException("A restart offset is not meaningful in ASCII mode, where byte counts differ between client and server.", nameof(offset));
        }
    }

    private static void ValidateTransferOptions(TransferOptions options)
    {
        if (options.BufferSize <= 0)
        {
            throw new ValidationException(nameof(TransferOptions.BufferSize), "BufferSize must be positive.");
        }

        if (options.Verify is not null)
        {
            throw new NotSupportedException("Checksum verification needs the HASH command, which this version does not implement. Use VerifySize.");
        }
    }

    private void RequireRestart(long offset)
    {
        if (offset > 0 && !_features.RestStream)
        {
            throw new NotSupportedException("The server does not advertise REST STREAM, so transfers cannot start at an offset.");
        }
    }

    private void ReleaseGate() => _gate.Release();

    private void SyncAfterFailure()
    {
        if (_connection is { } connection)
        {
            SyncFaultState(connection);
        }
    }
}
