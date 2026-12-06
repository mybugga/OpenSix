using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Hashing;

/// <summary>Insertion and enumeration order of the Delphi hash table used by OpenIV 4.1.</summary>
internal static class DelphiDictionaryOrder
{
    public static int[] For(ReadOnlySpan<uint> hashes)
    {
        int[] slots = [];
        for (int entry = 0; entry < hashes.Length; entry++)
        {
            if (entry == slots.Length * 3 / 4)
            {
                var grown = new int[slots.Length == 0 ? 4 : checked(slots.Length * 2)];
                foreach (int existing in slots)
                    if (existing != 0)
                        Insert(grown, existing, hashes[existing - 1]);
                slots = grown;
            }
            Insert(slots, entry + 1, hashes[entry]);
        }
        return slots.Where(slot => slot != 0).Select(slot => slot - 1).ToArray();
    }

    static void Insert(int[] slots, int entry, uint hash)
    {
        int mask = slots.Length - 1;
        int index = (int)(((hash & 0x7FFFFFFF) + 1) & (uint)mask);
        while (slots[index] != 0)
            index = (index + 1) & mask;
        slots[index] = entry;
    }

    /// <summary>Bob Jenkins' lookup3 hash of little-endian bytes, with initial value zero.</summary>
    public static uint HashLittle(ReadOnlySpan<byte> bytes)
    {
        unchecked
        {
            uint a = 0xDEADBEEF + (uint)bytes.Length;
            uint b = a, c = a;
            while (bytes.Length > 12)
            {
                a += BinaryPrimitives.ReadUInt32LittleEndian(bytes);
                b += BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
                c += BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
                a -= c; a ^= BitOperations.RotateLeft(c, 4); c += b;
                b -= a; b ^= BitOperations.RotateLeft(a, 6); a += c;
                c -= b; c ^= BitOperations.RotateLeft(b, 8); b += a;
                a -= c; a ^= BitOperations.RotateLeft(c, 16); c += b;
                b -= a; b ^= BitOperations.RotateLeft(a, 19); a += c;
                c -= b; c ^= BitOperations.RotateLeft(b, 4); b += a;
                bytes = bytes[12..];
            }
            if (bytes.IsEmpty)
                return c;

            Span<byte> tail = stackalloc byte[12];
            tail.Clear();
            bytes.CopyTo(tail);
            a += BinaryPrimitives.ReadUInt32LittleEndian(tail);
            b += BinaryPrimitives.ReadUInt32LittleEndian(tail[4..]);
            c += BinaryPrimitives.ReadUInt32LittleEndian(tail[8..]);
            c ^= b; c -= BitOperations.RotateLeft(b, 14);
            a ^= c; a -= BitOperations.RotateLeft(c, 11);
            b ^= a; b -= BitOperations.RotateLeft(a, 25);
            c ^= b; c -= BitOperations.RotateLeft(b, 16);
            a ^= c; a -= BitOperations.RotateLeft(c, 4);
            b ^= a; b -= BitOperations.RotateLeft(a, 14);
            c ^= b; c -= BitOperations.RotateLeft(b, 24);
            return c;
        }
    }
}
