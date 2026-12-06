using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>Writes textures to a PC Max Payne 3 type-11 RSC5 WTD.</summary>
public static class MaxPayneTextureDictionaryWriter
{
    public const uint ResourceType = 0x0B;
    internal const int TextureRecordSize = 0x5C;
    const int DictionarySize = 0x20;
    const int SegmentLimit = 0x10000000;
    const uint SystemBase = 0x50000000;
    const uint GraphicsBase = 0x60000000;

    public static bool CanWrite(IReadOnlyList<Texture> textures)
    {
        try
        {
            ValidateDictionary(textures);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static void ValidateTexture(Texture texture)
    {
        if (string.IsNullOrWhiteSpace(texture.Name) || texture.Name.Length > 4000 ||
            texture.Name.Any(c => c > 0xFF || char.IsControl(c) || c is '/' or '\\'))
            throw new InvalidDataException($"'{texture.Name}' cannot be represented as a Max Payne 3 texture name.");
        int expectedSurfaces = texture.IsCubeMap ? 6 : 1;
        byte type = GetTextureType(texture);
        if (!Texture.IsKnownFormat((uint)texture.Format) || texture.Format == TextureFormat.BC7 ||
            texture.SurfaceCount != expectedSurfaces || texture.DxgiFormat.HasValue ||
            (texture.IsCubeMap && (texture.Width != texture.Height || texture.IsVolume)) ||
            texture.VolumeDepth is < 0 or > ushort.MaxValue ||
            texture.RawBlock is { Length: TextureRecordSize } original && original[0x2C] != type ||
            texture.Width is < 1 or > 16384 || texture.Height is < 1 or > 16384 ||
            texture.Levels < 1 || texture.Levels > BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) + 1)
            throw new InvalidDataException($"'{texture.Name}' does not use a writable Max Payne 3 texture layout.");
        if (texture.IsVolume && (texture.VolumeDepth >> (texture.Levels - 1)) == 0)
            throw new InvalidDataException($"'{texture.Name}' has a volume mip with an empty depth.");
        int stride = Texture.ComputeStride(texture.Format, texture.Width);
        if (stride > ushort.MaxValue)
            throw new InvalidDataException($"'{texture.Name}' exceeds the Max Payne 3 texture stride limit.");

        long expected = 0;
        for (int level = 0; level < texture.Levels; level++)
        {
            int levelSize = texture.GetLevelSize(level);
            // The native writer addresses a mip as shifted pitch times shifted height.
            if (levelSize != (stride >> level) * (texture.Height >> level))
                throw new InvalidDataException($"'{texture.Name}' has a mip that cannot be stored with the native Max Payne 3 pitch.");
            expected += (long)levelSize * (texture.IsVolume ? texture.GetSurfaceCount(level) : 1);
        }
        expected *= texture.SurfaceCount;
        if (texture.Data.Length != expected || expected > SegmentLimit)
            throw new InvalidDataException($"'{texture.Name}' has an invalid Max Payne 3 texture payload length.");
    }

    public static byte[] Write(IReadOnlyList<Texture> textures)
    {
        var (systemLength, graphicsLength) = ValidateDictionary(textures);
        uint systemFlags = SegmentFlags(ref systemLength);
        uint graphicsFlags = SegmentFlags(ref graphicsLength);
        var system = new byte[systemLength];
        var graphics = new byte[graphicsLength];

        int hashOffset = DictionarySize;
        int valueOffset = Align16(hashOffset + textures.Count * 4);
        int textureOffset = Align16(valueOffset + textures.Count * 4);
        int nameOffset = textureOffset + textures.Count * Align16(TextureRecordSize);
        int pixelOffset = 0;

        Word(system, 0, GtaHash.Joaat("pgDictionary<grcTexturePC>"));
        // This is the unassigned page map used by the native Max Payne 3 WTD creator.
        Word(system, 4, uint.MaxValue);
        Word(system, 0x0C, 1);
        if (textures.Count != 0)
        {
            Word(system, 0x10, SystemBase + (uint)hashOffset);
            Word(system, 0x18, SystemBase + (uint)valueOffset);
        }
        Half(system, 0x14, textures.Count);
        Half(system, 0x16, textures.Count);
        Half(system, 0x1C, textures.Count);
        Half(system, 0x1E, textures.Count);

        foreach (var (texture, hash) in textures
                     .Select(texture => (Texture: texture, Hash: GtaHash.JoaatUtf16(texture.Name)))
                     .OrderBy(entry => entry.Hash))
        {
            Word(system, hashOffset, hash);
            Word(system, valueOffset, SystemBase + (uint)textureOffset);
            var block = system.AsSpan(textureOffset, TextureRecordSize);
            WriteTexture(block, texture, SystemBase + (uint)nameOffset, GraphicsBase + (uint)pixelOffset);
            byte[] name = Encoding.Latin1.GetBytes($"pack:/{texture.Name}.dds\0");
            name.CopyTo(system.AsSpan(nameOffset));
            texture.Data.CopyTo(graphics.AsSpan(pixelOffset));

            hashOffset += 4;
            valueOffset += 4;
            textureOffset += Align16(TextureRecordSize);
            nameOffset += Align16(name.Length);
            pixelOffset += Align16(texture.Data.Length);
        }

        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        Word(header, 0, Rsc5Resource.Magic);
        Word(header, 4, ResourceType);
        Word(header, 8, 0xC0000000 | systemFlags | (graphicsFlags << 15));
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressed.Write(system);
            compressed.Write(graphics);
        }
        return output.ToArray();
    }

    internal static void WriteTexture(Span<byte> block, Texture texture, uint name, uint pixels)
    {
        Word(block, 0, GtaHash.Joaat("grcTexturePC"));
        Word(block, 8, 1);
        Word(block, 0x18, name);
        Half(block, 0x20, texture.Width);
        Half(block, 0x22, texture.Height);
        Half(block, 0x24, texture.IsVolume ? texture.VolumeDepth : 1);
        Half(block, 0x26, Texture.ComputeStride(texture.Format, texture.Width));
        Word(block, 0x28, (uint)texture.Format);
        if (texture.IsCubeMap)
            Half(block, 0x0E, texture.SurfaceCount - 1);
        block[0x2C] = GetTextureType(texture);
        block[0x2D] = (byte)texture.Levels;
        if (texture.RawBlock is { Length: TextureRecordSize } original)
        {
            uint classHash = BinaryPrimitives.ReadUInt32LittleEndian(original);
            if (classHash != 0)
                Word(block, 0, classHash);
            original.AsSpan(0x2E, 0x1A).CopyTo(block[0x2E..]);
        }
        else
        {
            Word(block, 0x30, 0x3F800000);
            Word(block, 0x34, 0x3F800000);
            Word(block, 0x38, 0x3F800000);
        }
        Word(block, 0x50, pixels);
    }

    static (int SystemSize, int GraphicsSize) ValidateDictionary(IReadOnlyList<Texture> textures)
    {
        if (textures.Count > ushort.MaxValue)
            throw new InvalidDataException("A Max Payne 3 WTD cannot contain more than 65,535 textures.");
        long system = DictionarySize + 2L * Align16(textures.Count * 4) + (long)textures.Count * Align16(TextureRecordSize);
        long graphics = 0;
        var hashes = new HashSet<uint>();
        foreach (var texture in textures)
        {
            ValidateTexture(texture);
            if (!hashes.Add(GtaHash.JoaatUtf16(texture.Name)))
                throw new InvalidDataException($"The WTD contains a duplicate hash for '{texture.Name}'.");
            system += Align16(texture.Name.Length + "pack:/.dds\0".Length);
            graphics += Align16(texture.Data.Length);
        }
        if (system > SegmentLimit || graphics > SegmentLimit)
            throw new InvalidDataException("A Max Payne 3 WTD segment exceeds the RSC5 pointer range.");
        return ((int)system, (int)graphics);
    }

    static uint SegmentFlags(ref int length)
    {
        int unit = 256;
        int shift = 0;
        while ((length + unit - 1) / unit > 0x7FF)
        {
            unit <<= 1;
            shift++;
        }
        int count = (length + unit - 1) / unit;
        length = unit * count;
        return (uint)(count | (shift << 11));
    }

    static int Align16(int value) => (value + 15) & -16;
    static byte GetTextureType(Texture texture) => texture.IsVolume ? (byte)3 : texture.IsCubeMap ? (byte)1 : (byte)0;
    static void Word(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    static void Half(Span<byte> data, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], (ushort)value);
}
