using System.Globalization;
using System.Xml.Linq;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A part an outfit dresses a ped in: the kit it comes from, the kit's category (<c>hair</c>, <c>shoes</c>, ...), the
/// state worn (<c>base</c> unless the outfit says otherwise) and the part drawable's path hash (MurmurHash3, as RPF9
/// entries are named). <see cref="Face"/> is the joaat of the face a head kit names, whose drawable is the ped's shaped
/// head; zero for other kits. <see cref="SunTanMask"/> and <see cref="HairCullMask"/> are the texture hashes of a garment's
/// body masks, which mark the skin it covers (<see cref="Gta6BodyMasks"/>); zero when the kit gives none.
/// </summary>
/// <param name="Albedo">The albedo (or compound texture) hash the kit, or its nearest parent, gives the state; zero when none does.</param>
public readonly record struct Gta6KitPart(uint Kit, uint Category, uint State, ulong Drawable, uint Face, ulong SunTanMask = 0, ulong HairCullMask = 0,
    ulong Albedo = 0, ulong Normal = 0, ulong Material = 0);

/// <summary>One of the outfits <c>kitped_definitions.psin</c> lists for a ped: the outfit kit, and whether it is the default.</summary>
public readonly record struct Gta6PedOutfit(uint Name, uint Outfit, bool IsDefault, float Scale);

/// <summary>
/// GTA VI character kits: what peds wear. A ped's <c>.zkit</c> (<c>packs/base/data/character_kits_streamed.rpf</c>, named
/// after the ped model) and <c>character_kits_streamed.psin</c> hold two lists. <b>Part kits</b> name a drawable for each
/// of their states (<c>base</c>, open, left/right ...); a kit without one takes it from its parent kit, so the many
/// colour and material variants of a garment share its drawable. <b>Outfit kits</b> list part kits and other outfit kits
/// (the ped's head and body, its groom), each with the state to wear. <c>kitped_definitions.psin</c> lists each ped's
/// outfits, the first marked as the default.
/// </summary>
public sealed class Gta6CharacterKits
{
    /// <summary>The state parts are worn in unless an outfit says otherwise.</summary>
    public static readonly uint BaseState = GtaHash.Joaat("base");

    // Members of the kit library (type 0x8DCB4CF5) and its items; the names are not known, only the hashes.
    const uint PartLibraries = 0x05269A03, OutfitLibraries = 0x9BCF5F90, KitHash = 0x65121749, ParentKit = 0x080EEC39,
        StateName = 0x3EADDCD7, ModelMember = 0xE7CB9E1B, ModelDrawable = 0x41ACF8EB, Properties = 0x12F85293,
        OutfitParts = 0xFB5BB20D, FaceProperty = 0x1C114E61;
    // A state's model overrides (key → {0x7DEBA6F8 texture or drawable}), keyed by the joaat of their names.
    const uint ModelOverrides = 0xB70A22C1, OverrideAsset = 0x7DEBA6F8;
    static readonly uint AlbedoMember = GtaHash.JoaatCaseSensitive("Albedo"), NormalMember = GtaHash.JoaatCaseSensitive("Normal"),
        MaterialMember = GtaHash.JoaatCaseSensitive("Material");
    static readonly uint SunTanMaskOverride = GtaHash.Joaat("suntanmask"), HairCullMaskOverride = GtaHash.Joaat("haircullmask");
    // kitped_definitions.psin: a map of ped name to {outfit name, outfit kit, default, scale}.
    const uint PedOutfits = 0xA0DAB8B2, OutfitName = 0xFEE182A6, OutfitKit = 0xFC7EAA76, OutfitDefault = 0x548DE055;
    static readonly string Kits = Member(GtaHash.JoaatCaseSensitive("Kits")), States = Member(GtaHash.JoaatCaseSensitive("States")),
        CategoryMember = Member(GtaHash.JoaatCaseSensitive("Category")), ScaleMember = Member(GtaHash.JoaatCaseSensitive("Scale"));

    readonly record struct StateModel(ulong Drawable, ulong SunTanMask, ulong HairCullMask, ulong Albedo = 0, ulong Normal = 0, ulong Material = 0);

    sealed record PartKit(uint Parent, uint Category, IReadOnlyDictionary<uint, StateModel> States, uint Face);

    readonly Dictionary<uint, PartKit> parts = [];
    readonly Dictionary<uint, IReadOnlyList<(uint Kit, uint State)>> outfits = [];

    public int PartKitCount => parts.Count;
    /// <summary>Every kit the library defines (part kits and outfit kits), by hash.</summary>
    public IEnumerable<uint> KitHashes => parts.Keys.Concat(outfits.Keys);
    public int OutfitCount => outfits.Count;

    public bool Contains(uint kit) => parts.ContainsKey(kit) || outfits.ContainsKey(kit);

    /// <summary>Reads a kit library: a <c>.zkit</c> resource or <c>character_kits_streamed.psin</c>.</summary>
    public static Gta6CharacterKits Read(Gta6Pso pso)
    {
        var root = Document(pso);
        var kits = new Gta6CharacterKits();
        foreach (var kit in Items(root, PartLibraries))
        {
            var states = new Dictionary<uint, StateModel>();
            foreach (var state in kit.Element(States)?.Elements("Item") ?? [])
            {
                uint name = Hash(state.Element(Member(StateName)));
                var model = state.Element(Member(ModelMember));
                var overrides = model?.Element(Member(ModelOverrides))?.Elements("Item").ToList() ?? [];
                ulong Override(uint key) => Hash64(overrides.FirstOrDefault(item => Hash(item.Element("Key")) == key)?.Element("Value")?.Element(Member(OverrideAsset)));
                states.TryAdd(name == 0 ? BaseState : name,
                    new StateModel(Hash64(model?.Element(Member(ModelDrawable))), Override(SunTanMaskOverride), Override(HairCullMaskOverride),
                        Hash64(model?.Element(Member(AlbedoMember))), Hash64(model?.Element(Member(NormalMember))),
                        Hash64(model?.Element(Member(MaterialMember)))));
            }
            uint face = Property(kit, FaceProperty).FirstOrDefault();
            kits.parts.TryAdd(Hash(kit.Element(Member(KitHash))), new PartKit(Hash(kit.Element(Member(ParentKit))),
                Hash(kit.Element(CategoryMember)), states, face));
        }
        foreach (var outfit in Items(root, OutfitLibraries))
        {
            var list = (outfit.Element(Member(OutfitParts))?.Elements("Item") ?? [])
                .Select(item => (Hash(item.Element(Member(KitHash))), Hash(item.Element(Member(StateName))))).ToArray();
            kits.outfits.TryAdd(Hash(outfit.Element(Member(KitHash))), list);
        }
        return kits;
    }

    /// <summary>Adds the kits of another library that this one lacks (a ped's own kits come first, then the shared ones).</summary>
    public void Add(Gta6CharacterKits other)
    {
        foreach (var (hash, kit) in other.parts)
            parts.TryAdd(hash, kit);
        foreach (var (hash, outfit) in other.outfits)
            outfits.TryAdd(hash, outfit);
    }

    /// <summary>The kits an outfit refers to, nested outfits included, that this library does not hold.</summary>
    public IReadOnlyList<uint> Missing(uint outfit)
    {
        var missing = new List<uint>();
        Walk(outfit, BaseState, (kit, _) =>
        {
            if (!parts.ContainsKey(kit))
                missing.Add(kit);
        }, 0);
        return missing;
    }

    /// <summary>
    /// The parts an outfit dresses a ped in, nested outfits expanded, each kit's drawable taken from the kit or its parents.
    /// Kits that name no drawable (tints, make-up, skin details) are left out. A garment's body masks are those the state
    /// naming its drawable gives.
    /// </summary>
    public IReadOnlyList<Gta6KitPart> Resolve(uint outfit)
    {
        var result = new List<Gta6KitPart>();
        Walk(outfit, BaseState, (kit, state) =>
        {
            if (Drawable(kit, state, 0) is { } found)
                result.Add(new Gta6KitPart(kit, Category(kit), state, found.Drawable, Face(kit), found.SunTanMask, found.HairCullMask, Albedo(kit, state),
                    Texture(kit, state, m => m.Normal), Texture(kit, state, m => m.Material)));
        }, 0);
        return result;
    }

    /// <summary>
    /// Every kit an outfit wears, nested outfits expanded, with or without a drawable: the parts and the kits that only
    /// change them (groom colours, tints, make-up, skin details).
    /// </summary>
    public IReadOnlyList<uint> WornKits(uint outfit)
    {
        var result = new List<uint>();
        Walk(outfit, BaseState, (kit, _) => result.Add(kit), 0);
        return result;
    }

    void Walk(uint kit, uint state, Action<uint, uint> leaf, int depth)
    {
        if (depth > 16)
            return;
        if (outfits.TryGetValue(kit, out var list))
        {
            foreach (var (part, partState) in list)
                Walk(part, partState == 0 ? BaseState : partState, leaf, depth + 1);
            return;
        }
        leaf(kit, state);
    }

    // A kit's drawable for a state: its own, else its parent's for that state; a state no kit in the line has falls back
    // to the base state.
    StateModel? Drawable(uint kit, uint state, int depth)
    {
        for (uint at = kit; at != 0 && depth < 16 && parts.TryGetValue(at, out var part); at = part.Parent, depth++)
            if (part.States.TryGetValue(state, out var model) && model.Drawable != 0)
                return model;
        return state != BaseState ? Drawable(kit, BaseState, depth) : null;
    }

    // A kit's albedo for a state: its own, else its nearest parent's (skin tone variants give only an albedo).
    ulong Albedo(uint kit, uint state) => Texture(kit, state, m => m.Albedo);

    ulong Texture(uint kit, uint state, Func<StateModel, ulong> pick)
    {
        for (int depth = 0; kit != 0 && depth < 16 && parts.TryGetValue(kit, out var part); kit = part.Parent, depth++)
            if ((part.States.TryGetValue(state, out var model) || part.States.TryGetValue(BaseState, out model)) && pick(model) != 0)
                return pick(model);
        return 0;
    }

    uint Category(uint kit)
    {
        for (int depth = 0; kit != 0 && depth < 16 && parts.TryGetValue(kit, out var part); kit = part.Parent, depth++)
            if (part.Category != 0)
                return part.Category;
        return 0;
    }

    uint Face(uint kit)
    {
        for (int depth = 0; kit != 0 && depth < 16 && parts.TryGetValue(kit, out var part); kit = part.Parent, depth++)
            if (part.Face != 0)
                return part.Face;
        return 0;
    }

    /// <summary>The outfits <c>kitped_definitions.psin</c> lists for a ped model, the default first.</summary>
    public static IReadOnlyList<Gta6PedOutfit> PedOutfitsOf(Gta6Pso definitions, string pedName)
    {
        uint ped = GtaHash.Joaat(pedName);
        var entry = Document(definitions).Element(Member(PedOutfits))?.Elements("Item")
            .FirstOrDefault(item => Hash(item.Element("Key")) == ped);
        var result = (entry?.Element("Value")?.Elements("Item") ?? []).Select(item => new Gta6PedOutfit(
            Hash(item.Element(Member(OutfitName))), Hash(item.Element(Member(OutfitKit))),
            item.Element(Member(OutfitDefault))?.Attribute("value")?.Value == "true",
            float.TryParse(item.Element(ScaleMember)?.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) ? scale : 1))
            .ToList();
        return [.. result.Where(outfit => outfit.IsDefault), .. result.Where(outfit => !outfit.IsDefault)];
    }

    // The PSO is read through its XML form, written without names so every member is UNK_MEMBER_0x… and every hash 0x….
    static XElement Document(Gta6Pso pso)
    {
        var document = Gta6PsoXml.Write(pso, new Gta6PsoNames());
        using var stream = new MemoryStream(document.Xml);
        return XDocument.Load(stream).Root ?? throw new InvalidDataException("The kit file has no root.");
    }

    static IEnumerable<XElement> Items(XElement root, uint library) =>
        (root.Element(Member(library))?.Elements("Item") ?? []).SelectMany(item => item.Element(Kits)?.Elements("Item") ?? []);

    static IEnumerable<uint> Property(XElement kit, uint key) =>
        (kit.Element(Member(Properties))?.Elements("Item") ?? []).Where(item => Hash(item.Element("Key")) == key)
            .SelectMany(item => item.Element("Value")?.Elements("Item") ?? []).Select(Hash).Where(value => value != 0);

    static string Member(uint hash) => $"UNK_MEMBER_0x{hash:X8}";

    static uint Hash(XElement? element) =>
        element?.Value is ['0', 'x', .. var digits] && uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) ? value : 0;

    static ulong Hash64(XElement? element) =>
        element?.Value is ['0', 'x', .. var digits] && ulong.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value) ? value : 0;
}
