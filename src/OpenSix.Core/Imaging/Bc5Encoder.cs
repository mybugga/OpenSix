namespace OpenSix.Core.Imaging;

/// <summary>
/// BC5 (two BC4 channels: red, then green) from BGRA pixels, as normal maps are stored: each 4x4 block's channel gets its
/// minimum and maximum as endpoints (the eight-value mode) and every pixel the nearest of the eight values.
/// </summary>
public static class Bc5Encoder
{
    /// <summary>Encodes <paramref name="bgra"/> (width and height multiples of 4) to BC5 blocks, row by row.</summary>
    public static byte[] Encode(byte[] bgra, int width, int height)
    {
        int blocksX = (width + 3) / 4, blocksY = (height + 3) / 4;
        var output = new byte[blocksX * blocksY * 16];
        Span<byte> values = stackalloc byte[16];
        for (int by = 0; by < blocksY; by++)
            for (int bx = 0; bx < blocksX; bx++)
            {
                int block = (by * blocksX + bx) * 16;
                foreach (var (channel, at) in (ReadOnlySpan<(int, int)>)[(2, 0), (1, 8)])
                {
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int px = Math.Min(bx * 4 + x, width - 1), py = Math.Min(by * 4 + y, height - 1);
                            values[y * 4 + x] = bgra[(py * width + px) * 4 + channel];
                        }
                    Bc4(values, output.AsSpan(block + at, 8));
                }
            }
        return output;
    }

    static void Bc4(ReadOnlySpan<byte> values, Span<byte> block)
    {
        byte high = 0, low = 255;
        foreach (byte v in values)
        {
            high = Math.Max(high, v);
            low = Math.Min(low, v);
        }
        block.Clear();
        block[0] = high;
        block[1] = low;
        if (high == low)
            return;   // every index 0: the first endpoint
        Span<int> palette = stackalloc int[8];
        palette[0] = high;
        palette[1] = low;
        for (int i = 1; i <= 6; i++)
            palette[i + 1] = ((7 - i) * high + i * low + 3) / 7;
        ulong bits = 0;
        for (int p = 0; p < 16; p++)
        {
            int best = 0;
            for (int i = 1; i < 8; i++)
                if (Math.Abs(palette[i] - values[p]) < Math.Abs(palette[best] - values[p]))
                    best = i;
            bits |= (ulong)best << (p * 3);
        }
        for (int i = 0; i < 6; i++)
            block[2 + i] = (byte)(bits >> (i * 8));
    }
}
