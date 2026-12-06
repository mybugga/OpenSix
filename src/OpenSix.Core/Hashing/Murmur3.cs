using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Hashing;

/// <summary>MurmurHash3 (Austin Appleby, public domain), the x64 128-bit variant.</summary>
public static class Murmur3
{
    const ulong C1 = 0x87C37B91114253D5;
    const ulong C2 = 0x4CF5AD432745937F;

    /// <summary>The first 64 bits of MurmurHash3_x64_128.</summary>
    public static ulong Hash64(ReadOnlySpan<byte> data, uint seed = 0)
    {
        ulong h1 = seed, h2 = seed;
        int blocks = data.Length / 16;
        for (int i = 0; i < blocks; i++)
        {
            ulong k1 = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * 16)..]);
            ulong k2 = BinaryPrimitives.ReadUInt64LittleEndian(data[(i * 16 + 8)..]);
            h1 ^= MixK1(k1);
            h1 = BitOperations.RotateLeft(h1, 27) + h2;
            h1 = h1 * 5 + 0x52DCE729;
            h2 ^= MixK2(k2);
            h2 = BitOperations.RotateLeft(h2, 31) + h1;
            h2 = h2 * 5 + 0x38495AB5;
        }

        var tail = data[(blocks * 16)..];
        ulong t1 = 0, t2 = 0;
        for (int i = tail.Length - 1; i >= 8; i--)
            t2 = (t2 << 8) | tail[i];
        for (int i = Math.Min(tail.Length, 8) - 1; i >= 0; i--)
            t1 = (t1 << 8) | tail[i];
        if (tail.Length > 8)
            h2 ^= MixK2(t2);
        if (tail.Length > 0)
            h1 ^= MixK1(t1);

        h1 ^= (ulong)data.Length;
        h2 ^= (ulong)data.Length;
        h1 += h2;
        h2 += h1;
        h1 = Finish(h1);
        h2 = Finish(h2);
        return h1 + h2;
    }

    static ulong MixK1(ulong k) => BitOperations.RotateLeft(k * C1, 31) * C2;

    static ulong MixK2(ulong k) => BitOperations.RotateLeft(k * C2, 33) * C1;

    static ulong Finish(ulong k)
    {
        k ^= k >> 33;
        k *= 0xFF51AFD7ED558CCD;
        k ^= k >> 33;
        k *= 0xC4CEB9FE1A85EC53;
        k ^= k >> 33;
        return k;
    }
}
