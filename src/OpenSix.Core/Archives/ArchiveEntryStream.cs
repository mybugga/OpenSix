namespace OpenSix.Core.Archives;

internal delegate void ArchivePayloadRead(long offset, Span<byte> buffer);

internal sealed class ArchiveEntryStream(ArchivePayloadRead read, long start, long length, byte[] header, Action? closeArchives) : Stream
{
    long position;
    bool disposed;

    public override bool CanRead => !disposed;
    public override bool CanSeek => !disposed;
    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return position;
        }
        set
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (position >= length || buffer.IsEmpty)
            return 0;

        int count = (int)Math.Min(buffer.Length, length - position);
        int headerCount = position < header.Length ? Math.Min(count, header.Length - (int)position) : 0;
        if (headerCount > 0)
            header.AsSpan((int)position, headerCount).CopyTo(buffer);
        if (headerCount < count)
            read(start + position + headerCount, buffer[headerCount..count]);
        position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(Position + offset),
            SeekOrigin.End => checked(Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!disposed && disposing)
        {
            disposed = true;
            closeArchives?.Invoke();
        }
        base.Dispose(disposing);
    }
}
