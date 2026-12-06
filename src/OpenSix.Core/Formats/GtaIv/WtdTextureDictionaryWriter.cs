using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

internal static class WtdTextureDictionaryWriter
{
    const int DictionarySize = 0x20;
    const int PageMapSize = 0x210;
    const int TextureSize = 0x50;
    const uint SystemBase = 0x50000000;
    const uint GraphicsBase = 0x60000000;

    public static byte[] Write(IReadOnlyList<Texture> textures)
    {
        if (textures.Count > ushort.MaxValue)
            throw new InvalidDataException("A WTD cannot contain more than 65,535 textures.");

        // New OpenIV resources use the lowercase class hashes and a root page map.
        int hashOffset = DictionarySize + PageMapSize;
        int pointerOffset = Align(hashOffset + textures.Count * 4, 16);
        int objectOffset = Align(pointerOffset + textures.Count * 4, 16);
        int systemLength = objectOffset + textures.Count * TextureSize;
        int graphicsLength = 0;
        var entries = new List<(Texture Texture, uint Hash, byte[] Name, int NameOffset, int GraphicsOffset)>(textures.Count);
        var hashes = new HashSet<uint>();
        foreach (var texture in textures)
        {
            ValidateTexture(texture);
            if (!WtdTextureDictionary.IsValidTextureName(texture.Name))
                throw new InvalidDataException($"'{texture.Name}' cannot be represented as a WTD texture name.");
            uint hash = GtaHash.Joaat(texture.Name);
            if (!hashes.Add(hash))
                throw new InvalidDataException($"The WTD contains a duplicate texture hash for '{texture.Name}'.");
            byte[] name = Encoding.Latin1.GetBytes($"pack:/{texture.Name}.dds\0");
            entries.Add((texture, hash, name, systemLength, graphicsLength));
            systemLength = checked(systemLength + name.Length);
            graphicsLength = checked(Align(graphicsLength + texture.Data.Length, 16));
        }
        entries.Sort((left, right) => left.Hash.CompareTo(right.Hash));

        uint systemFlags = SegmentFlags(ref systemLength);
        uint graphicsFlags = SegmentFlags(ref graphicsLength);
        var system = new byte[systemLength];
        var graphics = new byte[graphicsLength];
        WriteWord(system, 0, GtaHash.Joaat("pgDictionary<grcTexturePC>"));
        WriteWord(system, 4, SystemBase + DictionarySize);
        WriteWord(system, 0x0C, 1);
        if (entries.Count != 0)
        {
            WriteWord(system, 0x10, SystemBase + (uint)hashOffset);
            WriteWord(system, 0x18, SystemBase + (uint)pointerOffset);
        }
        WriteHalfWord(system, 0x14, textures.Count);
        WriteHalfWord(system, 0x16, textures.Count);
        WriteHalfWord(system, 0x1C, textures.Count);
        WriteHalfWord(system, 0x1E, textures.Count);
        system.AsSpan(DictionarySize + 4, PageMapSize - 4).Fill(0xCD);

        for (int i = 0; i < entries.Count; i++)
        {
            var (texture, hash, name, nameOffset, pixelOffset) = entries[i];
            int at = objectOffset + i * TextureSize;
            WriteWord(system, hashOffset + i * 4, hash);
            WriteWord(system, pointerOffset + i * 4, SystemBase + (uint)at);
            var block = system.AsSpan(at, TextureSize);
            WriteWord(block, 0, GtaHash.Joaat("grcTexturePC"));
            WriteHalfWord(block, 0x0A, 1);
            WriteWord(block, 0x14, SystemBase + (uint)nameOffset);
            WriteHalfWord(block, 0x1C, texture.Width);
            WriteHalfWord(block, 0x1E, texture.Height);
            WriteWord(block, 0x20, (uint)texture.Format);
            WriteHalfWord(block, 0x24, Texture.ComputeStride(texture.Format, texture.Width));
            block[0x27] = (byte)texture.Levels;
            if (texture.RawBlock is { Length: TextureSize } original)
                original.AsSpan(0x28, 0x18).CopyTo(block[0x28..]);
            else
                for (int component = 0; component < 3; component++)
                    WriteWord(block, 0x28 + component * 4, 0x3F800000);
            WriteWord(block, 0x48, GraphicsBase + (uint)pixelOffset);
            name.CopyTo(system.AsSpan(nameOffset));
            texture.Data.CopyTo(graphics.AsSpan(pixelOffset));
        }

        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        WriteWord(header, 0, Rsc5Resource.Magic);
        WriteWord(header, 4, WtdTextureDictionary.ResourceType);
        WriteWord(header, 8, 0xC0000000 | systemFlags | (graphicsFlags << 15));
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressed.Write(system);
            compressed.Write(graphics);
        }
        return output.ToArray();
    }

    static void ValidateTexture(Texture texture)
    {
        if (!WtdTextureDictionary.IsSupportedFormat(texture.Format) || texture.SurfaceCount != 1 || texture.IsCubeMap ||
            texture.Width is < 1 or > 16384 || texture.Height is < 1 or > 16384 ||
            texture.Levels < 1 || texture.Levels > BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) + 1 ||
            Texture.ComputeStride(texture.Format, texture.Width) > ushort.MaxValue)
            throw new InvalidDataException($"'{texture.Name}' does not have a supported GTA IV PC texture layout.");
        int expected = 0;
        for (int level = 0; level < texture.Levels; level++)
            expected = checked(expected + texture.GetLevelSize(level));
        if (texture.Data.Length != expected)
            throw new InvalidDataException($"'{texture.Name}' has a texture payload of the wrong length.");
    }

    static uint SegmentFlags(ref int length)
    {
        const int segmentLimit = 0x10000000;
        if (length > segmentLimit)
            throw new InvalidDataException("A WTD segment exceeds the 28-bit resource pointer range.");
        int unit = 256;
        int shift = 0;
        length = Align(length, unit);
        while (length / unit > 0x7FF)
        {
            unit <<= 1;
            shift++;
            length = Align(length, unit);
        }
        return (uint)(length / unit | (shift << 11));
    }

    static int Align(int value, int alignment) => checked(value + alignment - 1) & -alignment;
    static void WriteWord(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    static void WriteHalfWord(Span<byte> data, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], (ushort)value);
}
