using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Meta;

public enum PsoLayout { Unknown, GtaV, Rdr2 }

public static class PsoLayoutProbe
{
    /// <summary>Identifies the block map layout of a PSIN file without loading the data chunk.</summary>
    public static PsoLayout Detect(Stream input)
    {
        if (!input.CanSeek)
            return PsoLayout.Unknown;

        long originalPosition = input.Position;
        try
        {
            Span<byte> header = stackalloc byte[8];
            uint dataSize = 0;
            bool hasSchema = false;
            PsoLayout layout = PsoLayout.Unknown;
            while (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length)
            {
                long chunkStart = input.Position - header.Length;
                uint size = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
                if (size < header.Length || size > input.Length - chunkStart)
                    return PsoLayout.Unknown;

                var tag = header[..4];
                if (dataSize == 0)
                {
                    if (!tag.SequenceEqual("PSIN"u8) || size < 16)
                        return PsoLayout.Unknown;
                    dataSize = size;
                }
                else if (tag.SequenceEqual("PMAP"u8))
                {
                    layout = ReadMapLayout(input, chunkStart, size, dataSize);
                    if (layout == PsoLayout.Unknown)
                        return layout;
                }
                else if (size >= 24 && tag.SequenceEqual("PSCH"u8))
                {
                    input.ReadExactly(header[..4]);
                    uint count = BinaryPrimitives.ReadUInt32BigEndian(header);
                    hasSchema = count > 0 && count <= (size - 12) / 8;
                }

                if (hasSchema && layout != PsoLayout.Unknown)
                    return layout;
                input.Position = chunkStart + size;
            }
            return PsoLayout.Unknown;
        }
        finally
        {
            input.Position = originalPosition;
        }
    }

    static PsoLayout ReadMapLayout(Stream input, long chunkStart, uint size, uint dataSize)
    {
        const int entrySize = 16;
        // The PSO6 map adds eight header bytes. Both maps use 16-byte entries.
        int headerSize = (size % entrySize) switch { 0 => 16, 8 => 24, _ => 0 };
        if (headerSize == 0 || size < headerSize + entrySize)
            return PsoLayout.Unknown;

        Span<byte> row = stackalloc byte[entrySize];
        input.ReadExactly(row[..(headerSize - 8)]);
        uint rootIndex = BinaryPrimitives.ReadUInt32BigEndian(row);
        int count = BinaryPrimitives.ReadUInt16BigEndian(row[(headerSize == 16 ? 4 : 8)..]);
        if (size != headerSize + count * entrySize || rootIndex < 1 || rootIndex > count)
            return PsoLayout.Unknown;

        input.Position = chunkStart + headerSize + (rootIndex - 1) * entrySize;
        input.ReadExactly(row);
        uint offset = BinaryPrimitives.ReadUInt32BigEndian(row[4..]);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(row[12..]);
        if (offset < 8 || offset > dataSize || length == 0 || length > dataSize - offset)
            return PsoLayout.Unknown;
        return headerSize == 24 ? PsoLayout.Rdr2 : PsoLayout.GtaV;
    }
}
