using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The binary maps of the game's item database files (<c>data/itemdatabase</c> of the story pack): PSO files whose root holds
/// maps of a 32-bit key and an inline value, <c>{u64; pairs*; u16 count; u16 capacity}</c>, sorted by key, each map's pairs
/// filling a block of their own. An item is added as a copy of another's pair under a new key; a map with new pairs is
/// written anew at its block's end, so nothing else moves.
/// </summary>
internal static class Gta6ItemMaps
{
    /// <summary>Where a pair's value starts.</summary>
    public const int ValueAt = 8;

    /// <summary>A map written anew: its place in the root, and its pairs' pointer and count.</summary>
    public readonly record struct Written(int At, ulong Pointer, int Count);

    /// <summary>An item database file, to be edited.</summary>
    public static Gta6Pso Load(byte[] file)
    {
        var pso = Gta6Pso.Load(file);
        return pso.ChecksumValid == true ? pso : throw new InvalidDataException("The item database's checksum does not match.");
    }

    /// <summary>The map at <paramref name="at"/> of the root: its pointer, pairs, count and pair size.</summary>
    public static (ulong Pointer, byte[] Pairs, int Count, int Size) Map(Gta6Pso pso, int at)
    {
        var root = pso.Block(pso.RootIndex);
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(root[(at + 8)..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(root[(at + 16)..]);
        var target = pso.Resolve(pointer) ?? throw new InvalidDataException("An item database map is empty.");
        int size = (pso.Struct(pso.Blocks[target.Block - 1].TypeHash) ?? throw new InvalidDataException("An item database map has no pair type.")).Size;
        return (pointer, pso.Block(target.Block).Slice(target.Offset, count * size).ToArray(), count, size);
    }

    /// <summary>The keys of the map at <paramref name="at"/> of the root.</summary>
    public static HashSet<uint> Keys(Gta6Pso pso, int at)
    {
        var (_, pairs, count, size) = Map(pso, at);
        return [.. Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)))];
    }

    /// <summary>Where the member <paramref name="name"/> of the root is.</summary>
    public static int MemberAt(Gta6Pso pso, uint name) => MemberAt(pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!, name);

    /// <summary>Where the member <paramref name="name"/> of <paramref name="type"/> is.</summary>
    public static int MemberAt(Gta6PsoStruct type, uint name) => (type.Members.FirstOrDefault(member => member.NameHash == name)
        ?? throw new InvalidDataException($"The item database's 0x{type.Hash:X8} has no 0x{name:X8}.")).Offset;

    /// <summary>The structure of the values of the map at <paramref name="at"/> of the root.</summary>
    public static Gta6PsoStruct ValueType(Gta6Pso pso, int at)
    {
        var target = pso.Resolve(Map(pso, at).Pointer)!.Value;
        return pso.Struct(pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!.Members.First(m => m.Offset == ValueAt).Extra)
            ?? throw new InvalidDataException("An item database map's values have no type.");
    }

    /// <summary>
    /// The map at <paramref name="at"/> of the root with a copy of each item's donor pair, in key order, at its block's end.
    /// The value's own key fields (32-bit names holding the donor's key) take the new key.
    /// </summary>
    /// <param name="key">The donor pair's key and the copy's.</param>
    /// <param name="edit">Changes the copied pair further.</param>
    public static Written Insert<T>(Gta6Pso pso, Gta6PsoGrowth growth, int at, IReadOnlyList<T> items, Func<T, (uint Donor, uint Own)> key, Action<T, byte[]>? edit = null)
    {
        var (pointer, pairs, count, size) = Map(pso, at);
        var keyFields = ValueType(pso, at).Members.Where(m => m.Type is Gta6PsoType.NamespacedHash or Gta6PsoType.StringHash).ToList();
        var rows = new List<(uint Key, byte[] Pair)>(count + items.Count);
        for (int i = 0; i < count; i++)
            rows.Add((BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)), pairs.AsSpan(i * size, size).ToArray()));
        var keys = rows.Select(row => row.Key).ToHashSet();
        foreach (var item in items)
        {
            var (donorKey, ownKey) = key(item);
            if (!keys.Add(ownKey))
                throw new InvalidOperationException($"The item database already has an item 0x{ownKey:X8}.");
            var donor = rows.FirstOrDefault(row => row.Key == donorKey).Pair
                ?? throw new InvalidDataException($"The item database has no item 0x{donorKey:X8} to copy.");
            var pair = (byte[])donor.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(pair, ownKey);
            foreach (var field in keyFields.Where(field => BinaryPrimitives.ReadUInt32LittleEndian(pair.AsSpan(ValueAt + field.Offset)) == donorKey))
                BinaryPrimitives.WriteUInt32LittleEndian(pair.AsSpan(ValueAt + field.Offset), ownKey);
            edit?.Invoke(item, pair);
            rows.Add((ownKey, pair));
        }
        var sorted = rows.OrderBy(row => row.Key).SelectMany(row => row.Pair).ToArray();
        return new Written(at, growth.Append(pso.Resolve(pointer)!.Value.Block, sorted, 16, pointer), rows.Count);
    }

    /// <summary><paramref name="file"/> with what was added to it, its root naming the maps written anew.</summary>
    public static byte[] Apply(byte[] file, Gta6PsoGrowth growth, IEnumerable<Written> maps)
    {
        var data = growth.Apply(file);
        var grown = Gta6Pso.Load(data);
        int root = grown.Blocks[grown.RootIndex - 1].Offset;
        foreach (var (at, pointer, count) in maps)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(root + at + 8), pointer);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(root + at + 16), checked((ushort)count));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(root + at + 18), checked((ushort)count));
        }
        Gta6Pso.UpdateChecksum(data);
        if (Gta6Pso.Load(data).ChecksumValid != true)
            throw new InvalidDataException("The edited item database's checksum does not verify.");
        return data;
    }

    /// <summary>The file <paramref name="path"/> of the story pack at <paramref name="storyPath"/> itself.</summary>
    public static byte[] Extract(string storyPath, Rpf9Keys keys, string path)
    {
        using var story = Rpf9Archive.Open(storyPath, keys, Rpf9Names.Shared());
        return story.Extract(story.Find(path)
            ?? throw new InvalidDataException($"The story pack has no {path}."));
    }

    /// <summary>The file <paramref name="path"/> of <paramref name="nestedPath"/> in the story pack at <paramref name="storyPath"/> (a copy under mods, or the game's).</summary>
    public static byte[] Extract(string storyPath, Rpf9Keys keys, string nestedPath, string path)
    {
        using var story = Rpf9Archive.Open(storyPath, keys, Rpf9Names.Shared());
        var nested = story.Find(nestedPath)
            ?? throw new InvalidDataException($"The story pack has no {nestedPath}.");
        using var archive = story.OpenNested(nested);
        var entry = archive.Find(path)
            ?? throw new InvalidDataException($"{nestedPath} has no {path}.");
        return archive.Extract(entry);
    }
}
