using System.Buffers.Binary;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Texture formats used by GTA V PC textures (Direct3D 9 style codes and FourCCs).</summary>
public enum TextureFormat : uint
{
    A8R8G8B8 = 21,
    X8R8G8B8 = 22,
    R5G6B5 = 23,
    A1R5G5B5 = 25,
    A4R4G4B4 = 26,
    A8 = 28,
    A8B8G8R8 = 32,
    L8 = 50,
    L16 = 81,
    DXT1 = 0x31545844,
    DXT3 = 0x33545844,
    DXT5 = 0x35545844,
    ATI1 = 0x31495441,
    ATI2 = 0x32495441,
    BC7 = 0x20374342,
    BC6H = 0x48364342,
}

public sealed record Texture
{
    public required string Name { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Levels { get; init; }
    public required int Stride { get; init; }
    public required TextureFormat Format { get; init; }

    /// <summary>The exact DXGI format when it must be preserved in an exported DDS.</summary>
    public byte? DxgiFormat { get; init; }

    /// <summary>The number of faces or array layers, or one for a regular or volume texture.</summary>
    public int SurfaceCount { get; init; } = 1;
    public bool IsCubeMap { get; init; }

    /// <summary>The base depth of a volume texture, or zero for a regular texture, array, or cubemap.</summary>
    public int VolumeDepth { get; init; }
    public bool IsVolume => VolumeDepth > 0;

    /// <summary>Tightly packed mip chains per surface, or tightly packed slices per mip for a volume.</summary>
    public required byte[] Data { get; init; }

    /// <summary>
    /// The original texture block, including format-specific fields that must survive a save.
    /// </summary>
    public byte[]? RawBlock { get; init; }
    internal ulong ResourceBlockAddress { get; init; }

    /// <summary>Row pitch as GTA V stores it: bytes per pixel row of the top mip (a quarter of a block row for BC formats).</summary>
    public static int ComputeStride(TextureFormat format, int width) => format switch
    {
        TextureFormat.DXT1 or TextureFormat.ATI1 => Math.Max(1, (width + 3) / 4) * 8 / 4,
        TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI2 or TextureFormat.BC7 or TextureFormat.BC6H => Math.Max(1, (width + 3) / 4) * 16 / 4,
        TextureFormat.A8R8G8B8 or TextureFormat.X8R8G8B8 or TextureFormat.A8B8G8R8 => width * 4,
        TextureFormat.A1R5G5B5 or TextureFormat.A4R4G4B4 or TextureFormat.R5G6B5 or TextureFormat.L16 => width * 2,
        _ => width,
    };

    public bool IsBlockCompressed => Format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5
        or TextureFormat.ATI1 or TextureFormat.ATI2 or TextureFormat.BC7 or TextureFormat.BC6H;

    public int BlockSize => Format is TextureFormat.DXT1 or TextureFormat.ATI1 ? 8 : 16;

    public int BytesPerPixel => Format switch
    {
        TextureFormat.A8R8G8B8 or TextureFormat.X8R8G8B8 or TextureFormat.A8B8G8R8 => 4,
        TextureFormat.A1R5G5B5 or TextureFormat.A4R4G4B4 or TextureFormat.R5G6B5 or TextureFormat.L16 => 2,
        TextureFormat.A8 or TextureFormat.L8 => 1,
        _ => 0,
    };

    public static bool IsKnownFormat(uint format) => format != (uint)TextureFormat.BC6H && Enum.IsDefined(typeof(TextureFormat), format);

    public int GetLevelSize(int level) => GetLevelSize(Format, Width, Height, level);

    public int GetSurfaceCount(int level) => IsVolume ? Math.Max(1, VolumeDepth >> level) : SurfaceCount;

    public int GetLevelOffset(int level)
    {
        int offset = 0;
        for (int i = 0; i < level; i++)
            offset = checked(offset + GetLevelSize(i) * (IsVolume ? GetSurfaceCount(i) : 1));
        return offset;
    }

    internal int GetLevelOffset(int level, int surface)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, Levels);
        ArgumentOutOfRangeException.ThrowIfNegative(surface);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(surface, GetSurfaceCount(level));
        int mipOffset = GetLevelOffset(level);
        if (IsVolume)
            return checked(mipOffset + surface * GetLevelSize(level));
        return surface == 0 ? mipOffset : checked(surface * GetLevelOffset(Levels) + mipOffset);
    }

    public static int GetLevelSize(TextureFormat format, int width, int height, int level)
    {
        int w = Math.Max(1, width >> level);
        int h = Math.Max(1, height >> level);
        return format switch
        {
            TextureFormat.DXT1 or TextureFormat.ATI1 => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8,
            TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI2 or TextureFormat.BC7 or TextureFormat.BC6H => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16,
            TextureFormat.A8R8G8B8 or TextureFormat.X8R8G8B8 or TextureFormat.A8B8G8R8 => w * h * 4,
            TextureFormat.A1R5G5B5 or TextureFormat.A4R4G4B4 or TextureFormat.R5G6B5 or TextureFormat.L16 => w * h * 2,
            _ => w * h,
        };
    }

    public override string ToString() => $"{Name} {Width}x{Height} {Format} ({Levels} levels)";
}

/// <summary>A GTA V texture dictionary (.ytd): a hash-sorted list of textures.</summary>
public sealed class TextureDictionary
{
    const int TextureBlockSize = 0x90;
    const int HeaderSize = 0x40;
    public const int ResourceVersion = 13;

    // Field values shared by every texture block in the retail game, used for textures that have no original block.
    static readonly byte[] DefaultTextureBlock = Convert.FromHexString(
        "68756140010000000000000000000000" + "00000000000000000000000000000000" +
        "00000000000000000000000000000000" + "01003000000000000000000000000000" +
        "01000220000000000000000000000000" + "00000000000000000000000000000000" +
        "00000000000000000000000000000000" + "00000000000000000000000000000000" +
        "00000000000000000000000000000000");

    static readonly byte[] DefaultHeader = Convert.FromHexString(
        "00155740010000000000000000000000" + "00000000000000000100000000000000" +
        "00000000000000000000000000000000" + "00000000000000000000000000000000");

    public List<Texture> Textures { get; } = [];

    /// <summary>The 0x40-byte dictionary block as read; null for a new dictionary.</summary>
    public byte[]? RawHeader { get; private set; }

    public static TextureDictionary Load(byte[] rsc7File) => Read(Rsc7Resource.Load(rsc7File), 0x50000000);

    /// <summary>Reads a dictionary block at <paramref name="pointer"/> (also used for textures embedded in models).</summary>
    public static TextureDictionary Read(Rsc7Resource resource, ulong pointer)
    {
        var block = resource.Resolve(pointer, HeaderSize);
        ulong texturesPointer = BinaryPrimitives.ReadUInt64LittleEndian(block[0x30..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(block[0x38..]);

        var textures = new ulong[count];
        if (count > 0)
        {
            var pointers = resource.Resolve(texturesPointer, count * 8);
            for (int i = 0; i < count; i++)
                textures[i] = BinaryPrimitives.ReadUInt64LittleEndian(pointers[(i * 8)..]);
        }
        var dict = new TextureDictionary
        {
            RawHeader = block.ToArray(),
            IsGen9 = resource.Version == Gen9ResourceVersion || textures.Any(t => IsGen9Texture(resource, t)),
        };
        foreach (var texture in textures)
            dict.Textures.Add(ReadTexture(resource, texture));
        return dict;
    }

    /// <summary>Resource version of GTA V Enhanced ("Gen9") texture dictionaries; Legacy uses 13.</summary>
    public const int Gen9ResourceVersion = 5;
    const int Gen9TextureBlockSize = 0x80;

    /// <summary>
    /// True for a GTA V Enhanced (Gen9) dictionary, which is read and saved in the Enhanced layout. Set it for a new
    /// dictionary meant for Enhanced.
    /// </summary>
    public bool IsGen9 { get; init; }

    public bool IsRegularTexture(Texture texture) => IsGen9 || ReadLegacyMetadata(texture).Regular;

    // Field values shared by every Enhanced texture block (2,411 surveyed), used for textures that have no original
    // Enhanced block. +0x40 is the usage word: usage DEFAULT with the flags of the Legacy default block.
    static readonly byte[] DefaultGen9TextureBlock = Convert.FromHexString(
        "40796B40010000000000000000000000" + "08022600000000000000000001000100" +
        "FF000000000001000000000000000000" + "00000000000000000000000000000000" +
        "01023000020000000000000000000000" + "0000000000000000D8776B4001000000" +
        "00000000000000004100FFFFFFFFFFFF" + "00000000000000000000000000000000");

    static readonly byte[] DefaultGen9Header = Convert.FromHexString(
        "08C36840010000000000000000000000" + "00000000000000000100000000000000" +
        "00000000000000000000000000000000" + "00000000000000000000000000000000");

    static int ToDxgi(TextureFormat format) => format switch
    {
        TextureFormat.DXT1 => 71,
        TextureFormat.DXT3 => 74,
        TextureFormat.DXT5 => 77,
        TextureFormat.ATI1 => 80,
        TextureFormat.ATI2 => 83,
        TextureFormat.BC7 => 98,
        TextureFormat.A8R8G8B8 => 87,
        TextureFormat.A8B8G8R8 => 28,
        TextureFormat.A8 => 65,
        TextureFormat.L8 => 61,
        TextureFormat.L16 => 56,
        TextureFormat.A1R5G5B5 => 86,
        _ => throw new InvalidDataException($"Format {format} can't be stored in a GTA V Enhanced texture."),
    };

    internal static TextureFormat FromDxgi(int dxgi, string name) => dxgi switch
    {
        71 or 72 => TextureFormat.DXT1,
        74 or 75 => TextureFormat.DXT3,
        77 or 78 => TextureFormat.DXT5,
        80 => TextureFormat.ATI1,
        83 => TextureFormat.ATI2,
        98 or 99 => TextureFormat.BC7,
        87 or 91 => TextureFormat.A8R8G8B8,
        28 or 29 => TextureFormat.A8B8G8R8,
        65 => TextureFormat.A8,
        61 => TextureFormat.L8,
        56 => TextureFormat.L16,
        86 => TextureFormat.A1R5G5B5,
        _ => throw new InvalidDataException($"Texture {name} uses unsupported DXGI format {dxgi}."),
    };

    // Gen9 texture block (0x80): +0x08 total 4x4 blocks (or pixels) in all mips, +0x0C bytes per block,
    // +0x18 width, +0x1A height, +0x1C depth, +0x1F DXGI format, +0x22 mip levels, +0x28 name,
    // +0x30 pointer to the view object stored at +0x58 of the same block, +0x38 pixel data.
    static Texture ReadGen9Texture(Rsc7Resource resource, ulong pointer)
    {
        var t = resource.Resolve(pointer, Gen9TextureBlockSize);
        string name = resource.ReadString(BinaryPrimitives.ReadUInt64LittleEndian(t[0x28..]));
        int width = BinaryPrimitives.ReadUInt16LittleEndian(t[0x18..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(t[0x1A..]);
        int levels = Math.Max(1, (int)t[0x22]);
        var format = FromDxgi(t[0x1F], name);
        ulong dataPointer = BinaryPrimitives.ReadUInt64LittleEndian(t[0x38..]);
        int length = 0;
        for (int level = 0; level < levels; level++)
            length += Texture.GetLevelSize(format, width, height, level);
        return new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = levels,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            Data = resource.Resolve(dataPointer, length).ToArray(),
            RawBlock = t.ToArray(),
            ResourceBlockAddress = pointer,
        };
    }

    /// <summary>
    /// A Gen9 texture block points at +0x30 to a view object embedded at +0x58 of itself; in a Legacy block that
    /// field is not a pointer. This works for every Enhanced resource version seen (2 and 5).
    /// </summary>
    static bool IsGen9Texture(Rsc7Resource resource, ulong pointer) =>
        BinaryPrimitives.ReadUInt64LittleEndian(resource.Resolve(pointer + 0x30, 8)) == pointer + 0x58;

    static Texture ReadTexture(Rsc7Resource resource, ulong pointer)
    {
        if (IsGen9Texture(resource, pointer))
            return ReadGen9Texture(resource, pointer);
        var t = resource.Resolve(pointer, TextureBlockSize);
        string name = resource.ReadString(BinaryPrimitives.ReadUInt64LittleEndian(t[0x28..]));
        int width = BinaryPrimitives.ReadUInt16LittleEndian(t[0x50..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(t[0x52..]);
        int stride = BinaryPrimitives.ReadUInt16LittleEndian(t[0x56..]);
        uint format = BinaryPrimitives.ReadUInt32LittleEndian(t[0x58..]);
        int levels = Math.Max(1, (int)t[0x5D]);
        ulong dataPointer = BinaryPrimitives.ReadUInt64LittleEndian(t[0x70..]);
        if (!Texture.IsKnownFormat(format))
            throw new InvalidDataException($"Texture {name} uses unsupported format 0x{format:X8}.");

        int length = 0;
        for (int level = 0; level < levels; level++)
            length += Texture.GetLevelSize((TextureFormat)format, width, height, level);
        return new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = levels,
            Stride = stride,
            Format = (TextureFormat)format,
            Data = resource.Resolve(dataPointer, length).ToArray(),
            RawBlock = t.ToArray(),
            ResourceBlockAddress = pointer,
        };
    }

    /// <summary>Writes the dictionary as a standalone RSC7 .ytd file, in the Legacy or Enhanced layout it was read in.</summary>
    public byte[] Save()
    {
        var builder = new Rsc7Builder();
        var header = builder.Add((RawHeader ?? (IsGen9 ? DefaultGen9Header : DefaultHeader)).ToArray());
        var pagesInfo = builder.Add(new byte[0x10 + 8 * 2]);
        builder.Pointer(header, 0x08, pagesInfo);
        WriteEntries(builder, header, Textures, IsGen9);

        // The pages-info block lists every page, so its size depends on the layout it is part of.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var layout = builder.Arrange();
            int needed = 0x10 + 8 * (layout.SystemPages + layout.GraphicsPages);
            if (pagesInfo.Data.Length == needed)
            {
                pagesInfo.Data[8] = (byte)layout.SystemPages;
                pagesInfo.Data[9] = (byte)layout.GraphicsPages;
                return builder.Build(IsGen9 ? Gen9ResourceVersion : ResourceVersion, layout);
            }
            pagesInfo.Data = new byte[needed];
        }
        throw new InvalidDataException("Could not settle the resource page layout.");
    }

    internal static Rsc7Builder.Block AddLegacyDictionary(Rsc7Builder builder, IReadOnlyList<Texture> textures,
        Dictionary<string, Rsc7Builder.Block> textureBlocks)
    {
        var header = builder.Add(DefaultHeader.ToArray());
        WriteEntries(builder, header, textures, gen9: false, textureBlocks);
        return header;
    }

    static void WriteEntries(Rsc7Builder builder, Rsc7Builder.Block header, IReadOnlyList<Texture> textures,
        bool gen9, Dictionary<string, Rsc7Builder.Block>? textureBlocks = null)
    {
        if (textures.Count > ushort.MaxValue)
            throw new InvalidDataException("The texture dictionary contains too many textures.");
        // The game binary-searches textures by name hash, so they must be stored in hash order.
        var ordered = textures
            .Select(t => (Hash: Hashing.GtaHash.Joaat(t.Name), Texture: t))
            .OrderBy(x => x.Hash)
            .ToList();
        if (ordered.Select(x => x.Hash).Distinct().Count() != ordered.Count)
            throw new InvalidDataException("Two textures have the same name.");

        int count = ordered.Count;
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x28), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x2A), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x38), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x3A), (ushort)count);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Data.AsSpan(0x20), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Data.AsSpan(0x30), 0);

        if (count > 0)
        {
            var hashes = builder.Add(new byte[count * 4]);
            var list = builder.Add(new byte[count * 8]);
            builder.Pointer(header, 0x20, hashes);
            builder.Pointer(header, 0x30, list);
            for (int i = 0; i < count; i++)
            {
                var (hash, t) = ordered[i];
                BinaryPrimitives.WriteUInt32LittleEndian(hashes.Data.AsSpan(i * 4), hash);
                var block = gen9 ? AddGen9Texture(builder, t) : AddTexture(builder, t);
                builder.Pointer(list, i * 8, block);
                textureBlocks?.Add(t.Name, block);
            }
        }
    }

    internal static (bool Regular, uint PackedUsage, uint ExtraFlags) ReadLegacyMetadata(Texture texture)
    {
        var block = texture.RawBlock is { Length: TextureBlockSize } raw ? raw : DefaultTextureBlock;
        return (block[0x5C] == 0, BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(0x44)),
            BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(0x4C)));
    }

    internal static Texture WithLegacyMetadata(Texture texture, uint packedUsage, uint extraFlags)
    {
        var block = (texture.RawBlock is { Length: TextureBlockSize } raw ? raw : DefaultTextureBlock).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x44), packedUsage);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x4C), extraFlags);
        return texture with { RawBlock = block };
    }

    /// <summary>A Legacy texture block (0x90) with its name and pixel data.</summary>
    static Rsc7Builder.Block AddTexture(Rsc7Builder builder, Texture t)
    {
        int stride = Texture.ComputeStride(t.Format, t.Width);
        if (stride > ushort.MaxValue)
            throw new InvalidDataException($"'{t.Name}' has a row pitch that cannot be stored in a Legacy texture.");
        var raw = (t.RawBlock is { Length: TextureBlockSize } original ? original : DefaultTextureBlock).ToArray();
        var s = raw.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x50..], (ushort)t.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x52..], (ushort)t.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x54..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x56..], (ushort)stride);
        BinaryPrimitives.WriteUInt32LittleEndian(s[0x58..], (uint)t.Format);
        s[0x5D] = (byte)t.Levels;

        var block = builder.Add(raw);
        var name = builder.Add(System.Text.Encoding.UTF8.GetBytes(t.Name + "\0"), alignment: 1);
        var data = builder.Add(t.Data, physical: true);
        builder.Pointer(block, 0x28, name);
        builder.Pointer(block, 0x70, data);
        return block;
    }

    /// <summary>
    /// An Enhanced texture block (0x80) with its name and pixel data. A block read from
    /// an Enhanced file keeps its other fields (usage, flags) and its DXGI format when the format is unchanged, so an
    /// sRGB variant stays sRGB.
    /// </summary>
    static Rsc7Builder.Block AddGen9Texture(Rsc7Builder builder, Texture t)
    {
        bool hasOriginal = t.RawBlock is { Length: Gen9TextureBlockSize };
        var raw = (hasOriginal ? t.RawBlock! : DefaultGen9TextureBlock).ToArray();
        var s = raw.AsSpan();
        int unitSize = t.IsBlockCompressed ? t.BlockSize : t.BytesPerPixel;
        long units = 0;
        for (int level = 0; level < t.Levels; level++)
            units += t.GetLevelSize(level) / unitSize;
        BinaryPrimitives.WriteUInt32LittleEndian(s[0x08..], checked((uint)units));
        BinaryPrimitives.WriteUInt32LittleEndian(s[0x0C..], (uint)unitSize);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x18..], (ushort)t.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x1A..], (ushort)t.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x1C..], 1);
        if (!hasOriginal || FromDxgi(s[0x1F], t.Name) != t.Format)
            s[0x1F] = (byte)ToDxgi(t.Format);
        s[0x22] = (byte)t.Levels;

        var block = builder.Add(raw);
        var name = builder.Add(System.Text.Encoding.UTF8.GetBytes(t.Name + "\0"), alignment: 1);
        var data = builder.Add(t.Data, physical: true);
        builder.Pointer(block, 0x28, name);
        builder.Pointer(block, 0x30, block, 0x58); // the view object embedded in the block
        builder.Pointer(block, 0x38, data);
        return block;
    }
}
