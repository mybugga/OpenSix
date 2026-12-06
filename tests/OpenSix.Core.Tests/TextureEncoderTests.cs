using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class TextureEncoderTests
{
    [Theory]
    [InlineData(TextureFormat.DXT1, 12, 85, 239, 255)]
    [InlineData(TextureFormat.DXT3, 12, 85, 239, 178)]
    [InlineData(TextureFormat.DXT5, 12, 85, 239, 178)]
    [InlineData(TextureFormat.ATI1, 239, 239, 239, 255)]
    [InlineData(TextureFormat.ATI2, 0, 85, 239, 255)]
    [InlineData(TextureFormat.BC7, 12, 85, 239, 178)]
    [InlineData(TextureFormat.A1R5G5B5, 12, 85, 239, 255)]
    [InlineData(TextureFormat.A8R8G8B8, 12, 85, 239, 178)]
    [InlineData(TextureFormat.A8B8G8R8, 12, 85, 239, 178)]
    [InlineData(TextureFormat.A8, 255, 255, 255, 178)]
    [InlineData(TextureFormat.L8, 123, 123, 123, 255)]
    [InlineData(TextureFormat.L16, 123, 123, 123, 255)]
    public void EncodesRasterFormatsAsDdsMipChains(TextureFormat format, int blue, int green, int red, int alpha)
    {
        const int width = 5, height = 3, levels = 3;
        ReadOnlySpan<byte> color = [12, 85, 239, 178];
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            color.CopyTo(pixels.AsSpan(i));

        var texture = TextureEncoder.Encode("paint", width, height, pixels, format, levels);
        var roundTrip = DdsReader.Read(DdsWriter.Write(texture), texture.Name);
        Assert.Equal(("paint", width, height, levels, format), (roundTrip.Name, roundTrip.Width, roundTrip.Height, roundTrip.Levels, roundTrip.Format));
        Assert.Equal(Texture.ComputeStride(format, width), roundTrip.Stride);
        Assert.Equal(Enumerable.Range(0, levels).Sum(level => Texture.GetLevelSize(format, width, height, level)), texture.Data.Length);
        Assert.Equal(texture.Data, roundTrip.Data);

        int[] expected = [blue, green, red, alpha];
        for (int level = 0; level < levels; level++)
        {
            var decoded = BcDecoder.DecodeToBgra(roundTrip, level);
            Assert.Equal(Math.Max(1, width >> level) * Math.Max(1, height >> level) * 4, decoded.Length);
            for (int i = 0; i < decoded.Length; i++)
                Assert.InRange(Math.Abs(decoded[i] - expected[i % 4]), 0, 10);
        }
    }

    [Fact]
    public void Bc1KeepsOpaqueColorAndBinaryAlpha()
    {
        byte[] pixels = [0, 0, 255, 128, 0, 255, 0, 127];
        var texture = TextureEncoder.Encode("cutout", 2, 1, pixels, TextureFormat.DXT1, 1);
        Assert.Equal([0, 0, 255, 255, 0, 0, 0, 0], BcDecoder.DecodeToBgra(texture));
    }

    [Fact]
    public void Bc7CanEncodeIndependentColorAndAlphaSelectors()
    {
        byte[] pixels = [255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 0, 255, 0, 0, 0, 0];
        var texture = TextureEncoder.Encode("mask", 2, 2, pixels, TextureFormat.BC7, 1);
        Assert.Equal(pixels, BcDecoder.DecodeToBgra(texture));
    }

    [Fact]
    public void MipsUseTheFullOddImageAndRespectTransparency()
    {
        byte[] oddPixels = [0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255];
        var oddSize = TextureEncoder.Encode("odd", 3, 1, oddPixels, TextureFormat.A8R8G8B8, 2);
        Assert.Equal([85, 85, 85, 255], BcDecoder.DecodeToBgra(oddSize, 1));

        byte[] transparentPixels = [0, 0, 255, 255, 0, 255, 0, 0];
        var transparent = TextureEncoder.Encode("transparent", 2, 1, transparentPixels, TextureFormat.A8R8G8B8, 2);
        Assert.Equal([0, 0, 255, 128], BcDecoder.DecodeToBgra(transparent, 1));
    }

    [Fact]
    public void ChangingTexturePropertiesKeepsAuthoredMipsAndExtendsTheLastLevel()
    {
        var texture = TextureEncoder.Encode("paint", 4, 4, new byte[64], TextureFormat.A8R8G8B8, 2);
        byte[] green = [0, 255, 0, 128];
        for (int offset = texture.GetLevelOffset(1); offset < texture.Data.Length; offset += green.Length)
            green.CopyTo(texture.Data, offset);

        var original = texture with { DxgiFormat = 91, RawBlock = [1, 2, 3] };
        var trimmed = TextureEncoder.Reformat(original, original.Format, 1);
        Assert.Equal(original.Data[..64], trimmed.Data);
        Assert.Equal(original.DxgiFormat, trimmed.DxgiFormat);

        var grown = TextureEncoder.Reformat(original, original.Format, 3);
        Assert.Equal(original.Data, grown.Data[..original.Data.Length]);
        Assert.Equal(green, grown.Data[^4..]);

        var opaque = TextureEncoder.Reformat(original, TextureFormat.X8R8G8B8, 3);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, BcDecoder.DecodeToBgra(opaque, 2));
        Assert.Equal(255, BcDecoder.DecodeToBgra(opaque, 1)[3]);
        Assert.Null(opaque.DxgiFormat);
        Assert.Same(original.RawBlock, opaque.RawBlock);
    }

    [Fact]
    public void RejectsInvalidMipCountsAndPixelLengths()
    {
        Assert.Throws<InvalidDataException>(() => TextureEncoder.Encode("invalid", 2, 1, new byte[8], TextureFormat.DXT1, 3));
        Assert.Throws<InvalidDataException>(() => TextureEncoder.Encode("invalid", 2, 1, new byte[7], TextureFormat.DXT1, 1));
    }
}
