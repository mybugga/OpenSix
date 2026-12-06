using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>One texture of a GTA VI texture database file, as its index describes it.</summary>
/// <param name="Hash">MurmurHash3 (x64, first 64 bits) of the texture's name in lower case, as drawables refer to it.</param>
/// <param name="Dimension">1 for a 2D texture or array, 2 for a cube map, 3 for a volume.</param>
/// <param name="Tiles64K">The data uses 64 KB blocks (swizzle mode 9) rather than 4 KB ones (mode 5).</param>
/// <param name="Page">The first 4 KB page of the texture's data in the file's virtual space.</param>
public sealed record Gta6PackedTexture(int Index, ulong Hash, int Width, int Height, int Levels, int Depth, int Dimension,
    bool IsArray, byte DxgiFormat, bool Tiles64K, long Page);

/// <summary>
/// A GTA VI (Xbox Series) texture database file (<c>data/ttdb/**/*.ttpf</c>, magic <c>RDS5</c>): a paged virtual file whose
/// 4 KB pages are stored in blocks, mostly zlib-compressed. Page 0 holds the index (<c>ETPF</c>): a 16-byte description of
/// every texture and the textures' name hashes, sorted. The pixel data is laid out for the GPU as in texture dictionaries.
/// Blocks the game decompresses with the Xbox's BCPack hardware codec are not decoded; a texture whose largest mips are
/// in one is read from its largest mip that is not. Only the index is read when the file is opened.
/// </summary>
public sealed class Gta6TexturePack
{
    const uint Magic = 0x35534452, IndexMagic = 0x46505445; // "RDS5", "ETPF"
    const int PageSize = 4096;
    const int StoredCodec = 0, ZlibCodec = 0x20;

    readonly long[] blockPages, blockOffsets;
    readonly int[] blockCodecs, blockPadding;
    readonly ulong[] hashes, descriptions;

    public string Path { get; }
    public IReadOnlyList<Gta6PackedTexture> Textures { get; }

    Gta6TexturePack(string path, long[] pages, long[] offsets, int[] codecs, int[] padding, Stream stream)
    {
        Path = path;
        blockPages = pages;
        blockOffsets = offsets;
        blockCodecs = codecs;
        blockPadding = padding;
        var head = ReadPages(stream, 0, 1, out _);
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != IndexMagic)
            throw new InvalidDataException("The texture database has no texture index.");
        if ((head[5] & 2) == 0)
            throw new InvalidDataException("The texture database's index has no name hashes.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(8));
        if (count is < 0 or > 1 << 20)
            throw new InvalidDataException("The texture database's index is too large.");
        long indexSize = 16 + count * 24L;
        var index = ReadPages(stream, 0, (int)((indexSize + PageSize - 1) / PageSize), out _);
        // Kept packed: an install has some 357,000 textures, and only a few are described at a time.
        descriptions = new ulong[count * 2];
        hashes = new ulong[count];
        for (int i = 0; i < count * 2; i++)
            descriptions[i] = BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(16 + i * 8));
        for (int i = 0; i < count; i++)
            hashes[i] = BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(16 + count * 16 + i * 8));
        Textures = new TextureList(this);
    }

    sealed class TextureList(Gta6TexturePack pack) : IReadOnlyList<Gta6PackedTexture>
    {
        public Gta6PackedTexture this[int index] => Describe(index, pack.hashes[index], pack.descriptions[index * 2], pack.descriptions[index * 2 + 1]);
        public int Count => pack.hashes.Length;
        public IEnumerator<Gta6PackedTexture> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Reads the file's block table and texture index.</summary>
    public static Gta6TexturePack Open(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        Span<byte> header = stackalloc byte[16];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
            throw new InvalidDataException("The file is not a GTA VI texture database (RDS5).");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (count is < 2 or > 1 << 24 || 16 + count * 8L > stream.Length)
            throw new InvalidDataException("The texture database's block table is damaged.");
        var table = new byte[count * 8];
        stream.ReadExactly(table);
        // Each row: bits 0-23 the file offset / 256, 24-29 the codec, 30-51 the first virtual page, 52-63 the padding after
        // the compressed data. The last row ends the table: its offset is the end of the data and its page the page count.
        var pages = new long[count];
        var offsets = new long[count];
        var codecs = new int[count];
        var padding = new int[count];
        int rows = 0;
        for (int i = 0; i < count; i++)
        {
            ulong row = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(i * 8));
            if (row == 0 && i > 0)
                break;
            offsets[i] = (long)(row & 0xFFFFFF) * 256;
            codecs[i] = (int)(row >> 24) & 0x3F;
            pages[i] = (long)(row >> 30) & 0x3FFFFF;
            padding[i] = (int)(row >> 52);
            if (i > 0 && (pages[i] < pages[i - 1] || offsets[i] < offsets[i - 1] || offsets[i] > stream.Length))
                throw new InvalidDataException("The texture database's block table is out of order.");
            rows++;
        }
        if (rows < 2)
            throw new InvalidDataException("The texture database has no data blocks.");
        return new Gta6TexturePack(path, pages[..rows], offsets[..rows], codecs[..rows], padding[..rows], stream);
    }

    /// <summary>Whether <paramref name="header"/> starts a texture database file.</summary>
    public static bool IsTexturePack(ReadOnlySpan<byte> header) =>
        header.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic;

    /// <summary>The texture with this name hash, or null.</summary>
    public Gta6PackedTexture? Find(ulong hash)
    {
        int index = Array.BinarySearch(hashes, hash);
        return index >= 0 ? Textures[index] : null;
    }

    /// <summary>Name hashes, in index order (sorted).</summary>
    public IReadOnlyList<ulong> Hashes => hashes;

    // a: 0-13 width - 1, 14-27 height - 1, 28-31 mips kept with the tail, 32-34 mips streamed on their own (the mip count is
    // their sum), 35-41 DXGI format, 42-52 depth - 1, 53-54 dimension, 55 array, 56-58 streaming layout. b: 0-20 first page,
    // 21-40 the sizes of the streamed parts, 51-52 streaming layout. The game uses 64 KB blocks when both layouts are zero.
    static Gta6PackedTexture Describe(int index, ulong hash, ulong a, ulong b) => new(
        index, hash,
        Width: (int)(a & 0x3FFF) + 1,
        Height: (int)((a >> 14) & 0x3FFF) + 1,
        Levels: (int)((a >> 28) & 0xF) + (int)((a >> 32) & 7),
        Depth: (int)((a >> 42) & 0x7FF) + 1,
        Dimension: (int)((a >> 53) & 3),
        IsArray: ((a >> 55) & 1) != 0,
        DxgiFormat: (byte)((a >> 35) & 0x7F),
        Tiles64K: ((a >> 56) & 7) == 0 && ((b >> 51) & 3) == 0,
        Page: (long)(b & 0x1FFFFF));

    /// <summary>
    /// Decodes a texture into the linear mip chains the texture viewer shows. Mips larger than <paramref name="maxSize"/>
    /// pixels (when positive) are skipped, as are mips stored in BCPack blocks; the texture then starts at the largest one
    /// read, and <paramref name="firstLevel"/> says which.
    /// </summary>
    public Texture ReadTexture(Gta6PackedTexture entry, string name, out int firstLevel, int maxSize = 0)
    {
        if (entry.Dimension is < 1 or > 3)
            throw new InvalidDataException($"{name} uses an unsupported texture dimension {entry.Dimension}.");
        if (entry.Dimension == 2)
            throw new InvalidDataException($"{name} is a cube map, whose layout in the texture database is not known yet.");
        if (entry.Levels is < 1 or > 15)
            throw new InvalidDataException($"{name} has an invalid mip count.");
        var format = entry.DxgiFormat is 95 or 96 ? TextureFormat.BC6H : TextureDictionary.FromDxgi(entry.DxgiFormat, name);
        var probe = new Texture { Name = name, Width = 1, Height = 1, Levels = 1, Stride = 0, Format = format, Data = [] };
        bool compressed = probe.IsBlockCompressed;
        int unit = compressed ? probe.BlockSize : probe.BytesPerPixel;
        if (unit == 0)
            throw new InvalidDataException($"{name} uses DXGI format {entry.DxgiFormat}, which OpenSix does not read.");
        bool volume = entry.Dimension == 3;
        var layout = new Gta6SwizzleLayout(entry.Width, entry.Height, entry.Depth, entry.Levels, unit, compressed, volume, entry.Tiles64K);
        int slices = volume ? 1 : entry.Depth;
        int lastLevel = volume ? layout.FirstTailLevel : entry.Levels;
        if (lastLevel == 0)
            throw new InvalidDataException($"{name} is a volume texture held entirely in a mip tail, which OpenSix does not read yet.");

        int first = 0;
        while (maxSize > 0 && first < lastLevel - 1 && Math.Max(entry.Width, entry.Height) >> first > maxSize)
            first++;
        // Read everything from the start of the texture to the end of the first wanted mip of the last slice: the smaller mips
        // come before it, and slices follow one another.
        var (lastOffset, lastLength) = layout.Range(first, slices - 1);
        long bytes = volume ? layout.TotalSize : lastOffset + lastLength;
        using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var data = ReadPages(stream, entry.Page, checked((int)((bytes + PageSize - 1) / PageSize)), out var unread);
        while (first < lastLevel && !LevelIsRead(layout, first, slices, volume, unread))
            first++;
        if (first == lastLevel)
            throw new InvalidDataException($"{name} is stored with the Xbox's BCPack codec, which OpenSix does not decode.");

        int width = Math.Max(1, entry.Width >> first), height = Math.Max(1, entry.Height >> first);
        var texture = new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = lastLevel - first,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            SurfaceCount = volume ? 1 : entry.Depth,
            VolumeDepth = volume ? Math.Max(1, entry.Depth >> first) : 0,
            DxgiFormat = entry.DxgiFormat,
            Data = [],
        };
        var linear = new byte[texture.GetLevelOffset(texture.Levels) * (volume ? 1 : entry.Depth)];
        for (int level = 0; level < texture.Levels; level++)
            for (int surface = 0; surface < texture.GetSurfaceCount(level); surface++)
                layout.Read(data, first + level, volume ? 0 : surface, volume ? surface : 0,
                    linear.AsSpan(texture.GetLevelOffset(level, surface), texture.GetLevelSize(level)));
        firstLevel = first;
        return texture with { Data = linear };
    }

    static bool LevelIsRead(Gta6SwizzleLayout layout, int level, int slices, bool volume, List<(long Start, long End)> unread)
    {
        if (unread.Count == 0)
            return true;
        if (volume)
            return false;
        for (int slice = 0; slice < slices; slice++)
        {
            var (offset, length) = layout.Range(level, slice);
            foreach (var (start, end) in unread)
                if (offset < end && start < offset + length)
                    return false;
        }
        return true;
    }

    /// <summary>
    /// Reads <paramref name="count"/> virtual pages from <paramref name="first"/>. Pages in blocks of codecs OpenSix does not
    /// decode are left zero and reported in <paramref name="unread"/> as byte ranges of the result.
    /// </summary>
    byte[] ReadPages(Stream stream, long first, int count, out List<(long Start, long End)> unread)
    {
        unread = [];
        var output = new byte[(long)count * PageSize];
        long end = first + count;
        int block = Array.BinarySearch(blockPages, first);
        if (block < 0)
            block = ~block - 1;
        if (block < 0 || end > blockPages[^1])
            throw new InvalidDataException("The texture lies outside the texture database's data.");
        for (; block < blockPages.Length - 1 && blockPages[block] < end; block++)
        {
            long blockFirst = blockPages[block], blockEnd = blockPages[block + 1];
            if (blockEnd <= first)
                continue;
            long copyFirst = Math.Max(first, blockFirst), copyEnd = Math.Min(end, blockEnd);
            int codec = blockCodecs[block];
            if (codec is not (StoredCodec or ZlibCodec))
            {
                unread.Add(((copyFirst - first) * PageSize, (copyEnd - first) * PageSize));
                continue;
            }
            byte[] pages = ReadBlock(stream, block);
            pages.AsSpan((int)((copyFirst - blockFirst) * PageSize), (int)((copyEnd - copyFirst) * PageSize))
                .CopyTo(output.AsSpan((int)((copyFirst - first) * PageSize)));
        }
        return output;
    }

    byte[] ReadBlock(Stream stream, int block)
    {
        long size = (blockPages[block + 1] - blockPages[block]) * PageSize;
        long stored = blockOffsets[block + 1] - blockOffsets[block] - blockPadding[block];
        if (size > 1 << 28 || stored < 0 || stored > 1 << 28)
            throw new InvalidDataException("A texture database block is too large.");
        var input = new byte[stored];
        stream.Position = blockOffsets[block];
        stream.ReadExactly(input);
        if (blockCodecs[block] == StoredCodec)
        {
            if (stored < size)
                Array.Resize(ref input, (int)size);
            return input;
        }
        var output = new byte[size];
        using var inflater = new ZLibStream(new MemoryStream(input, writable: false), CompressionMode.Decompress);
        if (inflater.ReadAtLeast(output, output.Length, throwOnEndOfStream: false) != output.Length)
            throw new InvalidDataException("A texture database block is shorter than its pages.");
        return output;
    }
}
