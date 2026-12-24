using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// What the story mode's items cost (<c>catalog_price_sp.rpf/catalog_price_sp.psin</c> of the story pack's
/// <c>data/itemdatabase</c>, 13 MB, stored as <see cref="Gta6ItemCatalog"/>'s file is). Four of the root's maps
/// (<see cref="Gta6ItemMaps"/>) can hold a vehicle under the key of its catalog item:
/// <list type="bullet">
/// <item><see cref="Offers"/>: what is bought with it, a list of one element that names the item again, with the parts it takes;</item>
/// <item><see cref="Costs"/>: its costs, each under its kind: contender's $165,000 to buy (0xC96FEC6B) and $29,150 to
/// register (<see cref="Registration"/>), which the shop asks for by that name (its script's func_0077CBE8);</item>
/// <item>0x6778ED8B, the costs of the workshops, and 0xE9FD34CE, the modifiers of them.</item>
/// </list>
/// A vehicle without an entry is offered for free and never becomes the player's (sierra25, in game 2026-12-23).
/// </summary>
internal static class Gta6ItemPrices
{
    public const string NestedPath = "data/itemdatabase/catalog_price_sp.rpf";
    public const string FilePath = "catalog_price_sp.psin";
    /// <summary>The kind of the cost of registering a vehicle.</summary>
    public const uint Registration = 0xF84593A4;
    const uint Offers = 0x77378909, Costs = 0x11F28028;
    static readonly uint[] Maps = [Offers, Costs, 0x6778ED8B, 0xE9FD34CE];
    const uint OfferedList = 0xC53812FF, CostList = 0x68DB4C30, KeyMember = 0xE9806307;

    /// <summary><paramref name="prices"/> with each of <paramref name="items"/> at its donor's prices, in every map that has the donor.</summary>
    public static byte[] AddItems(byte[] prices, IReadOnlyList<Gta6CatalogItem> items)
    {
        var pso = Gta6ItemMaps.Load(prices);
        var growth = new Gta6PsoGrowth(pso);
        var maps = new List<Gta6ItemMaps.Written>();
        foreach (uint name in Maps)
        {
            int at = Gta6ItemMaps.MemberAt(pso, name);
            var known = Gta6ItemMaps.Keys(pso, at);
            var priced = items.Where(item => known.Contains(item.Donor)).ToList();
            if (priced.Count > 0)
                maps.Add(Gta6ItemMaps.Insert(pso, growth, at, priced, item => (item.Donor, item.Key), name == Offers ? (item, pair) => OwnOffer(pso, growth, at, item, pair) : null));
        }
        return Gta6ItemMaps.Apply(prices, growth, maps);
    }

    /// <summary>The items that cost something to register.</summary>
    public static HashSet<uint> Registrable(byte[] prices)
    {
        var pso = Gta6ItemMaps.Load(prices);
        int at = Gta6ItemMaps.MemberAt(pso, Costs), list = Gta6ItemMaps.ValueAt + Gta6ItemMaps.MemberAt(Gta6ItemMaps.ValueType(pso, at), CostList);
        var (_, pairs, count, size) = Gta6ItemMaps.Map(pso, at);
        var items = new HashSet<uint>();
        for (int i = 0; i < count; i++)
        {
            var pair = pairs.AsSpan(i * size, size);
            if (Elements(pso, pair[list..]) is { } costs && costs.Offsets.Any(cost => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(costs.Block)[(cost + costs.KeyAt)..]) == Registration))
                items.Add(BinaryPrimitives.ReadUInt32LittleEndian(pair));
        }
        return items;
    }

    // The offer's list of its own: a copy of the donor's, whose element of the donor's name gives the item's.
    static void OwnOffer(Gta6Pso pso, Gta6PsoGrowth growth, int at, Gta6CatalogItem item, byte[] pair)
    {
        var list = pair.AsSpan(Gta6ItemMaps.ValueAt + Gta6ItemMaps.MemberAt(Gta6ItemMaps.ValueType(pso, at), OfferedList));
        if (Elements(pso, list) is not { } offered)
            return;
        var copy = pso.Block(offered.Block).Slice(offered.Offsets[0], offered.Offsets.Count * offered.Size).ToArray();
        for (int i = 0; i < offered.Offsets.Count; i++)
        {
            var key = copy.AsSpan(i * offered.Size + offered.KeyAt);
            if (BinaryPrimitives.ReadUInt32LittleEndian(key) == item.Donor)
                BinaryPrimitives.WriteUInt32LittleEndian(key, item.Key);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(list, growth.AppendLike(BinaryPrimitives.ReadUInt64LittleEndian(list), copy));
        BinaryPrimitives.WriteUInt16LittleEndian(list[10..], (ushort)offered.Offsets.Count);
    }

    // The elements of a list {pointer; u16 count; u16 capacity} of structures with a key; null for an empty one.
    static (int Block, List<int> Offsets, int Size, int KeyAt)? Elements(Gta6Pso pso, ReadOnlySpan<byte> list)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(list[8..]);
        if (count == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list)) is not { } first)
            return null;
        var type = pso.Struct(pso.Blocks[first.Block - 1].TypeHash) ?? throw new InvalidDataException("A list of the item prices has no type.");
        return (first.Block, [.. Enumerable.Range(0, count).Select(i => first.Offset + i * type.Size)], type.Size, Gta6ItemMaps.MemberAt(type, KeyMember));
    }
}
