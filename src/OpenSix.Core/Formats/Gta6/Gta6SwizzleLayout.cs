using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The placement of a GTA VI texture's elements in the Xbox GPU's tiled memory, following AMD's address library
/// (GFX10 <c>ComputeSurfaceInfoMacroTiled</c>): each mip's elements in 4 KB or 64 KB blocks, the smallest mips packed
/// together in a tail block, and the mips in reverse order (tail first, mip 0 last). Array slices and cube faces follow one
/// another; a volume's depth is interleaved by slabs of the block's depth. Texture dictionaries use the 4 KB standard
/// swizzle (SW_4KB_S, or SW_4KB_S3 for volumes); the texture database (.ttpf) also uses 64 KB blocks, whose elements
/// follow the 64 KB display pattern (SW_64KB_D).
/// </summary>
internal sealed class Gta6SwizzleLayout
{
    // Element-index bit patterns within a block, least significant bit first, by bytes per element.
    static readonly Dictionary<int, string> Thin = new()
    {
        [1] = "x0 x1 x2 x3 y0 y1 y2 y3 y4 x4 y5 x5", [2] = "x0 x1 x2 y0 y1 y2 x3 y3 x4 y4 x5",
        [4] = "x0 x1 y0 y1 y2 x2 y3 x3 y4 x4", [8] = "x0 y0 y1 x1 x2 y2 x3 y3 x4", [16] = "y0 y1 x0 x1 y2 x2 y3 x3",
    };
    static readonly Dictionary<int, string> Thick = new()
    {
        [1] = "x0 x1 z0 y0 z1 y1 x2 z2 y2 x3 z3 y3", [2] = "x0 z0 y0 z1 y1 x1 z2 y2 x2 z3 y3",
        [4] = "x0 y0 z0 y1 x1 z1 y2 x2 z2 y3", [8] = "x0 z0 y0 x1 z1 y1 x2 z2 y2", [16] = "z0 y0 x0 z1 y1 x1 z2 y2",
    };
    static readonly Dictionary<int, string> Display64K = new()
    {
        [1] = "x0 x1 x2 y1 y0 y2 x3 y3 y4 x4 y5 x5 y6 x6 y7 x7", [2] = "x0 x1 x2 y0 y1 y2 x3 y3 x4 y4 x5 y5 x6 y6 x7",
        [4] = "x0 x1 y0 y1 y2 x2 y3 x3 y4 x4 y5 x5 y6 x6", [8] = "x0 y0 x1 x2 y1 y2 x3 y3 x4 y4 x5 y5 x6",
        [16] = "x0 y0 x1 y1 y2 x2 y3 x3 y4 x4 y5 x5",
    };

    sealed record Mip(int Width, int Height, int Depth, int Pitch, int Rows, long Offset, long Size, int TailX, int TailY, bool InTail);

    readonly int unit;
    readonly bool volume;
    readonly int blockSize, blockWidth, blockHeight, blockDepth;
    readonly int[] tableX, tableY, tableZ;
    readonly Mip[] mips;
    readonly long slab;

    public int FirstTailLevel { get; }
    public long SliceSize { get; }
    public long TotalSize { get; }

    /// <param name="tiles64K">64 KB blocks with the display pattern (thin surfaces only) instead of 4 KB standard ones.</param>
    public Gta6SwizzleLayout(int width, int height, int depth, int levels, int unit, bool compressed, bool volume, bool tiles64K = false)
    {
        if (!Thin.ContainsKey(unit))
            throw new InvalidDataException($"Elements of {unit} bytes have no swizzle pattern.");
        if (tiles64K && volume)
            throw new InvalidDataException("Volume textures in 64 KB blocks are not supported.");
        this.unit = unit;
        this.volume = volume;
        string[] bits = (volume ? Thick : tiles64K ? Display64K : Thin)[unit].Split(' ');
        tableX = Table(bits, 'x');
        tableY = Table(bits, 'y');
        tableZ = Table(bits, 'z');
        blockWidth = tableX.Length;
        blockHeight = tableY.Length;
        blockDepth = tableZ.Length;
        blockSize = tiles64K ? 0x10000 : 0x1000;

        // GetMipTailDim and GetMaxNumMipsInTail: log2(block size) - 4 mips for thin 64 KB surfaces, 8 for thin 4 KB, 5 for thick.
        int tailWidth = volume ? blockWidth : blockWidth >> 1, tailHeight = volume ? blockHeight >> 1 : blockHeight;
        int maxInTail = volume ? 5 : tiles64K ? 12 : 8;
        var sizes = new (int W, int H, int D)[levels];
        for (int i = 0; i < levels; i++)
        {
            int w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            sizes[i] = (compressed ? (w + 3) / 4 : w, compressed ? (h + 3) / 4 : h, volume ? Math.Max(1, depth >> i) : 1);
        }
        FirstTailLevel = levels;
        if (levels > 1)
            for (int i = 0; i < levels; i++)
                if (sizes[i].W <= tailWidth && sizes[i].H <= tailHeight && levels - i <= maxInTail)
                {
                    FirstTailLevel = i;
                    break;
                }

        mips = new Mip[levels];
        bool hasTail = FirstTailLevel < levels;
        for (int i = FirstTailLevel; i < levels; i++)
        {
            // A tail mip starts at a byte offset within the tail block; its first element is where the pattern puts that offset.
            int k = maxInTail - 1 - (i - FirstTailLevel);
            int placement = (k > 6 ? 16 << k : k << 8) / unit;
            int x = 0, y = 0;
            for (int position = 0; position < bits.Length; position++)
                if (((placement >> position) & 1) != 0)
                {
                    int bit = 1 << int.Parse(bits[position].AsSpan(1));
                    if (bits[position][0] == 'x')
                        x |= bit;
                    else if (bits[position][0] == 'y')
                        y |= bit;
                }
            mips[i] = new Mip(sizes[i].W, sizes[i].H, sizes[i].D, 0, 0, 0, blockSize, x, y, true);
        }
        if (!volume)
        {
            long offset = hasTail ? blockSize : 0;
            for (int i = FirstTailLevel - 1; i >= 0; i--)
            {
                int pitch = Align(sizes[i].W, blockWidth), rows = Align(sizes[i].H, blockHeight);
                long size = (long)pitch * rows * unit;
                mips[i] = new Mip(sizes[i].W, sizes[i].H, 1, pitch, rows, offset, size, 0, 0, false);
                offset += size;
            }
            SliceSize = offset;
            TotalSize = SliceSize * depth;
        }
        else
        {
            long chain = hasTail ? blockSize / blockDepth : 0;
            long macro = hasTail ? blockSize : 0;
            for (int i = FirstTailLevel - 1; i >= 0; i--)
            {
                int pitch = Align(sizes[i].W, blockWidth), rows = Align(sizes[i].H, blockHeight);
                mips[i] = new Mip(sizes[i].W, sizes[i].H, sizes[i].D, pitch, rows, macro, (long)pitch * rows * unit * blockDepth, 0, 0, false);
                chain += (long)pitch * rows * unit;
                macro += (long)pitch * rows * unit * blockDepth;
            }
            slab = chain * blockDepth;
            SliceSize = slab;
            TotalSize = chain * Align(depth, blockDepth);
        }
    }

    /// <summary>Where one mip of one array slice lies (offset and length in bytes), for a thin surface.</summary>
    public (long Offset, long Length) Range(int level, int slice)
    {
        if (volume)
            return (0, TotalSize);
        var mip = mips[level];
        return (slice * SliceSize + mip.Offset, mip.Size);
    }

    static int[] Table(string[] bits, char axis)
    {
        int count = bits.Count(bit => bit[0] == axis);
        var table = new int[1 << count];
        for (int value = 0; value < table.Length; value++)
            for (int position = 0; position < bits.Length; position++)
                if (bits[position][0] == axis && ((value >> int.Parse(bits[position].AsSpan(1))) & 1) != 0)
                    table[value] |= 1 << position;
        return table;
    }

    static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

    /// <summary>
    /// Places one mip of one array slice of a thin surface, given as linear rows of elements, into tiled memory: the
    /// reverse of <see cref="Read"/>. Padding elements are left as they are.
    /// </summary>
    public void Write(ReadOnlySpan<byte> source, int level, int slice, Span<byte> destination)
    {
        if (volume)
            throw new NotSupportedException("Writing volume textures is not supported.");
        var mip = mips[level];
        int rowBytes = mip.Width * unit;
        if (source.Length < (long)mip.Height * rowBytes)
            throw new ArgumentOutOfRangeException(nameof(source));
        long start;
        var columns = new long[mip.Width];
        var rows = new long[mip.Height];
        if (mip.InTail)
        {
            start = slice * SliceSize;
            for (int x = 0; x < columns.Length; x++)
                columns[x] = (long)tableX[x + mip.TailX] * unit;
            for (int y = 0; y < rows.Length; y++)
                rows[y] = (long)tableY[y + mip.TailY] * unit;
        }
        else
        {
            long blocksPerRow = mip.Pitch / blockWidth;
            long blockBytes = (long)blockWidth * blockHeight * unit;
            start = slice * SliceSize + mip.Offset;
            for (int x = 0; x < columns.Length; x++)
                columns[x] = x / blockWidth * blockBytes + (long)tableX[x % blockWidth] * unit;
            for (int y = 0; y < rows.Length; y++)
                rows[y] = y / blockHeight * blocksPerRow * blockBytes + (long)tableY[y % blockHeight] * unit;
        }
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < columns.Length; x++)
            {
                long at = start + rows[y] + columns[x];
                if (at < 0 || at + unit > destination.Length)
                    throw new ArgumentOutOfRangeException(nameof(destination), "A tiled element lies outside the texture data.");
                source.Slice(y * rowBytes + x * unit, unit).CopyTo(destination[(int)at..]);
            }
    }

    /// <summary>Copies one mip of one array slice (or one depth slice of a volume) into linear rows of elements.</summary>
    public void Read(ReadOnlySpan<byte> source, int level, int slice, int z, Span<byte> destination)
    {
        var mip = mips[level];
        if (mip.InTail && volume)
            throw new InvalidDataException("A volume's mip tail is not read yet.");
        int rowBytes = mip.Width * unit;
        int elementsPerBlock = blockWidth * blockHeight;
        if (destination.Length < (long)mip.Height * rowBytes)
            throw new ArgumentOutOfRangeException(nameof(destination));

        // The pattern's x, y and z bits are disjoint, so an element's byte offset is a part from its row plus a part from its
        // column: worked out once per row and column rather than per element.
        long start;
        var columns = new long[mip.Width];
        var rows = new long[mip.Height];
        if (mip.InTail)
        {
            start = slice * SliceSize;
            for (int x = 0; x < columns.Length; x++)
                columns[x] = (long)tableX[x + mip.TailX] * unit;
            for (int y = 0; y < rows.Length; y++)
                rows[y] = (long)tableY[y + mip.TailY] * unit;
        }
        else
        {
            long blocksPerRow = mip.Pitch / blockWidth;
            long blockBytes = volume ? blockSize : (long)elementsPerBlock * unit;
            start = volume ? (long)(z / blockDepth) * slab + mip.Offset + (long)tableZ[z % blockDepth] * unit
                : slice * SliceSize + mip.Offset;
            for (int x = 0; x < columns.Length; x++)
                columns[x] = x / blockWidth * blockBytes + (long)tableX[x % blockWidth] * unit;
            for (int y = 0; y < rows.Length; y++)
                rows[y] = y / blockHeight * blocksPerRow * blockBytes + (long)tableY[y % blockHeight] * unit;
        }
        long widest = 0;
        foreach (long column in columns)
            widest = Math.Max(widest, column);

        ref byte from = ref MemoryMarshal.GetReference(source);
        ref byte to = ref MemoryMarshal.GetReference(destination);
        for (int y = 0; y < rows.Length; y++)
        {
            long row = start + rows[y];
            if (row < 0 || row + widest > source.Length - unit)
                throw new ArgumentOutOfRangeException(nameof(source), "A tiled element lies outside the texture data.");
            ref byte line = ref Unsafe.Add(ref from, (nint)row);
            ref byte output = ref Unsafe.Add(ref to, (nint)((long)y * rowBytes));
            switch (unit)
            {
                case 16:
                    for (int x = 0; x < columns.Length; x++)
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, x * 16), Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref line, (nint)columns[x])));
                    break;
                case 8:
                    for (int x = 0; x < columns.Length; x++)
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, x * 8), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref line, (nint)columns[x])));
                    break;
                case 4:
                    for (int x = 0; x < columns.Length; x++)
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, x * 4), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref line, (nint)columns[x])));
                    break;
                case 2:
                    for (int x = 0; x < columns.Length; x++)
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, x * 2), Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref line, (nint)columns[x])));
                    break;
                default:
                    for (int x = 0; x < columns.Length; x++)
                        Unsafe.Add(ref output, x) = Unsafe.Add(ref line, (nint)columns[x]);
                    break;
            }
        }
    }
}
