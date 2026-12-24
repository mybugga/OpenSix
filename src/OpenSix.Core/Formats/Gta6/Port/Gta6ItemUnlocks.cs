using System.Buffers.Binary;
using System.Runtime.InteropServices;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Which of the story mode's items are unlocked, in two files of the story pack's <c>data/itemdatabase</c>:
/// <list type="bullet">
/// <item><see cref="ListPath"/> (1.3 MB, a file of the pack itself): one list of keys in ascending order, among them every
/// item of the catalog. The game takes an item that isn't in it as locked and hidden (UNLOCK_IS_UNLOCKED, UNLOCK_IS_VISIBLE);
/// one that is starts locked and hidden as well.</item>
/// <item><see cref="AwardsPath"/> (3.7 MB, stored as <see cref="Gta6ItemCatalog"/>'s file is): the awards, each with a row
/// for every item it unlocks: its key and a list of flags. At every load the game gives the award of the first rank again,
/// which has the cars a player starts with, and then takes the states the save holds.</item>
/// </list>
/// A save holds the state of an item under its key, unless an award gave it. So an item in the list and in no award would
/// be saved as locked, and that would win over an award it gets later: an addon gets both or neither.
/// </summary>
internal static class Gta6ItemUnlocks
{
    public const string ListPath = "data/itemdatabase/catalog_unlocks_sp.psin";
    public const string AwardsNestedPath = "data/itemdatabase/catalog_awards_sp.rpf";
    public const string AwardsPath = "catalog_awards_sp.psin";

    // The name of a list of keys, and of the structure that holds the unlocks'.
    const uint KeyList = 0xD7010B19;
    const uint AwardsRoot = 0x94F14FC3, Contents = 0xF64F10F4;

    /// <summary>
    /// Both files with each of <paramref name="items"/> whose donor an award unlocks, in the awards its donor is in, and the
    /// items that are left out because no award has their donor.
    /// </summary>
    public static (byte[] List, byte[] Awards, IReadOnlyList<Gta6CatalogItem> Left) AddItems(byte[] list, byte[] awards, IReadOnlyList<Gta6CatalogItem> items)
    {
        var awarded = AwardedKeys(awards);
        var listed = Keys(list).ToHashSet();
        var unlocked = items.Where(item => awarded.Contains(item.Donor) && listed.Contains(item.Donor)).ToList();
        var left = items.Except(unlocked).ToList();
        if (unlocked.Count == 0)
            return (list, awards, left);
        foreach (var item in unlocked)
            if (!listed.Add(item.Key) || awarded.Contains(item.Key))
                throw new InvalidOperationException($"The unlocks already have an item 0x{item.Key:X8}.");
        return (AddToList(list, unlocked), AddToAwards(awards, unlocked), left);
    }

    /// <summary>The keys in the list of unlocks, in the file's order.</summary>
    public static uint[] Keys(byte[] list)
    {
        var pso = Gta6ItemMaps.Load(list);
        return MemoryMarshal.Cast<byte, uint>(pso.Block(ListOf(pso).Block)).ToArray();
    }

    /// <summary>The keys of the items in any award.</summary>
    public static HashSet<uint> AwardedKeys(byte[] awards)
    {
        var pso = Gta6ItemMaps.Load(awards);
        return [.. RowsOf(pso).Rows.SelectMany(award => award).Select(row => row.Key)];
    }

    static byte[] AddToList(byte[] list, List<Gta6CatalogItem> items)
    {
        var pso = Gta6ItemMaps.Load(list);
        var (at, block) = ListOf(pso);
        uint[] keys = [.. Keys(list).Concat(items.Select(item => item.Key)).Order()];
        byte[] data = Gta6Pso.SpliceBlock(list, block, 0, pso.Block(block).Length, MemoryMarshal.AsBytes<uint>(keys));
        WriteCount(data, Gta6Pso.Load(data).Blocks[pso.RootIndex - 1].Offset + at, keys.Length);
        Gta6Pso.UpdateChecksum(data);
        return data;
    }

    // Each award's rows with a copy of the donors' under the items' keys, in key order. The awards' rows fill one block, an
    // award's behind another's, so the block is written anew. A row has a list of flags of its own, as all of the game's.
    static byte[] AddToAwards(byte[] awards, List<Gta6CatalogItem> items)
    {
        var pso = Gta6ItemMaps.Load(awards);
        var growth = new Gta6PsoGrowth(pso);
        var (places, block, rows) = RowsOf(pso);
        var type = pso.Struct(pso.Blocks[block - 1].TypeHash)!;
        int keyAt = Gta6ItemMaps.MemberAt(type, GtaHash.Joaat("key")), flagsAt = Gta6ItemMaps.MemberAt(type, GtaHash.Joaat("flags"));
        var made = new List<byte>(pso.Block(block).Length);
        var starts = new List<int>();
        foreach (var award in rows)
        {
            var donors = award.ToDictionary(row => row.Key, row => row.Data);
            var own = items.Where(item => donors.ContainsKey(item.Donor)).Select(item => (item.Key, Copy(donors[item.Donor], item.Key))).ToList();
            starts.Add(made.Count);
            made.AddRange(award.Concat(own).OrderBy(row => row.Item1).SelectMany(row => row.Item2));
        }
        byte[] data = Gta6Pso.SpliceBlock(growth.Apply(awards), block, 0, pso.Block(block).Length, CollectionsMarshal.AsSpan(made));
        var grown = Gta6Pso.Load(data);
        for (int i = 0; i < places.Count; i++)
        {
            int place = grown.Blocks[places[i].Block - 1].Offset + places[i].Offset, end = i + 1 < starts.Count ? starts[i + 1] : made.Count;
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(place), (ulong)block | ((ulong)starts[i] << 20));
            WriteCount(data, place, (end - starts[i]) / type.Size);
        }
        Gta6Pso.UpdateChecksum(data);
        return data;

        byte[] Copy(byte[] donor, uint key)
        {
            var row = (byte[])donor.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(keyAt), key);
            ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(row.AsSpan(flagsAt));
            if (pso.Resolve(flags) is { } target)
            {
                int length = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(flagsAt + 8)) * pso.Struct(pso.Blocks[target.Block - 1].TypeHash)!.Size;
                BinaryPrimitives.WriteUInt64LittleEndian(row.AsSpan(flagsAt), growth.AppendLike(flags, pso.Block(target.Block).Slice(target.Offset, length)));
            }
            return row;
        }
    }

    // The list of unlocks {pointer; u16 count; u16 capacity}: its place in the root, and the block it fills.
    static (int At, int Block) ListOf(Gta6Pso pso)
    {
        int at = Nested(pso, pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!, KeyList, KeyList);
        var list = pso.Block(pso.RootIndex)[at..];
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list)) is not (int block, 0)
            || pso.Block(block).Length != BinaryPrimitives.ReadUInt16LittleEndian(list[8..]) * sizeof(uint))
            throw new InvalidDataException("The list of unlocks does not fill a block of its own.");
        return (at, block);
    }

    // The awards that unlock items, in the order of their rows: where each one's list {pointer; u16 count; u16 capacity}
    // is, the block the rows fill, and the rows.
    static (List<(int Block, int Offset)> Places, int Block, List<List<(uint Key, byte[] Data)>> Rows) RowsOf(Gta6Pso pso)
    {
        int map = Nested(pso, pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!, AwardsRoot, GtaHash.Joaat("awards"));
        int listAt = Gta6ItemMaps.ValueAt + Nested(pso, Gta6ItemMaps.ValueType(pso, map), Contents, KeyList);
        var (pointer, pairs, count, size) = Gta6ItemMaps.Map(pso, map);
        var start = pso.Resolve(pointer)!.Value;
        var lists = new List<(int Block, int Offset, int Count, int Place)>();
        for (int i = 0; i < count; i++)
        {
            var list = pairs.AsSpan(i * size + listAt);
            if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list)) is { } target)
                lists.Add((target.Block, target.Offset, BinaryPrimitives.ReadUInt16LittleEndian(list[8..]), start.Offset + i * size + listAt));
        }
        lists.Sort((a, b) => (a.Block, a.Offset).CompareTo((b.Block, b.Offset)));
        int block = lists[0].Block;
        var type = pso.Struct(pso.Blocks[block - 1].TypeHash) ?? throw new InvalidDataException("The awards' items have no type.");
        int keyAt = Gta6ItemMaps.MemberAt(type, GtaHash.Joaat("key")), end = 0;
        var rows = new List<List<(uint Key, byte[] Data)>>();
        foreach (var list in lists)
        {
            if (list.Block != block || list.Offset != end)
                throw new InvalidDataException("The awards' items do not lie one after another.");
            rows.Add([.. pso.Block(block).Slice(end, list.Count * type.Size).ToArray().Chunk(type.Size)
                .Select(row => (BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(keyAt)), row))]);
            end += list.Count * type.Size;
        }
        if (end != pso.Block(block).Length)
            throw new InvalidDataException("The awards' items do not fill their block.");
        return ([.. lists.Select(list => (start.Block, list.Place))], block, rows);
    }

    // Where the member inner of the structure that is the member outer of type is.
    static int Nested(Gta6Pso pso, Gta6PsoStruct type, uint outer, uint inner)
    {
        int at = Gta6ItemMaps.MemberAt(type, outer);
        return at + Gta6ItemMaps.MemberAt(pso.Struct(type.Members.First(member => member.NameHash == outer).Extra)!, inner);
    }

    static void WriteCount(byte[] data, int list, int count)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(list + 8), checked((ushort)count));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(list + 10), checked((ushort)count));
    }
}
