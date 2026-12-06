using System.Buffers.Binary;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class Rdr2TextureDictionaryTests
{
    [Fact]
    public void RepackagesNonPowerOfTwoMipRowsAndKeepsTheExactDxgiFormat()
    {
        byte[] data = Enumerable.Repeat((byte)0xEE, 192 * 4).ToArray();
        var expected = new List<byte>();
        AddLevel(0, 9, 5, 64);
        AddLevel(512, 4, 2, 32);

        var dictionary = Rdr2TextureDictionary.Load(Fixture(9, 5, depth: 1, dimension: 1, format: 29, mips: 2, unit: 4, data));
        Assert.Empty(dictionary.Issues);
        var texture = Assert.Single(dictionary.Dictionary.Textures);
        Assert.Equal("test_texture", texture.Name);
        Assert.Equal(expected, texture.Data);
        Assert.Equal(2, texture.Levels);
        Assert.Equal<byte?>(29, texture.DxgiFormat);
        Assert.Equal([3, 2, 1, 255], BcDecoder.DecodeToBgra(texture)[..4]);
        byte[] dds = DdsWriter.Write(texture);
        Assert.Equal(29u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(128)));
        Assert.Equal(expected, dds[148..]);

        void AddLevel(int start, int width, int height, int pitch)
        {
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    byte[] rgba = [(byte)(x + 1), (byte)(y + 2), 3, 255];
                    rgba.CopyTo(data, start + y * pitch + x * 4);
                    expected.AddRange(rgba);
                }
        }
    }

    [Fact]
    public void WritesSixCubeFacesAndTheirMipsToDds()
    {
        const int storedMipSize = 8 * 8 * 8;
        byte[] data = new byte[8 * 2 * storedMipSize];
        byte[] expected = new byte[6 * 2 * 8];
        for (int i = 0; i < 12; i++)
        {
            data.AsSpan(i * storedMipSize, 8).Fill((byte)(i + 1));
            expected.AsSpan(i * 8, 8).Fill((byte)(i + 1));
        }

        var dictionary = Rdr2TextureDictionary.Load(Fixture(4, 4, depth: 6, dimension: 2, format: 71, mips: 2, unit: 8, data));
        Assert.Empty(dictionary.Issues);
        var texture = Assert.Single(dictionary.Dictionary.Textures);
        Assert.True(texture.IsCubeMap);
        Assert.Equal(6, texture.SurfaceCount);
        byte[] dds = DdsWriter.Write(texture);
        Assert.Equal(0xFE00u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(112)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(136)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(140)));
        Assert.Equal(expected, dds[148..]);
    }

    [Fact]
    public void DecodesSixCubeFacesAtEachMipWithoutReadingOtherSurfaces()
    {
        const int storedMipSize = 8 * 8 * 4;
        byte[] storage = new byte[8 * 2 * storedMipSize];
        for (int face = 0; face < 6; face++)
        {
            storage.AsSpan((face * 2) * storedMipSize, storedMipSize).Fill((byte)(face + 1));
            storage.AsSpan((face * 2 + 1) * storedMipSize, storedMipSize).Fill((byte)(face + 20));
        }

        var result = Rdr2TextureDictionary.Load(Fixture(4, 4, depth: 6, dimension: 2, format: 28, mips: 2, unit: 4, storage));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.True(texture.IsCubeMap);
        for (int face = 0; face < 6; face++)
        {
            byte[] baseMip = BcDecoder.DecodeToBgra(texture, level: 0, surface: face);
            byte[] lowerMip = BcDecoder.DecodeToBgra(texture, level: 1, surface: face);
            Assert.Equal(4 * 4 * 4, baseMip.Length);
            Assert.Equal(2 * 2 * 4, lowerMip.Length);
            Assert.All(baseMip, channel => Assert.Equal(face + 1, channel));
            Assert.All(lowerMip, channel => Assert.Equal(face + 20, channel));
        }
        Assert.Equal(BcDecoder.DecodeToBgra(texture, level: 1, surface: 0), BcDecoder.DecodeToBgra(texture, level: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BcDecoder.DecodeToBgra(texture, level: 1, surface: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => BcDecoder.DecodeToBgra(texture, level: 2, surface: 3));
    }

    static Rsc8Resource Fixture(ushort width, ushort height, ushort depth, byte dimension, byte format, byte mips, int unit, byte[] data)
    {
        const int resourceHeader = 16, systemSize = 512;
        var bytes = new byte[resourceHeader + systemSize + data.Length];
        "RSC8"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0x1F02);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), systemSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), data.Length);

        var system = bytes.AsSpan(resourceHeader, systemSize);
        BinaryPrimitives.WriteUInt64LittleEndian(system[0x30..], 0x50000040);
        BinaryPrimitives.WriteUInt16LittleEndian(system[0x38..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(system[0x40..], 0x50000080);
        var texture = system[0x80..];
        BinaryPrimitives.WriteInt32LittleEndian(texture[0x08..], data.Length / unit);
        BinaryPrimitives.WriteInt32LittleEndian(texture[0x0C..], unit);
        BinaryPrimitives.WriteUInt16LittleEndian(texture[0x18..], width);
        BinaryPrimitives.WriteUInt16LittleEndian(texture[0x1A..], height);
        BinaryPrimitives.WriteUInt16LittleEndian(texture[0x1C..], depth);
        texture[0x1E] = dimension;
        texture[0x1F] = format;
        texture[0x22] = mips;
        BinaryPrimitives.WriteUInt64LittleEndian(texture[0x28..], 0x50000100);
        BinaryPrimitives.WriteUInt64LittleEndian(texture[0x38..], 0x60000000);
        "test_texture\0"u8.CopyTo(system[0x100..]);
        data.CopyTo(bytes, resourceHeader + systemSize);
        return Rsc8Resource.Load(bytes);
    }
}
