using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

internal static class WtdTestFixture
{
    public static byte[] Create(bool compressed, bool includeBrokenTexture = false)
    {
        var system = new byte[0x400];
        var graphics = new byte[0x100];
        var textures = new List<(string Name, TextureFormat Format, ushort Width, ushort Height, ushort Stride, byte Levels, int GraphicsOffset)>
        {
            ("gradient", TextureFormat.X8R8G8B8, 4, 2, 20, 2, 0x60),
            ("palette", TextureFormat.R5G6B5, 2, 1, 4, 1, 0xA0),
            ("tiles", TextureFormat.DXT1, 8, 8, 4, 3, 0),
        };
        if (includeBrokenTexture)
            textures.Add(("broken", TextureFormat.A8R8G8B8, 4, 2, 16, 1, 0xF8));

        WriteU32(0x0C, 1);
        WriteU32(0x10, 0x50000020);
        WriteU16(0x14, (ushort)textures.Count);
        WriteU16(0x16, (ushort)textures.Count);
        WriteU32(0x18, 0x50000030);
        WriteU16(0x1C, (ushort)textures.Count);
        WriteU16(0x1E, (ushort)textures.Count);
        int index = 0;
        foreach (var texture in textures.OrderBy(texture => GtaHash.Joaat(texture.Name)))
        {
            int blockOffset = 0x60 + index * 0x60;
            int nameOffset = 0x200 + index * 0x40;
            WriteU32(0x20 + index * 4, GtaHash.Joaat(texture.Name));
            WriteU32(0x30 + index * 4, 0x50000000u + (uint)blockOffset);
            WriteU16(blockOffset + 0x0A, 1);
            WriteU32(blockOffset + 0x14, 0x50000000u + (uint)nameOffset);
            WriteU16(blockOffset + 0x1C, texture.Width);
            WriteU16(blockOffset + 0x1E, texture.Height);
            WriteU32(blockOffset + 0x20, (uint)texture.Format);
            WriteU16(blockOffset + 0x24, texture.Stride);
            system[blockOffset + 0x27] = texture.Levels;
            WriteU32(blockOffset + 0x48, 0x60000000u + (uint)texture.GraphicsOffset);
            Encoding.ASCII.GetBytes($"pack:/{texture.Name}.dds\0").CopyTo(system, nameOffset);
            index++;
        }

        for (int block = 0; block < 4; block++)
            BinaryPrimitives.WriteUInt16LittleEndian(graphics.AsSpan(block * 8), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(graphics.AsSpan(32), 0x07E0);
        BinaryPrimitives.WriteUInt16LittleEndian(graphics.AsSpan(40), 0x001F);
        graphics.AsSpan(0x60, 50).Fill(0xCC);
        graphics.AsSpan(0x60, 16).Fill(0x12);
        graphics.AsSpan(0x74, 16).Fill(0x34);
        graphics.AsSpan(0x88, 8).Fill(0x56);
        BinaryPrimitives.WriteUInt16LittleEndian(graphics.AsSpan(0xA0), 0x07E0);
        BinaryPrimitives.WriteUInt16LittleEndian(graphics.AsSpan(0xA2), 0xF800);

        uint flags = 0x80000000u | (uint)(system.Length >> 8) | ((uint)(graphics.Length >> 8) << 15);
        using var file = new MemoryStream();
        using (var header = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            header.Write(Rsc5Resource.Magic);
            header.Write(WtdTextureDictionary.ResourceType);
            header.Write(compressed ? flags | 0x40000000u : flags);
        }
        if (compressed)
        {
            using var zlib = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true);
            zlib.Write(system);
            zlib.Write(graphics);
        }
        else
        {
            file.Write(system);
            file.Write(graphics);
        }
        return file.ToArray();

        void WriteU32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(offset), value);
        void WriteU16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(offset), value);
    }
}
