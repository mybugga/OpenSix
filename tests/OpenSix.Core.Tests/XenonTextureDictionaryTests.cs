using System.Buffers.Binary;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public sealed class XenonTextureDictionaryTests
{
    [Fact]
    public void UntilesBc1BlocksAndRestoresTheirByteOrder()
    {
        // Byte offsets for the first 4×4 blocks from the Xenon CoordsToOffset routine.
        int[] offsets = [0, 8, 32, 40, 16, 24, 48, 56, 512, 520, 544, 552, 528, 536, 560, 568];
        byte[] pixels = new byte[16 * 8];
        byte[] stored = new byte[576];
        for (int i = 0; i < offsets.Length; i++)
        {
            byte[] block = i % 2 == 0 ? [0, 0xF8, 0, 0, 0, 0, 0, 0] : [0xE0, 7, 0, 0, 0, 0, 0, 0];
            block.CopyTo(pixels, i * 8);
            for (int j = 0; j < block.Length; j++)
                stored[offsets[i] + (j ^ 1)] = block[j];
        }
        var result = XenonTextureDictionary.Load(Fixture(new Input("swizzled", 16, 16, 18, 32, 1, stored, Tiled: true)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(("swizzled", TextureFormat.DXT1, 16, 16, 1), (texture.Name, texture.Format, texture.Width, texture.Height, texture.Levels));
        Assert.Equal(pixels, texture.Data);
        byte[] bgra = BcDecoder.DecodeToBgra(texture, 0);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, bgra[..4]);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, bgra[16..20]);
        Assert.Equal(pixels, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Theory]
    [InlineData(19, TextureFormat.DXT3)]
    [InlineData(20, TextureFormat.DXT5)]
    public void RestoresTheNativeAlphaAndColorBlocks(byte format, TextureFormat expected)
    {
        byte[] color = [0, 0xF8, 0, 0, 0, 0, 0, 0];
        byte[] pixels = format == 19
            ? [255, 255, 255, 255, 255, 255, 255, 255, .. color]
            : [255, 0, 0, 0, 0, 0, 0, 0, .. color];
        var stored = pixels.Select((_, at) => pixels[at ^ 2]).ToArray();
        var result = XenonTextureDictionary.Load(Fixture(new Input("alpha", 4, 4, format, 32, 3, stored)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(expected, texture.Format);
        Assert.Equal(pixels, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
    }

    [Fact]
    public void ReadsTheBaseOfALinearPackedTextureWithPaddedRows()
    {
        // The square's base begins at texel (16, 0), with the next row 256 bytes farther along.
        byte[] stored = new byte[328];
        byte[] firstRow = [255, 10, 20, 30, 255, 40, 50, 60];
        byte[] secondRow = [255, 70, 80, 90, 255, 100, 110, 120];
        firstRow.CopyTo(stored, 64);
        secondRow.CopyTo(stored, 320);
        var result = XenonTextureDictionary.Load(Fixture(new Input("linear", 2, 2, 6, 64, 2, stored, Packed: true)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.A8R8G8B8, texture.Format);
        Assert.Equal(new byte[] { 30, 20, 10, 255, 60, 50, 40, 255, 90, 80, 70, 255, 120, 110, 100, 255 }, texture.Data);
    }

    [Fact]
    public void ReadsSeparateXboxPagesForThePackedBaseAndLowerMip()
    {
        byte[] stored = new byte[328];
        stored.AsSpan(64, 8).Fill(10);
        stored.AsSpan(320, 8).Fill(20);
        byte[] lower = new byte[36];
        new byte[] { 255, 90, 80, 70 }.CopyTo(lower, 32);
        var result = XenonTextureDictionary.Load(Fixture(new Input("packed", 2, 2, 6, 64, 2, stored, Packed: true,
            MaxMip: 1, MipPixels: lower)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(new byte[] { 70, 80, 90, 255 }, BcDecoder.DecodeToBgra(texture, 1));
        var dds = DdsReader.Read(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(2, dds.Levels);
        Assert.Equal(texture.Data, dds.Data);
    }

    [Fact]
    public void AdvancesBetweenUnpackedMipsUsingPaddedSubresources()
    {
        byte[] lower = new byte[8192 + 256 + 40];
        for (int row = 0; row < 4; row++)
            lower.AsSpan(row * 256, 80).Fill((byte)(row + 20));
        lower.AsSpan(8192, 40).Fill(40);
        lower.AsSpan(8192 + 256, 40).Fill(50);
        var result = XenonTextureDictionary.Load(Fixture(new Input("unpacked", 160, 8, 2, 256, 0, new byte[1952],
            MaxMip: 2, MipPixels: lower)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(3, texture.Levels);
        int firstMip = texture.GetLevelOffset(1);
        int secondMip = texture.GetLevelOffset(2);
        Assert.Equal(Enumerable.Range(20, 4).SelectMany(value => Enumerable.Repeat((byte)value, 80)), texture.Data[firstMip..secondMip]);
        Assert.Equal(Enumerable.Repeat((byte)40, 40).Concat(Enumerable.Repeat((byte)50, 40)), texture.Data[secondMip..]);
    }

    [Fact]
    public void ReadsEveryTiledBcMipFromThePackedTail()
    {
        // OpenIV's native CoordsToOffset routine applied to the Xenos packed positions of a 33×20 BC1 texture.
        int[][] offsets =
        [
            [1024, 1032, 1056, 1064, 1040, 1048, 1072, 1080, 1536, 1544, 1568, 1576],
            [512, 520, 528, 536],
            [16],
            [256],
            [32],
        ];
        byte[] lower = new byte[1584];
        for (int level = 0; level < offsets.Length; level++)
            for (int block = 0; block < offsets[level].Length; block++)
                lower.AsSpan(offsets[level][block], 8).Fill((byte)(level * 16 + block + 1));
        var result = XenonTextureDictionary.Load(Fixture(new Input("tail", 33, 20, 18, 64, 0, new byte[4096],
            Tiled: true, Packed: true, MaxMip: 5, MipPixels: lower)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(6, texture.Levels);
        for (int level = 1; level <= 5; level++)
        {
            var expected = Enumerable.Range((level - 1) * 16 + 1, offsets[level - 1].Length)
                .SelectMany(value => Enumerable.Repeat((byte)value, 8));
            Assert.Equal(expected, texture.Data.AsSpan(texture.GetLevelOffset(level), texture.GetLevelSize(level)).ToArray());
        }
    }

    [Fact]
    public void KeepsTheBaseReadableWhenTheLowerMipPageIsTruncated()
    {
        var result = XenonTextureDictionary.Load(Fixture(new Input("truncated", 4, 4, 6, 64, 0, new byte[784],
            MaxMip: 2, MipPixels: [1], MipPageOffset: 0x3000)));
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(1, texture.Levels);
        Assert.Contains("Mip 2 starts past", Assert.Single(result.Issues));
    }

    [Theory]
    [InlineData(3, TextureFormat.A1R5G5B5, 0xFC)]
    [InlineData(4, TextureFormat.R5G6B5, 0xF8)]
    public void PreservesPacked16BitColor(byte format, TextureFormat expected, byte red)
    {
        var result = XenonTextureDictionary.Load(Fixture(new Input("red", 1, 1, format, 128, 1, [red, 0])));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(expected, texture.Format);
        Assert.Equal(new byte[] { 0, red }, texture.Data);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
    }

    [Fact]
    public void ReadsLinearArgb4444IncludingExactPackedMipAndAlpha()
    {
        byte[] stored = new byte[68];
        new byte[] { 0xA9, 0x3D, 0xFF, 0x00 }.CopyTo(stored, 0);
        new byte[] { 0xF0, 0xF0, 0xF0, 0x0F }.CopyTo(stored, 64);
        var result = XenonTextureDictionary.Load(Fixture(new Input("argb", 2, 2, 15, 32, 1, stored,
            MaxMip: 1, MipPixels: [0x57, 0x42])));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.A4R4G4B4, texture.Format);
        Assert.Equal(new byte[] { 0x3D, 0xA9, 0, 0xFF, 0xF0, 0xF0, 0x0F, 0xF0, 0x42, 0x57 }, texture.Data);
        Assert.Equal(new byte[] { 221, 51, 153, 170 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
        Assert.Equal(new byte[] { 34, 68, 119, 85 }, BcDecoder.DecodeToBgra(texture, 1));
        Assert.Equal(texture.Data, DdsReader.ReadLegacyPc(DdsWriter.Write(texture), "argb").Data);
    }

    [Fact]
    public void ExpandsXenonExplicitAlphaMasksIncludingPartialBlocksAndMipEdges()
    {
        byte[] stored = [0x32, 0x10, 0x76, 0x54, 0xBA, 0x98, 0xFE, 0xDC, .. Enumerable.Repeat((byte)0xAA, 8)];
        var result = XenonTextureDictionary.Load(Fixture(new Input("explicit", 5, 3, 58, 32, 1, stored,
            MaxMip: 1, MipPixels: [0, 0x32, 0, 0, 0, 0, 0, 0])));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.A8R8G8B8, texture.Format);
        Assert.Equal((5, 3, 2, 20), (texture.Width, texture.Height, texture.Levels, texture.Stride));
        byte[] top = [0, 17, 34, 51, 170, 68, 85, 102, 119, 170, 136, 153, 170, 187, 170];
        Assert.Equal(top.SelectMany(value => new byte[] { value, value, value, 255 }), BcDecoder.DecodeToBgra(texture, 0));
        Assert.Equal(new byte[] { 34, 34, 34, 255, 51, 51, 51, 255 }, BcDecoder.DecodeToBgra(texture, 1));
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), "explicit").Data);
    }

    [Fact]
    public void UntilesInterpolatedAlphaMasksAndUsesXenonPaletteRounding()
    {
        // The native 2×2 block addresses are 0, 8, 16 and 24. Use both BC4 palettes.
        byte[] stored = [.. AlphaBlock(200, 80, 2), .. AlphaBlock(20, 188, 2), .. AlphaBlock(20, 188, 7), .. AlphaBlock(20, 188, 6)];
        var result = XenonTextureDictionary.Load(Fixture(new Input("interpolated", 8, 8, 59, 32, 0, stored, Tiled: true)));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        byte[] pixels = BcDecoder.DecodeToBgra(texture, 0);
        Assert.Equal(new byte[] { 183, 183, 183, 255 }, pixels[..4]);
        Assert.Equal(new byte[] { 54, 54, 54, 255 }, pixels[16..20]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, pixels[128..132]);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, pixels[144..148]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReconstructsDxnNormalChannelsInBaseAndLowerMip(bool tiled)
    {
        byte[][] blocks =
        [
            [.. AlphaBlock(200, 80, 2), .. AlphaBlock(20, 188, 2)],
            [.. AlphaBlock(127, 0, 0), .. AlphaBlock(128, 0, 0)],
            [.. AlphaBlock(255, 0, 0), .. AlphaBlock(0, 0, 0)],
            [.. AlphaBlock(99, 0, 0), .. AlphaBlock(201, 0, 0)],
        ];
        int[] offsets = tiled ? [0, 32, 16, 48] : [0, 16, 128, 144];
        byte[] stored = new byte[offsets.Max() + 16];
        for (int block = 0; block < offsets.Length; block++)
        {
            for (int i = 0; i < 16; i++)
                stored[offsets[block] + (i ^ 1)] = blocks[block][i];
        }
        byte[] lower = [0, 153, 0, 0, 0, 0, 0, 0, 0, 112, 0, 0, 0, 0, 0, 0];
        var result = XenonTextureDictionary.Load(Fixture(new Input("dxn", 8, 8, 49, 32, 1, stored,
            Tiled: tiled, MaxMip: 1, MipPixels: lower)));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.A8R8G8B8, texture.Format);
        Assert.Equal((8, 8, 2, 32), (texture.Width, texture.Height, texture.Levels, texture.Stride));
        byte[] pixels = BcDecoder.DecodeToBgra(texture, 0);
        Assert.Equal(new byte[] { 215, 54, 183, 255 }, pixels[..4]);
        Assert.Equal(new byte[] { 254, 128, 127, 255 }, pixels[16..20]);
        Assert.Equal(new byte[] { 127, 0, 255, 255 }, pixels[128..132]);
        Assert.Equal(new byte[] { 227, 201, 99, 255 }, pixels[144..148]);
        Assert.Equal(new byte[] { 251, 112, 153, 255 }, BcDecoder.DecodeToBgra(texture, 1)[..4]);
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), "dxn").Data);
    }

    static byte[] AlphaBlock(byte endpoint0, byte endpoint1, int index)
    {
        ulong block = endpoint0 | (ulong)endpoint1 << 8;
        for (int texel = 0; texel < 16; texel++)
            block |= (ulong)index << (16 + texel * 3);
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, block);
        return bytes;
    }

    [Fact]
    public void KeepsReadableTexturesWhenAnotherFormatOrAddressFails()
    {
        var result = XenonTextureDictionary.Load(Fixture(
            new("unknown", 2, 2, 0x3F, 32, 0, []),
            new("bad_pointer", 2, 2, 6, 64, 0, [], InvalidAddress: true),
            new("luminance", 2, 1, 2, 256, 1, [170, 85])));
        Assert.Equal(2, result.Issues.Count);
        Assert.Contains("unknown: Unsupported Xbox 360 texture format 0x3F", result.Issues[0]);
        Assert.Contains("bad_pointer: Invalid resource pointer", result.Issues[1]);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.L8, texture.Format);
        Assert.Equal(new byte[] { 85, 170 }, texture.Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void OpensNativeAndShiftedStandaloneTextureStructures(int fieldOffset)
    {
        var result = XenonTextureDictionary.Load(BuildFixture(fieldOffset,
            new Input("sky", 2, 1, 6, 32, 2, [220, 181, 96, 18, 255, 91, 144, 229], MaxMip: 1,
                MipPixels: [85, 17, 45, 90]),
            new Input("unknown", 1, 1, 63, 32, 0, [])));

        Assert.Contains("unknown: Unsupported Xbox 360 texture format", Assert.Single(result.Issues));
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal("sky", texture.Name);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(new byte[] { 18, 96, 181, 220, 229, 144, 91, 255 }, BcDecoder.DecodeToBgra(texture, 0));
        Assert.Equal(new byte[] { 90, 45, 17, 85 }, BcDecoder.DecodeToBgra(texture, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void RejectsStandaloneTextureDictionariesWithInvalidMemberArrays(int fieldOffset)
    {
        var file = BuildFixture(fieldOffset, new Input("texture", 1, 1, 2, 32, 0, [12]));
        const int systemStart = 37; // System bytes in the fixture's uncompressed XMem block.
        Word(file.AsSpan(systemStart + 0x18 + fieldOffset), 0x70000000);

        Assert.Throws<InvalidDataException>(() => XenonTextureDictionary.Load(file));
    }

    sealed record Input(string Name, ushort Width, ushort Height, byte Format, int Pitch, int Endian, byte[] Pixels,
        bool Tiled = false, bool Packed = false, bool InvalidAddress = false, int MaxMip = 0, byte[]? MipPixels = null,
        int MipPageOffset = 0x1000);

    static byte[] Fixture(params Input[] inputs) => BuildFixture(4, inputs);

    static byte[] BuildFixture(int fieldOffset, params Input[] inputs)
    {
        const uint virtualBase = 0x50000000;
        const uint physicalBase = 0x60000000;
        const int systemSize = 512;
        byte[] pages = new byte[systemSize + 16384];
        Word(pages.AsSpan(0x10 + fieldOffset), virtualBase + 0x24);
        Half(pages.AsSpan(0x14 + fieldOffset), (ushort)inputs.Length);
        Half(pages.AsSpan(0x16 + fieldOffset), (ushort)inputs.Length);
        Word(pages.AsSpan(0x18 + fieldOffset), virtualBase + 0x30);
        Half(pages.AsSpan(0x1C + fieldOffset), (ushort)inputs.Length);
        Half(pages.AsSpan(0x1E + fieldOffset), (ushort)inputs.Length);
        for (int i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            int texture = 0x40 + i * 0x40;
            int d3dTexture = 0x100 + i * 0x38;
            int name = 0x1B0 + i * 0x18;
            int page = i * 0x1000;
            Word(pages.AsSpan(0x24 + i * 4), (uint)(0xAA55AA00 + i));
            Word(pages.AsSpan(0x30 + i * 4), virtualBase + (uint)texture);
            Word(pages.AsSpan(texture + 0x20 + fieldOffset), virtualBase + (uint)name);
            Word(pages.AsSpan(texture + 0x34 + fieldOffset), virtualBase + (uint)d3dTexture);
            Half(pages.AsSpan(texture + 0x38 + fieldOffset), input.Width);
            Half(pages.AsSpan(texture + 0x3A + fieldOffset), input.Height);
            Encoding.ASCII.GetBytes(input.Name, pages.AsSpan(name));
            int fetch = d3dTexture + 0x20;
            Word(pages.AsSpan(fetch), 2u | (uint)(input.Pitch / 32) << 22 | (input.Tiled ? 0x80000000u : 0));
            uint address = input.InvalidAddress ? 0x70000000u : physicalBase + (uint)page;
            Word(pages.AsSpan(fetch + 4), address | (uint)(input.Endian << 6) | input.Format);
            Word(pages.AsSpan(fetch + 8), (uint)((input.Height - 1) << 13 | (input.Width - 1)));
            Word(pages.AsSpan(fetch + 16), (uint)input.MaxMip << 6);
            uint mipAddress = input.MipPixels == null ? 0 : physicalBase + (uint)input.MipPageOffset;
            Word(pages.AsSpan(fetch + 20), mipAddress | 0x200u | (input.Packed ? 0x800u : 0));
            input.Pixels.CopyTo(pages, systemSize + page);
            input.MipPixels?.CopyTo(pages, systemSize + input.MipPageOffset);
        }

        // One short XMem frame contains a native LZX uncompressed block.
        var file = new byte[16 + 5 + 16 + pages.Length];
        "7CSR"u8.CopyTo(file);
        Word(file.AsSpan(4), 13);
        Word(file.AsSpan(8), 0x08000000);
        Word(file.AsSpan(12), 0xD0000800);
        file[16] = 0xFF;
        Half(file.AsSpan(17), (ushort)pages.Length);
        Half(file.AsSpan(19), (ushort)(16 + pages.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(21), (ushort)(0x3000 | pages.Length >> 12));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(23), (ushort)(pages.Length << 4));
        for (int i = 0; i < 3; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(25 + i * 4), 1);
        pages.CopyTo(file, 37);
        return file;
    }

    static void Word(Span<byte> target, uint value) => BinaryPrimitives.WriteUInt32BigEndian(target, value);
    static void Half(Span<byte> target, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(target, value);
}
