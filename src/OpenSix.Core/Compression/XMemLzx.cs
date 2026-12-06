using System.Buffers.Binary;

namespace OpenSix.Core.Compression;

/// <summary>Decodes the 64 KiB-window LZX stream used by Xbox 360 RPF7.</summary>
internal static class XMemLzx
{
    const int FrameSize = 0x8000;
    const int WindowSize = 0x10000;
    const int LiteralCount = 256;
    const int LengthCount = 249;

    public static byte[] Inflate(ReadOnlySpan<byte> source, uint expectedSize)
    {
        if (expectedSize > Array.MaxLength)
            throw new InvalidDataException("The Xbox 360 XMem output exceeds the supported size.");

        int size = (int)expectedSize;
        // Check the framed output size before allocating from an archive-supplied size field.
        var remaining = source;
        int total = 0;
        while (total < size)
            total += ReadFrame(ref remaining, size - total).OutputSize;
        // An XMem stream can end with a zero terminator after its last frame.
        if (remaining.Length > 5 || remaining.IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("The Xbox 360 XMem stream continues beyond the expected size.");

        var output = new byte[size];
        var decoder = new Decoder(output);
        while (decoder.Written < size)
        {
            var frame = ReadFrame(ref source, size - decoder.Written);
            decoder.DecodeFrame(frame.Data, frame.OutputSize);
        }
        decoder.Complete();
        return output;
    }

    static Frame ReadFrame(ref ReadOnlySpan<byte> source, int remainingOutput)
    {
        if (source.Length < 2)
            throw new InvalidDataException("The Xbox 360 XMem frame header is truncated.");

        bool extended = source[0] == 0xff;
        int headerSize = extended ? 5 : 2;
        if (source.Length < headerSize)
            throw new InvalidDataException("The Xbox 360 XMem frame header is truncated.");

        int outputSize = extended ? BinaryPrimitives.ReadUInt16BigEndian(source[1..]) : FrameSize;
        int packedSize = BinaryPrimitives.ReadUInt16BigEndian(source[(headerSize - 2)..]);
        if (outputSize == 0 || outputSize > FrameSize || outputSize > remainingOutput ||
            packedSize == 0 || packedSize > source.Length - headerSize)
            throw new InvalidDataException("The Xbox 360 XMem frame has an invalid size.");

        var frame = new Frame(source.Slice(headerSize, packedSize), outputSize);
        source = source[(headerSize + packedSize)..];
        return frame;
    }

    readonly ref struct Frame(ReadOnlySpan<byte> data, int outputSize)
    {
        public readonly ReadOnlySpan<byte> Data = data;
        public readonly int OutputSize = outputSize;
    }

    enum BlockType { Verbatim = 1, Aligned = 2, Uncompressed = 3 }

    sealed class Decoder(byte[] output)
    {
        readonly byte[] mainLengths = new byte[LiteralCount + 32 * 8];
        readonly byte[] lengthLengths = new byte[LengthCount];
        readonly int[] recentOffsets = [1, 1, 1];
        readonly List<(int Start, int Size)> translatedFrames = [];
        Huffman main = null!;
        Huffman lengths = null!;
        Huffman aligned = null!;
        BlockType blockType;
        int blockRemaining;
        int translationSize;
        bool translationStarted;
        int frameCount;

        public int Written { get; private set; }

        public void DecodeFrame(ReadOnlySpan<byte> frame, int outputSize)
        {
            var bits = new FrameBits(frame);
            if (frameCount == 0 && bits.Read(1) != 0)
                translationSize = (bits.Read(16) << 16) | bits.Read(16);

            int start = Written;
            int end = start + outputSize;
            while (Written < end)
            {
                // XMem starts the next block directly after raw bytes, even after an odd-sized block.
                if (blockRemaining == 0)
                    ReadBlock(ref bits);

                int run = Math.Min(blockRemaining, end - Written);
                if (blockType == BlockType.Uncompressed)
                {
                    bits.ReadBytes(run).CopyTo(output.AsSpan(Written, run));
                    Written += run;
                }
                else
                {
                    int runEnd = Written + run;
                    while (Written < runEnd)
                        ReadSymbol(ref bits, runEnd);
                }
                blockRemaining -= run;
            }

            bits.CompleteFrame();
            if (translationStarted && translationSize > 0 && frameCount < 32768)
                translatedFrames.Add((start, outputSize));
            frameCount++;
        }

        void ReadBlock(ref FrameBits bits)
        {
            blockType = (BlockType)bits.Read(3);
            blockRemaining = (bits.Read(16) << 8) | bits.Read(8);
            if (blockRemaining == 0 || blockRemaining > output.Length - Written)
                throw new InvalidDataException("The Xbox 360 LZX block has an invalid size.");

            switch (blockType)
            {
                case BlockType.Uncompressed:
                    bits.BeginUncompressedBlock();
                    for (int i = 0; i < recentOffsets.Length; i++)
                    {
                        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(bits.ReadBytes(4));
                        if (offset is 0 or > WindowSize)
                            throw new InvalidDataException("The Xbox 360 LZX block has an invalid recent match offset.");
                        recentOffsets[i] = (int)offset;
                    }
                    translationStarted = true;
                    break;
                case BlockType.Aligned:
                    Span<byte> alignedLengths = stackalloc byte[8];
                    for (int i = 0; i < alignedLengths.Length; i++)
                        alignedLengths[i] = (byte)bits.Read(3);
                    aligned = new Huffman(alignedLengths);
                    goto case BlockType.Verbatim;
                case BlockType.Verbatim:
                    ReadLengths(ref bits, mainLengths.AsSpan(0, LiteralCount));
                    ReadLengths(ref bits, mainLengths.AsSpan(LiteralCount));
                    ReadLengths(ref bits, lengthLengths);
                    main = new Huffman(mainLengths);
                    lengths = new Huffman(lengthLengths);
                    translationStarted |= mainLengths[0xe8] != 0;
                    break;
                default:
                    throw new InvalidDataException("The Xbox 360 LZX block type is invalid.");
            }
        }

        void ReadSymbol(ref FrameBits bits, int runEnd)
        {
            int symbol = main.Decode(ref bits);
            if (symbol < LiteralCount)
            {
                output[Written++] = (byte)symbol;
                return;
            }

            int match = symbol - LiteralCount;
            int length = (match & 7) + 2;
            if (length == 9)
                length += lengths.Decode(ref bits);
            int offset = ReadOffset(ref bits, match >> 3);
            if (length > runEnd - Written || offset > Written)
                throw new InvalidDataException("The Xbox 360 LZX match exceeds its data range.");

            int end = Written + length;
            for (; Written < end; Written++)
                output[Written] = output[Written - offset];
        }

        int ReadOffset(ref FrameBits bits, int slot)
        {
            if (slot < 3)
            {
                int recent = recentOffsets[slot];
                recentOffsets[slot] = recentOffsets[0];
                recentOffsets[0] = recent;
                return recent;
            }

            int extra = (slot >> 1) - 1;
            int offset = ((2 + (slot & 1)) << extra) - 2;
            offset += blockType == BlockType.Aligned && extra >= 3
                ? (bits.Read(extra - 3) << 3) + aligned.Decode(ref bits)
                : bits.Read(extra);
            recentOffsets[2] = recentOffsets[1];
            recentOffsets[1] = recentOffsets[0];
            recentOffsets[0] = offset;
            return offset;
        }

        static void ReadLengths(ref FrameBits bits, Span<byte> lengths)
        {
            Span<byte> codes = stackalloc byte[20];
            for (int i = 0; i < codes.Length; i++)
                codes[i] = (byte)bits.Read(4);
            var pretree = new Huffman(codes);

            for (int index = 0; index < lengths.Length;)
            {
                int symbol = pretree.Decode(ref bits);
                int count = 1;
                byte length = 0;
                switch (symbol)
                {
                    case 17: count = 4 + bits.Read(4); break;
                    case 18: count = 20 + bits.Read(5); break;
                    case 19:
                        count = 4 + bits.Read(1);
                        symbol = pretree.Decode(ref bits);
                        if (symbol > 16)
                            throw new InvalidDataException("The Xbox 360 LZX tree length delta is invalid.");
                        goto default;
                    default:
                        length = (byte)((lengths[index] - symbol + 17) % 17);
                        break;
                }

                if (count > lengths.Length - index)
                    throw new InvalidDataException("The Xbox 360 LZX tree lengths exceed their table.");

                lengths.Slice(index, count).Fill(length);
                index += count;
            }
        }

        public void Complete()
        {
            // Match history must retain the preprocessed bytes until the last frame has been decoded.
            foreach (var (start, size) in translatedFrames)
            {
                for (int i = start; i < start + size - 10; i++)
                {
                    if (output[i] != 0xe8)
                        continue;

                    var operand = output.AsSpan(i + 1, 4);
                    int absolute = BinaryPrimitives.ReadInt32LittleEndian(operand);
                    if (absolute >= -i && absolute < translationSize)
                        BinaryPrimitives.WriteInt32LittleEndian(operand, absolute >= 0 ? absolute - i : absolute + translationSize);
                    i += 4;
                }
            }
        }
    }

    sealed class Huffman
    {
        readonly int[] counts = new int[17];
        readonly int[] symbols;

        public Huffman(ReadOnlySpan<byte> lengths)
        {
            symbols = new int[lengths.Length];
            foreach (byte length in lengths)
                counts[length]++;
            counts[0] = 0;

            Span<int> offsets = stackalloc int[17];
            offsets[1] = 0;
            int free = 1;
            for (int length = 1; length < counts.Length; length++)
            {
                free = (free << 1) - counts[length];
                if (free < 0)
                    throw new InvalidDataException("The Xbox 360 LZX Huffman table is over-subscribed.");
                if (length + 1 < counts.Length)
                    offsets[length + 1] = offsets[length] + counts[length];
            }
            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                byte length = lengths[symbol];
                if (length != 0)
                    symbols[offsets[length]++] = symbol;
            }
        }

        public int Decode(ref FrameBits bits)
        {
            int code = 0, first = 0, offset = 0;
            for (int length = 1; length < counts.Length; length++)
            {
                code = (code << 1) + bits.Read(1);
                int relative = code - first;
                if ((uint)relative < (uint)counts[length])
                    return symbols[offset + relative];
                first = (first + counts[length]) << 1;
                offset += counts[length];
            }
            throw new InvalidDataException("The Xbox 360 LZX Huffman code is invalid.");
        }
    }

    // LZX presents each little-endian 16-bit word most-significant-bit first.
    ref struct FrameBits(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        int word;
        int remaining;

        public int Read(int count)
        {
            int value = 0;
            while (count > 0)
            {
                if (remaining == 0)
                {
                    word = BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(2));
                    remaining = 16;
                }
                int take = Math.Min(count, remaining);
                remaining -= take;
                value = (value << take) | ((word >> remaining) & ((1 << take) - 1));
                count -= take;
            }
            return value;
        }

        public void BeginUncompressedBlock()
        {
            // Stored-block headers use one to sixteen padding bits even when the header ends on a word boundary.
            if (remaining == 0)
                ReadBytes(2);
            remaining = 0;
        }

        public void CompleteFrame()
        {
            // Any unread alignment bits in the last word are discarded at the frame boundary.
            if (!data.IsEmpty)
                throw new InvalidDataException("The Xbox 360 LZX frame contains data beyond its declared output.");
        }

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count > data.Length)
                throw new InvalidDataException("The Xbox 360 LZX frame is truncated.");
            var bytes = data[..count];
            data = data[count..];
            return bytes;
        }
    }
}
