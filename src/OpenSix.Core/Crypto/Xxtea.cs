using System.Buffers.Binary;

namespace OpenSix.Core.Crypto;

/// <summary>Corrected Block TEA (XXTEA) over whole little-endian words; trailing bytes are left untouched.</summary>
public static class Xxtea
{
    const uint Delta = 0x9E3779B9;

    public static void Decrypt(Span<byte> data, ReadOnlySpan<byte> key)
    {
        var (v, k) = Words(data, key);
        int n = v.Length;
        if (n < 2)
            return;
        uint sum = (uint)(6 + 52 / n) * Delta, y = v[0];
        while (sum != 0)
        {
            uint e = sum >> 2 & 3;
            for (int p = n - 1; p > 0; p--)
                y = v[p] -= Mix(sum, y, v[p - 1], p, e, k);
            y = v[0] -= Mix(sum, y, v[n - 1], 0, e, k);
            sum -= Delta;
        }
        Store(v, data);
    }

    public static void Encrypt(Span<byte> data, ReadOnlySpan<byte> key)
    {
        var (v, k) = Words(data, key);
        int n = v.Length;
        if (n < 2)
            return;
        uint sum = 0, z = v[n - 1];
        for (int round = 6 + 52 / n; round > 0; round--)
        {
            sum += Delta;
            uint e = sum >> 2 & 3;
            for (int p = 0; p < n - 1; p++)
                z = v[p] += Mix(sum, v[p + 1], z, p, e, k);
            z = v[n - 1] += Mix(sum, v[0], z, n - 1, e, k);
        }
        Store(v, data);
    }

    static uint Mix(uint sum, uint y, uint z, int p, uint e, uint[] k) =>
        ((z >> 5 ^ y << 2) + (y >> 3 ^ z << 4)) ^ ((sum ^ y) + (k[(p & 3) ^ e] ^ z));

    static (uint[] Words, uint[] Key) Words(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        if (key.Length != 16)
            throw new ArgumentException("XXTEA takes a 128-bit key.", nameof(key));
        var words = new uint[data.Length / 4];
        for (int i = 0; i < words.Length; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
        var k = new uint[4];
        for (int i = 0; i < 4; i++)
            k[i] = BinaryPrimitives.ReadUInt32LittleEndian(key[(i * 4)..]);
        return (words, k);
    }

    static void Store(uint[] words, Span<byte> data)
    {
        for (int i = 0; i < words.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(data[(i * 4)..], words[i]);
    }
}
