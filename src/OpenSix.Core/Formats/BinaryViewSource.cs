namespace OpenSix.Core.Formats;

/// <summary>Owns a seekable byte source for a read-only binary viewer.</summary>
public sealed class BinaryViewSource(Stream input) : IDisposable
{
    readonly object ioLock = new();

    public long Length { get; } = input.Length;

    public void Read(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > Length - destination.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        lock (ioLock)
        {
            input.Position = offset;
            input.ReadExactly(destination);
        }
    }

    public long Find(ReadOnlySpan<byte> pattern, long start, bool backwards, CancellationToken cancellation = default)
    {
        if (pattern.IsEmpty)
            throw new ArgumentException("Enter at least one byte to search for.", nameof(pattern));

        long last = Length - pattern.Length;
        if (last < 0)
            return -1;
        long candidate = backwards ? Math.Min(start, last) : Math.Max(start, 0);
        var buffer = new byte[(int)Math.Min(Array.MaxLength, (long)pattern.Length + 64 * 1024 - 1)];
        int step = buffer.Length - pattern.Length + 1;

        while (candidate >= 0 && candidate <= last)
        {
            cancellation.ThrowIfCancellationRequested();
            long offset = backwards ? Math.Max(0, candidate - step + 1) : candidate;
            int count = backwards ? checked((int)(candidate - offset) + pattern.Length) :
                (int)Math.Min(buffer.Length, Length - offset);
            Span<byte> window = buffer.AsSpan(0, count);
            Read(offset, window);
            int found = backwards ? window.LastIndexOf(pattern) : window.IndexOf(pattern);
            if (found >= 0)
                return offset + found;
            if (backwards)
                candidate = offset - 1;
            else if (last - candidate < step)
                break;
            else
                candidate += step;
        }
        return -1;
    }

    public void Dispose()
    {
        lock (ioLock)
            input.Dispose();
    }
}
