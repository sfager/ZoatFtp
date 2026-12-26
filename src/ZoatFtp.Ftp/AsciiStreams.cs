namespace ZoatFtp.Ftp;

/// <summary>
/// Converts line endings for <c>TYPE A</c> transfers (RFC 959 §3.1.1.1): the wire always carries CRLF,
/// and the local side uses <see cref="Environment.NewLine"/>. When the local convention is already CRLF nothing changes.
/// </summary>
internal static class AsciiLineEndings
{
    public static bool NeedsConversion => Environment.NewLine == "\n";
}

/// <summary>Wire CRLF to local LF while reading.</summary>
internal sealed class AsciiReadStream(Stream inner) : Stream
{
    private byte[]? _pending;
    private int _pendingStart;
    private int _pendingEnd;
    private bool _heldCarriageReturn;
    private bool _eof;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!AsciiLineEndings.NeedsConversion)
        {
            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        if (buffer.Length == 0)
        {
            return 0;
        }

        while (true)
        {
            if (_pendingStart < _pendingEnd)
            {
                var take = Math.Min(buffer.Length, _pendingEnd - _pendingStart);
                _pending.AsSpan(_pendingStart, take).CopyTo(buffer.Span);
                _pendingStart += take;
                return take;
            }

            if (_eof)
            {
                return 0;
            }

            _pending ??= new byte[8192];
            var read = await inner.ReadAsync(_pending.AsMemory(0, _pending.Length - 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _eof = true;
                if (_heldCarriageReturn)
                {
                    _heldCarriageReturn = false;
                    _pending[0] = (byte)'\r';
                    _pendingStart = 0;
                    _pendingEnd = 1;
                }

                continue;
            }

            // Convert in place: CR LF becomes LF; a CR at the end of the chunk waits for the next byte.
            var output = 0;
            var span = _pending.AsSpan(0, read);
            var input = 0;
            var scratch = new byte[read + 1];
            if (_heldCarriageReturn)
            {
                _heldCarriageReturn = false;
                if (span[0] == (byte)'\n')
                {
                    scratch[output++] = (byte)'\n';
                    input = 1;
                }
                else
                {
                    scratch[output++] = (byte)'\r';
                }
            }

            for (; input < read; input++)
            {
                var b = span[input];
                if (b == (byte)'\r')
                {
                    if (input + 1 == read)
                    {
                        _heldCarriageReturn = true;
                    }
                    else if (span[input + 1] == (byte)'\n')
                    {
                        scratch[output++] = (byte)'\n';
                        input++;
                    }
                    else
                    {
                        scratch[output++] = b;
                    }
                }
                else
                {
                    scratch[output++] = b;
                }
            }

            scratch.AsSpan(0, output).CopyTo(_pending);
            _pendingStart = 0;
            _pendingEnd = output;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use ReadAsync.");

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Local LF to wire CRLF while writing. A LF that already follows a CR is left alone.</summary>
internal sealed class AsciiWriteStream(Stream inner) : Stream
{
    private bool _lastWasCarriageReturn;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!AsciiLineEndings.NeedsConversion)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            return;
        }

        var span = buffer.Span;
        var extra = 0;
        var last = _lastWasCarriageReturn;
        foreach (var b in span)
        {
            if (b == (byte)'\n' && !last)
            {
                extra++;
            }

            last = b == (byte)'\r';
        }

        var converted = new byte[span.Length + extra];
        var position = 0;
        foreach (var b in span)
        {
            if (b == (byte)'\n' && !_lastWasCarriageReturn)
            {
                converted[position++] = (byte)'\r';
            }

            converted[position++] = b;
            _lastWasCarriageReturn = b == (byte)'\r';
        }

        await inner.WriteAsync(converted, cancellationToken).ConfigureAwait(false);
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use WriteAsync.");

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
