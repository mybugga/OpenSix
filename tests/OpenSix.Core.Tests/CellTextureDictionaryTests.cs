using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public sealed class CellTextureDictionaryTests
{
    [Theory]
    [InlineData(0x86, TextureFormat.DXT1)]
    [InlineData(0x87, TextureFormat.DXT3)]
    [InlineData(0x88, TextureFormat.DXT5)]
    public void PreservesTheNativeBcBlockByteOrder(byte format, TextureFormat expected)
    {
        byte[] colors = [0x00, 0xF8, 0xE0, 0x07, 0, 0, 0, 0];
        byte[] pixels = format switch
        {
            0x87 => [255, 255, 255, 255, 255, 255, 255, 255, .. colors],
            0x88 => [255, 0, 0, 0, 0, 0, 0, 0, .. colors],
            _ => colors,
        };
        var result = CellTextureDictionary.Load(Fixture(new Input("bc_red", 4, 4, format, 1, 0, pixels)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(expected, texture.Format);
        Assert.Equal(1, texture.Levels);
        Assert.Equal(pixels, texture.Data);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
        Assert.Equal(pixels, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Fact]
    public void ConvertsRectangularMortonArgbAtEachMipLevel()
    {
        // Source order covers the first 2x2 quad before the second quad.
        byte[] mortonOrder = [0, 1, 4, 5, 2, 3, 6, 7];
        byte[] encoded = [.. mortonOrder.SelectMany(value => new byte[] { 255, (byte)(10 + value), 100, 200 }),
            255, 22, 33, 44, 255, 55, 66, 77, 255, 88, 99, 111];
        byte[] basePixels = Enumerable.Range(0, 8).SelectMany(value => new byte[] { 200, 100, (byte)(10 + value), 255 }).ToArray();
        byte[] mip1 = [44, 33, 22, 255, 77, 66, 55, 255];
        byte[] mip2 = [111, 99, 88, 255];
        var result = CellTextureDictionary.Load(Fixture(new Input("rectangle", 4, 2, 0x85, 3, 0, encoded)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal((4, 2, 3, 16), (texture.Width, texture.Height, texture.Levels, texture.Stride));
        Assert.Equal(basePixels, BcDecoder.DecodeToBgra(texture, 0));
        Assert.Equal(mip1, BcDecoder.DecodeToBgra(texture, 1));
        Assert.Equal(mip2, BcDecoder.DecodeToBgra(texture, 2));
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Fact]
    public void AdvancesPastLinearMipPaddingAndConvertsLuminanceByteOrder()
    {
        byte[] encoded = [0x12, 0x01, 0x34, 0x02, 0x56, 0x03, 0xEE, 0xEE,
            0x78, 0x04, 0x9A, 0x05, 0xBC, 0x06, 0xEE, 0xEE, 0xDE, 0x07];
        var result = CellTextureDictionary.Load(Fixture(new Input("linear", 3, 2, 0xB4, 2, 8, encoded)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(TextureFormat.L16, texture.Format);
        Assert.Equal(6, texture.Stride);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(new byte[] { 1, 0x12, 2, 0x34, 3, 0x56, 4, 0x78, 5, 0x9A, 6, 0xBC, 7, 0xDE }, texture.Data);
        Assert.Equal(texture.Data, DdsReader.Read(DdsWriter.Write(texture), texture.Name).Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsAndExportsOneDimensionalMipChains(bool linear)
    {
        byte[] encoded = [0x12, 1, 0x34, 2, 0x56, 3, 0x78, 4, 0x9A, 5, 0xBC, 6, 0xDE, 7];
        byte[] padding = [0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE];
        byte[] stored = linear ? [.. encoded[..8], .. padding[..4], .. encoded[8..12], .. padding, .. encoded[12..]] : encoded;
        var file = Fixture(new Input("ramp", 4, 1, linear ? (byte)0xB4 : (byte)0x94, 3,
            linear ? 12u : 0u, stored, Dimension: 1));

        var result = CellTextureDictionary.Load(file);

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal((4, 1, 3, 8), (texture.Width, texture.Height, texture.Levels, texture.Stride));
        Assert.Equal(new byte[] { 1, 0x12, 2, 0x34, 3, 0x56, 4, 0x78, 5, 0x9A, 6, 0xBC, 7, 0xDE }, texture.Data);
        Assert.Equal(new byte[] { 0xDE, 0xDE, 0xDE, 255 }, BcDecoder.DecodeToBgra(texture, 2));
        var restored = DdsReader.Read(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(1, restored.Height);
        Assert.Equal(3, restored.Levels);
        Assert.Equal(texture.Data, restored.Data);
    }

    [Fact]
    public void PreservesSingleRowPackedColorsWithoutLinearFlag()
    {
        byte[] stored = [0x3D, 0xA9, 0x42, 0x57, 0, 0xFF];
        var result = CellTextureDictionary.Load(Fixture(new Input("packed_ramp", 2, 1, 0x83, 2, 0, stored, Dimension: 1)));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(stored, texture.Data);
        Assert.Equal(new byte[] { 221, 51, 153, 170, 34, 68, 119, 85 }, BcDecoder.DecodeToBgra(texture, 0));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 1));
    }

    [Theory]
    [InlineData(1, 2, 1, 0, "single row")]
    [InlineData(1, 1, 2, 0, "Only 1D and 2D")]
    [InlineData(2, 4, 1, 1, "Only 1D and 2D")]
    [InlineData(3, 1, 2, 0, "Only 1D and 2D")]
    public void RejectsInvalidDimensionsWithoutHidingUsableEntries(byte dimension, ushort height, ushort depth, byte cube,
        string message)
    {
        var result = CellTextureDictionary.Load(Fixture(
            new("bad", 4, height, 0x81, 1, 0, new byte[16], Dimension: dimension, Depth: depth, Cube: cube),
            new("ramp", 4, 1, 0x81, 1, 0, [0, 17, 34, 51], Dimension: 1)));

        Assert.Contains(message, Assert.Single(result.Issues));
        Assert.Equal("ramp", Assert.Single(result.Dictionary.Textures).Name);
    }

    [Theory]
    [InlineData(0xA2, TextureFormat.A1R5G5B5, 0xFC00, 0x001F, 0, 0, 255, 255, 255, 0, 0, 0)]
    [InlineData(0xA3, TextureFormat.A4R4G4B4, 0xA93D, 0x5742, 221, 51, 153, 170, 34, 68, 119, 85)]
    [InlineData(0xA4, TextureFormat.R5G6B5, 0x07E0, 0x001F, 0, 255, 0, 255, 255, 0, 0, 255)]
    public void PreservesLinearPackedWordsAndMipColors(byte colorFormat, TextureFormat format, ushort primary, ushort mip,
        byte blue, byte green, byte red, byte alpha, byte mipBlue, byte mipGreen, byte mipRed, byte mipAlpha)
    {
        byte[] stored = new byte[18];
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 3; x++)
                BinaryPrimitives.WriteUInt16LittleEndian(stored.AsSpan(y * 8 + x * 2), primary);
            stored.AsSpan(y * 8 + 6, 2).Fill(0xCC);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(stored.AsSpan(16), mip);

        var result = CellTextureDictionary.Load(Fixture(new Input("packed", 3, 2, colorFormat, 2, 8, stored)));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(format, texture.Format);
        Assert.Equal(6, texture.Stride);
        Assert.Equal(2, texture.BytesPerPixel);
        byte[] expected = [.. stored[..6], .. stored[8..14], .. stored[16..]];
        Assert.Equal(expected, texture.Data);
        Assert.Equal(new byte[] { blue, green, red, alpha }, BcDecoder.DecodeToBgra(texture, 0)[20..]);
        Assert.Equal(new byte[] { mipBlue, mipGreen, mipRed, mipAlpha }, BcDecoder.DecodeToBgra(texture, 1));
        var restored = DdsReader.ReadLegacyPc(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(texture.Format, restored.Format);
        Assert.Equal(texture.Data, restored.Data);
        Assert.Equal(texture.Levels, restored.Levels);
    }

    [Theory]
    [InlineData(0x82, TextureFormat.A1R5G5B5, 2, 4, 3, 0xFC00, 0x001F, 0, 0, 255, 255, 255, 0, 0, 0)]
    [InlineData(0x83, TextureFormat.A4R4G4B4, 8, 1, 4, 0xA93D, 0x5742, 221, 51, 153, 170, 34, 68, 119, 85)]
    [InlineData(0x84, TextureFormat.R5G6B5, 1, 8, 4, 0x07E0, 0x001F, 0, 255, 0, 255, 255, 0, 0, 255)]
    public void ReadsSwizzledPacked2DTexturesWhenMortonOrderMatchesRowOrder(byte colorFormat, TextureFormat format,
        ushort width, ushort height, byte levels, ushort first, ushort next, byte blue, byte green, byte red, byte alpha,
        byte nextBlue, byte nextGreen, byte nextRed, byte nextAlpha)
    {
        using var storage = new MemoryStream();
        using var packed = new BinaryWriter(storage);
        for (int level = 0; level < levels; level++)
        {
            int texels = Math.Max(1, width >> level) * Math.Max(1, height >> level);
            for (int i = 0; i < texels; i++)
                packed.Write(((level + i) & 1) == 0 ? first : next);
        }
        byte[] encoded = storage.ToArray();
        var result = CellTextureDictionary.Load(Fixture(new Input("small_packed", width, height, colorFormat, levels, 0, encoded)));

        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal((format, (int)width, (int)height, (int)levels), (texture.Format, texture.Width, texture.Height, texture.Levels));
        Assert.Equal(encoded, texture.Data);
        byte[] firstPixel = [blue, green, red, alpha];
        byte[] nextPixel = [nextBlue, nextGreen, nextRed, nextAlpha];
        for (int level = 0; level < levels; level++)
        {
            int texels = Math.Max(1, width >> level) * Math.Max(1, height >> level);
            byte[] expected = Enumerable.Range(0, texels).SelectMany(i => ((level + i) & 1) == 0 ? firstPixel : nextPixel).ToArray();
            Assert.Equal(expected, BcDecoder.DecodeToBgra(texture, level));
        }
        var restored = DdsReader.ReadLegacyPc(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(encoded, restored.Data);
        Assert.Equal(texture.Levels, restored.Levels);
    }

    [Fact]
    public void ReportsSwizzledPackedTextureWithDifferentTexelOrderWhileKeepingLinearNeighbor()
    {
        var result = CellTextureDictionary.Load(Fixture(
            new("swizzled", 4, 2, 0x83, 1, 0, new byte[16]),
            new("linear", 2, 2, 0xA3, 1, 4, new byte[8])));

        Assert.Contains("Swizzled A4R4G4B4", Assert.Single(result.Issues));
        Assert.Equal("linear", Assert.Single(result.Dictionary.Textures).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreservesEveryBcMipIncludingMinimumSizedBlocks(bool linear)
    {
        byte[] red = [0, 0xF8, 0, 0, 0, 0, 0, 0];
        byte[] green = [0xE0, 0x07, 0, 0, 0, 0, 0, 0];
        byte[] blue = [0x1F, 0, 0, 0, 0, 0, 0, 0];
        byte[] white = [0xFF, 0xFF, 0, 0, 0, 0, 0, 0];
        byte[] padding = Enumerable.Repeat((byte)0xCC, 16).ToArray();
        byte[] packed = [.. red, .. red, .. red, .. red, .. green, .. blue, .. white];
        byte[] stored = linear ? [.. red, .. red, .. padding[..8], .. red, .. red, .. padding[..8],
            .. green, .. padding, .. blue, .. padding, .. white] : packed;
        var result = CellTextureDictionary.Load(Fixture(new Input("blocks", 8, 8, linear ? (byte)0xA6 : (byte)0x86, 4,
            linear ? 24u : 0u, stored)));
        Assert.Empty(result.Issues);
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal(4, texture.Levels);
        Assert.Equal(packed, texture.Data);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, BcDecoder.DecodeToBgra(texture, 2)[..4]);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, BcDecoder.DecodeToBgra(texture, 3));
        var exported = DdsReader.Read(DdsWriter.Write(texture), "blocks");
        Assert.Equal(4, exported.Levels);
        Assert.Equal(packed, exported.Data);
    }

    [Fact]
    public void RejectsMipDataThatExtendsPastThePhysicalSegment()
    {
        var result = CellTextureDictionary.Load(Fixture(new Input("bad_mip", 8, 8, 0x86, 2, 0, new byte[32], 480)));
        Assert.Empty(result.Dictionary.Textures);
        Assert.Contains("Mip 1 extends past", Assert.Single(result.Issues));
    }

    [Fact]
    public void KeepsUsableEntriesWhenAnotherTextureFormatIsUnsupported()
    {
        var result = CellTextureDictionary.Load(Fixture(
            new("unknown", 2, 2, 0x8F, 1, 0, [0, 0, 0, 0]),
            new("luminance", 2, 2, 0x81, 1, 0, [0, 17, 34, 51])));
        Assert.Contains("0x8F", Assert.Single(result.Issues));
        Assert.Equal(new byte[] { 0, 17, 34, 51 }, Assert.Single(result.Dictionary.Textures).Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void OpensNativeAndShiftedStandaloneDictionaryRecords(int fieldOffset)
    {
        var result = CellTextureDictionary.Load(BuildFixture(fieldOffset,
            new Input("bright", 2, 1, 0xA3, 1, 4, [0x3D, 0xA9, 0, 0xFF]),
            new Input("unknown", 1, 1, 0x8F, 1, 0, [0])));

        Assert.Contains("unknown: Unsupported Cell GCM color format", Assert.Single(result.Issues));
        var texture = Assert.Single(result.Dictionary.Textures);
        Assert.Equal("bright", texture.Name);
        Assert.Equal(new byte[] { 221, 51, 153, 170, 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0));
    }

    sealed record Input(string Name, ushort Width, ushort Height, byte Format, byte Levels, uint Pitch, byte[] Pixels,
        int? PixelOffset = null, byte Dimension = 2, ushort Depth = 1, byte Cube = 0);

    static byte[] Fixture(params Input[] inputs) => BuildFixture(4, inputs);

    static byte[] BuildFixture(int fieldOffset, params Input[] inputs)
    {
        const uint virtualBase = 0x50000000;
        const uint physicalBase = 0x60000000;
        var pages = new byte[1024];
        Word(pages.AsSpan(0x10 + fieldOffset), virtualBase + 0x30);
        Half(pages.AsSpan(0x14 + fieldOffset), (ushort)inputs.Length);
        Half(pages.AsSpan(0x16 + fieldOffset), (ushort)inputs.Length);
        Word(pages.AsSpan(0x18 + fieldOffset), virtualBase + 0x40);
        Half(pages.AsSpan(0x1C + fieldOffset), (ushort)inputs.Length);
        Half(pages.AsSpan(0x1E + fieldOffset), (ushort)inputs.Length);
        for (int i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            int texture = 0x60 + i * 0x40;
            int name = 0x150 + i * 0x20;
            int data = input.PixelOffset ?? i * 0x60;
            Word(pages.AsSpan(0x30 + i * 4), 0xC0010000 + (uint)i);
            Word(pages.AsSpan(0x40 + i * 4), virtualBase + (uint)texture);
            int descriptor = texture + 0x08 + fieldOffset;
            pages[descriptor] = input.Format;
            pages[descriptor + 1] = input.Levels;
            pages[descriptor + 2] = input.Dimension;
            pages[descriptor + 3] = input.Cube;
            Half(pages.AsSpan(descriptor + 8), input.Width);
            Half(pages.AsSpan(descriptor + 10), input.Height);
            Half(pages.AsSpan(descriptor + 12), input.Depth);
            Word(pages.AsSpan(descriptor + 16), input.Pitch);
            Word(pages.AsSpan(descriptor + 20), physicalBase + (uint)data);
            Word(pages.AsSpan(descriptor + 24), virtualBase + (uint)name);
            Encoding.ASCII.GetBytes(input.Name, pages.AsSpan(name));
            input.Pixels.CopyTo(pages, 512 + data);
        }

        using var file = new MemoryStream();
        var header = new byte[16];
        "7CSR"u8.CopyTo(header);
        Word(header.AsSpan(4), 13);
        Word(header.AsSpan(8), 0x08000000);
        Word(header.AsSpan(12), 0xD8000000);
        file.Write(header);
        using (var compress = new DeflateStream(file, CompressionMode.Compress, leaveOpen: true))
            compress.Write(pages);
        return file.ToArray();
    }

    static void Word(Span<byte> target, uint value) => BinaryPrimitives.WriteUInt32BigEndian(target, value);
    static void Half(Span<byte> target, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(target, value);
}
