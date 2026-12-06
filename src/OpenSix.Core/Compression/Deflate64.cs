namespace OpenSix.Core.Compression;

/// <summary>
/// Inflates Deflate64 ("Enhanced Deflate"): DEFLATE (RFC 1951) with a 64 KB window, length code 285 meaning 3 plus a
/// 16-bit extra value, and distance codes 30 and 31 (14 extra bits). A few GTA V resources are stored this way; .NET
/// decodes Deflate64 only inside ZIP files.
/// </summary>
internal static class Deflate64
{
    static readonly int[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 3];
    static readonly int[] LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 16];
    static readonly int[] DistanceBase =
    [
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145,
        8193, 12289, 16385, 24577, 32769, 49153,
    ];
    static readonly int[] DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14];
    static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    static readonly Huffman FixedLiterals = new(Enumerable.Range(0, 288).Select(s => (byte)(s < 144 ? 8 : s < 256 ? 9 : s < 280 ? 7 : 8)).ToArray());
    static readonly Huffman FixedDistances = new(Enumerable.Repeat((byte)5, 32).ToArray());

    /// <summary>
    /// Inflates as many bytes as fit in <paramref name="output"/> and returns the number written.
    /// RSC7 page flags give the length to read, even when the last match extends beyond those pages.
    /// </summary>
    public static int Inflate(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var bits = new BitReader(input);
        int written = 0;
        bool last;
        do
        {
            last = bits.Read(1) == 1;
            switch (bits.Read(2))
            {
                case 0:
                    bits.AlignToByte();
                    int length = bits.Read(16);
                    if ((bits.Read(16) ^ 0xFFFF) != length)
                        throw new InvalidDataException("Corrupt stored block.");
                    length = Math.Min(length, output.Length - written);
                    bits.CopyBytes(output.Slice(written, length));
                    written += length;
                    break;
                case 1:
                    written = InflateBlock(ref bits, FixedLiterals, FixedDistances, output, written);
                    break;
                case 2:
                    var (literals, distances) = ReadDynamicCodes(ref bits);
                    written = InflateBlock(ref bits, literals, distances, output, written);
                    break;
                default:
                    throw new InvalidDataException("Invalid block type.");
            }
        }
        while (!last && written < output.Length);
        return written;
    }

    static int InflateBlock(ref BitReader bits, Huffman literals, Huffman distances, Span<byte> output, int written)
    {
        while (written < output.Length)
        {
            int symbol = literals.Decode(ref bits);
            if (symbol < 256)
            {
                output[written++] = (byte)symbol;
                continue;
            }
            if (symbol == 256)
                return written;
            symbol -= 257;
            if (symbol >= LengthBase.Length)
                throw new InvalidDataException("Invalid length code.");
            int length = Math.Min(LengthBase[symbol] + bits.Read(LengthExtra[symbol]), output.Length - written);
            int code = distances.Decode(ref bits);
            if (code >= DistanceBase.Length)
                throw new InvalidDataException("Invalid distance code.");
            int distance = DistanceBase[code] + bits.Read(DistanceExtra[code]);
            // The window starts out filled with zeros: the game files compressed this way refer to bytes before
            // the start of the data to repeat zeros. Byte by byte, as the source may overlap the bytes being written.
            for (int i = 0; i < length; i++)
            {
                int source = written - distance + i;
                output[written + i] = source < 0 ? (byte)0 : output[source];
            }
            written += length;
        }
        return written;
    }

    static (Huffman Literals, Huffman Distances) ReadDynamicCodes(ref BitReader bits)
    {
        int literalCount = bits.Read(5) + 257;
        int distanceCount = bits.Read(5) + 1;
        int codeLengthCount = bits.Read(4) + 4;
        if (literalCount > 286)
            throw new InvalidDataException("Too many literal/length codes.");

        Span<byte> codeLengthLengths = stackalloc byte[19];
        codeLengthLengths.Clear();
        for (int i = 0; i < codeLengthCount; i++)
            codeLengthLengths[CodeLengthOrder[i]] = (byte)bits.Read(3);
        var codeLengths = new Huffman(codeLengthLengths);

        var lengths = new byte[literalCount + distanceCount];
        for (int i = 0; i < lengths.Length;)
        {
            int symbol = codeLengths.Decode(ref bits);
            if (symbol < 16)
            {
                lengths[i++] = (byte)symbol;
                continue;
            }
            byte value = 0;
            int repeat;
            if (symbol == 16)
            {
                if (i == 0)
                    throw new InvalidDataException("A repeat code has nothing to repeat.");
                value = lengths[i - 1];
                repeat = 3 + bits.Read(2);
            }
            else if (symbol == 17)
                repeat = 3 + bits.Read(3);
            else
                repeat = 11 + bits.Read(7);
            if (i + repeat > lengths.Length)
                throw new InvalidDataException("Code lengths overflow their table.");
            lengths.AsSpan(i, repeat).Fill(value);
            i += repeat;
        }
        if (lengths[256] == 0)
            throw new InvalidDataException("The block has no end-of-block code.");
        return (new Huffman(lengths.AsSpan(0, literalCount)), new Huffman(lengths.AsSpan(literalCount)));
    }

    /// <summary>A canonical Huffman code, decoded one bit at a time from the shortest codes up.</summary>
    sealed class Huffman
    {
        readonly int[] counts = new int[16];
        readonly int[] symbols;

        public Huffman(ReadOnlySpan<byte> lengths)
        {
            symbols = new int[lengths.Length];
            foreach (var length in lengths)
                counts[length]++;
            counts[0] = 0;
            int available = 1;
            for (int length = 1; length < 16; length++)
            {
                available = (available << 1) - counts[length];
                if (available < 0)
                    throw new InvalidDataException("Over-subscribed Huffman code.");
            }
            var next = new int[16];
            for (int length = 1; length < 15; length++)
                next[length + 1] = next[length] + counts[length];
            for (int symbol = 0; symbol < lengths.Length; symbol++)
                if (lengths[symbol] != 0)
                    symbols[next[lengths[symbol]]++] = symbol;
        }

        public int Decode(ref BitReader bits)
        {
            int code = 0, first = 0, index = 0;
            for (int length = 1; length < 16; length++)
            {
                code |= bits.Read(1);
                int count = counts[length];
                if (code - first < count)
                    return symbols[index + code - first];
                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }
            throw new InvalidDataException("Invalid Huffman code.");
        }
    }

    /// <summary>Reads bits least significant first, as DEFLATE stores them.</summary>
    ref struct BitReader
    {
        readonly ReadOnlySpan<byte> data;
        int position;
        uint buffer;
        int count;

        public BitReader(ReadOnlySpan<byte> data) => this.data = data;

        public int Read(int bits)
        {
            while (count < bits)
            {
                if (position >= data.Length)
                    throw new InvalidDataException("The compressed data ended early.");
                buffer |= (uint)data[position++] << count;
                count += 8;
            }
            int value = (int)(buffer & ((1u << bits) - 1));
            buffer >>= bits;
            count -= bits;
            return value;
        }

        /// <summary>Drops the rest of the current byte (only whole bytes are ever buffered ahead).</summary>
        public void AlignToByte()
        {
            buffer = 0;
            count = 0;
        }

        public void CopyBytes(Span<byte> destination)
        {
            if (destination.Length > data.Length - position)
                throw new InvalidDataException("The compressed data ended early.");
            data.Slice(position, destination.Length).CopyTo(destination);
            position += destination.Length;
        }
    }
}
