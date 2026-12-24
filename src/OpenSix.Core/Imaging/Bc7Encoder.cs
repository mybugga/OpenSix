using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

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

    // Each colour's share of the first endpoint and of the second.
    static ReadOnlySpan<short> WeightPairs => [64, 0, 60, 4, 55, 9, 51, 13, 47, 17, 43, 21, 38, 26, 34, 30, 30, 34, 26, 38, 21, 43, 17, 47, 13, 51, 9, 55, 4, 60, 0, 64];

    // A block's pixels (R, G, B, A of each, 0-255), and the same as 16-bit pairs: every pixel's R and G, then every pixel's B and A.
    readonly ref struct Pixels(ReadOnlySpan<int> values, ReadOnlySpan<short> pairs)
    {
        public readonly ReadOnlySpan<int> Values = values;
        public readonly ReadOnlySpan<short> Pairs = pairs;
    }

    internal static void ToPairs(ReadOnlySpan<int> pixels, Span<short> pairs)
    {
        for (int i = 0; i < 16; i++)
            (pairs[i * 2], pairs[i * 2 + 1], pairs[32 + i * 2], pairs[33 + i * 2]) =
                ((short)pixels[i * 4], (short)pixels[i * 4 + 1], (short)pixels[i * 4 + 2], (short)pixels[i * 4 + 3]);
    }

    /// <summary>The fewest blocks whose rows are encoded side by side; for fewer the threads cost more than they give.</summary>
    const int ParallelBlocks = 1024;

    public static byte[] Encode(byte[] bgra, int width, int height, int tolerance = 0)
    {
        int blocksWide = (width + 3) / 4, blocksHigh = (height + 3) / 4;
        var output = new byte[blocksWide * blocksHigh * 16];
        // A row takes nothing from another: a block has at most its left neighbour's endpoints.
        if (blocksWide * blocksHigh < ParallelBlocks)
            for (int by = 0; by < blocksHigh; by++)
                EncodeRow(bgra, width, height, tolerance, by, output.AsSpan(by * blocksWide * 16, blocksWide * 16));
        else
            try
            {
                Parallel.For(0, blocksHigh, by => EncodeRow(bgra, width, height, tolerance, by, output.AsSpan(by * blocksWide * 16, blocksWide * 16)));
            }
            catch (AggregateException errors)
            {
                ExceptionDispatchInfo.Throw(errors.Flatten().InnerExceptions[0]);
            }
        return output;
    }

    static void EncodeRow(byte[] bgra, int width, int height, int tolerance, int by, Span<byte> row)
    {
        var values = new int[16 * 4];
        Span<short> pairs = stackalloc short[16 * 4];
        var pixels = new Pixels(values, pairs);
        int[] endpoints = new int[8], leftEndpoints = new int[8];
        Span<int> indices = stackalloc int[16], reused = stackalloc int[16];
        for (int bx = 0; bx * 16 < row.Length; bx++)
        {
            for (int i = 0; i < 16; i++)
            {
                int x = Math.Min(width - 1, bx * 4 + i % 4), y = Math.Min(height - 1, by * 4 + i / 4);
                int at = (y * width + x) * 4;
                (values[i * 4], values[i * 4 + 1], values[i * 4 + 2], values[i * 4 + 3]) = (bgra[at + 2], bgra[at + 1], bgra[at], bgra[at + 3]);
            }
            ToPairs(values, pairs);
            if (tolerance > 0 && Spread(values) <= tolerance)
            {
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int i = 0; i < 16; i++)
                        sum += values[i * 4 + c];
                    endpoints[c] = endpoints[4 + c] = (sum + 8) / 16;
                }
                BestPBits(pixels, endpoints, indices);
            }
            else
            {
                long own = FitBlock(pixels, endpoints, indices);
                if (tolerance > 0 && bx > 0 && Nearest(pixels, leftEndpoints, reused) <= own + 16L * tolerance * tolerance)
                {
                    reused.CopyTo(indices);
                    leftEndpoints.CopyTo(endpoints, 0);
                }
            }
            Pack(endpoints, indices, row.Slice(bx * 16, 16));
            (endpoints, leftEndpoints) = (leftEndpoints, endpoints);
        }
    }

    // The quantized endpoints (R, G, B, A of each) and the selectors that fit the block; their squared error.
    static long FitBlock(in Pixels block, int[] chosen, Span<int> chosenIndices)
    {
        var pixels = block.Values;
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
        var quantized = new int[8];
        Span<int> indices = stackalloc int[16];
        Span<double> x0 = stackalloc double[4], x1 = stackalloc double[4];
        for (int round = 0; round < 4; round++)
        {
            for (int k = 0; k < 8; k++)
                quantized[k] = Math.Clamp((int)Math.Round(e[k]), 0, 255);
            long error = BestPBits(block, quantized, indices);
            if (error < best)
            {
                best = error;
                indices.CopyTo(chosenIndices);
                quantized.CopyTo(chosen, 0);
            }
            if (error == 0)
                break;
            // Least squares: the endpoints that best give the pixels with the selectors just chosen.
            double aa = 0, ab = 0, bb = 0;
            x0.Clear();
            x1.Clear();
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

    // The endpoints (R, G, B, A of each, 0-255) become the quantized ones with the p-bits that fit the pixels best, and the
    // selectors each pixel's against them in that order; their squared error.
    static long BestPBits(in Pixels pixels, int[] endpoints, Span<int> indices)
    {
        long best = long.MaxValue;
        Span<int> candidate = stackalloc int[16], q = stackalloc int[8], bestQ = stackalloc int[8];
        // (Of equal ones the first counts, so none after an exact one can.)
        for (int p = 0; p < 4 && best > 0; p++)
        {
            for (int c = 0; c < 4; c++)
            {
                q[c] = Quantize(endpoints[c], p >> 1);
                q[4 + c] = Quantize(endpoints[4 + c], p & 1);
            }
            long error = Nearest(pixels, q, candidate);
            if (error < best)
            {
                best = error;
                q.CopyTo(bestQ);
                candidate.CopyTo(indices);
            }
        }
        bestQ.CopyTo(endpoints);
        return best;
    }

    static int Quantize(int value, int pBit) => Math.Clamp((value - pBit + 1) >> 1, 0, 127) << 1 | pBit;

    // Each pixel's nearest of the sixteen colours the quantized endpoints give (R, G, B, A of each, each 2k + p with one p per
    // endpoint), the first of equally near ones; their squared error.
    static long Nearest(in Pixels pixels, ReadOnlySpan<int> q, Span<int> indices) =>
        Avx2.IsSupported ? NearestAvx2(pixels.Pairs, q, indices) : NearestPlain(pixels.Values, q, indices);

    internal static long NearestPlain(ReadOnlySpan<int> pixels, ReadOnlySpan<int> q, Span<int> indices)
    {
        Span<int> palette = stackalloc int[16 * 4];
        for (int k = 0; k < 16; k++)
            for (int c = 0; c < 4; c++)
                palette[k * 4 + c] = (q[c] * (64 - Weights[k]) + q[4 + c] * Weights[k] + 32) >> 6;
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
        return error;
    }

    // The same for all pixels at once, one colour after the other. A pixel's distance to a colour (18 bits at most) is kept
    // above the colour's number, so the smallest of these is the nearest colour, and of equally near ones the first.
    internal static long NearestAvx2(ReadOnlySpan<short> pairs, ReadOnlySpan<int> q, Span<int> indices)
    {
        Span<int> redGreen = stackalloc int[16], blueAlpha = stackalloc int[16];
        for (int half = 0; half < 16; half += 8)
        {
            var weights = Vector256.Create<short>(WeightPairs.Slice(half * 2, 16));
            Avx2.Or(Levels(q, 0, weights), Avx2.ShiftLeftLogical(Levels(q, 1, weights), 16)).CopyTo(redGreen[half..]);
            Avx2.Or(Levels(q, 2, weights), Avx2.ShiftLeftLogical(Levels(q, 3, weights), 16)).CopyTo(blueAlpha[half..]);
        }
        Vector256<short> redGreen0 = Vector256.Create(pairs[..16]), redGreen1 = Vector256.Create(pairs.Slice(16, 16)),
            blueAlpha0 = Vector256.Create(pairs.Slice(32, 16)), blueAlpha1 = Vector256.Create(pairs.Slice(48, 16));
        Vector256<int> best0 = Vector256.Create(int.MaxValue), best1 = best0;
        for (int k = 0; k < 16; k++)
        {
            var (first, second, number) = (Vector256.Create(redGreen[k]).AsInt16(), Vector256.Create(blueAlpha[k]).AsInt16(), Vector256.Create(k));
            best0 = Avx2.Min(best0, Numbered(redGreen0, blueAlpha0, first, second, number));
            best1 = Avx2.Min(best1, Numbered(redGreen1, blueAlpha1, first, second, number));
        }
        var low = Vector256.Create(15);
        Avx2.And(best0, low).CopyTo(indices);
        Avx2.And(best1, low).CopyTo(indices[8..]);
        return Vector256.Sum(Avx2.Add(Avx2.ShiftRightLogical(best0, 4), Avx2.ShiftRightLogical(best1, 4)));
    }

    // A channel of eight of the colours between the endpoints.
    static Vector256<int> Levels(ReadOnlySpan<int> q, int channel, Vector256<short> weights) =>
        Avx2.ShiftRightLogical(Avx2.Add(Avx2.MultiplyAddAdjacent(Vector256.Create(q[channel] | q[4 + channel] << 16).AsInt16(), weights), Vector256.Create(32)), 6);

    static Vector256<int> Numbered(Vector256<short> redGreen, Vector256<short> blueAlpha, Vector256<short> first, Vector256<short> second, Vector256<int> number)
    {
        var (a, b) = (Avx2.Subtract(redGreen, first), Avx2.Subtract(blueAlpha, second));
        return Avx2.Or(Avx2.ShiftLeftLogical(Avx2.Add(Avx2.MultiplyAddAdjacent(a, a), Avx2.MultiplyAddAdjacent(b, b)), 4), number);
    }

    // The block of quantized endpoints and selectors.
    static void Pack(ReadOnlySpan<int> q, ReadOnlySpan<int> indices, Span<byte> block)
    {
        // The first pixel's selector has three bits: swap the endpoints (and turn the selectors round) if it needs four.
        bool swap = indices[0] >= 8;
        var (first, second) = swap ? (4, 0) : (0, 4);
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
            Write(ref bits, ref offset, swap ? 15 - indices[i] : indices[i], i == 0 ? 3 : 4);
        BinaryPrimitives.WriteUInt128LittleEndian(block, bits);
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
