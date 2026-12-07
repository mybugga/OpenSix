using System.Buffers.Binary;

namespace OpenSix.Core.Imaging;

/// <summary>
/// Encodes BGRA pixels as BC1 (DXT1) blocks: per 4x4 block, the two colours at the ends of the block's spread along its
/// brightest-to-darkest axis, and for each pixel the nearest of the four colours they give. Opaque; quick rather than
/// best. With a <c>tolerance</c> (0-255) it trades a little accuracy for data that compresses better: blocks whose
/// channels vary by no more than the tolerance become one colour, and a block takes its left neighbour's two colours when
/// they fit it almost as well as its own (repeated bytes).
/// </summary>
internal static class Bc1Encoder
{
    public static byte[] Encode(byte[] bgra, int width, int height, int tolerance = 0)
    {
        int blocksWide = (width + 3) / 4, blocksHigh = (height + 3) / 4;
        var output = new byte[blocksWide * blocksHigh * 8];
        Span<int> r = stackalloc int[16], g = stackalloc int[16], b = stackalloc int[16];
        Span<byte> candidate = stackalloc byte[8];
        for (int by = 0; by < blocksHigh; by++)
            for (int bx = 0; bx < blocksWide; bx++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(width - 1, bx * 4 + i % 4), y = Math.Min(height - 1, by * 4 + i / 4);
                    int at = (y * width + x) * 4;
                    (b[i], g[i], r[i]) = (bgra[at], bgra[at + 1], bgra[at + 2]);
                }
                var block = output.AsSpan((by * blocksWide + bx) * 8, 8);
                if (tolerance > 0 && Spread(r) <= tolerance && Spread(g) <= tolerance && Spread(b) <= tolerance)
                {
                    ushort flat = To565(Mean(r), Mean(g), Mean(b));
                    BinaryPrimitives.WriteUInt16LittleEndian(block, flat);
                    BinaryPrimitives.WriteUInt16LittleEndian(block[2..], flat);
                    BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 0);
                    continue;
                }
                long own = EncodeBlock(r, g, b, block);
                if (tolerance > 0 && bx > 0)
                {
                    var left = output.AsSpan((by * blocksWide + bx - 1) * 8, 8);
                    ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(left), c1 = BinaryPrimitives.ReadUInt16LittleEndian(left[2..]);
                    long reused = WithColours(r, g, b, c0, c1, candidate);
                    if (reused <= own + 16L * tolerance * tolerance)
                        candidate.CopyTo(block);
                }
            }
        return output;
    }

    static int Spread(Span<int> values)
    {
        int low = int.MaxValue, high = int.MinValue;
        foreach (int value in values)
            (low, high) = (Math.Min(low, value), Math.Max(high, value));
        return high - low;
    }

    static int Mean(Span<int> values)
    {
        int sum = 0;
        foreach (int value in values)
            sum += value;
        return (sum + 8) / 16;
    }

    // The block with the given two colours (in the four-colour order) and each pixel's nearest; its squared error.
    static long WithColours(Span<int> r, Span<int> g, Span<int> b, ushort c0, ushort c1, Span<byte> block)
    {
        if (c0 < c1)
            (c0, c1) = (c1, c0);
        Span<int> pr = stackalloc int[4], pg = stackalloc int[4], pb = stackalloc int[4];
        (pr[0], pg[0], pb[0]) = From565(c0);
        (pr[1], pg[1], pb[1]) = From565(c1);
        (pr[2], pg[2], pb[2]) = ((2 * pr[0] + pr[1]) / 3, (2 * pg[0] + pg[1]) / 3, (2 * pb[0] + pb[1]) / 3);
        (pr[3], pg[3], pb[3]) = ((pr[0] + 2 * pr[1]) / 3, (pg[0] + 2 * pg[1]) / 3, (pb[0] + 2 * pb[1]) / 3);
        int colours = c0 == c1 ? 1 : 4;
        uint indices = 0;
        long error = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestDistance = int.MaxValue;
            for (int k = 0; k < colours; k++)
            {
                int dr = r[i] - pr[k], dg = g[i] - pg[k], db = b[i] - pb[k];
                int distance = dr * dr + dg * dg + db * db;
                if (distance < bestDistance)
                    (bestDistance, best) = (distance, k);
            }
            indices |= (uint)best << (i * 2);
            error += bestDistance;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(block, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(block[2..], c1);
        BinaryPrimitives.WriteUInt32LittleEndian(block[4..], indices);
        return error;
    }

    // Encodes the block; its squared error.
    static long EncodeBlock(Span<int> r, Span<int> g, Span<int> b, Span<byte> block)
    {
        // The axis from the darkest to the brightest pixel (by luma); the ends are the extreme projections on it.
        int darkest = 0, brightest = 0;
        for (int i = 1; i < 16; i++)
        {
            if (Luma(r[i], g[i], b[i]) < Luma(r[darkest], g[darkest], b[darkest]))
                darkest = i;
            if (Luma(r[i], g[i], b[i]) > Luma(r[brightest], g[brightest], b[brightest]))
                brightest = i;
        }
        int ar = r[brightest] - r[darkest], ag = g[brightest] - g[darkest], ab = b[brightest] - b[darkest];
        int low = 0, high = 0, lowValue = int.MaxValue, highValue = int.MinValue;
        for (int i = 0; i < 16; i++)
        {
            int value = r[i] * ar + g[i] * ag + b[i] * ab;
            if (value < lowValue)
                (lowValue, low) = (value, i);
            if (value > highValue)
                (highValue, high) = (value, i);
        }
        // One colour (c0 == c1) leaves every pixel the first.
        return WithColours(r, g, b, To565(r[high], g[high], b[high]), To565(r[low], g[low], b[low]), block);
    }

    static int Luma(int r, int g, int b) => r * 299 + g * 587 + b * 114;

    static ushort To565(int r, int g, int b) => (ushort)((r * 31 + 127) / 255 << 11 | (g * 63 + 127) / 255 << 5 | (b * 31 + 127) / 255);

    static (int R, int G, int B) From565(ushort c)
    {
        int r = c >> 11 & 31, g = c >> 5 & 63, b = c & 31;
        return (r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2);
    }
}
