using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A replacement texture does not compress into the blocks of the texture database that hold the original.</summary>
public sealed class Gta6TextureDoesNotFitException(string message) : InvalidOperationException(message);

/// <summary>One texture of a GTA VI texture database file, as its index describes it.</summary>
/// <param name="Hash">MurmurHash3 (x64, first 64 bits) of the texture's name in lower case, as drawables refer to it.</param>
/// <param name="Dimension">1 for a 2D texture or array, 2 for a cube map, 3 for a volume.</param>
/// <param name="Tiles64K">The data uses 64 KB blocks (swizzle mode 9) rather than 4 KB ones (mode 5).</param>
/// <param name="Page">The first 4 KB page of the texture's data in the file's virtual space.</param>
public sealed record Gta6PackedTexture(int Index, ulong Hash, int Width, int Height, int Levels, int Depth, int Dimension,
    bool IsArray, byte DxgiFormat, bool Tiles64K, long Page);

/// <summary>
/// How a texture database's index describes a texture (<see cref="Gta6TexturePack.ShapeOf"/>): its size, format, mips and GPU
/// layout, for another to be added in the same way, also to another file.
/// </summary>
public sealed record Gta6TextureShape(Gta6PackedTexture Texture, ulong A, ulong B);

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
        using var stream = Gta6LooseFile.OpenRead(path);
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

    /// <summary>The shape of the texture <paramref name="hash"/>; null when the file doesn't have it.</summary>
    public Gta6TextureShape? ShapeOf(ulong hash) =>
        Array.BinarySearch(hashes, hash) is >= 0 and var index ? new(Textures[index], descriptions[index * 2], descriptions[index * 2 + 1]) : null;

    /// <summary>
    /// The bytes of the file holding a texture's data: the blocks its pages are stored in. Replacing the texture
    /// (<see cref="ReplaceTexture(string, ulong, IReadOnlyList{byte[]}, int)"/>) writes only
    /// there, so a copy of them puts the texture back.
    /// </summary>
    public (long Offset, long Length) StoredRange(ulong hash)
    {
        var entry = Find(hash) ?? throw new InvalidOperationException($"That texture (0x{hash:X16}) is not in {System.IO.Path.GetFileName(Path)}.");
        var format = entry.DxgiFormat is 95 or 96 ? TextureFormat.BC6H : TextureDictionary.FromDxgi(entry.DxgiFormat, $"0x{hash:X16}");
        var probe = new Texture { Name = "", Width = 1, Height = 1, Levels = 1, Stride = 0, Format = format, Data = [] };
        int unit = probe.IsBlockCompressed ? probe.BlockSize : probe.BytesPerPixel;
        var layout = new Gta6SwizzleLayout(entry.Width, entry.Height, entry.Depth, entry.Levels, unit, probe.IsBlockCompressed, entry.Dimension == 3, entry.Tiles64K);
        long first = entry.Page, end = first + (layout.TotalSize + PageSize - 1) / PageSize;
        int firstBlock = Array.BinarySearch(blockPages, first);
        if (firstBlock < 0)
            firstBlock = ~firstBlock - 1;
        int endBlock = firstBlock;
        while (endBlock < blockPages.Length - 1 && blockPages[endBlock] < end)
            endBlock++;
        return (blockOffsets[firstBlock], blockOffsets[endBlock] - blockOffsets[firstBlock]);
    }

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
            throw new InvalidDataException($"{name} uses a texture format OpenSix can't show yet (DXGI format {entry.DxgiFormat}).");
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
        using var stream = Gta6LooseFile.OpenRead(Path);
        var data = ReadPages(stream, entry.Page, checked((int)((bytes + PageSize - 1) / PageSize)), out var unread);
        while (first < lastLevel && !LevelIsRead(layout, first, slices, volume, unread))
            first++;
        if (first == lastLevel)
            throw new InvalidDataException($"{name} is compressed with the Xbox's BCPack, which OpenSix can't decode yet.");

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

    /// <summary>
    /// Replaces a 2D BC1 or BC7 texture's pixels in a texture database file, in place (never the game's own, but as mods change it, <see cref="Gta6LooseFile"/>): <paramref name="bgra"/> (as large as the texture) and its box-filtered halvings are encoded with the
    /// texture's format and mip count and laid out for the GPU, and each block of the file holding its pages is
    /// recompressed to exactly its stored length; see <see cref="ReplaceTexture(string, ulong, IReadOnlyList{byte[]}, int)"/>.
    /// </summary>
    public static int[] ReplaceTexture(string path, ulong hash, byte[] bgra, int width, int height, int maximumStep = 12)
    {
        var pack = Open(path);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException($"That texture (0x{hash:X16}) is not in {System.IO.Path.GetFileName(path)}.");
        if (entry.Width != width || entry.Height != height)
            throw new ArgumentException($"The texture is {entry.Width}x{entry.Height}, not {width}x{height}.");
        var levels = new List<byte[]> { bgra };
        for (int w = width, h = height; levels.Count < entry.Levels; w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
            levels.Add(Halve(levels[^1], w, h));
        return ReplaceTexture(path, hash, levels, maximumStep);
    }

    /// <summary>
    /// Replaces a 2D BC1 or BC7 texture's pixels in a texture database file, in place (never the game's own, but as mods change it, <see cref="Gta6LooseFile"/>): <paramref name="levels"/> gives every mip's BGRA pixels, largest first. Each 4x4 block whose pixels are
    /// the ones the file's block decodes to keeps its bytes; the others are encoded (BC1, or BC7 mode 6), the mips are laid
    /// out for the GPU, and each block of the file holding the texture's pages is recompressed to exactly its stored
    /// length (padded inside the zlib stream), so the block table and every other byte of the file stay as they are. Mips
    /// whose block the new pixels do not compress into are encoded with more give each try (step n: encoder tolerance 3n,
    /// see <see cref="Imaging.Bc1Encoder"/> and <see cref="Imaging.Bc7Encoder"/>; from step 6 also n - 5 passes of a 3x3
    /// box blur over the changed pixels) until they do; the result gives the step each mip took. Nothing is written unless
    /// every block fits.
    /// </summary>
    public static int[] ReplaceTexture(string path, ulong hash, IReadOnlyList<byte[]> levels, int maximumStep = 12)
    {
        var pack = Open(path);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException($"That texture (0x{hash:X16}) is not in {System.IO.Path.GetFileName(path)}.");
        bool bc7 = entry.DxgiFormat is 98 or 99;
        if (entry.DxgiFormat is not (71 or 72 or 98 or 99) || entry.Dimension != 1 || entry.Depth != 1 || entry.IsArray)
            throw new NotSupportedException("Only single 2D BC1 and BC7 textures can be replaced.");
        if (levels.Count != entry.Levels)
            throw new ArgumentException($"The texture has {entry.Levels} mips, not {levels.Count}.");
        int width = entry.Width, height = entry.Height, unit = bc7 ? 16 : 8;
        var format = bc7 ? TextureFormat.BC7 : TextureFormat.DXT1;
        var layout = new Gta6SwizzleLayout(width, height, 1, entry.Levels, unit, compressed: true, volume: false, entry.Tiles64K);
        int pageCount = checked((int)((layout.TotalSize + PageSize - 1) / PageSize));
        using var stream = Gta6LooseFile.OpenWrite(path);
        var original = pack.ReadPages(stream, entry.Page, pageCount, out var unread);
        if (unread.Count > 0)
            throw new NotSupportedException("The texture lies in blocks OpenSix does not decode (BCPack).");

        // Each mip's blocks as the file holds them, and the pixels they decode to.
        var images = new List<(byte[] Pixels, int Width, int Height, byte[] Blocks, byte[] Decoded)>();
        for (int level = 0, w = width, h = height; level < entry.Levels; level++, w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
        {
            if (levels[level].Length != w * h * 4)
                throw new ArgumentException($"Mip {level} must be {w}x{h} BGRA pixels.");
            var blocks = new byte[Texture.GetLevelSize(format, w, h, 0)];
            layout.Read(original, level, 0, 0, blocks);
            var decoded = Imaging.BcDecoder.DecodeToBgra(new Texture
            {
                Name = "", Width = w, Height = h, Levels = 1, Format = format, Stride = Texture.ComputeStride(format, w), Data = blocks,
            });
            images.Add((levels[level], w, h, blocks, decoded));
        }
        var softening = new int[entry.Levels];

        long first = entry.Page, end = first + pageCount;
        int firstBlock = Array.BinarySearch(pack.blockPages, first);
        if (firstBlock < 0)
            firstBlock = ~firstBlock - 1;
        while (true)
        {
            var data = (byte[])original.Clone();
            for (int level = 0; level < entry.Levels; level++)
            {
                var (pixels, w, h, blocks, decoded) = images[level];
                for (int pass = 0; pass < softening[level] - 5; pass++)
                    pixels = SoftenChanged(pixels, decoded, w, h);
                int tolerance = 3 * softening[level];
                var encoded = bc7
                    ? Imaging.Bc7Encoder.Encode(Pad(pixels, w, h), Math.Max(4, w), Math.Max(4, h), tolerance)
                    : Imaging.Bc1Encoder.Encode(Pad(pixels, w, h), Math.Max(4, w), Math.Max(4, h), tolerance);
                KeepUnchangedBlocks(encoded, blocks, pixels, decoded, w, h, unit);
                layout.Write(encoded, level, 0, data);
            }

            var (writes, failed, lastFailure) = FitBlocks(pack, stream, firstBlock, first, end, data);
            if (failed.Count == 0)
            {
                foreach (var (offset, bytes) in writes)
                {
                    stream.Position = offset;
                    stream.Write(bytes);
                }
                return softening;
            }
            // Soften the mips lying in the blocks that did not fit.
            bool softened = false;
            for (int level = 0; level < entry.Levels; level++)
            {
                var (offset, length) = layout.Range(level, 0);
                if (failed.Any(range => offset < range.End && range.First < offset + length) && softening[level] < maximumStep)
                {
                    softening[level]++;
                    softened = true;
                }
            }
            if (!softened)
                throw new Gta6TextureDoesNotFitException($"The new texture does not compress into the blocks of {path} that hold it, even softened ({lastFailure}; mips at {string.Join(", ", Enumerable.Range(0, entry.Levels).Select(level => $"{level}: {layout.Range(level, 0).Offset}+{layout.Range(level, 0).Length} step {softening[level]}"))}; failed {string.Join(", ", failed.Select(range => $"{range.First}-{range.End}"))}).");
        }
    }

    /// <summary>
    /// Replaces a 2D block-compressed texture's data in a texture database file, in place (never the game's own, but as mods change it, <see cref="Gta6LooseFile"/>): <paramref name="levels"/> gives every mip's blocks in linear order, largest mip first (as
    /// <see cref="ReadTexture"/> gives them), with the texture's format. They are laid out for the GPU and each block of
    /// the file holding the texture's pages is recompressed to exactly its stored length, as by
    /// <see cref="ReplaceTexture(string, ulong, IReadOnlyList{byte[]}, int)"/>; nothing is written unless every block fits.
    /// </summary>
    public static void ReplaceTextureBlocks(string path, ulong hash, IReadOnlyList<byte[]> levels)
    {
        var pack = Open(path);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException($"That texture (0x{hash:X16}) is not in {System.IO.Path.GetFileName(path)}.");
        if (entry.Dimension != 1 || entry.Depth != 1 || entry.IsArray)
            throw new NotSupportedException("Only single 2D textures can be replaced.");
        var format = TextureDictionary.FromDxgi(entry.DxgiFormat, $"0x{hash:X16}");
        var probe = new Texture { Name = "", Width = 1, Height = 1, Levels = 1, Stride = 0, Format = format, Data = [] };
        if (!probe.IsBlockCompressed)
            throw new NotSupportedException("Only block-compressed textures can be replaced by their blocks.");
        if (levels.Count != entry.Levels)
            throw new ArgumentException($"The texture has {entry.Levels} mips, not {levels.Count}.");
        var layout = new Gta6SwizzleLayout(entry.Width, entry.Height, 1, entry.Levels, probe.BlockSize, compressed: true, volume: false, entry.Tiles64K);
        int pageCount = checked((int)((layout.TotalSize + PageSize - 1) / PageSize));
        using var stream = Gta6LooseFile.OpenWrite(path);
        var data = pack.ReadPages(stream, entry.Page, pageCount, out var unread);
        if (unread.Count > 0)
            throw new NotSupportedException("The texture lies in blocks OpenSix does not decode (BCPack).");
        for (int level = 0; level < entry.Levels; level++)
        {
            if (levels[level].Length != Texture.GetLevelSize(format, entry.Width, entry.Height, level))
                throw new ArgumentException($"Mip {level} must be {Texture.GetLevelSize(format, entry.Width, entry.Height, level)} bytes.");
            layout.Write(levels[level], level, 0, data);
        }
        long first = entry.Page, end = first + pageCount;
        int firstBlock = Array.BinarySearch(pack.blockPages, first);
        if (firstBlock < 0)
            firstBlock = ~firstBlock - 1;
        var (writes, failed, lastFailure) = FitBlocks(pack, stream, firstBlock, first, end, data);
        if (failed.Count > 0)
            throw new Gta6TextureDoesNotFitException($"The new texture does not compress into the blocks of {path} that hold it ({lastFailure}).");
        foreach (var (offset, bytes) in writes)
        {
            stream.Position = offset;
            stream.Write(bytes);
        }
    }

    /// <summary>
    /// Multiplies the colours of a BC7 texture in a texture database file by <paramref name="red"/>, <paramref name="green"/>
    /// and <paramref name="blue"/>, in place, by scaling the endpoints of its blocks (<see cref="Imaging.Bc7Blocks"/>), only
    /// the blocks holding a pixel with alpha above zero when <paramref name="visibleOnly"/>. When the blocks do not compress
    /// into the file's, the smaller mips' colours (then every mip's) are rounded to coarser steps until they do. Returns
    /// the colour steps used (largest mip, smaller mips).
    /// </summary>
    public static (int Top, int Smaller) ScaleTextureColours(string path, ulong hash, double red, double green, double blue, bool visibleOnly = true)
    {
        var pack = Open(path);
        var entry = pack.Find(hash) ?? throw new InvalidOperationException($"That texture (0x{hash:X16}) is not in {System.IO.Path.GetFileName(path)}.");
        if (entry.DxgiFormat is not (98 or 99))
            throw new NotSupportedException("Only BC7 textures can be recoloured by their blocks.");
        var texture = pack.ReadTexture(entry, $"0x{hash:X16}", out int firstLevel);
        if (firstLevel != 0)
            throw new NotSupportedException("The texture's largest mips are in blocks OpenSix does not decode (BCPack).");
        int[] ladder = [1, 2, 3, 4, 6, 8, 12, 16];
        string lastFailure = "";
        for (int rung = 0; rung < 2 * ladder.Length - 1; rung++)
        {
            int smaller = ladder[Math.Min(rung, ladder.Length - 1)], top = rung >= ladder.Length ? ladder[rung - ladder.Length + 1] : 1;
            var levels = new List<byte[]>();
            for (int level = 0; level < texture.Levels; level++)
            {
                int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
                var blocks = texture.Data.AsSpan(texture.GetLevelOffset(level), texture.GetLevelSize(level)).ToArray();
                var pixels = visibleOnly ? Imaging.BcDecoder.DecodeToBgra(texture, level) : null;
                int wide = (width + 3) / 4, high = (height + 3) / 4;
                for (int by = 0; by < high; by++)
                    for (int bx = 0; bx < wide; bx++)
                    {
                        bool visible = pixels == null;
                        for (int y = by * 4; !visible && y < Math.Min(height, by * 4 + 4); y++)
                            for (int x = bx * 4; !visible && x < Math.Min(width, bx * 4 + 4); x++)
                                visible = pixels![(y * width + x) * 4 + 3] > 0;
                        if (visible)
                            Imaging.Bc7Blocks.ScaleColours(blocks.AsSpan((by * wide + bx) * 16, 16), red, green, blue, level == 0 ? top : smaller);
                    }
                levels.Add(blocks);
            }
            try
            {
                ReplaceTextureBlocks(path, hash, levels);
                return (top, smaller);
            }
            catch (Gta6TextureDoesNotFitException error)
            {
                lastFailure = error.Message;
            }
        }
        throw new Gta6TextureDoesNotFitException($"The recoloured texture does not fit even with coarse colours: {lastFailure}");
    }

    // Each block of the file holding the pages first..end, with them replaced by data, as a zlib stream of the block's
    // stored length (or the pages themselves for a stored block); the byte ranges of data in the blocks that do not fit.
    static (List<(long Offset, byte[] Bytes)> Writes, List<(long First, long End)> Failed, string LastFailure) FitBlocks(
        Gta6TexturePack pack, Stream stream, int firstBlock, long first, long end, byte[] data)
    {
        var writes = new List<(long Offset, byte[] Bytes)>();
        var failed = new List<(long First, long End)>();
        string lastFailure = "";
        for (int block = firstBlock; block < pack.blockPages.Length - 1 && pack.blockPages[block] < end; block++)
        {
            long blockFirst = pack.blockPages[block], blockEnd = pack.blockPages[block + 1];
            long copyFirst = Math.Max(first, blockFirst), copyEnd = Math.Min(end, blockEnd);
            var pages = pack.ReadBlock(stream, block);
            data.AsSpan((int)((copyFirst - first) * PageSize), (int)((copyEnd - copyFirst) * PageSize))
                .CopyTo(pages.AsSpan((int)((copyFirst - blockFirst) * PageSize)));
            long stored = pack.blockOffsets[block + 1] - pack.blockOffsets[block] - pack.blockPadding[block];
            if (pack.blockCodecs[block] == StoredCodec)
            {
                writes.Add((pack.blockOffsets[block], pages.AsSpan(0, (int)Math.Min(stored, pages.Length)).ToArray()));
                continue;
            }
            var before = new byte[stored];
            stream.Position = pack.blockOffsets[block];
            stream.ReadExactly(before);
            if (Archives.Rpf9.Rpf9Zlib.StreamOfLength(pages, stored, before) is { } fitted)
                writes.Add((pack.blockOffsets[block], fitted));
            else
            {
                failed.Add(((copyFirst - first) * PageSize, (copyEnd - first) * PageSize));
                var deflated = new MemoryStream();
                using (var zlib = new ZLibStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
                    zlib.Write(pages);
                lastFailure = $"pages {blockFirst}-{blockEnd - 1}: {stored:N0} bytes stored, the new pages deflate to {deflated.Length:N0}";
            }
        }
        return (writes, failed, lastFailure);
    }

    // Each encoded 4x4 block whose pixels (those inside the mip) are the ones the file's block decodes to takes the file's
    // block's bytes.
    static void KeepUnchangedBlocks(byte[] encoded, byte[] blocks, byte[] pixels, byte[] decoded, int width, int height, int unit)
    {
        int blocksWide = (width + 3) / 4, blocksHigh = (height + 3) / 4;
        for (int by = 0; by < blocksHigh; by++)
            for (int bx = 0; bx < blocksWide; bx++)
            {
                bool same = true;
                for (int y = by * 4; same && y < Math.Min(height, by * 4 + 4); y++)
                    same = pixels.AsSpan((y * width + bx * 4) * 4, (Math.Min(width, bx * 4 + 4) - bx * 4) * 4)
                        .SequenceEqual(decoded.AsSpan((y * width + bx * 4) * 4, (Math.Min(width, bx * 4 + 4) - bx * 4) * 4));
                if (same)
                    blocks.AsSpan((by * blocksWide + bx) * unit, unit).CopyTo(encoded.AsSpan((by * blocksWide + bx) * unit));
            }
    }

    // A 3x3 box blur of the pixels that differ from the original's; the others stay as they are.
    static byte[] SoftenChanged(byte[] pixels, byte[] original, int width, int height)
    {
        var softened = Soften(pixels, width, height);
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels.AsSpan(i, 4).SequenceEqual(original.AsSpan(i, 4)))
                pixels.AsSpan(i, 4).CopyTo(softened.AsSpan(i));
        return softened;
    }

    // A 3x3 box blur of BGRA pixels.
    static byte[] Soften(byte[] source, int width, int height)
    {
        var output = new byte[source.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0, n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int sx = x + dx, sy = y + dy;
                            if ((uint)sx < (uint)width && (uint)sy < (uint)height)
                            {
                                sum += source[(sy * width + sx) * 4 + c];
                                n++;
                            }
                        }
                    output[(y * width + x) * 4 + c] = (byte)((sum + n / 2) / n);
                }
        return output;
    }

    /// <summary>
    /// Adds textures to a texture database file (never the game's own, but as mods change it, <see cref="Gta6LooseFile"/>), each under a new name hash: its
    /// pixels (BGRA, any size; scaled to the size of a template texture of the file) are encoded with every mip in the
    /// template's format and GPU layout, appended as new zlib blocks after the last page, and an index entry (the
    /// template's description pointing at the new pages) is inserted in hash order into the room the index pages keep
    /// after the index. The block table grows by a row per block, the data moving down when it has no room left. A hash
    /// already in the file is added again and its old entry dropped. Gives a line per texture.
    /// </summary>
    /// <param name="shapes">The shapes of the textures that take one of their own (2D, BC7) in place of a template's of the file.</param>
    public static IReadOnlyList<string> AddTextures(string path, IReadOnlyList<(ulong Hash, byte[] Bgra, int Width, int Height)> textures,
        IReadOnlySet<ulong>? normalMaps = null, Func<ulong, string>? nameOf = null, int? atOnce = null,
        IReadOnlyDictionary<ulong, Gta6TextureShape>? shapes = null) =>
        AddTextures(path, textures.Select(t => (t.Hash, new Func<byte[]>(() => t.Bgra), t.Width, t.Height)).ToList(), normalMaps, nameOf, atOnce, shapes);

    /// <summary>
    /// The same with each texture's pixels read when it is its turn to be encoded, several at once at times, and let go after:
    /// all of a shard's took more memory than the shard. The database isn't read into memory either (a ped shard is 1 GB).
    /// </summary>
    public static IReadOnlyList<string> AddTextures(string path, IReadOnlyList<(ulong Hash, Func<byte[]> Read, int Width, int Height)> textures,
        IReadOnlySet<ulong>? normalMaps, Func<ulong, string>? nameOf, int? atOnce = null, IReadOnlyDictionary<ulong, Gta6TextureShape>? shapes = null)
    {
        var log = new List<string>();
        var pack = Open(path);
        // (Closed by WriteAdded, before the new file takes its place.)
        using var source = Gta6LooseFile.OpenRead(path);
        var head = new byte[16];
        source.ReadExactly(head);
        var rowData = new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4)) * 8];
        source.ReadExactly(rowData);
        var rows = rowData.Chunk(8).Select(row => BinaryPrimitives.ReadUInt64LittleEndian(row)).ToList();
        if (BlockCodec(rows[0]) != StoredCodec || BlockPage(rows[0]) != 0)
            throw new InvalidDataException("The texture database's index is not stored as it is.");

        // The index: header, entries, hashes, trailing data; its pages run to the next block.
        var index = new byte[checked((BlockPage(rows[1]) - BlockPage(rows[0])) * PageSize)];
        source.Position = BlockOffset(rows[0]);
        source.ReadExactly(index);
        int count = BinaryPrimitives.ReadInt32LittleEndian(index.AsSpan(8));
        int trailing = BinaryPrimitives.ReadInt32LittleEndian(index.AsSpan(12));
        var entries = new List<(ulong Hash, ulong A, ulong B)>();
        for (int i = 0; i < count; i++)
            entries.Add((BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(16 + count * 16 + i * 8)),
                BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(16 + i * 16)), BinaryPrimitives.ReadUInt64LittleEndian(index.AsSpan(24 + i * 16))));
        var trailer = index.AsSpan(16 + count * 24, trailing).ToArray();
        // The texture data's pages: the first texture page, so the index never grows into them.
        long firstTexturePage = entries.Count == 0 ? BlockPage(rows[1]) : entries.Min(e => (long)(e.B & 0x1FFFFF));

        long pages = BlockPage(rows[^1]);
        var blocks = new List<(byte[] Stored, long Page)>();
        var encodings = new List<Func<List<(byte[] Stored, long Page)>>>();
        foreach (var (hash, read, width, height) in textures)
        {
            // A template: a single 2D BC7 (else BC1) sRGB texture of the same size, else the largest smaller one; for a
            // normal map, a BC5 one.
            bool normal = normalMaps?.Contains(hash) == true;
            var shape = shapes?.GetValueOrDefault(hash);
            if (shape?.Texture is { } own && (own.DxgiFormat is not (98 or 99) || own.Dimension != 1 || own.Depth != 1 || own.IsArray))
                throw new NotSupportedException($"0x{hash:X16} can't take the shape of 0x{own.Hash:X16}, which is not a plain BC7 texture.");
            var template = shape?.Texture;
            foreach (byte format in normal ? (byte[])[83] : [99, 72])
            {
                if (template != null)
                    break;
                template = pack.Textures.Where(t => t.DxgiFormat == format && t.Dimension == 1 && t.Depth == 1 && !t.IsArray &&
                        t.Width <= width && t.Height <= height && t.Width * height == t.Height * width && t.Levels > 1)
                    .OrderByDescending(t => t.Width).ThenByDescending(t => t.Levels).FirstOrDefault();
            }
            // A flat normal map looks the same at any size: the smallest BC5 texture of the file will do.
            if (template == null && normal)
                template = pack.Textures.Where(t => t.DxgiFormat == 83 && t.Dimension == 1 && t.Depth == 1 && !t.IsArray && t.Levels > 1)
                    .OrderBy(t => t.Width * t.Height).FirstOrDefault();
            // No texture of that shape in this shard (a 2048x512 one in ttdb_peds_0_3, 2026-12-13): the largest one no bigger,
            // of any shape (else the smallest), the picture scaled to it. A part's texture coordinates run 0 to 1 across the
            // map, so it lands the same; only its sharpness along one side changes.
            if (template == null && !normal)
                foreach (byte format in (byte[])[99, 72])
                {
                    var shaped = pack.Textures.Where(t => t.DxgiFormat == format && t.Dimension == 1 && t.Depth == 1 && !t.IsArray && t.Levels > 1).ToList();
                    template = shaped.Where(t => (long)t.Width * t.Height <= (long)width * height).OrderByDescending(t => (long)t.Width * t.Height).ThenByDescending(t => t.Levels).FirstOrDefault()
                        ?? shaped.OrderBy(t => (long)t.Width * t.Height).FirstOrDefault();
                    if (template != null)
                        break;
                }
            if (template == null)
                throw new NotSupportedException($"{System.IO.Path.GetFileName(path)} has no {(normal ? "BC5" : "BC1/BC7")} texture shaped like {width}x{height} to model 0x{hash:X16} on.");
            var description = shape != null ? (shape.A, shape.B) : entries.Where(e => e.Hash == template.Hash).Select(e => (e.A, e.B)).First();
            int w = template.Width, h = template.Height;
            bool bc7 = template.DxgiFormat is 98 or 99, bc5 = template.DxgiFormat == 83;
            var layout = new Gta6SwizzleLayout(w, h, 1, template.Levels, bc7 || bc5 ? 16 : 8, compressed: true, volume: false, template.Tiles64K);
            int pageCount = checked((int)((layout.TotalSize + PageSize - 1) / PageSize));
            long first = pages;
            // One block per streaming part, as the game's own files have them (it reads a part as whole blocks): the mips
            // kept with the tail, then each streamed mip (a 32-34), smallest first.
            int streamed = (int)((description.A >> 32) & 7);
            var starts = new SortedSet<long> { 0 };
            for (int level = 0; level < Math.Min(streamed, template.Levels); level++)
                starts.Add(layout.Range(level, 0).Offset / PageSize);
            var bounds = starts.Append(pageCount).ToList();
            encodings.Add(() =>
            {
                var bgra = read();
                try
                {
                    return EncodeBlocks(Scale(bgra, width, height, w, h), template, layout, bounds, first);
                }
                catch (Exception error)
                {
                    throw new InvalidDataException($"The texture {nameOf?.Invoke(hash) ?? $"0x{hash:X16}"} ({width}x{height}) could not be encoded: {error.Message}", error);
                }
            });
            pages += pageCount;
            entries.RemoveAll(e => e.Hash == hash);
            entries.Add((hash, description.A, (description.B & ~0x1FFFFFUL) | (ulong)first));
            log.Add($"0x{hash:X16}: {w}x{h} {(bc5 ? "BC5" : bc7 ? "BC7" : "BC1")} with {template.Levels} mips (modelled on 0x{template.Hash:X16}), {pageCount} pages from page {first} in {bounds.Count - 1} parts.");
        }

        // Several at once, as one core takes minutes for many packs; their blocks go into the file in the order they came.
        SharedWork.Run(() =>
        {
            foreach (var encoded in encodings.AsParallel().AsOrdered().WithDegreeOfParallelism(atOnce ?? EncodingsAtOnce()).Select(encode => encode()))
                blocks.AddRange(encoded);
        });

        // The new index, in hash order, in the index's pages.
        entries.Sort((x, y) => x.Hash.CompareTo(y.Hash));
        long indexSize = 16 + entries.Count * 24L + trailer.Length;
        if (indexSize > firstTexturePage * PageSize || indexSize > index.Length)
            throw new NotSupportedException($"The index of {System.IO.Path.GetFileName(path)} has no room for {textures.Count} more textures.");
        Array.Clear(index, 16, index.Length - 16);
        BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(8), entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16 + i * 16), entries[i].A);
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(24 + i * 16), entries[i].B);
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(16 + entries.Count * 16 + i * 8), entries[i].Hash);
        }
        trailer.CopyTo(index, 16 + entries.Count * 24);

        long shift = WriteAdded(path, source, rows, index, blocks, pages);
        log.Add($"{System.IO.Path.GetFileName(path)}: {textures.Count} textures added ({entries.Count} now), {blocks.Count} blocks{(shift > 0 ? $", data moved down {shift} bytes" : "")}.");
        return log;
    }

    /// <summary>
    /// How many blocks <see cref="AddTextures"/> added to <paramref name="original"/> to make <paramref name="path"/>: none
    /// when only textures were replaced in it; null when it isn't that file with textures added.
    /// </summary>
    public static int? BlocksAdded(string original, string path)
    {
        if (BlockTable(original) is not { } first || BlockTable(path) is not { } second || second.Length < first.Length)
            return null;
        // The original's blocks, all as far down as the first, then the added ones, from the original's last page on.
        long shift = BlockOffset(second[0]) - BlockOffset(first[0]);
        for (int i = 0; i < first.Length; i++)
            if (BlockOffset(second[i]) - BlockOffset(first[i]) != shift || (i < first.Length - 1 ? first[i] >> 24 != second[i] >> 24 : BlockPage(first[i]) != BlockPage(second[i])))
                return null;
        return shift < 0 ? null : second.Length - first.Length;
    }

    /// <summary>
    /// Writes what a texture database file was before <see cref="AddTextures"/>: <paramref name="original"/>'s block table and
    /// index with the data of its blocks as <paramref name="path"/> has it, so textures replaced there stay replaced.
    /// </summary>
    public static void TakeOutAdded(string original, string path, string output)
    {
        if (BlocksAdded(original, path) == null)
            throw new InvalidDataException($"{path} is not {original} with textures added.");
        var rows = BlockTable(original)!;
        // The first block is the index.
        long start = BlockOffset(rows[1]), end = BlockOffset(rows[^1]), shift = BlockOffset(BlockTable(path)![0]) - BlockOffset(rows[0]);
        Gta6LooseFile.Compose(output, Gta6LooseFile.Segment.Range(original, 0, start), Gta6LooseFile.Segment.Range(path, start + shift, end - start),
            Gta6LooseFile.Segment.Range(original, end, Gta6LooseFile.LengthOf(original) - end));
    }

    /// <summary>
    /// A file as ranges of <paramref name="original"/>, the game's own, and of itself where it isn't the same; null when it isn't
    /// that file with textures added or replaced (<see cref="BlocksAdded"/>).
    /// </summary>
    internal static IReadOnlyList<Gta6LooseFile.Segment>? ChangesOf(string original, string path, CancellationToken cancellation = default)
    {
        if (BlocksAdded(original, path) == null)
            return null;
        // Adding textures moved the original's data down.
        long shift = BlockOffset(BlockTable(path)![0]) - BlockOffset(BlockTable(original)![0]);
        using Stream own = Gta6LooseFile.OpenRead(original), changed = Gta6LooseFile.OpenRead(path);
        // (In steps that leave a changed texture in one piece.)
        const int step = 1 << 16;
        var segments = new List<Gta6LooseFile.Segment>();
        byte[] before = new byte[16 * step], now = new byte[before.Length];
        int count;
        for (long at = 0; (count = changed.ReadAtLeast(now, now.Length, throwOnEndOfStream: false)) > 0; at += count)
        {
            cancellation.ThrowIfCancellationRequested();
            int first = (int)Math.Clamp(shift - at, 0, count), end = (int)Math.Clamp(own.Length + shift - at, first, count);
            own.Position = at + first - shift;
            own.ReadExactly(before, first, end - first);
            for (int from = 0; from < count; from += step)
            {
                int to = Math.Min(from + step, count);
                bool isSame = from >= first && to <= end && now.AsSpan(from, to - from).SequenceEqual(before.AsSpan(from, to - from));
                var range = isSame ? Gta6LooseFile.Segment.Range(original, at + from - shift, to - from) : Gta6LooseFile.Segment.Range(path, at + from, to - from);
                if (segments.Count > 0 && segments[^1] is var last && last.Path == range.Path && last.Offset + last.Length == range.Offset)
                    segments[^1] = last with { Length = last.Length + range.Length };
                else
                    segments.Add(range);
            }
        }
        return segments;
    }

    /// <summary>How many more textures a file's index has room for.</summary>
    public static int RoomLeft(string path)
    {
        var rows = BlockTable(path) ?? throw new InvalidDataException($"{path} is not a texture database.");
        var pack = Open(path);
        // The index: header (its count, then the length of what follows the hashes), 24 bytes a texture, that rest.
        var header = new byte[16];
        using (var file = Gta6LooseFile.OpenRead(path))
        {
            file.Position = BlockOffset(rows[0]);
            file.ReadExactly(header);
        }
        long pages = Math.Min(BlockPage(rows[1]) - BlockPage(rows[0]), pack.Textures.Select(texture => texture.Page).DefaultIfEmpty(long.MaxValue).Min());
        return (int)((pages * PageSize - header.Length - BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12))) / 24) - pack.Textures.Count;
    }

    /// <summary>
    /// Writes a texture database anew over <paramref name="path"/>: its header, the table with rows for the new blocks, its data
    /// from <paramref name="source"/> (which is closed) with the new index, moved down if the table outgrew its room, and the
    /// new blocks. How far the data moved.
    /// </summary>
    internal static long WriteAdded(string path, Stream source, List<ulong> rows, byte[] index, List<(byte[] Stored, long Page)> blocks, long pages)
    {
        long dataStart = BlockOffset(rows[0]), dataEnd = BlockOffset(rows[^1]);
        int newRows = rows.Count + blocks.Count;
        // The rows are followed by 16 bytes the exe copies (zero in every file).
        long tableEnd = 16 + newRows * 8L + 16;
        long shift = tableEnd > dataStart ? (tableEnd - dataStart + 255) / 256 * 256 : 0;
        var header = new byte[16];
        source.Position = 0;
        source.ReadExactly(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), newRows);
        // +08: the virtual size in bytes (low 40 bits); the game reads no page past it.
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), (size & ~0xFF_FFFF_FFFFUL) | (ulong)(pages * PageSize));
        var table = new byte[dataStart + shift - 16];
        for (int i = 0; i < rows.Count - 1; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(i * 8), BlockRow(BlockOffset(rows[i]) + shift, BlockCodec(rows[i]), BlockPage(rows[i]), (int)(rows[i] >> 52)));
        long at = dataEnd + shift;
        for (int b = 0; b < blocks.Count; b++)
        {
            int padding = PaddingOf(blocks[b].Stored);
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan((rows.Count - 1 + b) * 8), BlockRow(at, ZlibCodec, blocks[b].Page, padding));
            at += blocks[b].Stored.Length + padding;
        }
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan((newRows - 1) * 8), BlockRow(at, 0, pages, 0));
        source.Dispose();
        long rest = Math.Min(dataStart + index.Length, dataEnd);
        Gta6LooseFile.Compose(path, [Gta6LooseFile.Segment.Of(header), Gta6LooseFile.Segment.Of(table), Gta6LooseFile.Segment.Of(index.AsMemory(0, (int)(rest - dataStart))),
            Gta6LooseFile.Segment.Range(path, rest, dataEnd - rest),
            .. blocks.SelectMany(block => new[] { Gta6LooseFile.Segment.Of(block.Stored), Gta6LooseFile.Segment.Of(new byte[PaddingOf(block.Stored)]) })]);
        return shift;
    }

    // Blocks start on 256 bytes.
    static int PaddingOf(byte[] stored) => (256 - stored.Length % 256) % 256;

    static ulong BlockRow(long offset, int codec, long page, int padding) =>
        (ulong)(offset / 256) | (ulong)codec << 24 | (ulong)page << 30 | (ulong)padding << 52;

    static int BlockCodec(ulong row) => (int)(row >> 24) & 0x3F;

    static long BlockOffset(ulong row) => (long)(row & 0xFFFFFF) * 256;

    static long BlockPage(ulong row) => (long)(row >> 30) & 0x3FFFFF;

    /// <summary>Whether a file is a texture database, and no part of its data is missing.</summary>
    internal static bool IsWhole(string path) => BlockTable(path) != null;

    // The rows of a file's block table; null when it isn't a texture database, or ends before its data does.
    static ulong[]? BlockTable(string path)
    {
        using var stream = Gta6LooseFile.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !IsTexturePack(header))
            return null;
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (count is < 2 or > 1 << 24 || 16 + count * 8L > stream.Length)
            return null;
        var table = new byte[count * 8];
        stream.ReadExactly(table);
        var rows = new ulong[count];
        for (int i = 0; i < count; i++)
            rows[i] = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(i * 8));
        return BlockOffset(rows[^1]) > stream.Length || BlockOffset(rows[^1]) < BlockOffset(rows[1]) ? null : rows;
    }

    /// <summary>
    /// Test: points the index entry of <paramref name="hash"/> at the data of <paramref name="source"/> (its description
    /// copied), in place. Both must be in the file.
    /// </summary>
    public static void Alias(string path, ulong hash, ulong source)
    {
        var pack = Open(path);
        int to = Array.BinarySearch(pack.hashes, hash), from = Array.BinarySearch(pack.hashes, source);
        if (to < 0 || from < 0)
            throw new InvalidOperationException("Both textures must be in the file.");
        using var file = Gta6LooseFile.OpenWrite(path);
        long at = pack.blockOffsets[0] + 16 + to * 16L;
        file.Position = at;
        file.Write(BitConverter.GetBytes(pack.descriptions[from * 2]));
        file.Write(BitConverter.GetBytes(pack.descriptions[from * 2 + 1]));
    }

    // A texture's blocks (from each bound's page to the next) as they are stored.
    static List<(byte[] Stored, long Page)> EncodeBlocks(byte[] pixels, Gta6PackedTexture template, Gta6SwizzleLayout layout, List<long> bounds, long first)
    {
        var data = new byte[bounds[^1] * PageSize];
        for (int level = 0, lw = template.Width, lh = template.Height; level < template.Levels; level++, lw = Math.Max(1, lw / 2), lh = Math.Max(1, lh / 2))
        {
            var padded = Pad(pixels, lw, lh);
            int width = Math.Max(4, lw), height = Math.Max(4, lh);
            var encoded = template.DxgiFormat switch
            {
                83 => Imaging.Bc5Encoder.Encode(padded, width, height),
                98 or 99 => Imaging.Bc7Encoder.Encode(padded, width, height),
                _ => Imaging.Bc1Encoder.Encode(padded, width, height),
            };
            layout.Write(encoded, level, 0, data);
            if (level + 1 < template.Levels)
                pixels = Halve(pixels, lw, lh);
        }
        var blocks = new List<(byte[], long)>();
        for (int i = 0; i + 1 < bounds.Count; i++)
        {
            if (bounds[i + 1] <= bounds[i])
                continue;
            var stored = new MemoryStream();
            using (var zlib = new ZLibStream(stored, CompressionLevel.SmallestSize, leaveOpen: true))
                zlib.Write(data, (int)(bounds[i] * PageSize), (int)((bounds[i + 1] - bounds[i]) * PageSize));
            blocks.Add((stored.ToArray(), first + bounds[i]));
        }
        return blocks;
    }

    const long MemoryForSeveral = 4L << 30;

    // How many textures to encode at once: at most four, half the cores, and one when the PC is short of memory.
    static int EncodingsAtOnce()
    {
        var memory = GC.GetGCMemoryInfo(GCKind.Any);
        return memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes < MemoryForSeveral ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    }

    // Bilinear resampling of BGRA pixels.
    static byte[] Scale(byte[] bgra, int width, int height, int newWidth, int newHeight)
    {
        if (width == newWidth && height == newHeight)
            return bgra;
        var result = new byte[newWidth * newHeight * 4];
        for (int y = 0; y < newHeight; y++)
        {
            float sy = Math.Clamp((y + 0.5f) * height / newHeight - 0.5f, 0, height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1);
            float fy = sy - y0;
            for (int x = 0; x < newWidth; x++)
            {
                float sx = Math.Clamp((x + 0.5f) * width / newWidth - 0.5f, 0, width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1);
                float fx = sx - x0;
                for (int c = 0; c < 4; c++)
                {
                    float top = bgra[(y0 * width + x0) * 4 + c] * (1 - fx) + bgra[(y0 * width + x1) * 4 + c] * fx;
                    float bottom = bgra[(y1 * width + x0) * 4 + c] * (1 - fx) + bgra[(y1 * width + x1) * 4 + c] * fx;
                    result[(y * newWidth + x) * 4 + c] = (byte)Math.Round(top * (1 - fy) + bottom * fy);
                }
            }
        }
        return result;
    }

    // Pixels repeated out to at least one 4x4 block.
    static byte[] Pad(byte[] source, int width, int height)
    {
        if (width >= 4 && height >= 4)
            return source;
        int w = Math.Max(4, width), h = Math.Max(4, height);
        var output = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                source.AsSpan((Math.Min(y, height - 1) * width + Math.Min(x, width - 1)) * 4, 4).CopyTo(output.AsSpan((y * w + x) * 4));
        return output;
    }

    /// <summary>The blocks holding a texture's pages: first and end page, stored bytes, padding and codec.</summary>
    public IReadOnlyList<(long FirstPage, long EndPage, long Stored, int Padding, int Codec)> BlocksOf(Gta6PackedTexture entry)
    {
        var layout = new Gta6SwizzleLayout(entry.Width, entry.Height, entry.Depth, entry.Levels, 8, compressed: true, entry.Dimension == 3, entry.Tiles64K);
        long first = entry.Page, end = first + (layout.TotalSize + PageSize - 1) / PageSize;
        int block = Array.BinarySearch(blockPages, first);
        if (block < 0)
            block = ~block - 1;
        var result = new List<(long, long, long, int, int)>();
        for (; block < blockPages.Length - 1 && blockPages[block] < end; block++)
            result.Add((blockPages[block], blockPages[block + 1], blockOffsets[block + 1] - blockOffsets[block] - blockPadding[block], blockPadding[block], blockCodecs[block]));
        return result;
    }

    static byte[] Halve(byte[] source, int width, int height)
    {
        int targetWidth = Math.Max(1, width / 2), targetHeight = Math.Max(1, height / 2);
        var output = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
            for (int x = 0; x < targetWidth; x++)
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                            sum += source[((Math.Min(height - 1, y * 2 + dy)) * width + Math.Min(width - 1, x * 2 + dx)) * 4 + c];
                    output[(y * targetWidth + x) * 4 + c] = (byte)((sum + 2) / 4);
                }
        return output;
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
