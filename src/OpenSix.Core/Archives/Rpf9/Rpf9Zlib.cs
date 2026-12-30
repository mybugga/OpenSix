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

    // The flag of a stream that needs a dictionary to be read.
    const int PresetDictionary = 0x20;

    // A 32 KB window deflate stream, as every RAGE zlib stream is (forge9 stops a chain at any other first byte). None has a
    // preset dictionary: what looks like one is something else, a text that begins with "x " for example.
    internal static bool IsHeader(ReadOnlySpan<byte> head) =>
        head.Length >= 2 && head[0] == 0x78 && ((head[0] << 8) | head[1]) % 31 == 0 && (head[1] & PresetDictionary) == 0;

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
    static long FindEnd(ArchivePayloadRead read, long streamStart, ChunkSource source, uint adler) =>
        (FindExactEnd(read, streamStart, source, adler) + 15) & ~15L;

    /// <summary>The distance from a stream's start to the end of its Adler-32 trailer: the stream's exact length.</summary>
    static long FindExactEnd(ArchivePayloadRead read, long streamStart, ChunkSource source, uint adler)
    {
        long from = Math.Max(0, source.LastChunkStart - 3);
        var window = new byte[source.Delivered - from];
        read(streamStart + from, window);
        Span<byte> trailer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, adler);
        int at = window.AsSpan().IndexOf(trailer);
        if (at < 0)
            throw new InvalidDataException("The end of a compressed block in the RPF9 entry was not found.");
        return from + at + 4;
    }

    /// <summary>
    /// The zlib streams of a stored chain that inflates to <paramref name="size"/> bytes: each one's start (from the start
    /// of <paramref name="stored"/>), exact length (to the end of its Adler-32 trailer) and inflated size. Null when the
    /// chain is not all zlib streams.
    /// </summary>
    internal static List<(long Start, long Length, long Inflated)>? Streams(byte[] stored, long size) =>
        Chunks(stored, size) is { } chunks && chunks.All(chunk => chunk.Compressed)
            ? [.. chunks.Select(chunk => (chunk.Start, chunk.Length, chunk.Inflated))]
            : null;

    /// <summary>
    /// The chunks of a stored chain that inflates to <paramref name="size"/> bytes, as <see cref="Decode"/> reads them:
    /// zlib streams (start, exact length, inflated size) and chunks stored as they are (64 KB of the output, or the
    /// rest, where compressing did not pay, e.g. the encrypted tail of a .psin). Null when the chain does not decode
    /// to that size.
    /// </summary>
    internal static List<(long Start, long Length, long Inflated, bool Compressed)>? Chunks(byte[] stored, long size)
    {
        ArchivePayloadRead read = (at, buffer) => stored.AsSpan((int)at, buffer.Length).CopyTo(buffer);
        var streams = new List<(long, long, long, bool)>();
        var buffer = new byte[64 * 1024];
        long position = 0, produced = 0;
        while (produced < size)
        {
            if (position + 2 > stored.Length)
                return null;
            if (!IsHeader(stored.AsSpan((int)position, 2)))
            {
                long raw = Math.Min(OutputChunkSize, size - produced);
                if (position + raw > stored.Length)
                    return null;
                streams.Add((position, raw, raw, false));
                produced += raw;
                position = (position + raw + 15) & ~15L;
                continue;
            }
            var source = new ChunkSource(read, position, stored.Length - position);
            uint adler = 1;
            long inflated = 0;
            using (var zlib = new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true))
            {
                int count;
                while ((count = zlib.Read(buffer)) > 0)
                {
                    adler = Adler32(adler, buffer.AsSpan(0, count));
                    inflated += count;
                }
            }
            long length = FindExactEnd(read, position, source, adler);
            streams.Add((position, length, inflated, true));
            produced += inflated;
            position = (position + length + 15) & ~15L;
        }
        return produced == size ? streams : null;
    }

    /// <summary>
    /// A zlib stream of exactly <paramref name="length"/> bytes that inflates to <paramref name="data"/>, or null when none is
    /// found. The data comes first, deflated (trying each compression level until one leaves room) and sync-flushed, so it
    /// ends on a byte boundary with no final block; the room left is filled with empty blocks (stored blocks of no bytes,
    /// 5 bytes each, and fixed-Huffman blocks that hold only their end code, 10 bits), the last one final, then the
    /// Adler-32, exactly <paramref name="length"/> bytes from the start. The header is <c>78 DA</c>, as
    /// the game's streams have. Readers that inflate only the first bytes (to tell a file's type) still see data.
    /// </summary>
    /// <remarks>
    /// Given the <paramref name="original"/> stream of the same length, keeps it when it already inflates to the data;
    /// otherwise, when compressing the data afresh does not leave room (the game's compressor packs tighter than .NET's),
    /// codes the data with the original's own matches wherever they still hold and its blocks
    /// (<see cref="Rpf9Deflate.Recode"/>), which for data that changed in places comes out close to the original's size.
    /// </remarks>
    internal static byte[]? StreamOfLength(ReadOnlySpan<byte> data, long length, ReadOnlySpan<byte> original = default)
    {
        byte[] input = data.ToArray();
        var parsed = original.Length == length && length > 6 && IsHeader(original) ? Rpf9Deflate.Parse(original[2..]) : null;
        if (parsed != null && parsed.Output.Length != input.Length)
            parsed = null;
        if (parsed != null && parsed.Output.AsSpan().SequenceEqual(input))
            return original.ToArray();
        for (int level = 9; level >= 1; level--)
        {
            var deflated = new MemoryStream();
            deflated.Write([0x78, 0xDA]);
            byte[] body;
            using (var deflate = new DeflateStream(deflated, new ZLibCompressionOptions { CompressionLevel = level }, leaveOpen: true))
            {
                deflate.Write(input);
                deflate.Flush(); // a sync flush: byte-aligned, ending in an empty stored block, not final
                body = deflated.ToArray(); // (before the stream is disposed, which would add a final block)
            }
            if (Fill(body, body.Length * 8L, input, length) is { } fresh && InflatesTo(fresh, input))
                return fresh;
        }
        if (parsed == null)
            return null;
        var coded = Rpf9Deflate.Recode(parsed, input);
        return Fill([0x78, 0xDA, .. coded.Bytes], 16 + coded.Bits, input, length) is { } recoded && InflatesTo(recoded, input)
            ? recoded
            : null;
    }

    static bool InflatesTo(byte[] stream, byte[] data)
    {
        try
        {
            using var inflate = new ZLibStream(new MemoryStream(stream, writable: false), CompressionMode.Decompress);
            var output = new byte[data.Length + 1];
            int read = 0, count;
            while (read < output.Length && (count = inflate.Read(output, read, output.Length - read)) > 0)
                read += count;
            return read == data.Length && output.AsSpan(0, read).SequenceEqual(data);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    // `body` (the zlib header, then `bits` bits of deflate blocks, none final), empty blocks ending with a final one
    // filling the room, and the Adler-32 of the data: exactly `length` bytes, or null when there is no room.
    static byte[]? Fill(byte[] body, long bits, byte[] input, long length)
    {
        if (length < 4 || Ending(bits, length - 4) is not { } ending)
            return null;
        var output = new byte[length];
        body.AsSpan(0, (int)((bits + 7) / 8)).CopyTo(output);
        long bit = bits;
        // m fixed-Huffman blocks with only their end code: BFINAL 0, BTYPE 01 (low bit first), seven zero bits.
        for (int i = 0; i < ending.FixedBefore; i++, bit += 10)
            SetBit(output, bit + 1);
        // j stored blocks of no bytes: BFINAL 0, BTYPE 00, padding to the byte, LEN 0000, NLEN FFFF.
        for (long i = 0; i < ending.Stored; i++)
            bit = WriteEmptyStored(output, bit);
        for (int i = 0; i < ending.FixedAfter; i++, bit += 10)
        {
            if (i == ending.FixedAfter - 1 && !ending.FinalStored)
                SetBit(output, bit);
            SetBit(output, bit + 1);
        }
        if (ending.FinalStored)
        {
            SetBit(output, bit);
            WriteEmptyStored(output, bit);
        }
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan((int)length - 4), Adler32(1, input));
        return output;
    }

    // Empty blocks from bit `bits` up to exactly byte `end`, the last one final: m fixed-Huffman blocks (10 bits each),
    // j stored blocks of no bytes (3 bits, padding to the byte, then 4 bytes), then k fixed-Huffman blocks, the last one
    // final, or a final stored block. Null when none fits (fewer than 2 bytes from a byte boundary).
    static (int FixedBefore, long Stored, int FixedAfter, bool FinalStored)? Ending(long bits, long end)
    {
        static long Align(long bit) => (bit + 7) & ~7L;
        for (int before = 0; before < 8; before++)
            foreach (bool finalStored in new[] { false, true })
                for (int after = finalStored ? 0 : 1; after < 9; after++)
                {
                    long Finish(long bit)
                    {
                        bit += 10L * after;
                        return finalStored ? Align(bit + 3) + 32 : bit;
                    }
                    long start = bits + 10L * before;
                    if (Align(Finish(start)) / 8 == end)
                        return (before, 0, after, finalStored);
                    long left = end - Align(Finish(Align(start + 3) + 32)) / 8;
                    if (left >= 0 && left % 5 == 0)
                        return (before, 1 + left / 5, after, finalStored);
                }
        return null;
    }

    static void SetBit(byte[] output, long bit) => output[bit / 8] |= (byte)(1 << (int)(bit % 8));

    // A stored block of no bytes (BFINAL as already set, BTYPE 00, padding, LEN 0000, NLEN FFFF) at a bit; where it ends.
    static long WriteEmptyStored(byte[] output, long bit)
    {
        long at = (bit + 3 + 7) / 8;
        output[at + 2] = 0xFF;
        output[at + 3] = 0xFF;
        return (at + 4) * 8;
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
