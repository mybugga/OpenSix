using System.Buffers.Binary;

namespace OpenSix.Core.Imaging;

/// <summary>
/// Edits BC7 blocks without re-encoding them: <see cref="ScaleColours"/> multiplies each endpoint's red, green and blue
/// and requantizes it in the block's own mode, keeping its mode, partition, rotation and selectors. As BC7 interpolates
/// linearly between endpoints, the block then decodes to (nearly) its old colours scaled, and its bytes keep the
/// structure, and so most of the compressibility, of the original encoder's.
/// </summary>
public static class Bc7Blocks
{
    // Per mode: subsets, partition bits, rotation bits, index selection bits, colour bits, alpha bits, p-bits (0 none,
    // 1 one per endpoint, 2 one per subset).
    static readonly (int Subsets, int Partition, int Rotation, int Selection, int Colour, int Alpha, int PBits)[] Modes =
    [
        (3, 4, 0, 0, 4, 0, 1),
        (2, 6, 0, 0, 6, 0, 2),
        (3, 6, 0, 0, 5, 0, 0),
        (2, 6, 0, 0, 7, 0, 1),
        (1, 0, 2, 1, 5, 6, 0),
        (1, 0, 2, 0, 7, 8, 0),
        (1, 0, 0, 0, 7, 7, 1),
        (2, 6, 0, 0, 5, 5, 1),
    ];

    /// <summary>The block's mode (0-7), or -1 for the reserved mode.</summary>
    public static int ModeOf(ReadOnlySpan<byte> block)
    {
        for (int mode = 0; mode < 8; mode++)
            if ((block[0] >> mode & 1) != 0)
                return mode;
        return -1;
    }

    /// <summary>
    /// Multiplies the colours a 16-byte BC7 block decodes to by <paramref name="red"/>, <paramref name="green"/> and
    /// <paramref name="blue"/> (alpha kept) by scaling its endpoints, each requantized (with the p-bits that fit best) to
    /// the nearest value its mode can hold. A <paramref name="step"/> above 1 first rounds each scaled value to a multiple
    /// of it (coarser colours, whose bytes compress better). Blocks of the reserved mode are left as they are.
    /// </summary>
    public static void ScaleColours(Span<byte> block, double red, double green, double blue, int step = 1)
    {
        int mode = ModeOf(block);
        if (mode < 0)
            return;
        var (subsets, partitionBits, rotationBits, selectionBits, colourBits, alphaBits, pBitKind) = Modes[mode];
        var bits = BinaryPrimitives.ReadUInt128LittleEndian(block);
        int offset = mode + 1;
        int rotation = rotationBits > 0 ? Read(bits, offset + partitionBits, rotationBits) : 0;
        offset += partitionBits + rotationBits + selectionBits;

        int endpoints = subsets * 2, channels = alphaBits > 0 ? 4 : 3;
        // Where each endpoint's channels lie, and their stored values.
        var at = new int[endpoints, 4];
        var raw = new int[endpoints, 4];
        for (int c = 0; c < 3; c++)
            for (int e = 0; e < endpoints; e++)
            {
                at[e, c] = offset;
                raw[e, c] = Read(bits, offset, colourBits);
                offset += colourBits;
            }
        if (alphaBits > 0)
            for (int e = 0; e < endpoints; e++)
            {
                at[e, 3] = offset;
                raw[e, 3] = Read(bits, offset, alphaBits);
                offset += alphaBits;
            }
        int pBitCount = pBitKind == 1 ? endpoints : pBitKind == 2 ? subsets : 0;
        int pAt = offset;
        var p = new int[endpoints];
        for (int e = 0; e < endpoints; e++)
            p[e] = pBitKind == 0 ? 0 : Read(bits, pAt + (pBitKind == 1 ? e : e / 2), 1);

        // The gain of each stored channel: rotation swaps alpha with red (1), green (2) or blue (3) on output.
        double[] output = [red, green, blue, 1];
        var gain = new double[4];
        for (int c = 0; c < 4; c++)
            gain[c] = output[rotation == 0 ? c : c == 3 ? rotation - 1 : c == rotation - 1 ? 3 : c];

        // The values wanted: each endpoint's 8-bit channel scaled.
        int pBit = pBitKind == 0 ? 0 : 1;
        var wanted = new double[endpoints, 4];
        for (int e = 0; e < endpoints; e++)
            for (int c = 0; c < channels; c++)
            {
                int bitsOf = c < 3 ? colourBits : alphaBits;
                int value = Expand(raw[e, c] << pBit | p[e], bitsOf + pBit);
                wanted[e, c] = gain[c] == 1 ? value : Math.Clamp(Math.Round(value * gain[c] / step) * step, 0, 255);
            }

        // Requantize: for p-bit modes the p-bit shared by an endpoint (or a subset's two) that gives the least error.
        int groupSize = pBitKind == 2 ? 2 : 1;
        for (int g = 0; g < endpoints; g += groupSize)
        {
            double bestError = double.MaxValue;
            int bestP = 0;
            for (int candidate = 0; candidate <= pBit; candidate++)
            {
                double error = 0;
                for (int e = g; e < g + groupSize; e++)
                    for (int c = 0; c < channels; c++)
                        error += Nearest(wanted[e, c], c < 3 ? colourBits : alphaBits, pBit, candidate).Error;
                if (error < bestError)
                    (bestError, bestP) = (error, candidate);
            }
            for (int e = g; e < g + groupSize; e++)
            {
                p[e] = bestP;
                for (int c = 0; c < channels; c++)
                    raw[e, c] = Nearest(wanted[e, c], c < 3 ? colourBits : alphaBits, pBit, bestP).Raw;
            }
        }

        for (int e = 0; e < endpoints; e++)
            for (int c = 0; c < channels; c++)
                bits = WriteAt(bits, at[e, c], c < 3 ? colourBits : alphaBits, raw[e, c]);
        for (int i = 0; i < pBitCount; i++)
            bits = WriteAt(bits, pAt + i, 1, p[pBitKind == 1 ? i : i * 2]);
        BinaryPrimitives.WriteUInt128LittleEndian(block, bits);
    }

    // The stored value (of the given bits, with the p-bit appended when the mode has them) decoding nearest the value.
    static (int Raw, double Error) Nearest(double value, int bits, int pBit, int p)
    {
        int precision = bits + pBit, best = 0;
        double bestError = double.MaxValue;
        int guess = (int)Math.Round(value / 255 * ((1 << bits) - 1));
        for (int k = Math.Max(0, guess - 2); k <= Math.Min((1 << bits) - 1, guess + 2); k++)
        {
            double d = Expand(k << pBit | p, precision) - value;
            if (d * d < bestError)
                (bestError, best) = (d * d, k);
        }
        return (best, bestError);
    }

    static int Expand(int value, int precision)
    {
        int v = value << (8 - precision);
        return v | v >> precision;
    }

    static int Read(UInt128 bits, int offset, int count) => (int)(uint)((bits >> offset) & (((UInt128)1 << count) - 1));

    static UInt128 WriteAt(UInt128 bits, int offset, int count, int value)
    {
        var mask = (((UInt128)1 << count) - 1) << offset;
        return (bits & ~mask) | ((UInt128)(uint)value << offset & mask);
    }
}
