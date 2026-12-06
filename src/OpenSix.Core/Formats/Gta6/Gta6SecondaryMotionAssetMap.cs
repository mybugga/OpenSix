namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI secondary motion asset map (<c>.zsmam</c>, RPF9 resource type 110, <c>packs/base/secondary_motion/
/// &lt;characters|environments|vehicles&gt;_secondary_motion_asset_map.rpf</c>): for each model, the secondary motion
/// resources (<c>.zsm</c>) that animate it. Models and <c>.zsm</c> files are named by their archive name hash
/// (<see cref="Archives.Rpf9.Rpf9Names.Hash"/> of the name without its extension): the character map's keys are the ped
/// component dictionaries of <c>packs/base/models/metapeds_*.rpf</c> (<c>hairbob_fr1_028_curly_l06_non_sr_p_full.zdd</c>),
/// the environment map's mostly the props, named like their <c>.zsm</c>.
/// </summary>
public sealed class Gta6SecondaryMotionAssetMap
{
    public const uint ResourceKind = 110;

    public IReadOnlyList<Gta6SecondaryMotionAsset> Assets { get; }

    readonly Gta6Resource resource;

    // Root: +00 u64 0, +08 page map, +10 swiss table {u32 groups; u32 count; Group*}; slot (0x20): {u64 model hash; A*; B*;
    // Value*}, A and B set for a few character models (see Write). Value: {u32 counts; u64 hashes[] (from +4, unaligned)},
    // the low 3 bits of counts the number of the first list's hashes, the rest (counts >> 3) the second list's, which
    // follows it.
    Gta6SecondaryMotionAssetMap(Gta6Resource resource)
    {
        this.resource = resource;
        var assets = new List<Gta6SecondaryMotionAsset>();
        foreach (long slot in resource.SwissSlots(0x10, 0x20))
        {
            long value = resource.PointerAt(slot + 0x18);
            uint counts = value < 0 ? 0 : resource.U32(value);
            int first = (int)(counts & 7), second = (int)(counts >> 3);
            var hashes = new ulong[first + second];
            for (int i = 0; i < hashes.Length; i++)
                hashes[i] = resource.U64(value + 4 + i * 8L);
            assets.Add(new Gta6SecondaryMotionAsset(resource.U64(slot), hashes[..first], hashes[first..],
                resource.PointerAt(slot + 8), resource.PointerAt(slot + 0x10)));
        }
        Assets = assets;
    }

    public static Gta6SecondaryMotionAssetMap Load(byte[] data, ulong resourceFlags) => new(new Gta6Resource(data, resourceFlags));

    /// <summary>The archive name hashes of every setup that moves a model (both lists), by its name hash; empty when none do.</summary>
    public IReadOnlyList<ulong> SetupsOf(ulong model)
    {
        setupsByModel ??= Assets.GroupBy(asset => asset.Model).ToDictionary(group => group.Key,
            group => (IReadOnlyList<ulong>)[.. group.First().Cloth, .. group.First().Setups]);
        return setupsByModel.TryGetValue(model, out var list) ? list : [];
    }

    Dictionary<ulong, IReadOnlyList<ulong>>? setupsByModel;

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("SecondaryMotionAssetMap");
        xml.Open("Assets");
        foreach (var asset in Assets.OrderBy(asset => xml.Names.Path(asset.Model) ?? $"~{asset.Model:X16}", StringComparer.OrdinalIgnoreCase))
        {
            xml.Open("Item");
            xml.PathHash("Model", asset.Model);
            WriteList(xml, "Cloth", asset.Cloth);
            WriteList(xml, "Setups", asset.Setups);
            if (asset.ExtraA >= 0)
                xml.Part("Unknown_08", () => WriteExtraA(xml, asset.ExtraA));
            if (asset.ExtraB >= 0)
                xml.Part("Unknown_10", () => WriteExtraB(xml, asset.ExtraB));
            xml.Close();
        }
        xml.Close();
        xml.Close();
    }

    // A (0x20): {u32 count; u32 capacity; Item*; 16 bytes of 0}, Item (0x10): {u32 kind (2); u32 0; u64 name hash}, naming
    // creature kits and fragments (crr_snake_corn_m_00).
    void WriteExtraA(Gta6ResourceXml xml, long offset)
    {
        uint count = resource.U32(offset);
        if (count > resource.U32(offset + 4) || resource.U64(offset + 0x10) != 0 || resource.U64(offset + 0x18) != 0)
            throw new InvalidDataException("A GTA VI secondary motion asset list is malformed.");
        long items = count == 0 ? -1 : resource.PointerAt(offset + 8);
        xml.Open("Unknown_08");
        for (int i = 0; i < count; i++)
            xml.Text("Item", xml.Names.Path(resource.U64(items + i * 16L + 8)) ?? $"0x{resource.U64(items + i * 16L + 8):X16}",
                Gta6ResourceXml.Attr("kind", resource.U32(items + i * 16L)));
        xml.Close();
    }

    // B (0x20): {f32; u32; u32; u32 0; u32 count; u32 capacity; Object**}, objects of 0x30 not reversed.
    void WriteExtraB(Gta6ResourceXml xml, long offset)
    {
        uint count = resource.U32(offset + 0x10);
        if (count > resource.U32(offset + 0x14))
            throw new InvalidDataException("A GTA VI secondary motion asset list is malformed.");
        xml.Open("Unknown_10");
        xml.Value("Unknown_00", resource.F32(offset));
        xml.Integers("Unknown_04", [resource.U32(offset + 4), resource.U32(offset + 8), resource.U32(offset + 0xC)]);
        long items = count == 0 ? -1 : resource.PointerAt(offset + 0x18);
        for (int i = 0; i < count; i++)
        {
            long item = resource.PointerAt(items + i * 8L);
            xml.Raw("Item", resource.Slice(item, 0x30), item);
        }
        xml.Close();
    }

    static void WriteList(Gta6ResourceXml xml, string name, IReadOnlyList<ulong> hashes)
    {
        if (hashes.Count == 0)
        {
            xml.Empty(name);
            return;
        }
        xml.Open(name);
        foreach (ulong hash in hashes)
            xml.PathHash("Item", hash);
        xml.Close();
    }
}

/// <summary>A model and the archive name hashes of its <c>.zsm</c> files, in two lists.</summary>
/// <param name="Cloth">The first list (up to 7): cloth setups (<c>.zsm</c> type 2), large and made for this model.</param>
/// <param name="Setups">The second list: the other setups (bone springs, hair, colliders: types 1, 3 and 5), some shared
/// between models (one collider set per necklace style, say).</param>
/// <param name="ExtraA">Offset of the slot's first extra list, or -1.</param>
/// <param name="ExtraB">Offset of the slot's second extra list, or -1.</param>
public sealed record Gta6SecondaryMotionAsset(ulong Model, IReadOnlyList<ulong> Cloth, IReadOnlyList<ulong> Setups, long ExtraA, long ExtraB);
