using System.Text;

namespace OpenSix.Core.Hashing;

/// <summary>
/// RAGE string hash: Jenkins one-at-a-time over the string's bytes, with A-Z folded to lower case
/// and '\' mapped to '/'.
/// </summary>
public static class GtaHash
{
    static readonly byte[] Fold = BuildFold();

    static byte[] BuildFold()
    {
        var fold = new byte[256];
        for (int i = 0; i < fold.Length; i++)
            fold[i] = (byte)i;
        for (int c = 'A'; c <= 'Z'; c++)
            fold[c] = (byte)(c + ('a' - 'A'));
        fold['\\'] = (byte)'/';
        return fold;
    }

    public static uint Joaat(string text) => Joaat(Encoding.UTF8.GetBytes(text));

    // Legacy tools hash UTF-16 code units and fold ASCII letters without changing path separators.
    internal static uint JoaatUtf16(string text)
    {
        uint hash = 0;
        foreach (char character in text)
        {
            hash += character is >= 'A' and <= 'Z' ? (uint)(character + ('a' - 'A')) : character;
            hash += hash << 10;
            hash ^= hash >> 6;
        }
        hash += hash << 3;
        hash ^= hash >> 11;
        return hash + (hash << 15);
    }

    /// <summary>One-at-a-time without any case folding.</summary>
    public static uint JoaatCaseSensitive(string text)
    {
        uint h = 0;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            h += b;
            h += h << 10;
            h ^= h >> 6;
        }
        h += h << 3;
        h ^= h >> 11;
        h += h << 15;
        return h;
    }

    /// <summary>Stream ids in audio wave containers keep only the low 29 bits of the hash.</summary>
    public static uint AwcStreamId(string text) => Joaat(text) & 0x1FFFFFFF;

    public static uint Joaat(ReadOnlySpan<byte> bytes)
    {
        uint h = 0;
        foreach (byte b in bytes)
        {
            h += Fold[b];
            h += h << 10;
            h ^= h >> 6;
        }
        h += h << 3;
        h ^= h >> 11;
        h += h << 15;
        return h;
    }
}
