using System.Buffers.Binary;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Writes a texture as GTA VI (Xbox Series) keeps one: the 0x70-byte texture block and its pixel data in the GPU's tiled
/// layout (AMD's 4 KB standard swizzle). The reverse of <see cref="Gta6TextureDictionary"/>'s reading.
/// </summary>
static class Gta6TextureWriter
{
    public const int BlockSize = 0x70;
    const byte StandardSwizzle = 5;

    /// <summary>
    /// A texture block and its tiled pixel data. The block's pointers (pixel data +18, its own +50 at +28, the name record
    /// at +30) are left for the caller to fill in.
    /// </summary>
    public sealed record Written(byte[] Block, byte[] Pixels);

    /// <param name="texture">A 2D texture with its mips as linear rows (GTA V's layout).</param>
    /// <param name="dxgi">The DXGI format to declare (the same data, e.g. BC1 as its sRGB form for colour textures).</param>
    public static Written Write(Texture texture, byte dxgi)
    {
        if (texture.SurfaceCount != 1 || texture.IsCubeMap || texture.IsVolume)
            throw new NotSupportedException($"{texture.Name}: only plain 2D textures are written.");
        bool compressed = texture.IsBlockCompressed;
        int unit = compressed ? texture.BlockSize : texture.BytesPerPixel;
        int levels = Math.Max(1, texture.Levels);
        var layout = new Gta6SwizzleLayout(texture.Width, texture.Height, 1, levels, unit, compressed, volume: false);
        var pixels = new byte[layout.TotalSize];
        for (int level = 0; level < levels; level++)
            layout.Write(texture.Data.AsSpan(texture.GetLevelOffset(level), texture.GetLevelSize(level)), level, 0, pixels);

        // +08 elements, +0C element size, +0E 8, +10 0x980, +38 width, +3A height, +3C depth, +3E dimension (1: 2D),
        // +3F DXGI format, +40 swizzle mode, +42 mips, +44 0x10000, +4C 2, +60 0xFFFFFFFFFFFF0241 (as the game's own).
        var block = new byte[BlockSize];
        var span = block.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x08..], checked((uint)(layout.TotalSize / unit)));
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x0C..], (ushort)unit);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x0E..], 8);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x10..], 0x980);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x38..], (ushort)texture.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x3A..], (ushort)texture.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(span[0x3C..], 1);
        span[0x3E] = 1;
        span[0x3F] = dxgi;
        span[0x40] = StandardSwizzle;
        span[0x42] = (byte)levels;
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x44..], 0x10000);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x4C..], 2);
        BinaryPrimitives.WriteUInt64LittleEndian(span[0x60..], 0xFFFF_FFFF_FFFF_0241);
        return new Written(block, pixels);
    }

    /// <summary>The DXGI format a GTA V texture's data is in; colour textures (albedo) as sRGB.</summary>
    public static byte Dxgi(Texture texture, bool srgb) => texture.Format switch
    {
        TextureFormat.DXT1 => (byte)(srgb ? 72 : 71),
        TextureFormat.DXT3 => (byte)(srgb ? 75 : 74),
        TextureFormat.DXT5 => (byte)(srgb ? 78 : 77),
        TextureFormat.ATI1 => 80,
        TextureFormat.ATI2 => 83,
        TextureFormat.BC7 => (byte)(srgb ? 99 : 98),
        TextureFormat.A8B8G8R8 => (byte)(srgb ? 29 : 28),
        TextureFormat.A8R8G8B8 => (byte)(srgb ? 91 : 87),
        _ => throw new NotSupportedException($"{texture.Name} is in {texture.Format}, which is not written for GTA VI."),
    };
}
