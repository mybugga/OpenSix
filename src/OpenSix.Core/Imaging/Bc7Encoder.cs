using System.Buffers.Binary;

namespace OpenSix.Core.Imaging;

/// <summary>
/// Encodes BGRA pixels as BC7 blocks in mode 6 (one subset, RGBA endpoints of seven bits plus a p-bit each, four-bit
/// selectors): per 4x4 block, endpoints on the pixels' principal axis refined by least squares against the selectors
/// they give, with the p-bits that fit best. With a <c>tolerance</c> (0-255) it trades a little accuracy for data that
/// compresses better, as <see cref="Bc1Encoder"/> does: blocks whose channels vary by no more than the tolerance become
/// one colour, and a block takes its left neighbour's endpoints when they fit it almost as well as its own.
/// </summary>
internal static class Bc7Encoder
{
    static readonly int[] Weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    public static byte[] Encode(byte[] bgra, int width, int height, int tolerance = 0)
    {
        int blocksWide = (width + 3) / 4, blocksHigh = (height + 3) / 4;
        var output = new byte[blocksWide * blocksHigh * 16];
        var pixels = new int[16 * 4];
        var leftEndpoints = new int[8];
        for (int by = 0; by < blocksHigh; by++)
            for (int bx = 0; bx < blocksWide; bx++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(width - 1, bx * 4 + i % 4), y = Math.Min(height - 1, by * 4 + i / 4);
                    int at = (y * width + x) * 4;
                    (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (bgra[at + 2], bgra[at + 1], bgra[at], bgra[at + 3]);
                }
                var block = output.AsSpan((by * blocksWide + bx) * 16, 16);
                var endpoints = new int[8];
                if (tolerance > 0 && Spread(pixels) <= tolerance)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        int sum = 0;
                        for (int i = 0; i < 16; i++)
                            sum += pixels[i * 4 + c];
                        endpoints[c] = endpoints[4 + c] = (sum + 8) / 16;
                    }
                    BestPBits(pixels, endpoints, block);
                }
                else
                {
                    long own = EncodeBlock(pixels, block, endpoints);
                    if (tolerance > 0 && bx > 0)
                    {
                        Span<byte> candidate = stackalloc byte[16];
                        long reused = WithEndpoints(pixels, leftEndpoints, candidate);
                        if (reused <= own + 16L * tolerance * tolerance)
                        {
                            candidate.CopyTo(block);
                            leftEndpoints.CopyTo(endpoints, 0);
                        }
                    }
                }
                endpoints.CopyTo(leftEndpoints, 0);
            }
        return output;
    }

    /// <summary>Encodes one block of 16 RGBA pixels (R, G, B, A per pixel); its squared error.</summary>
    public static long EncodeBlock(ReadOnlySpan<int> pixels, Span<byte> block) => EncodeBlock(pixels, block, new int[8]);

    // The block's encoding, and the quantized endpoints it used (R, G, B, A of each); its squared error.
    static long EncodeBlock(ReadOnlySpan<int> pixels, Span<byte> block, int[] chosen)
    {
        Span<double> mean = stackalloc double[4];
        for (int i = 0; i < 16; i++)
            for (int c = 0; c < 4; c++)
                mean[c] += pixels[i * 4 + c] / 16.0;
        // The principal axis of the pixels' spread, by power iteration on their covariance.
        Span<double> cov = stackalloc double[16];
        for (int i = 0; i < 16; i++)
            for (int a = 0; a < 4; a++)
                for (int b = 0; b < 4; b++)
                    cov[a * 4 + b] += (pixels[i * 4 + a] - mean[a]) * (pixels[i * 4 + b] - mean[b]);
        Span<double> axis = stackalloc double[4];
        int widest = 0;
        for (int c = 1; c < 4; c++)
            if (cov[c * 4 + c] > cov[widest * 4 + widest])
                widest = c;
        axis[widest] = 1;
        Span<double> next = stackalloc double[4];
        for (int pass = 0; pass < 8; pass++)
        {
            double length = 0;
            for (int a = 0; a < 4; a++)
            {
                next[a] = 0;
                for (int b = 0; b < 4; b++)
                    next[a] += cov[a * 4 + b] * axis[b];
                length += next[a] * next[a];
            }
            if (length < 1e-12)
                break;
            length = Math.Sqrt(length);
            for (int a = 0; a < 4; a++)
                axis[a] = next[a] / length;
        }
        double low = double.MaxValue, high = double.MinValue;
        for (int i = 0; i < 16; i++)
        {
            double t = 0;
            for (int c = 0; c < 4; c++)
                t += (pixels[i * 4 + c] - mean[c]) * axis[c];
            low = Math.Min(low, t);
            high = Math.Max(high, t);
        }
        Span<double> e = stackalloc double[8];
        for (int c = 0; c < 4; c++)
        {
            e[c] = mean[c] + axis[c] * low;
            e[4 + c] = mean[c] + axis[c] * high;
        }

        long best = long.MaxValue;
        Span<byte> candidate = stackalloc byte[16];
        var quantized = new int[8];
        Span<int> indices = stackalloc int[16];
        for (int round = 0; round < 4; round++)
        {
            for (int k = 0; k < 8; k++)
                quantized[k] = Math.Clamp((int)Math.Round(e[k]), 0, 255);
            long error = BestPBits(pixels, quantized, candidate, indices);
            if (error < best)
            {
                best = error;
                candidate.CopyTo(block);
                quantized.CopyTo(chosen, 0);
            }
            if (error == 0)
                break;
            // Least squares: the endpoints that best give the pixels with the selectors just chosen.
            double aa = 0, ab = 0, bb = 0;
            Span<double> x0 = stackalloc double[4], x1 = stackalloc double[4];
            for (int i = 0; i < 16; i++)
            {
                double w = Weights[indices[i]] / 64.0, v = 1 - w;
                aa += v * v;
                ab += v * w;
                bb += w * w;
                for (int c = 0; c < 4; c++)
                {
                    x0[c] += v * pixels[i * 4 + c];
                    x1[c] += w * pixels[i * 4 + c];
                }
            }
            double det = aa * bb - ab * ab;
            if (Math.Abs(det) < 1e-9)
                break;
            for (int c = 0; c < 4; c++)
            {
                e[c] = (bb * x0[c] - ab * x1[c]) / det;
                e[4 + c] = (aa * x1[c] - ab * x0[c]) / det;
            }
        }
        return best;
    }

    // The block for the endpoints (R, G, B, A of each, 0-255) with the p-bits that fit the pixels best; its squared error.
    // The endpoints become the quantized ones used, and the selectors (when asked for) are each pixel's against them in
    // that order.
    static long BestPBits(ReadOnlySpan<int> pixels, int[] endpoints, Span<byte> block, Span<int> indices = default)
    {
        long best = long.MaxValue;
        Span<byte> candidate = stackalloc byte[16];
        Span<int> candidateIndices = stackalloc int[16];
        var q = new int[8];
        var bestQ = new int[8];
        for (int p0 = 0; p0 < 2; p0++)
            for (int p1 = 0; p1 < 2; p1++)
            {
                for (int c = 0; c < 4; c++)
                {
                    q[c] = Quantize(endpoints[c], p0);
                    q[4 + c] = Quantize(endpoints[4 + c], p1);
                }
                long error = WithEndpoints(pixels, q, candidate, candidateIndices);
                if (error < best)
                {
                    best = error;
                    candidate.CopyTo(block);
                    q.CopyTo(bestQ, 0);
                    if (!indices.IsEmpty)
                        candidateIndices.CopyTo(indices);
                }
            }
        bestQ.CopyTo(endpoints, 0);
        return best;
    }

    static int Quantize(int value, int pBit) => Math.Clamp((value - pBit + 1) >> 1, 0, 127) << 1 | pBit;

    // The block with the given quantized endpoints (R, G, B, A of each, each 2k + p with one p per endpoint) and each
    // pixel's nearest of the sixteen colours they give (into chosen, when given, before any swap); its squared error.
    static long WithEndpoints(ReadOnlySpan<int> pixels, int[] q, Span<byte> block, Span<int> chosen = default)
    {
        Span<int> palette = stackalloc int[16 * 4];
        for (int k = 0; k < 16; k++)
            for (int c = 0; c < 4; c++)
                palette[k * 4 + c] = (q[c] * (64 - Weights[k]) + q[4 + c] * Weights[k] + 32) >> 6;
        Span<int> indices = stackalloc int[16];
        long error = 0;
        for (int i = 0; i < 16; i++)
        {
            int bestIndex = 0, bestDistance = int.MaxValue;
            for (int k = 0; k < 16; k++)
            {
                int distance = 0;
                for (int c = 0; c < 4; c++)
                {
                    int d = pixels[i * 4 + c] - palette[k * 4 + c];
                    distance += d * d;
                }
                if (distance < bestDistance)
                    (bestDistance, bestIndex) = (distance, k);
            }
            indices[i] = bestIndex;
            error += bestDistance;
        }
        if (!chosen.IsEmpty)
            indices.CopyTo(chosen);
        // The first pixel's selector has three bits: swap the endpoints (and turn the selectors round) if it needs four.
        int first = 0, second = 4;
        if (indices[0] >= 8)
        {
            (first, second) = (4, 0);
            for (int i = 0; i < 16; i++)
                indices[i] = 15 - indices[i];
        }
        UInt128 bits = 1 << 6;
        int offset = 7;
        for (int c = 0; c < 4; c++)
        {
            Write(ref bits, ref offset, q[first + c] >> 1, 7);
            Write(ref bits, ref offset, q[second + c] >> 1, 7);
        }
        Write(ref bits, ref offset, q[first] & 1, 1);
        Write(ref bits, ref offset, q[second] & 1, 1);
        for (int i = 0; i < 16; i++)
            Write(ref bits, ref offset, indices[i], i == 0 ? 3 : 4);
        BinaryPrimitives.WriteUInt128LittleEndian(block, bits);
        return error;
    }

    static void Write(ref UInt128 bits, ref int offset, int value, int count)
    {
        bits |= (UInt128)(uint)value << offset;
        offset += count;
    }

    static int Spread(int[] pixels)
    {
        int spread = 0;
        for (int c = 0; c < 4; c++)
        {
            int low = 255, high = 0;
            for (int i = 0; i < 16; i++)
                (low, high) = (Math.Min(low, pixels[i * 4 + c]), Math.Max(high, pixels[i * 4 + c]));
            spread = Math.Max(spread, high - low);
        }
        return spread;
    }
}
