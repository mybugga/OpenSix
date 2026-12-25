using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// An item the catalog gets as a copy of its donor's, and what sets it apart. What is null stays the donor's.
/// </summary>
/// <param name="Donor">The key of the donor's item, which is copied: a weapon's or a part's spec, or what a vehicle's shop data names.</param>
/// <param name="Key">Its own key: also its short name's label, as the game's own items have.</param>
/// <param name="FullName">The label of its full name (a weapon's is, for instance, "Duke 1922 Pistol").</param>
/// <param name="Description">The label of its description.</param>
/// <param name="Model">The name of its model.</param>
/// <param name="Magazine">The magazine a weapon comes with in place of its donor's.</param>
/// <param name="Pictures">The names of its own pictures.</param>
public sealed record Gta6CatalogItem(uint Donor, uint Key, uint? FullName = null, uint? Description = null, string? Model = null,
    Gta6CatalogMagazine? Magazine = null, Gta6CatalogPictures? Pictures = null);

/// <summary>
/// The names of an item's three pictures: in colour (the weapon wheel's), in grey, and as it is shown in hand (at the top of
/// the screen). The game names the first after the item's spec.
/// </summary>
public sealed record Gta6CatalogPictures(string Colour, string Grey, string InHand);

/// <summary>A picture the catalog gives an item: its texture (MurmurHash3 of its name) and what it is for.</summary>
public sealed record Gta6CatalogPicture(ulong Texture, uint Kind);

/// <summary>A weapon's own magazine and the magazines its donor's spec takes, one of which the donor comes with.</summary>
public sealed record Gta6CatalogMagazine(IReadOnlyCollection<uint> Donors, uint Own);

/// <summary>
/// The story mode item catalog (<c>pack/story000/story000.rpf/data/itemdatabase/catalog_sp.rpf/catalog_sp.psin</c>,
/// 11 MB, stored as one raw deflate stream, encrypted, with no chunk list). The inventory only takes items it lists, so a
/// weapon the game knows but the catalog doesn't is given and silently dropped (tested in game 2026-12-21: giving an addon
/// weapon put nothing in the weapon wheel until its spec had a catalog item). Two of the root's maps (<see cref="Gta6ItemMaps"/>)
/// hold an item by its key (a weapon's is its spec), a third the parts it comes with:
/// <list type="bullet">
/// <item><see cref="ItemsAt"/>: the item itself (0x60-byte value 78A842AD: key +8, category, group ("weapon", "vehicle"), the model
/// by its name's 64-bit hash (<see cref="ModelHash"/>) and its joaat (<see cref="Model"/>): one name in both, in every item that has them).</item>
/// <item><see cref="TextsAt"/>: its texts and pictures (value BE8D71A3: key +0, a list of {kind, label list} at +8, the
/// weapon wheel's pictures at +0x18: {texture, texture dictionary (<c>weapons</c>, by its 64-bit name), joaat of the texture's name, kind}).
/// The kinds <see cref="ShortName"/> name the item by its own key (the game's
/// items are labelled by their key in the item text database), <see cref="LongName"/> and <see cref="DescriptionKind"/>
/// have labels of their own; the class, make, calibre and firing mode (the other kinds) stay the donor's.</item>
/// <item><see cref="BundlesAt"/>: the parts a weapon is given with (value 6B6CD5A2: key +0, a list of nodes 10B1D781 at
/// +8: item +0, slot +4, child nodes +0x20), under the key the item names at +0x14. A weapon that comes with a part its spec
/// doesn't take gets none: an addon with a magazine of its own, on its donor's bundle, had no magazine to reload and was
/// loaded one round at a time (in game 2026-12-22). So it gets a bundle of its own that names its magazine.</item>
/// </list>
/// A copy of the donor's pair goes into each map under the new key; the text pair gets a label list of its own whose name
/// and description point at the new labels.
/// </summary>
public static class Gta6ItemCatalog
{
    public const string Archive = @"pack\story000\story000.rpf";
    public const string NestedPath = "data/itemdatabase/catalog_sp.rpf";
    public const string FilePath = "catalog_sp.psin";
    const int BundlesAt = 0x18, ItemsAt = 0x40 + 0x10, TextsAt = 0x108;
    const int ItemBundleAt = 0x14, BundleNodesAt = 0x08, NodeChildrenAt = 0x20;
    const uint ModelHash = 0xA56A5DFC, Model = 0x6C42F444;
    const uint ShortName = 0x73186832, ShortName2 = 0x1E32A1BB, LongName = 0x00DCA6E6, DescriptionKind = 0x6BB4C3BC;
    const int TextListAt = 0x08, KindSize = 0x18, KindLabelsAt = 0x08;
    const int PictureListAt = 0x18, PictureSize = 0x18, PictureNameAt = 0x10, PictureKindAt = 0x14;
    /// <summary>The kinds of a weapon's picture in colour and in grey; any other (a gun's and a melee weapon's differ) is the one in hand.</summary>
    public const uint ColourPicture = 0xAB4B056D, GreyPicture = 0x88AA32FB;

    /// <summary>Whether the catalog has an item under <paramref name="key"/>.</summary>
    public static bool Has(byte[] catalog, uint key)
    {
        var (_, pairs, count, size) = Gta6ItemMaps.Map(Gta6Pso.Load(catalog), ItemsAt);
        return Enumerable.Range(0, count).Any(i => BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)) == key);
    }

    /// <summary>The keys of the items that can be copied: those with an item and texts.</summary>
    internal static HashSet<uint> Keys(byte[] catalog)
    {
        var pso = Gta6Pso.Load(catalog);
        return [.. Gta6ItemMaps.Keys(pso, ItemsAt).Intersect(Gta6ItemMaps.Keys(pso, TextsAt))];
    }

    /// <summary><paramref name="catalog"/> with each of <paramref name="items"/>, copied from its donor's.</summary>
    public static byte[] AddItems(byte[] catalog, IReadOnlyList<Gta6CatalogItem> items)
    {
        var pso = Gta6ItemMaps.Load(catalog);
        var growth = new Gta6PsoGrowth(pso);
        var itemType = Gta6ItemMaps.ValueType(pso, ItemsAt);
        var bundled = items.Where(item => item.Magazine != null).ToList();
        var donorBundles = Bundles(pso, bundled.Select(item => item.Donor).ToHashSet());
        var maps = new List<Gta6ItemMaps.Written>
        {
            Gta6ItemMaps.Insert(pso, growth, ItemsAt, items, item => (item.Donor, item.Key), (item, pair) =>
            {
                if (item.Magazine != null)
                    BinaryPrimitives.WriteUInt32LittleEndian(pair.AsSpan(Gta6ItemMaps.ValueAt + ItemBundleAt), BundleOf(item.Key));
                if (item.Model != null)
                    OwnModel(itemType, item.Model, pair);
            }),
            Gta6ItemMaps.Insert(pso, growth, TextsAt, items, item => (item.Donor, item.Key), (item, pair) =>
            {
                OwnTexts(pso, growth, item, pair);
                OwnPictures(pso, growth, item, pair);
            }),
        };
        if (bundled.Count > 0)
            maps.Add(Gta6ItemMaps.Insert(pso, growth, BundlesAt, bundled, item => (donorBundles[item.Donor], BundleOf(item.Key)),
                (item, pair) => OwnBundle(pso, growth, item, pair)));
        return Gta6ItemMaps.Apply(catalog, growth, maps);
    }

    /// <summary>The model of the item under <paramref name="key"/>: its name's 64-bit hash and its joaat.</summary>
    internal static (ulong Hash, uint Joaat) ModelOf(byte[] catalog, uint key)
    {
        var pso = Gta6Pso.Load(catalog);
        var type = Gta6ItemMaps.ValueType(pso, ItemsAt);
        var (_, pairs, count, size) = Gta6ItemMaps.Map(pso, ItemsAt);
        int at = Enumerable.Range(0, count).First(i => BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)) == key) * size;
        return (BinaryPrimitives.ReadUInt64LittleEndian(pairs.AsSpan(at + MemberAt(type, ModelHash))),
            BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(at + MemberAt(type, Model))));
    }

    static void OwnModel(Gta6PsoStruct type, string model, byte[] pair)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(pair.AsSpan(MemberAt(type, ModelHash)), Rpf9Names.Hash(model));
        BinaryPrimitives.WriteUInt32LittleEndian(pair.AsSpan(MemberAt(type, Model)), GtaHash.Joaat(model));
    }

    // Where a pair has the member `name` of its value.
    static int MemberAt(Gta6PsoStruct type, uint name) => Gta6ItemMaps.ValueAt + (type.Members.FirstOrDefault(member => member.NameHash == name)
        ?? throw new InvalidDataException($"The catalog's items have no 0x{name:X8}.")).Offset;

    /// <summary>The parts (item hashes) the catalog gives <paramref name="spec"/> with, its base set first; none without a bundle.</summary>
    internal static List<uint> PartsOf(byte[] catalog, uint spec) => PartsOf(catalog, new HashSet<uint> { spec })[spec];

    /// <summary>The same for several specs at once, by the spec; those the catalog doesn't have are left out.</summary>
    internal static Dictionary<uint, List<uint>> PartsOf(byte[] catalog, IReadOnlySet<uint> specs)
    {
        var pso = Gta6Pso.Load(catalog);
        var bundles = Bundles(pso, specs);
        var parts = bundles.Values.Distinct().ToDictionary(bundle => bundle, _ => new List<uint>());
        var (_, pairs, count, size) = Gta6ItemMaps.Map(pso, BundlesAt);
        for (int i = 0; i < count; i++)
            if (parts.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)), out var given))
                Nodes(pairs.AsSpan(i * size + 8 + BundleNodesAt), false, given);
        return bundles.ToDictionary(item => item.Key, item => parts[item.Value]);

        void Nodes(ReadOnlySpan<byte> list, bool pointers, List<uint> given)
        {
            int nodes = BinaryPrimitives.ReadInt32LittleEndian(list);
            if (nodes == 0 || pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list[8..])) is not { } at)
                return;
            for (int i = 0; i < nodes; i++)
            {
                var node = pointers ? pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(at.Block)[(at.Offset + i * 8)..]))!.Value
                    : (at.Block, Offset: at.Offset + i * pso.Struct(pso.Blocks[at.Block - 1].TypeHash)!.Size);
                given.Add(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(node.Block)[node.Offset..]));
                Nodes(pso.Block(node.Block)[(node.Offset + NodeChildrenAt)..], true, given);
            }
        }
    }

    static uint BundleOf(uint spec) => GtaHash.Joaat($"{spec:X8}_PARTS");

    // The keys of the bundles the items of `specs` come with.
    static Dictionary<uint, uint> Bundles(Gta6Pso pso, IReadOnlySet<uint> specs)
    {
        var (_, pairs, count, size) = Gta6ItemMaps.Map(pso, ItemsAt);
        return Enumerable.Range(0, count).Select(i => (Spec: BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size)),
                Bundle: BinaryPrimitives.ReadUInt32LittleEndian(pairs.AsSpan(i * size + 8 + ItemBundleAt))))
            .Where(item => specs.Contains(item.Spec)).ToDictionary(item => item.Spec, item => item.Bundle);
    }

    // The bundle pair's nodes as its own: a copy of the donor's that shares nothing with them, its magazine the weapon's own.
    static void OwnBundle(Gta6Pso pso, Gta6PsoGrowth growth, Gta6CatalogItem item, byte[] pair)
    {
        const int listAt = 8 + BundleNodesAt;
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pair.AsSpan(listAt + 8));
        int count = BinaryPrimitives.ReadInt32LittleEndian(pair.AsSpan(listAt)), replaced = 0;
        if (count > 0 && pso.Resolve(pointer) is { } list)
        {
            uint type = pso.Blocks[list.Block - 1].TypeHash;
            int size = pso.Struct(type)!.Size;
            var nodes = Enumerable.Range(0, count).SelectMany(i => growth.DeepCopy(list.Block, list.Offset + i * size, type)).ToArray();
            ulong own = growth.Append(list.Block, nodes, like: pointer);
            BinaryPrimitives.WriteUInt64LittleEndian(pair.AsSpan(listAt + 8), own);
            BinaryPrimitives.WriteInt32LittleEndian(pair.AsSpan(listAt + 4), count);
            for (int i = 0; i < count; i++)
                Replace(own, i * size);
        }
        if (replaced == 0)
            throw new InvalidDataException($"The parts the catalog gives 0x{item.Donor:X8} with have no magazine to replace.");

        void Replace(ulong at, int offset)
        {
            if (item.Magazine!.Donors.Contains(BinaryPrimitives.ReadUInt32LittleEndian(growth.Read(at, offset, 4))))
            {
                growth.Write(at, offset, BitConverter.GetBytes(item.Magazine.Own));
                replaced++;
            }
            var children = growth.Read(at, offset + NodeChildrenAt, 16);
            ulong pointers = BinaryPrimitives.ReadUInt64LittleEndian(children.AsSpan(8));
            for (int i = 0; i < BinaryPrimitives.ReadInt32LittleEndian(children); i++)
                Replace(BinaryPrimitives.ReadUInt64LittleEndian(growth.Read(pointers, i * 8, 8)), 0);
        }
    }

    // The text pair's label list as its own: a copy of the donor's, with the names and the description it has of its own on new labels.
    static void OwnTexts(Gta6Pso pso, Gta6PsoGrowth growth, Gta6CatalogItem item, byte[] pair)
    {
        int listAt = 8 + TextListAt;
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pair.AsSpan(listAt));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pair.AsSpan(listAt + 8));
        if (pso.Resolve(pointer) is not { } list)
            return;
        var kinds = pso.Block(list.Block).Slice(list.Offset, count * KindSize).ToArray();
        for (int i = 0; i < count; i++)
        {
            var kind = kinds.AsSpan(i * KindSize, KindSize);
            uint? label = BinaryPrimitives.ReadUInt32LittleEndian(kind) switch
            {
                ShortName or ShortName2 => item.Key,
                LongName => item.FullName,
                DescriptionKind => item.Description,
                _ => null,
            };
            if (label == null)
                continue;
            ulong labels = BinaryPrimitives.ReadUInt64LittleEndian(kind[KindLabelsAt..]);
            var at = pso.Resolve(labels) ?? throw new InvalidDataException("A catalog text kind has no labels.");
            var value = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(value, label.Value);
            BinaryPrimitives.WriteUInt64LittleEndian(kind[KindLabelsAt..], growth.Append(at.Block, value, 4, labels));
            BinaryPrimitives.WriteUInt16LittleEndian(kind[(KindLabelsAt + 8)..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(kind[(KindLabelsAt + 10)..], 1);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(pair.AsSpan(listAt), growth.Append(list.Block, kinds, 8, pointer));
    }

    // Gives the text pair a picture list of its own that names the item's pictures, each of its donor's kind.
    static void OwnPictures(Gta6Pso pso, Gta6PsoGrowth growth, Gta6CatalogItem item, byte[] pair)
    {
        if (item.Pictures is not { } own || PictureRows(pso, pair) is not { } rows)
            return;
        for (int at = 0; at < rows.Length; at += PictureSize)
        {
            string name = BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(at + PictureKindAt)) switch
            {
                ColourPicture => own.Colour,
                GreyPicture => own.Grey,
                _ => own.InHand,
            };
            BinaryPrimitives.WriteUInt64LittleEndian(rows.AsSpan(at), Rpf9Names.Hash(name));
            BinaryPrimitives.WriteUInt32LittleEndian(rows.AsSpan(at + PictureNameAt), GtaHash.Joaat(name));
        }
        int listAt = 8 + PictureListAt;
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pair.AsSpan(listAt));
        BinaryPrimitives.WriteUInt64LittleEndian(pair.AsSpan(listAt), growth.Append(pso.Resolve(pointer)!.Value.Block, rows, 8, pointer));
    }

    // The picture list of a pair of the text map; null when it has none.
    static byte[]? PictureRows(Gta6Pso pso, ReadOnlySpan<byte> pair)
    {
        var list = pair[(8 + PictureListAt)..];
        int count = BinaryPrimitives.ReadUInt16LittleEndian(list[8..]);
        return count > 0 && pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(list)) is { } at ? pso.Block(at.Block).Slice(at.Offset, count * PictureSize).ToArray() : null;
    }

    /// <summary>The pictures the catalog gives each of <paramref name="specs"/> it lists.</summary>
    public static Dictionary<uint, List<Gta6CatalogPicture>> Pictures(byte[] catalog, IReadOnlySet<uint> specs)
    {
        var pso = Gta6Pso.Load(catalog);
        var (_, pairs, count, size) = Gta6ItemMaps.Map(pso, TextsAt);
        var pictures = new Dictionary<uint, List<Gta6CatalogPicture>>();
        for (int i = 0; i < count; i++)
        {
            var pair = pairs.AsSpan(i * size, size);
            uint spec = BinaryPrimitives.ReadUInt32LittleEndian(pair);
            if (!specs.Contains(spec) || PictureRows(pso, pair) is not { } rows)
                continue;
            pictures[spec] = [.. Enumerable.Range(0, rows.Length / PictureSize).Select(row => rows.AsMemory(row * PictureSize)).Select(row =>
                new Gta6CatalogPicture(BinaryPrimitives.ReadUInt64LittleEndian(row.Span), BinaryPrimitives.ReadUInt32LittleEndian(row.Span[PictureKindAt..])))];
        }
        return pictures;
    }

    /// <summary>The labels of a weapon's full name and description, made from its spec's name.</summary>
    public static (uint FullName, uint Description) Labels(string spec) =>
        (GtaHash.Joaat(spec + "_FULLNAME"), GtaHash.Joaat(spec + "_DESCRIPTION"));

    /// <summary>The catalog file in the story pack at <paramref name="storyPath"/> (a copy under mods, or the game's).</summary>
    public static byte[] Extract(string storyPath, Rpf9Keys keys) => Gta6ItemMaps.Extract(storyPath, keys, NestedPath, FilePath);
}
