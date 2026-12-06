using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class Bc6TextureTests
{
    [Theory]
    [InlineData("036E6D7E067163001487AB9DDADDB53B", false, "64E6 2448 5687 625B 28A6 503C")]
    [InlineData("036E6D7E067163001487AB9DDADDB53B", true, "AE70 25A9 A845 B386 1EE1 A557")]
    [InlineData("8F767195756B382E2202EEEC4715B847", true, "6856 390A DA4C 6855 390B DA4D")]
    [InlineData("DA2FFBD4618512E8B35930D0DCA62C6A", false, "3D46 7766 7196 3979 7747 6B30")]
    public void DecodesUnsignedAndSignedEndpointsWithReferencePrecision(string block, bool signed, string expected)
    {
        // Reference values from the native bcdec half-float decoder.
        var pixels = new ushort[16 * 3];
        BcDecoder.DecodeBc6HalfBlock(Convert.FromHexString(block), pixels, signed);

        ushort[] corners = [.. pixels[..3], .. pixels[^3..]];
        Assert.Equal(expected, string.Join(' ', corners.Select(channel => channel.ToString("X4"))));
    }

    [Fact]
    public void ReservedBc6ModeProducesOpaqueBlackInPreviewAndThumbnail()
    {
        byte[] block = new byte[16];
        block[0] = 0b11111;
        var texture = new Texture
        {
            Name = "reserved",
            Width = 3,
            Height = 2,
            Levels = 1,
            Stride = 4,
            Format = TextureFormat.BC6H,
            DxgiFormat = 95,
            Data = block,
        };

        Assert.Equal(Enumerable.Repeat(new byte[] { 0, 0, 0, 255 }, 6).SelectMany(pixel => pixel),
            BcDecoder.DecodeToBgra(texture));
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, BcDecoder.DecodeThumbnail(texture, 1, 1).Bgra);
    }
}
