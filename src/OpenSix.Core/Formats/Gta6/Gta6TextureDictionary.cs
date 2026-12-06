using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI (Xbox Series) texture dictionary: an RPF9 resource of type 5 (<c>ztd</c>). The dictionary is laid out as
/// RDR2's, with each texture a 0x70-byte block; the pixel data is in the Xbox GPU's tiled layout (AMD's 4 KB
/// "standard" swizzle, mode 5), which is undone here into the linear mip chains the texture viewer shows.
/// </summary>
public sealed class Gta6TextureDictionary
{
    public const uint ResourceKind = 5;
    const int TextureBlockSize = 0x70;
    const byte StandardSwizzle = 5;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues { get; }

    readonly byte[] data;
    readonly long systemSize;

    /// <param name="data">The resource's inflated data: its system section, then its graphics section.</param>
    /// <param name="resourceFlags">The resource record's page flags; the low word's size is the system section's.</param>
    /// <param name="root">The dictionary's offset: 0 for a texture dictionary, a drawable's shader group's for embedded textures.</param>
    Gta6TextureDictionary(byte[] data, ulong resourceFlags, long root = 0)
    {
        this.data = data;
        systemSize = (long)(resourceFlags & 0xFFFFFFF0);
        var issues = new List<string>();
        Issues = issues;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(Slice(root + 0x38, 2));
        if (count > 8192)
            throw new InvalidDataException("The GTA VI texture count exceeds the supported range.");
        if (count == 0)
            return;
        long list = Offset(BinaryPrimitives.ReadUInt64LittleEndian(Slice(root + 0x30, 8)));
        // Each texture is untiled on its own thread; they are listed (and their issues reported) in the dictionary's order.
        var textures = new Texture?[count];
        var errors = new Exception?[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = count < 4 ? 1 : -1 }, i =>
        {
            try
            {
                textures[i] = ReadTexture(Offset(BinaryPrimitives.ReadUInt64LittleEndian(Slice(list + i * 8, 8))));
            }
            catch (Exception error)
            {
                errors[i] = error;
            }
        });
        for (int i = 0; i < count; i++)
        {
            if (errors[i] is InvalidDataException or ArgumentOutOfRangeException)
                issues.Add($"Texture {i + 1}. {errors[i]!.Message}");
            else if (errors[i] is { } error)
                ExceptionDispatchInfo.Throw(error);
            else
                Dictionary.Textures.Add(textures[i]!);
        }
    }

    public static Gta6TextureDictionary Load(byte[] data, ulong resourceFlags) => new(data, resourceFlags);

    /// <summary>Reads the texture dictionary a drawable's shader group embeds, at <paramref name="offset"/> in the resource.</summary>
    internal static Gta6TextureDictionary LoadEmbedded(byte[] data, ulong resourceFlags, long offset) => new(data, resourceFlags, offset);

    // Pointers into the system section start at 0x50000000, into the graphics section (pixel data) at 0x60000000.
    long Offset(ulong pointer) => (pointer >> 28) switch
    {
        5 => (long)(pointer & 0x0FFFFFFF),
        6 => systemSize + (long)(pointer & 0x0FFFFFFF),
        _ => throw new InvalidDataException($"Invalid GTA VI resource pointer 0x{pointer:X}."),
    };

    ReadOnlySpan<byte> Slice(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset > data.Length - length)
            throw new InvalidDataException("Data in the GTA VI texture dictionary lies outside the resource.");
        return data.AsSpan((int)offset, (int)length);
    }

    // A texture's name record holds 8 zero bytes and then the name (texture dictionaries), or a pointer tagged with +5 to a
    // {u32 6; u32 0; u32 joaat(name); u32 0} record and then a 64-bit hash (textures embedded in drawables, which keep no
    // names). Those are named by the hash, as "0x" and 8 hex digits.
    string ReadName(long offset)
    {
        ulong record = BinaryPrimitives.ReadUInt64LittleEndian(Slice(offset, 8));
        if (record != 0)
            return HashName(BinaryPrimitives.ReadUInt32LittleEndian(Slice(Offset(record & ~7UL) + 8, 4)));
        offset += 8;
        var rest = data.AsSpan((int)offset, Math.Min(256, data.Length - (int)offset));
        int end = rest.IndexOf((byte)0);
        return System.Text.Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]);
    }

    /// <summary>The name given to a texture known only by the joaat hash of its name.</summary>
    internal static string HashName(uint hash) => $"0x{hash:X8}";

    /// <summary>The joaat hash a texture's name stands for: the hash itself for textures named by <see cref="HashName"/>.</summary>
    internal static uint NameHash(string name) =>
        name.Length == 10 && name.StartsWith("0x", StringComparison.Ordinal) &&
        uint.TryParse(name.AsSpan(2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out uint hash)
            ? hash : Hashing.GtaHash.Joaat(name);

    // Texture block: +0x08 stored elements (4×4 blocks for compressed formats), +0x0C bytes per element, +0x18 pixel
    // data, +0x30 name record (see ReadName), +0x38 width, +0x3A height, +0x3C depth (array
    // size, 6 per cube, or volume depth), +0x3E dimension (1 2D, 2 cube, 3 volume), +0x3F DXGI format, +0x40 swizzle
    // mode, +0x42 mip count.
    Texture ReadTexture(long offset)
    {
        var block = Slice(offset, TextureBlockSize);
        string name = ReadName(Offset(BinaryPrimitives.ReadUInt64LittleEndian(block[0x30..])));
        uint elements = BinaryPrimitives.ReadUInt32LittleEndian(block[0x08..]);
        int elementSize = BinaryPrimitives.ReadUInt16LittleEndian(block[0x0C..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(block[0x38..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(block[0x3A..]);
        int depth = Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(block[0x3C..]));
        byte dimension = block[0x3E], dxgi = block[0x3F], swizzle = block[0x40];
        int levels = Math.Max(1, (int)block[0x42]);
        if (swizzle != StandardSwizzle)
            throw new InvalidDataException($"{name} uses swizzle mode {swizzle}, which OpenSix does not undo yet.");
        if (dimension is < 1 or > 3)
            throw new InvalidDataException($"{name} uses an unsupported texture dimension {dimension}.");
        var format = dxgi is 95 or 96 ? TextureFormat.BC6H : TextureDictionary.FromDxgi(dxgi, name);
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || levels > 15)
            throw new InvalidDataException($"{name} has invalid texture dimensions or mip count.");
        bool volume = dimension == 3, cube = dimension == 2;
        if (cube && depth % 6 != 0)
            throw new InvalidDataException($"{name} has an incomplete cube map.");

        var probe = new Texture { Name = name, Width = width, Height = height, Levels = 1, Stride = 0, Format = format, Data = [] };
        bool compressed = probe.IsBlockCompressed;
        int unit = compressed ? probe.BlockSize : probe.BytesPerPixel;
        if (unit != elementSize)
            throw new InvalidDataException($"{name} stores {elementSize}-byte elements for a {unit}-byte format.");
        var layout = new Gta6SwizzleLayout(width, height, depth, levels, unit, compressed, volume);
        if (layout.TotalSize != (long)elements * elementSize)
            throw new InvalidDataException($"{name} does not match the expected tiled layout.");
        var pixels = Slice(Offset(BinaryPrimitives.ReadUInt64LittleEndian(block[0x18..])), layout.TotalSize);

        // A volume's smallest mips share a tail block whose placement is not known yet; its larger mips read.
        int readLevels = volume ? layout.FirstTailLevel : levels;
        if (readLevels == 0)
            throw new InvalidDataException($"{name} is a volume texture held entirely in a mip tail, which OpenSix does not read yet.");
        var texture = new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = readLevels,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            SurfaceCount = volume ? 1 : depth,
            IsCubeMap = cube,
            VolumeDepth = volume ? depth : 0,
            DxgiFormat = dxgi,
            Data = [],
        };
        var linear = new byte[texture.GetLevelOffset(readLevels) * (volume ? 1 : depth)];
        for (int level = 0; level < readLevels; level++)
            for (int surface = 0; surface < texture.GetSurfaceCount(level); surface++)
                layout.Read(pixels, level, volume ? 0 : surface, volume ? surface : 0,
                    linear.AsSpan(texture.GetLevelOffset(level, surface), texture.GetLevelSize(level)));
        return texture with { Data = linear };
    }
}
