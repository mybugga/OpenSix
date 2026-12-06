using System.Buffers.Binary;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// The order in which OpenIV prints the identifiers of a flag enum. OpenIV walks a hash
/// table that maps bit numbers 0..n-1 to identifiers; its iteration order is the table's bucket order, which depends
/// only on n: keys are hashed with Bob Jenkins' lookup3 (hashlittle of the key's 4 little-endian bytes, initial value
/// 0), the slot is ((hash &amp; 0x7FFFFFFF) + 1) &amp; 0x7FFFFFFF masked to the capacity with linear probing, and the
/// capacity starts at 4 and doubles whenever the count reaches 3/4 of it, re-inserting entries in slot order.
/// </summary>
public static class FlagOrder
{
    static readonly Dictionary<int, int[]> Cache = [];

    /// <summary>Bit numbers 0..count-1 in printing order.</summary>
    public static int[] For(int count)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(count, out var cached))
                return cached;
            var order = Compute(count);
            Cache[count] = order;
            return order;
        }
    }

    static int[] Compute(int count)
    {
        if (count <= 0)
            return [];
        var hashes = new uint[count];
        Span<byte> bytes = stackalloc byte[4];
        for (int key = 0; key < count; key++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes, key);
            hashes[key] = DelphiDictionaryOrder.HashLittle(bytes);
        }
        return DelphiDictionaryOrder.For(hashes);
    }
}
