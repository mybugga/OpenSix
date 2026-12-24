using System.Runtime.Intrinsics.X86;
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

    // Pictures that between them take every way through the encoder: noise, channels at their ends, one colour, a slope, near
    // one colour, and blocks much like their neighbours.
    static byte[] Picture(string kind, int width, int height, Random random)
    {
        var pixels = new byte[width * height * 4];
        var colour = new byte[4];
        random.NextBytes(colour);
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = i / 4 % width, y = i / 4 / width, c = i % 4;
            pixels[i] = kind switch
            {
                "noise" => (byte)random.Next(256),
                "ends" => (byte)(random.Next(2) * 255),
                "flat" => colour[c],
                "slope" => (byte)(x * (c + 1) + y * 2),
                "near flat" => (byte)Math.Clamp(colour[c] + random.Next(-4, 5), 0, 255),
                "alike" => (byte)Math.Clamp((x / 4 % 7 + x % 4 * 20) * (c + 1) + random.Next(3), 0, 255),
                _ => throw new ArgumentException(kind),
            };
        }
        return pixels;
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 7)]
    [InlineData(64, 64)]
    // Rows side by side: a whole number of blocks, a rest on both sides, one row, one column.
    [InlineData(256, 256)]
    [InlineData(261, 142)]
    [InlineData(4200, 4)]
    [InlineData(3, 4100)]
    public void GivesTheSameBlocksAsBefore(int width, int height)
    {
        var random = new Random(width * 31 + height);
        foreach (string kind in new[] { "noise", "ends", "flat", "slope", "near flat", "alike" })
        {
            var pixels = Picture(kind, width, height, random);
            foreach (int tolerance in new[] { 0, 1, 6, 40, 255 })
                Assert.True(Bc7EncoderReference.Encode(pixels, width, height, tolerance).AsSpan().SequenceEqual(Bc7Encoder.Encode(pixels, width, height, tolerance)),
                    $"{kind}, {width}x{height}, tolerance {tolerance}");
        }
    }

    // The search with vector instructions against the plain one, which processors without them take: endpoints and pixels at
    // random, at their ends, and so close together that many colours are equally near.
    [Fact]
    public void TheVectorSearchFindsWhatThePlainOneFinds()
    {
        if (!Avx2.IsSupported)
            return;
        var random = new Random(5);
        int[] pixels = new int[64], q = new int[8], plain = new int[16], vector = new int[16];
        var pairs = new short[64];
        for (int run = 0; run < 300_000; run++)
        {
            int kind = run % 5, centre = random.Next(256);
            int Value() => kind switch
            {
                0 => random.Next(256),
                1 => random.Next(2) * 255,
                2 => Math.Clamp(centre + random.Next(-3, 4), 0, 255),
                3 => centre,
                _ => random.Next(4) == 0 ? random.Next(2) * 255 : random.Next(256),
            };
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = Value();
            for (int i = 0; i < q.Length; i++)
                q[i] = Value();
            Bc7Encoder.ToPairs(pixels, pairs);
            Assert.Equal(Bc7Encoder.NearestPlain(pixels, q, plain), Bc7Encoder.NearestAvx2(pairs, q, vector));
            Assert.True(plain.AsSpan().SequenceEqual(vector), $"run {run}");
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(256)]
    public void TooFewPixelsFailTheSameWayHoweverLargeThePicture(int size) =>
        Assert.Throws<IndexOutOfRangeException>(() => Bc7Encoder.Encode(new byte[16], size, size));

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
