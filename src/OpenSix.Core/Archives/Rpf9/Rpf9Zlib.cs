using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Compressed RPF9 entries are a chain of zlib streams, each starting on a 16-byte boundary (forge9's
/// <c>inflate_zlib_chain</c>). .NET does not report how much input a zlib stream used, so the end of each stream is
/// found from its Adler-32 trailer, which must lie in the last input chunk the decoder asked for. Some entries continue
/// with blocks in another, unidentified compression after their zlib blocks; those are not decoded.
/// </summary>
internal static class Rpf9Zlib
{
    const int ChunkSize = 4096;
    // Each chunk of a chain gives at most this much output; one the game stored uncompressed holds this much, or the rest.
    const int OutputChunkSize = 0x10000;

    // A 32 KB window deflate stream, as every RAGE zlib stream is (forge9 stops a chain at any other first byte).
    internal static bool IsHeader(ReadOnlySpan<byte> head) =>
        head.Length >= 2 && head[0] == 0x78 && ((head[0] << 8) | head[1]) % 31 == 0;

    /// <summary>
    /// Inflates the first bytes of an entry, for recognizing its type: a zlib stream, or a raw DEFLATE stream if asked.
    /// Returns fewer bytes on bad data.
    /// </summary>
    internal static int InflateHead(byte[] compressed, int count, Span<byte> head, bool raw = false)
    {
        try
        {
            var source = new MemoryStream(compressed, 0, count, writable: false);
            using Stream inflater = raw ? new DeflateStream(source, CompressionMode.Decompress) : new ZLibStream(source, CompressionMode.Decompress);
            return inflater.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        catch (InvalidDataException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Writes the <paramref name="size"/> inflated bytes of the chain stored at <paramref name="offset"/>. A chunk that is
    /// not zlib was stored uncompressed: 64 KB of the output, or the rest, as it is. Returns false, having written part of
    /// the output, when such a chunk would run past the stored data.
    /// </summary>
    internal static bool Decode(ArchivePayloadRead read, long offset, long storedSize, long size, Stream destination)
    {
        var buffer = new byte[64 * 1024];
        Span<byte> header = stackalloc byte[2];
        long position = 0;
        long produced = 0;
        while (produced < size && position + 2 <= storedSize)
        {
            read(offset + position, header);
            if (!IsHeader(header))
            {
                int stored = (int)Math.Min(OutputChunkSize, size - produced);
                if (position + stored > storedSize)
                    return false;
                read(offset + position, buffer.AsSpan(0, stored));
                destination.Write(buffer, 0, stored);
                produced += stored;
                position = (position + stored + 15) & ~15L;
                continue;
            }
            var source = new ChunkSource(read, offset + position, storedSize - position);
            uint adler = 1;
            using (var zlib = new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true))
            {
                int count;
                while ((count = zlib.Read(buffer)) > 0)
                {
                    if (count > size - produced)
                        throw new InvalidDataException("The RPF9 entry expands beyond its declared size.");
                    destination.Write(buffer, 0, count);
                    adler = Adler32(adler, buffer.AsSpan(0, count));
                    produced += count;
                }
            }
            if (produced == size)
                break;
            position += FindEnd(read, offset + position, source, adler);
        }
        if (produced != size)
            throw new InvalidDataException("The compressed RPF9 entry is truncated.");
        return true;
    }

    /// <summary>
    /// Inflates the first <paramref name="count"/> bytes of the chain stored at <paramref name="offset"/>, whose whole
    /// output is <paramref name="size"/> bytes, reading only the chunks that hold them. Returns fewer bytes when the
    /// chain ends early.
    /// </summary>
    internal static byte[] DecodePrefix(ArchivePayloadRead read, long offset, long storedSize, long size, int count)
    {
        var output = new byte[count];
        Span<byte> header = stackalloc byte[2];
        long position = 0;
        int produced = 0;
        while (produced < count && position + 2 <= storedSize)
        {
            read(offset + position, header);
            if (!IsHeader(header))
            {
                long stored = Math.Min(OutputChunkSize, size - produced);
                if (stored <= 0 || position + stored > storedSize)
                    break;
                int take = (int)Math.Min(stored, count - produced);
                read(offset + position, output.AsSpan(produced, take));
                produced += take;
                position = (position + stored + 15) & ~15L;
                continue;
            }
            var source = new ChunkSource(read, offset + position, storedSize - position);
            uint adler = 1;
            using (var zlib = new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true))
            {
                int length;
                while (produced < count && (length = zlib.Read(output, produced, count - produced)) > 0)
                {
                    adler = Adler32(adler, output.AsSpan(produced, length));
                    produced += length;
                }
                if (produced == count)
                    break;
            }
            position += FindEnd(read, offset + position, source, adler);
        }
        return produced == count ? output : output[..produced];
    }

    /// <summary>
    /// Walks the chain of zlib streams that starts at <paramref name="offset"/>, without a table to give its length:
    /// each stream's end is found from its Adler-32 trailer, and the chain stops at the first 16-byte boundary that is not
    /// another zlib header. Returns the chain's stored byte length and total inflated size, or null when no valid stream
    /// starts there. Used by the no-keys salvage scanner; the output is counted, not kept.
    /// </summary>
    internal static (long Stored, long Inflated)? TryChain(ArchivePayloadRead read, long offset, long available)
    {
        long stored = 0;
        long inflated = 0;
        while (stored + 2 <= available)
        {
            if (InflateStream(read, offset + stored, available - stored) is not { } stream)
                break;
            stored += stream.Stored;
            inflated += stream.Inflated;
        }
        return inflated >= 16 ? (stored, inflated) : null;
    }

    /// <summary>Inflates one zlib stream and gives its stored length (to the next 16-byte boundary) and inflated size.</summary>
    static (long Stored, long Inflated)? InflateStream(ArchivePayloadRead read, long offset, long available)
    {
        Span<byte> header = stackalloc byte[2];
        read(offset, header);
        if (!IsHeader(header))
            return null;
        var source = new ChunkSource(read, offset, available);
        var buffer = new byte[64 * 1024];
        uint adler = 1;
        long produced = 0;
        try
        {
            using var zlib = new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true);
            int count;
            while ((count = zlib.Read(buffer)) > 0)
            {
                adler = Adler32(adler, buffer.AsSpan(0, count));
                produced += count;
            }
        }
        catch (InvalidDataException)
        {
            return null;
        }
        if (produced == 0)
            return null;
        try
        {
            return (FindEnd(read, offset, source, adler), produced);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The distance from a stream's start to the next 16-byte boundary after its Adler-32 trailer.</summary>
    static long FindEnd(ArchivePayloadRead read, long streamStart, ChunkSource source, uint adler)
    {
        long from = Math.Max(0, source.LastChunkStart - 3);
        var window = new byte[source.Delivered - from];
        read(streamStart + from, window);
        Span<byte> trailer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, adler);
        int at = window.AsSpan().IndexOf(trailer);
        if (at < 0)
            throw new InvalidDataException("The end of a compressed block in the RPF9 entry was not found.");
        return (from + at + 4 + 15) & ~15L;
    }

    static uint Adler32(uint adler, ReadOnlySpan<byte> data)
    {
        const uint mod = 65521;
        uint a = adler & 0xFFFF, b = adler >> 16;
        while (!data.IsEmpty)
        {
            // 5552 bytes is the most that can be summed before the 32-bit sums overflow.
            int length = Math.Min(data.Length, 5552);
            foreach (byte value in data[..length])
            {
                a += value;
                b += a;
            }
            a %= mod;
            b %= mod;
            data = data[length..];
        }
        return (b << 16) | a;
    }

    /// <summary>Hands the zlib decoder small chunks and remembers where the last one started.</summary>
    sealed class ChunkSource(ArchivePayloadRead read, long start, long length) : Stream
    {
        public long Delivered { get; private set; }
        public long LastChunkStart { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => Delivered; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(Math.Min(buffer.Length, ChunkSize), length - Delivered);
            if (count <= 0)
                return 0;
            read(start + Delivered, buffer[..count]);
            LastChunkStart = Delivered;
            Delivered += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
