using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Resources;

/// <summary>
/// Builds an RSC7 resource: blocks are packed into pages of the size classes RSC7 can describe, pointers between
/// blocks are fixed up, and the result is DEFLATE-compressed behind a 16-byte header.
/// The first virtual block added is the resource root and always lands at virtual offset 0.
/// </summary>
public sealed class Rsc7Builder
{
    public sealed class Block
    {
        internal Block(byte[] data, bool physical, int alignment)
        {
            Data = data;
            Physical = physical;
            Alignment = alignment;
        }

        public byte[] Data { get; set; }
        public bool Physical { get; }
        public int Alignment { get; }
        public long Offset { get; internal set; } = -1;
        public ulong Address => (Physical ? 0x60000000UL : 0x50000000UL) + (ulong)Offset;
    }

    public readonly record struct Layout(uint SystemFlags, uint GraphicsFlags, int SystemPages, int GraphicsPages, long SystemSize, long GraphicsSize);

    // Maximum page count per size class (class k = base << k), from the RSC7 flag bit widths.
    static readonly int[] MaxPages = [1, 1, 1, 1, 127, 63, 15, 3, 1];

    readonly List<Block> blocks = [];
    readonly List<(Block From, int At, Block To, long Addend)> pointers = [];

    public Block Add(byte[] data, bool physical = false, int alignment = 16)
    {
        var block = new Block(data, physical, alignment);
        blocks.Add(block);
        return block;
    }

    /// <summary>Writes the address of <paramref name="to"/> (plus an addend) as a 64-bit pointer at <paramref name="at"/> in <paramref name="from"/>.</summary>
    public void Pointer(Block from, int at, Block to, long addend = 0) => pointers.Add((from, at, to, addend));

    public Layout Arrange()
    {
        var (sysFlags, sysPages, sysSize) = ArrangeSegment(blocks.Where(b => !b.Physical).ToList(), rootFirst: true);
        var (gfxFlags, gfxPages, gfxSize) = ArrangeSegment(blocks.Where(b => b.Physical).ToList(), rootFirst: false);
        return new Layout(sysFlags, gfxFlags, sysPages, gfxPages, sysSize, gfxSize);
    }

    /// <summary>Lays the blocks out (if not done), fixes up pointers and returns the RSC7 file.</summary>
    public byte[] Build(int version, Layout layout)
    {
        var segment = new byte[layout.SystemSize + layout.GraphicsSize];
        foreach (var (from, at, to, addend) in pointers)
            BinaryPrimitives.WriteUInt64LittleEndian(from.Data.AsSpan(at), to.Address + (ulong)addend);
        foreach (var b in blocks)
            b.Data.CopyTo(segment, (b.Physical ? layout.SystemSize : 0) + b.Offset);

        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc7Resource.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], version);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], layout.SystemFlags | (uint)((version >> 4) & 0xF) << 28);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], layout.GraphicsFlags | (uint)(version & 0xF) << 28);
        output.Write(header);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(segment);
        return output.ToArray();
    }

    sealed class Page(int sizeClass, long capacity)
    {
        public int Class = sizeClass;
        public long Capacity = capacity;
        public long Used;
        public readonly List<(Block Block, long Position)> Items = [];
    }

    static long Align(long value, int alignment) => (value + alignment - 1) / alignment * alignment;

    static (uint Flags, int PageCount, long Size) ArrangeSegment(List<Block> segmentBlocks, bool rootFirst)
    {
        if (segmentBlocks.Count == 0)
            return (0, 0, 0);
        var root = rootFirst ? segmentBlocks[0] : null;
        var ordered = segmentBlocks.Where(b => b != root).OrderByDescending(b => b.Data.Length).ToList();
        if (root != null)
            ordered.Insert(0, root);
        long largest = segmentBlocks.Max(b => (long)b.Data.Length);

        for (int shift = 0; shift < 16; shift++)
        {
            long baseSize = 0x200L << shift;
            if (largest > baseSize << 8)
                continue;

            var pages = new List<Page>();
            foreach (var block in ordered)
            {
                var page = pages.FirstOrDefault(p => Align(p.Used, block.Alignment) + block.Data.Length <= p.Capacity);
                if (page == null)
                {
                    int k = 4;
                    while ((baseSize << k) < block.Data.Length)
                        k++;
                    page = new Page(k, baseSize << k);
                    pages.Add(page);
                }
                long position = Align(page.Used, block.Alignment);
                page.Items.Add((block, position));
                page.Used = position + block.Data.Length;
            }

            // Shrink pages to the smallest class that still holds their contents; classes 0-3 allow one page each.
            var used = new int[9];
            foreach (var page in pages.OrderBy(p => p.Used))
            {
                int k = 0;
                while ((baseSize << k) < page.Used || (k < 4 && used[k] >= MaxPages[k]))
                    k++;
                page.Class = Math.Min(k, page.Class);
                page.Capacity = baseSize << page.Class;
                used[page.Class]++;
            }

            // The root must sit at offset 0, i.e. in the first (largest) page.
            if (root != null)
            {
                var rootPage = pages[0];
                int maxClass = pages.Max(p => p.Class);
                if (rootPage.Class < maxClass)
                {
                    rootPage.Class = maxClass;
                    rootPage.Capacity = baseSize << maxClass;
                }
            }

            var counts = new int[9];
            foreach (var page in pages)
                counts[page.Class]++;
            if (Enumerable.Range(0, 9).Any(k => counts[k] > MaxPages[k]))
                continue;

            long offset = 0;
            foreach (var page in pages.OrderByDescending(p => p.Class).ThenBy(p => p == pages[0] && root != null ? 0 : 1))
            {
                foreach (var (block, position) in page.Items)
                    block.Offset = offset + position;
                offset += page.Capacity;
            }

            uint flags = (uint)shift
                | (uint)counts[8] << 4 | (uint)counts[7] << 5 | (uint)counts[6] << 7 | (uint)counts[5] << 11
                | (uint)counts[4] << 17 | (uint)counts[3] << 24 | (uint)counts[2] << 25 | (uint)counts[1] << 26 | (uint)counts[0] << 27;
            return (flags, pages.Count, offset);
        }
        throw new InvalidDataException("The resource is too large to fit in RSC7 pages.");
    }
}
