using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class Bc7EncoderTests
{
    static byte[] Decode(byte[] blocks, int width, int height) => BcDecoder.DecodeToBgra(new Texture
    {
        Name = "", Width = width, Height = height, Levels = 1, Format = TextureFormat.BC7,
        Stride = Texture.ComputeStride(TextureFormat.BC7, width), Data = blocks,
    });

    // An iris-like test image: a dark ring on a light background with a little noise, partly translucent.
    static byte[] Image(int width, int height, bool translucent)
    {
        var random = new Random(7);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double d = Math.Sqrt((x - width / 2.0) * (x - width / 2.0) + (y - height / 2.0) * (y - height / 2.0)) / (width / 2.0);
                double t = Math.Clamp(1.4 - d * 1.6, 0, 1);
                int at = (y * width + x) * 4;
                pixels[at] = (byte)Math.Clamp(240 - 200 * t + random.Next(-6, 7), 0, 255);
                pixels[at + 1] = (byte)Math.Clamp(235 - 170 * t + random.Next(-6, 7), 0, 255);
                pixels[at + 2] = (byte)Math.Clamp(230 - 120 * t + random.Next(-6, 7), 0, 255);
                pixels[at + 3] = translucent ? (byte)(128 + 127 * t) : (byte)255;
            }
        return pixels;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EncodesCloseToThePixels(bool translucent)
    {
        const int width = 64, height = 48;
        var pixels = Image(width, height, translucent);
        var blocks = Bc7Encoder.Encode(pixels, width, height);
        Assert.Equal(width / 4 * (height / 4) * 16, blocks.Length);
        var decoded = Decode(blocks, width, height);
        double error = 0;
        int worst = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            int d = Math.Abs(pixels[i] - decoded[i]);
            error += d;
            worst = Math.Max(worst, d);
        }
        Assert.True(error / pixels.Length < 3, $"mean error {error / pixels.Length}");
        Assert.True(worst < 24, $"worst error {worst}");
    }

    [Fact]
    public void GivesFlatBlocksTheirExactColourAndRepeatsThem()
    {
        const int width = 16, height = 8;
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(30 + i / 4 % 2 * 3), 90, 201, 255);
        var blocks = Bc7Encoder.Encode(pixels, width, height, tolerance: 6);
        for (int block = 1; block < blocks.Length / 16; block++)
            Assert.Equal(blocks.AsSpan(0, 16).ToArray(), blocks.AsSpan(block * 16, 16).ToArray());
        var decoded = Decode(blocks, width, height);
        for (int i = 0; i < pixels.Length; i++)
            Assert.InRange(decoded[i] - pixels[i], -2, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScalesBlockColoursKeepingSelectorsAndAlpha(bool translucent)
    {
        const int width = 32, height = 32;
        var pixels = Image(width, height, translucent);
        // Mode 6 blocks from this encoder; the general encoder gives mode 5 blocks where alpha varies.
        var blocks = translucent
            ? TextureEncoder.Encode("", width, height, pixels, TextureFormat.BC7, 1).Data
            : Bc7Encoder.Encode(pixels, width, height);
        var before = Decode(blocks, width, height);
        var scaled = (byte[])blocks.Clone();
        var modes = new HashSet<int>();
        for (int i = 0; i < scaled.Length; i += 16)
        {
            modes.Add(Bc7Blocks.ModeOf(scaled.AsSpan(i, 16)));
            Bc7Blocks.ScaleColours(scaled.AsSpan(i, 16), 0.86, 0.54, 0.39);
            Assert.Equal(Bc7Blocks.ModeOf(blocks.AsSpan(i, 16)), Bc7Blocks.ModeOf(scaled.AsSpan(i, 16)));
        }
        Assert.Contains(translucent ? 5 : 6, modes);
        var after = Decode(scaled, width, height);
        double[] gain = [0.39, 0.54, 0.86];
        for (int i = 0; i < before.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
                Assert.InRange(after[i + c] - before[i + c] * gain[c], -5, 5);
            Assert.InRange(after[i + 3] - before[i + 3], -4, 4);
        }
    }

    [Fact]
    public void EncodesSmallMipsByRepeatingEdgePixels()
    {
        var pixels = Image(2, 1, translucent: false);
        var blocks = Bc7Encoder.Encode(pixels, 2, 1);
        Assert.Equal(16, blocks.Length);
        var decoded = Decode(blocks, 2, 1);
        for (int i = 0; i < pixels.Length; i++)
            Assert.InRange(decoded[i] - pixels[i], -3, 3);
    }
}
