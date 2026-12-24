using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The decision trees that pick a ped's animations and their tuning (<c>packs/base/data/modularsystem/decisiontree_pots.psin</c>
/// and <c>decisiontree_animationpots.psin</c>). A node (64 bytes: a fallback pointer +0x10, a binary map of children +0x18)
/// can branch on the weapon in hand: its children are keyed by weapon names, and its fallback (<see cref="FallbackType"/>,
/// a binary map of 32-bit names at +8) names, for a weapon with no child of its own, the weapon whose child it takes (the
/// service pistol the polymer pistol's, the shotguns the carbine's...). A weapon in neither is held but never raised,
/// aimed or fired (tested in game 2026-12-21: the addon weapons, in none of them, did just that). An addon weapon goes into
/// every fallback whose node knows its donor: to the donor itself when the donor has a child, else mapped as the donor is.
/// The child comes first, as many a weapon with one is in the fallback too (the country sniper is mapped to the service
/// sniper, which has both): the auto shotgun is also mapped to the pump action, and an addon mapped as it is was loaded
/// shell by shell where its donor changes the magazine (in game 2026-12-22).
/// The maps' pairs lie together in one block; the new pairs go into it in place, in key order, and every pointer into it
/// moves with them, so the files grow by 8 bytes a pair and keep their 64 KB chunk count (the smaller has 1.3 KB to spare).
/// </summary>
public static class Gta6WeaponDecisionTrees
{
    /// <summary>An addon weapon and its donor, as hashes.</summary>
    /// <param name="ChildFirst">Whether it goes to a donor with a child even where the donor is in the fallback too; false for
    /// one installed before that was known, which stays where it was tested.</param>
    public readonly record struct Addon(uint Weapon, uint Donor, bool ChildFirst = true);

    public static readonly string[] Paths =
    [
        "packs/base/data/modularsystem/decisiontree_pots",
        "packs/base/data/modularsystem/decisiontree_animationpots",
    ];
    const uint FallbackType = 0x89190189, FallbackMember = 0x1E9DE12F, ChildrenMember = 0x92CA07C1;
    const int FallbackMapAt = 8, MapPairsAt = 8, MapCountAt = 16, MapCapacityAt = 18, PairSize = 8, ChildPairSize = 16;

    /// <summary>The file at <paramref name="path"/> of <paramref name="packsPath"/>, as the archive holds it.</summary>
    public static byte[] Extract(string packsPath, Rpf9Keys keys, string path)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        var entry = packs.Entries.FirstOrDefault(e => !e.IsArchive && !e.IsResource && e.NameHash == Rpf9Names.Hash(path))
            ?? throw new InvalidDataException($"packs.rpf has no {path}.");
        return packs.Extract(entry);
    }

    /// <summary>
    /// <paramref name="file"/> with each of <paramref name="weapons"/> in every
    /// fallback whose node knows the donor; the number of pairs added with it.
    /// </summary>
    public static (byte[] Data, int Added) AddWeapons(byte[] file, IReadOnlyList<Addon> weapons)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The decision tree's checksum does not match.");

        // Each fallback's map (by where it is) and the pairs it gets.
        var maps = new Dictionary<(int Block, int At), Fallback>();
        foreach (var (block, at, node) in Nodes(pso))
        {
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(node[node.FallbackAt..])) is not { } fallback
                || pso.Blocks[fallback.Block - 1].TypeHash != FallbackType)
                continue;
            var children = Keys(pso, node.Bytes, node.ChildrenAt, ChildPairSize);
            if (!maps.TryGetValue(fallback, out var map))
                maps[fallback] = map = new Fallback(fallback.Block, fallback.Offset + FallbackMapAt, Pairs(pso, fallback.Block, fallback.Offset + FallbackMapAt));
            foreach (var (weapon, donor, childFirst) in weapons)
            {
                if (map.Pairs.ContainsKey(weapon) || children.Contains(weapon))
                    continue;
                bool hasChild = children.Contains(donor);
                if (map.Pairs.TryGetValue(donor, out uint mapped) && !(hasChild && childFirst))
                    map.Added[weapon] = mapped;
                else if (hasChild)
                    map.Added[weapon] = donor;
            }
        }
        var grown = maps.Values.Where(m => m.Added.Count > 0).ToList();
        int added = grown.Sum(m => m.Added.Count);
        if (added == 0)
            return (file, 0);

        // The pairs block: where the maps keep their pairs (an empty map's go at its end).
        var blocks = maps.Values.Where(m => m.Count > 0).Select(m => m.PairsBlock).Distinct().ToList();
        if (blocks.Count != 1)
            throw new InvalidDataException("The decision tree keeps its maps' pairs in more than one block.");
        int pairsBlock = blocks[0];
        ulong owned = maps.Values.First(m => m.Count > 0).Pointer & (1UL << 63);
        var old = pso.Block(pairsBlock).ToArray();

        // The new block: the old one with each map's pairs re-sorted in place, the empty maps' pairs at the end.
        var byStart = grown.Where(m => m.Count > 0).GroupBy(m => m.PairsAt).OrderBy(g => g.Key).ToList();
        var output = new List<byte>(old.Length + added * PairSize);
        var moves = new List<(int Old, int New)>();
        int copied = 0;
        foreach (var group in byStart)
        {
            var maps0 = group.ToList();
            if (maps0.Any(m => m.Count != maps0[0].Count) || maps0.Any(m => !m.Added.OrderBy(p => p.Key).SequenceEqual(maps0[0].Added.OrderBy(p => p.Key))))
                throw new InvalidDataException("Two maps of the decision tree share pairs but would grow differently.");
            var map = maps0[0];
            output.AddRange(old.AsSpan(copied, map.PairsAt - copied).ToArray());
            moves.Add((map.PairsAt, output.Count));
            foreach (var (key, value) in map.Pairs.Concat(map.Added).OrderBy(p => p.Key))
                output.AddRange(Pair(key, value));
            copied = map.PairsAt + map.Count * PairSize;
            moves.Add((copied, output.Count));
        }
        output.AddRange(old.AsSpan(copied).ToArray());
        var empties = new Dictionary<Fallback, int>();
        foreach (var map in grown.Where(m => m.Count == 0))
        {
            empties[map] = output.Count;
            foreach (var (key, value) in map.Added.OrderBy(p => p.Key))
                output.AddRange(Pair(key, value));
        }

        // Pointers into the block move as the data they point at did: a map's start to its new start, the rest by the
        // pairs added before them.
        int Moved(int offset)
        {
            int result = offset;
            foreach (var (from, to) in moves)
                if (from <= offset)
                    result = to + (offset - from);
            return result;
        }
        var places = Gta6PsoFields.PointerPlaces(pso);
        var info = pso.Blocks[pairsBlock - 1];
        int oldPadded = (info.Length + 15) & ~15;
        var data = Gta6Pso.SpliceBlock(file, pairsBlock, 0, info.Length, output.ToArray());
        int delta = data.Length - file.Length;
        int Place(int place) => place >= info.Offset + oldPadded ? place + delta : place;
        foreach (int place in places)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(Place(place)));
            if ((int)(pointer & 0xFFFFF) != pairsBlock)
                continue;
            int offset = (int)((pointer & ~(1UL << 63)) >> 20);
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(Place(place)), (pointer & 0x80000000000FFFFFUL) | ((ulong)Moved(offset) << 20));
        }
        var grownPso = Gta6Pso.Load(data);
        foreach (var map in grown)
        {
            int at = grownPso.Blocks[map.Block - 1].Offset + map.At;
            if (empties.TryGetValue(map, out int start))
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(at + MapPairsAt), (uint)pairsBlock | ((ulong)start << 20) | owned);
            int count = map.Count + map.Added.Count;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + MapCountAt), checked((ushort)count));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + MapCapacityAt), checked((ushort)count));
        }
        Gta6Pso.UpdateChecksum(data);
        if (Gta6Pso.Load(data).ChecksumValid != true)
            throw new InvalidDataException("The edited decision tree's checksum does not verify.");
        return (data, added);
    }

    /// <summary>Every fallback's map of <paramref name="file"/>, in the order its blocks hold them.</summary>
    internal static List<Dictionary<uint, uint>> FallbackMaps(byte[] file)
    {
        var pso = Gta6Pso.Load(file);
        var maps = new List<Dictionary<uint, uint>>();
        int size = pso.Struct(FallbackType)!.Size;
        for (int block = 1; block <= pso.Blocks.Count; block++)
            if (pso.Blocks[block - 1].TypeHash == FallbackType)
                for (int at = 0; at + size <= pso.Blocks[block - 1].Length; at += size)
                    maps.Add(Pairs(pso, block, at + FallbackMapAt).Pairs);
        return maps;
    }

    sealed class Fallback(int block, int at, (ulong Pointer, int Block, int At, int Count, Dictionary<uint, uint> Pairs) map)
    {
        public ulong Pointer { get; } = map.Pointer;
        public int Block { get; } = block;
        public int At { get; } = at;
        public int PairsBlock { get; } = map.Block;
        public int PairsAt { get; } = map.At;
        public int Count { get; } = map.Count;
        public Dictionary<uint, uint> Pairs { get; } = map.Pairs;
        public Dictionary<uint, uint> Added { get; } = [];
    }

    // Every node of every type with a fallback pointer and a map of children.
    static IEnumerable<(int Block, int At, NodeInfo Node)> Nodes(Gta6Pso pso)
    {
        foreach (var type in pso.Structs.Values)
        {
            var fallback = type.Members.FirstOrDefault(m => m.NameHash == FallbackMember && m.Type == Gta6PsoType.Pointer);
            var children = type.Members.FirstOrDefault(m => m.NameHash == ChildrenMember && m.Type == Gta6PsoType.BinaryMap);
            if (fallback == null || children == null)
                continue;
            for (int block = 1; block <= pso.Blocks.Count; block++)
                if (pso.Blocks[block - 1].TypeHash == type.Hash)
                    for (int at = 0; at + type.Size <= pso.Blocks[block - 1].Length; at += type.Size)
                        yield return (block, at, new NodeInfo(pso.Block(block).Slice(at, type.Size).ToArray(), fallback.Offset, children.Offset));
        }
    }

    sealed class NodeInfo(byte[] bytes, int fallbackAt, int childrenAt)
    {
        public byte[] Bytes { get; } = bytes;
        public int FallbackAt { get; } = fallbackAt;
        public int ChildrenAt { get; } = childrenAt;
        public ReadOnlySpan<byte> this[Range range] => Bytes.AsSpan()[range];
    }

    // The keys of the binary map at `at` in `bytes` whose pairs are `pairSize` bytes long.
    static HashSet<uint> Keys(Gta6Pso pso, byte[] bytes, int at, int pairSize)
    {
        var keys = new HashSet<uint>();
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + MapCountAt));
        if (count > 0 && pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at + MapPairsAt))) is { } pairs)
            for (int i = 0; i < count; i++)
                keys.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(pairs.Block)[(pairs.Offset + i * pairSize)..]));
        return keys;
    }

    // The pairs of the binary map of 32-bit names at `at` in block `block`.
    static (ulong Pointer, int Block, int At, int Count, Dictionary<uint, uint> Pairs) Pairs(Gta6Pso pso, int block, int at)
    {
        var map = pso.Block(block)[at..];
        int count = BinaryPrimitives.ReadUInt16LittleEndian(map[MapCountAt..]);
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(map[MapPairsAt..]);
        var pairs = new Dictionary<uint, uint>();
        if (count == 0 || pso.Resolve(pointer) is not { } data)
            return (pointer, 0, 0, 0, pairs);
        for (int i = 0; i < count; i++)
        {
            var pair = pso.Block(data.Block)[(data.Offset + i * PairSize)..];
            pairs[BinaryPrimitives.ReadUInt32LittleEndian(pair)] = BinaryPrimitives.ReadUInt32LittleEndian(pair[4..]);
        }
        return (pointer, data.Block, data.Offset, count, pairs);
    }

    static byte[] Pair(uint key, uint value)
    {
        var pair = new byte[PairSize];
        BinaryPrimitives.WriteUInt32LittleEndian(pair, key);
        BinaryPrimitives.WriteUInt32LittleEndian(pair.AsSpan(4), value);
        return pair;
    }
}
