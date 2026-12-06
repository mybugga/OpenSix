using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf8;

namespace OpenSix.Core.Resources;

/// <summary>
/// Builds a standalone PC RSC8 resource with a virtual segment. As in stock RDR2 resources, the blocks after the root
/// are sorted from the largest to the smallest with std::sort, so blocks of equal size keep the order that algorithm
/// leaves them in, and are packed into at most one large page of 64 KiB units and one small page. The first block
/// added is the resource root and always lands at virtual offset 0.
/// </summary>
public sealed class Rsc8Builder
{
    public sealed class Block
    {
        internal Block(byte[] data) => Data = data;

        public byte[] Data { get; }
        internal bool IsPageMap { get; init; }
        public int Offset { get; internal set; } = -1;
        public ulong Address => Rsc8Resource.VirtualBase + (ulong)Offset;
        internal int AlignedSize => (Data.Length + 15) & ~15;
    }

    // OpenIV's RDR2 writer keeps a resource in one small page up to this size (pgResourceWriterRDR3.PlaceBlocks).
    const int SmallPageLimit = 0xC000;
    const int LargePageUnit = 0x10000;
    const int PageMapSize = 0x20;

    readonly List<Block> blocks = [];
    readonly List<(Block From, int At, Block To)> pointers = [];

    public Block Add(byte[] data)
    {
        if (data.Length == 0)
            throw new ArgumentException("An RSC8 block needs at least one byte.", nameof(data));
        var block = new Block(data);
        blocks.Add(block);
        return block;
    }

    /// <summary>Adds the page map, whose page count is filled in when the resource is laid out.</summary>
    public Block AddPageMap()
    {
        var block = new Block(new byte[PageMapSize]) { IsPageMap = true };
        blocks.Add(block);
        return block;
    }

    /// <summary>Writes the address of <paramref name="to"/> as a 64-bit pointer at <paramref name="at"/> in <paramref name="from"/>.</summary>
    public void Pointer(Block from, int at, Block to) => pointers.Add((from, at, to));

    /// <summary>Lays out the blocks and returns the RSC8 file, compressed with Oodle when a library is given and DEFLATE otherwise.</summary>
    public byte[] Build(byte version, string? oodleLibrary = null)
    {
        if (blocks.Count == 0)
            throw new InvalidOperationException("An RSC8 resource needs a root block.");
        var (size, pages) = Arrange();
        var segment = new byte[size];
        foreach (var block in blocks.Where(block => block.IsPageMap))
            block.Data[8] = (byte)pages;
        foreach (var (from, at, to) in pointers)
            BinaryPrimitives.WriteUInt64LittleEndian(from.Data.AsSpan(at), to.Address);
        foreach (var block in blocks)
            block.Data.CopyTo(segment, block.Offset);
        return Write(version, segment, oodleLibrary);
    }

    (int Size, int Pages) Arrange()
    {
        // Sizes are compared after 16-byte alignment, which reproduces the order of stock language tables.
        var ordered = blocks.ToArray();
        IntroSort.Sort(ordered.AsSpan(1), static (a, b) => a.AlignedSize > b.AlignedSize);
        long total = ordered.Sum(block => (long)block.AlignedSize);
        if (total <= SmallPageLimit)
        {
            int position = 0;
            foreach (var block in ordered)
            {
                block.Offset = position;
                position += block.AlignedSize;
            }
            return (position, 1);
        }

        long large = Math.Max(LargePageUnit, total / LargePageUnit * LargePageUnit);
        while (true)
        {
            if (large > int.MaxValue - LargePageUnit)
                throw new InvalidDataException("The RSC8 resource is too large.");
            int position = 0;
            var remaining = new List<Block>();
            foreach (var block in ordered)
            {
                if (position + block.AlignedSize <= large)
                {
                    block.Offset = position;
                    position += block.AlignedSize;
                }
                else
                    remaining.Add(block);
            }
            int small = remaining.Sum(block => block.AlignedSize);
            if (small > SmallPageLimit)
            {
                large += LargePageUnit;
                continue;
            }
            position = (int)large;
            foreach (var block in remaining)
            {
                block.Offset = position;
                position += block.AlignedSize;
            }
            return (position, small == 0 ? 1 : 2);
        }
    }

    /// <summary>Writes an unencrypted, unsigned RSC8 file around a decoded virtual segment.</summary>
    public static byte[] Write(byte version, ReadOnlySpan<byte> virtualSegment, string? oodleLibrary = null)
    {
        if (virtualSegment.Length % 16 != 0)
            throw new ArgumentException("RSC8 segment sizes are multiples of 16 bytes.", nameof(virtualSegment));
        // The flags hold the version, the compressor ID minus one, no signature, and key tag 0 for an unencrypted body.
        int compressor = oodleLibrary != null ? 2 : 1;
        byte[] payload = virtualSegment.ToArray();
        byte[] body = oodleLibrary != null ? Rpf8Oodle.Encode(oodleLibrary, payload) : Deflate(payload);
        var file = new byte[16 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc8Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), version | (uint)((compressor - 1) & 0x1F) << 8);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)virtualSegment.Length | (uint)(version >> 4 & 0xF));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)(version & 0xF));
        body.CopyTo(file, 16);
        return file;
    }

    static byte[] Deflate(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(payload);
        return output.ToArray();
    }
}
