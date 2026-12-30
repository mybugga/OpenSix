using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI ped put together from its parts: the body fragment's skeleton and the part drawables (head, hands, clothing
/// and so on), their skins bound to that skeleton so clips play on the whole ped.
/// </summary>
public sealed class Gta6Ped
{
    internal Gta6Ped(string name, Gta6Skeleton skeleton, Skeleton viewSkeleton, IReadOnlyList<Drawable> drawables, IReadOnlyList<string> parts,
        int boundBones, int proxyBones, IReadOnlyList<string> issues, IReadOnlyList<Gta6Drawable> sources)
    {
        Sources = sources;
        Name = name;
        Skeleton = skeleton;
        ViewSkeleton = viewSkeleton;
        Drawables = drawables;
        Parts = parts;
        BoundBones = boundBones;
        ProxyBones = proxyBones;
        Issues = issues;
    }

    public string Name { get; }
    /// <summary>The body fragment's skeleton, which every part is skinned to.</summary>
    public Gta6Skeleton Skeleton { get; }
    /// <summary>The skeleton as the model viewer poses it; every drawable of the ped shares it.</summary>
    public Skeleton ViewSkeleton { get; }
    /// <summary>The parts' drawables, their bone palettes pointing at <see cref="Skeleton"/>'s bones.</summary>
    public IReadOnlyList<Drawable> Drawables { get; }
    /// <summary>The names of the parts the ped was made of.</summary>
    public IReadOnlyList<string> Parts { get; }
    /// <summary>The distinct bones the parts are skinned to that the body skeleton has.</summary>
    public int BoundBones { get; }
    /// <summary>
    /// The distinct bones the parts are skinned to that the body skeleton lacks: garment bones (<c>GM_*</c>), which the game
    /// moves with the body at run time. Each follows the body bone it lies on.
    /// </summary>
    public int ProxyBones { get; }
    public IReadOnlyList<string> Issues { get; }
    /// <summary>The part drawables as read, which name the textures the install's texture database holds for them.</summary>
    public IReadOnlyList<Gta6Drawable> Sources { get; }
    /// <summary>How big the game makes the ped: its skeleton and parts are those of the standard body.</summary>
    public float Size { get; internal init; } = 1;
}

/// <summary>
/// Assembles GTA VI peds. Peds are modular: <c>metapeds.psin</c> names each ped model's body fragment
/// (<c>ambient_malebody</c>, <c>ambient_femalebody</c> and a few others in <c>packs/base/models/metaped_fragments</c>),
/// which holds the full skeleton (560 bones for men) but no visible mesh, and the visible parts are drawable dictionaries
/// in <c>metapeds_*.rpf</c>. A part carries no skeleton, or only a few garment bones: its model lists the ids of the bones
/// its blend indices address, and those are the body skeleton's bones. Which parts a ped wears comes from its character
/// kits (<see cref="Gta6CharacterKits"/>): <c>kitped_definitions.psin</c> lists the ped's outfits and its <c>.zkit</c> what
/// they are made of. Groom parts (hair, beards, brows, lashes) hold only a placeholder; their strands are secondary motion
/// setups (<see cref="Gta6HairSetup"/>), shown as cards.
/// </summary>
public static class Gta6PedAssembly
{
    const string Models = "packs/base/models/";
    const string Fragments = Models + "metaped_fragments";
    const string KitDefinitions = "packs/base/data/kitped_definitions";
    const string SharedKits = "packs/base/data/character_kits_streamed";
    const string HairSetups = "packs/base/secondary_motion/characters_secondary_motion";
    const string HairAssetMap = "packs/base/secondary_motion/characters_secondary_motion_asset_map";

    /// <summary>The story's players: Jason (<c>metapeds.psin</c> calls <c>player_story000_01</c> "jason") and Lucia (<c>_00</c>, "lucia").</summary>
    public const string JasonModel = "player_story000_01", LuciaModel = "player_story000_00";

    /// <summary>
    /// The default man is Jason, the story's male player, in his default outfit as his kits give it (used when the kits
    /// cannot be read): canvas shoes, cargo shorts, a crew-neck T-shirt and a chain, the Caesar haircut, beard stubble,
    /// brows and lashes, his head and eyes, teeth, bare hands and legs (the feet kit reaches the hips). His kits' body hair
    /// is left out (<see cref="IsBodyHair"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultMaleParts =
    [
        "shoescanvas_mr1_001_low_fh_full", "shortscargo_mr1_001_regular_mw_long_full", "cs_jason_haircaesar_mr1_000_straight_l02_non_sf_n_full",
        "tshirtcrewneck_mr1_012_regular_cc_un_short_full", "player_story000_01_browsflat_mr1_000_medium_m_full",
        "player_story000_01_lashesnatural_mr1_000_full", "player_story000_01_head_mr1_cau_000_m_eyes", "teethmodular_mr1_000_regular_ws00_full",
        "player_story000_01_head_mr1_cau_000_m", "hand_mr1_000_nude_cull", "feet_mr1_000_nude_cull",
        "player_story000_01_beardstubble_mr1_000_straight_l02_m_full", "necklacechain_mr1_000_regular_ws03_full",
    ];

    /// <summary>
    /// The default woman is Lucia, the story's female player, in her default outfit: a chain bracelet, a cropped tank top,
    /// hoop earrings, her ponytail, head, eyes, teeth, brows and lashes, bare hands and legs, denim shorts and sneakers.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultFemaleParts =
    [
        "braceletchain_fr1_004_small_ws00_full", "cs_iris_tanktopcropped_fr1_000_slim_un_full", "piercingshoop_fr1_001_ear_c_ws00_full",
        "player_story000_00_hairponytail_fr1_000_wavy_l08_non_sb_n_full", "player_story000_00_head_fr1_lat_000_m_eyes",
        "player_story000_00_head_fr1_lat_000_m", "teethmodular_fr1_000_regular_ws00_full", "feet_fr1_000_nude_cull", "hand_fr1_000_nude_cull",
        "player_story000_00_browsangle_fr1_000_medium_n_full", "player_story000_00_lashesnatural_fr1_000_full",
        "shortsjeans_fr1_001_regular_mw_high_full", "shoessneakers_fr1_027_mid_fh_full",
    ];

    // Kit categories left out: first-person hands, and the eyes' clear film (eye caps), which hides the eyes without
    // transparency.
    static readonly HashSet<uint> SkippedCategories = [0x9D283797, 0xF87BA513];

    /// <summary>The archives under <c>packs/base/models</c> that hold ped parts.</summary>
    public static readonly IReadOnlyList<string> PartArchiveNames =
    [
        .. "abcdefghjlmnprstuvw".Select(letter => $"metapeds_{letter}"), "metapeds_animals", "metapeds_cutscene_a_f",
        "metapeds_cutscene_g_l", "metapeds_cutscene_m_r", "metapeds_cutscene_s_z", "metapeds_hair", "metapeds_hand",
        "metapeds_head_fb", "metapeds_head_fo", "metapeds_head_fr", "metapeds_head_mb", "metapeds_head_mo", "metapeds_head_mr",
        "metapeds_player",
    ];

    /// <summary>
    /// The metaped archives a part most likely lives in, from its name: heads in <c>metapeds_head_mr</c> and the like,
    /// hands, hair and the players' parts in their own, other parts by their first letter.
    /// </summary>
    public static IReadOnlyList<string> PartArchives(string part)
    {
        string name = part.ToLowerInvariant();
        var result = new List<string>();
        var tokens = name.Split('_');
        if (tokens.Length > 1 && tokens[0] == "head" && tokens[1].Length >= 2)
            result.Add($"metapeds_head_{tokens[1][..2]}");
        if (name.StartsWith("a_head_", StringComparison.Ordinal))
            result.Add("metapeds_animals");
        if (name.StartsWith("hand_", StringComparison.Ordinal))
            result.Add("metapeds_hand");
        if (name.StartsWith("hair", StringComparison.Ordinal))
            result.Add("metapeds_hair");
        if (name.StartsWith("player_", StringComparison.Ordinal))
            result.Add("metapeds_player");
        // Cutscene characters' parts (cs_jason_..., cs_iris_...) by the first letter of the character.
        if (name.StartsWith("cs_", StringComparison.Ordinal) && name.Length > 3)
            result.Add(name[3] switch
            {
                <= 'f' => "metapeds_cutscene_a_f",
                <= 'l' => "metapeds_cutscene_g_l",
                <= 'r' => "metapeds_cutscene_m_r",
                _ => "metapeds_cutscene_s_z",
            });
        if (name.Length > 0)
            result.Add($"metapeds_{name[0]}");
        return result;
    }

    /// <summary>
    /// The default man or woman, read from a GTA VI game folder's <c>packs.rpf</c>: Jason or Lucia in the default outfit
    /// their kits give them (the skin under their clothes hidden, see <see cref="LoadDressed"/>), or wearing
    /// <see cref="DefaultMaleParts"/> / <see cref="DefaultFemaleParts"/> when the kits cannot be read.
    /// </summary>
    public static Gta6Ped LoadDefault(string gameFolder, Rpf9Keys keys, bool female, Gta6BoneNames? names = null, Gta6TextureDatabase? textures = null)
    {
        string body = female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody, model = female ? LuciaModel : JasonModel;
        string? failure;
        try
        {
            var ped = LoadDressed(gameFolder, keys, model, body, names: names, textures: textures);
            if (ped.Drawables.Count > 0)
                return ped;
            failure = "Its kits dress it in nothing.";
        }
        catch (InvalidDataException error)
        {
            failure = error.Message;
        }
        var fallback = Load(gameFolder, keys, body, female ? DefaultFemaleParts : DefaultMaleParts, names);
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        return WithIssues(fallback, [$"The default outfit could not be read from the kits: {failure}"], SizeOf(packs, model));
    }

    /// <summary>
    /// A ped model dressed by its character kits: the body fragment's skeleton wearing an outfit
    /// <c>kitped_definitions.psin</c> lists for it (its default one unless <paramref name="outfit"/> names another). A
    /// head kit's face (the shaped head the face engine makes of the base head) is worn when a part of the outfit or
    /// <paramref name="paths"/> names it. The skin under the garments is hidden by their body masks (<see cref="Gta6BodyMasks"/>),
    /// read from <paramref name="textures"/> (the install's texture database when null).
    /// </summary>
    public static Gta6Ped LoadDressed(string gameFolder, Rpf9Keys keys, string model, string body, uint? outfit = null,
        Gta6BoneNames? names = null, Rpf9Names? paths = null, Gta6TextureDatabase? textures = null)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        var issues = new List<string>();
        var kitParts = OutfitParts(packs, model, outfit, issues);
        var skeleton = LoadBody(packs, body);
        using var index = new PartIndex(packs);
        using var grooms = new Grooms(packs);
        var drawables = new List<Gta6Drawable>();
        var categories = new List<uint>();
        var bodyMasks = new List<ulong>();
        var garments = new List<(Gta6Drawable Drawable, bool Encloses)>();
        var faces = new List<(int Slot, uint Face)>();
        foreach (var part in kitParts)
        {
            if (SkippedCategories.Contains(part.Category))
                continue;
            if (index.Find(part.Drawable) is not { } located)
            {
                issues.Add($"The ped part 0x{part.Drawable:X16} (kit 0x{part.Kit:X8}) was not found.");
                continue;
            }
            // Invisible garments (invisible_brabalcony_...) only shape the body under them.
            if (ReadPart(located.Archive, located.Entry, grooms, issues) is not { } drawable ||
                drawable.Name.StartsWith("invisible_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (part.Face != 0)
                faces.Add((drawables.Count, part.Face));
            drawables.Add(drawable);
            categories.Add(part.Category);
            // Only garments shown hide skin: one missing from the dump would leave a hole.
            bool shoes = part.Category == Gta6BodyMasks.ShoesCategory;
            if (part.SunTanMask != 0 || part.HairCullMask != 0 || shoes)
            {
                bodyMasks.AddRange([part.SunTanMask, part.HairCullMask]);
                garments.Add((drawable, shoes));
            }
        }
        // A head kit wears the base head, which the game shapes into the face the kit names; that face's drawable is the
        // shaped head. It is found by its name, which the outfit's eyes (<face>_eyes) or the archive paths give.
        foreach (var (slot, face) in faces)
        {
            var candidates = drawables.Select(drawable => drawable.Name).Concat(paths?.Paths.Select(path => Path.GetFileNameWithoutExtension(path)) ?? [])
                .SelectMany(name => (string[])[name, .. FaceSuffixes.Where(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    .Select(suffix => name[..^suffix.Length])]);
            if (candidates.FirstOrDefault(name => Hashing.GtaHash.Joaat(name) == face) is { } faceName &&
                index.Find(Rpf9Names.Hash(faceName)) is { } located && ReadPart(located.Archive, located.Entry, grooms, issues) is { } shaped)
                drawables[slot] = shaped;
        }
        // The skin under the garments is hidden, by their body masks.
        Gta6BodyMasks? masks = null;
        if (garments.Count > 0)
        {
            masks = Gta6BodyMasks.Load(textures ?? new Gta6TextureDatabase(gameFolder), bodyMasks, issues);
            foreach (var (garment, encloses) in garments)
                masks.AddGarment(garment, encloses);
        }
        return WithIssues(Assemble(model, skeleton, drawables, names, masks, categories, SizeOf(packs, model)), issues);
    }

    static readonly string[] FaceSuffixes = ["_eyes", "_full"];

    /// <summary>The parts of one of a ped model's outfits (its default one when <paramref name="outfit"/> is null), from its kits.</summary>
    public static IReadOnlyList<Gta6KitPart> OutfitParts(string gameFolder, Rpf9Keys keys, string model, uint? outfit = null)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        return OutfitParts(packs, model, outfit, []);
    }

    /// <summary>The outfits <c>kitped_definitions.psin</c> lists for a ped model, the default first.</summary>
    public static IReadOnlyList<Gta6PedOutfit> Outfits(string gameFolder, Rpf9Keys keys, string model)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        return Gta6CharacterKits.PedOutfitsOf(ReadPso(packs, KitDefinitions), model);
    }

    /// <summary>
    /// The parts of one of a ped model's outfits (its default one when <paramref name="outfit"/> is null), and every kit
    /// it wears, those that only change its parts too: the groom colour kits that colour its hair
    /// (<see cref="Gta6PedMaterials"/>).
    /// </summary>
    public static (IReadOnlyList<Gta6KitPart> Parts, IReadOnlyList<uint> Kits) OutfitPartsAndKits(string gameFolder, Rpf9Keys keys, string model,
        uint? outfit = null)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        var kits = new List<uint>();
        return (OutfitParts(packs, model, outfit, [], kits), kits);
    }

    /// <summary>The outfits a ped model has, read from an open <c>packs.rpf</c>.</summary>
    internal static IReadOnlyList<Gta6PedOutfit> OutfitsOf(Rpf9Archive packs, string model) =>
        Gta6CharacterKits.PedOutfitsOf(ReadPso(packs, KitDefinitions), model);

    /// <summary>
    /// A ped model's kits from an open <c>packs.rpf</c> (its <c>.zkit</c>, and the shared kits when the outfits need them), with
    /// the bytes of its <c>.zkit</c>.
    /// </summary>
    internal static Gta6CharacterKits ReadModelKits(Rpf9Archive packs, string model, IEnumerable<uint> outfits, out byte[] kitData)
    {
        Gta6CharacterKits kits;
        using (var kitArchive = OpenNested(packs, SharedKits) ?? throw new InvalidDataException("packs.rpf has no character_kits_streamed archive."))
        {
            ulong hash = Rpf9Names.Hash(model);
            var entry = kitArchive.Entries.FirstOrDefault(entry => entry.NameHash == hash && entry.IsResource)
                ?? throw new InvalidDataException($"{model} has no character kits.");
            kitData = kitArchive.Extract(entry);
            kits = Gta6CharacterKits.Read(Gta6Pso.LoadResource(kitData, entry.ResourceFlags!.Value));
        }
        if (outfits.Any(outfit => kits.Missing(outfit).Count > 0))
            kits.Add(Gta6CharacterKits.Read(ReadPso(packs, SharedKits)));
        return kits;
    }

    internal const string SharedKitsPath = SharedKits, HairSetupsPath = HairSetups, HairAssetMapPath = HairAssetMap, ModelsPath = Models;

    /// <summary>A nested archive of an open <c>packs.rpf</c> by its path (<c>packs/base/models/metapeds_t</c>); null when absent.</summary>
    internal static Rpf9Archive? OpenNestedArchive(Rpf9Archive top, string path) => OpenNested(top, path);

    static IReadOnlyList<Gta6KitPart> OutfitParts(Rpf9Archive packs, string model, uint? outfit, List<string> issues, List<uint>? allKits = null)
    {
        uint chosen = outfit ?? Gta6CharacterKits.PedOutfitsOf(ReadPso(packs, KitDefinitions), model).FirstOrDefault().Outfit;
        if (chosen == 0)
            throw new InvalidDataException($"kitped_definitions.psin lists no outfit for {model}.");
        Gta6CharacterKits kits;
        using (var kitArchive = OpenNested(packs, SharedKits) ?? throw new InvalidDataException("packs.rpf has no character_kits_streamed archive."))
        {
            ulong hash = Rpf9Names.Hash(model);
            var entry = kitArchive.Entries.FirstOrDefault(entry => entry.NameHash == hash && entry.IsResource)
                ?? throw new InvalidDataException($"{model} has no character kits.");
            kits = Gta6CharacterKits.Read(Gta6Pso.LoadResource(kitArchive.Extract(entry), entry.ResourceFlags!.Value));
        }
        // A ped's own kits mostly suffice; the shared ones fill in what they lack.
        if (kits.Missing(chosen).Count > 0)
            kits.Add(Gta6CharacterKits.Read(ReadPso(packs, SharedKits)));
        foreach (uint missing in kits.Missing(chosen))
            issues.Add($"The kit 0x{missing:X8} was not found.");
        allKits?.AddRange(kits.WornKits(chosen));
        return kits.Resolve(chosen);
    }

    // A PSO file in packs.rpf by its path; a .psin and the archive beside it share their path hash.
    static Gta6Pso ReadPso(Rpf9Archive packs, string path)
    {
        ulong hash = Rpf9Names.Hash(path);
        var entry = packs.Entries.FirstOrDefault(entry => entry.NameHash == hash && !entry.IsArchive && !entry.IsResource)
            ?? throw new InvalidDataException($"packs.rpf has no {path}.psin.");
        return Gta6Pso.Load(packs.Extract(entry));
    }

    /// <summary>
    /// The skeleton of a ped body fragment (<c>ambient_malebody</c>, <c>ambient_femalebody</c> ...) from a GTA VI game folder's
    /// <c>packs.rpf</c>: the bones ped parts are skinned to.
    /// </summary>
    public static Gta6Skeleton LoadBodySkeleton(string gameFolder, Rpf9Keys keys, string body)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        return LoadBody(packs, body);
    }

    /// <summary>Jason's or Lucia's skeleton, as big as the game makes them.</summary>
    public static Gta6TargetSkeleton LoadPlayerSkeleton(string gameFolder, Rpf9Keys keys, bool female)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        return Gta6TargetSkeleton.From(LoadBody(packs, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody).ToSkeleton())
            .Sized(SizeOf(packs, female ? LuciaModel : JasonModel));
    }

    static float SizeOf(Rpf9Archive packs, string model) =>
        packs.Entries.FirstOrDefault(entry => !entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Gta6AddonPeds.MetapedsPath)) is { } peds ? Gta6AddonPeds.SizeOf(packs.Extract(peds), model) : 1;

    /// <summary>
    /// Ped parts whose shader samples a diffuse texture: GTA V-era peds brought into GTA VI whole ("legacy" peds, shader
    /// <c>0x7574B09B</c>), with <c>+hi</c> and <c>+lo</c> variants. Parts converted from GTA V with their own colour textures
    /// take one as their template (<see cref="Gta6PedPartConverter"/>).
    /// </summary>
    public static string LegacyPedPart(bool female) =>
        female ? "legacypedworld_fr1_005_fullbody_ws00_full" : "legacypedworld_mr1_016_fullbody_ws00_full";

    /// <summary>A ped part's resource (data, page flags, type) from a game folder's <c>packs.rpf</c>; null when it is not there.</summary>
    public static (byte[] Data, ulong Flags, uint Kind)? ExtractPart(string gameFolder, Rpf9Keys keys, string name)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        foreach (string archiveName in PartArchives(name))
        {
            using var archive = OpenNested(packs, Models + archiveName);
            if (archive != null && FindDrawable(archive, name) is { } entry)
                return (archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
        }
        return null;
    }

    /// <summary>
    /// The body's bare skin parts: the hands kit's (arms and torso) and the feet kit's (legs), which garments are worn
    /// over.
    /// </summary>
    public static IReadOnlyList<string> BodySkinParts(bool female) =>
        female ? ["hand_fr1_000_nude_cull", "feet_fr1_000_nude_cull"] : ["hand_mr1_000_nude_cull", "feet_mr1_000_nude_cull"];

    /// <summary>The most detailed geometry of the body's bare skin parts (<see cref="BodySkinParts"/>), from a game folder's <c>packs.rpf</c>.</summary>
    public static IReadOnlyList<DrawableGeometry> LoadBodySkin(string gameFolder, Rpf9Keys keys, bool female) =>
        [.. LoadBodySkinDrawables(gameFolder, keys, female).SelectMany(drawable => drawable.Model.Lods.FirstOrDefault(lod => lod.Count > 0) ?? [])];

    /// <summary>The body's bare skin parts (<see cref="BodySkinParts"/>) themselves, from a game folder's <c>packs.rpf</c>.</summary>
    public static IReadOnlyList<Gta6Drawable> LoadBodySkinDrawables(string gameFolder, Rpf9Keys keys, bool female)
    {
        using var packs = Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys);
        var drawables = new List<Gta6Drawable>();
        foreach (string part in BodySkinParts(female))
            foreach (string archiveName in PartArchives(part))
            {
                using var archive = OpenNested(packs, Models + archiveName);
                if (archive == null || FindDrawable(archive, part) is not { } entry)
                    continue;
                if (Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables.FirstOrDefault() is { } drawable)
                    drawables.Add(drawable);
                break;
            }
        return drawables;
    }

    static Gta6Skeleton LoadBody(Rpf9Archive packs, string body)
    {
        using var fragments = OpenNested(packs, Fragments) ?? throw new InvalidDataException("packs.rpf has no metaped_fragments archive.");
        var entry = FindDrawable(fragments, body) ?? throw new InvalidDataException($"The ped body {body} was not found.");
        return Gta6DrawableFile.Load(fragments.Extract(entry), entry.ResourceFlags!.Value, entry.Flags).Drawables.FirstOrDefault()?.Skeleton
            ?? throw new InvalidDataException($"The ped body {body} has no skeleton.");
    }

    static Gta6Ped WithIssues(Gta6Ped ped, IReadOnlyList<string> issues, float? size = null) => issues.Count == 0 ? ped :
        new Gta6Ped(ped.Name, ped.Skeleton, ped.ViewSkeleton, ped.Drawables, ped.Parts, ped.BoundBones, ped.ProxyBones,
            [.. issues, .. ped.Issues], ped.Sources) { Size = size ?? ped.Size };

    /// <summary>
    /// A ped of the given body fragment and parts, read from a GTA VI game folder's <c>packs.rpf</c>, or from the copy at
    /// <paramref name="packsPath"/> (one in the "mods" folder, to see its parts as the game will).
    /// </summary>
    public static Gta6Ped Load(string gameFolder, Rpf9Keys keys, string body, IEnumerable<string> parts, Gta6BoneNames? names = null,
        string? packsPath = null)
    {
        using var packs = packsPath == null ? Rpf9Archive.Open(Path.Combine(gameFolder, "packs.rpf"), keys) : Port.Gta6ModsArchive.Open(packsPath, keys);
        var issues = new List<string>();
        var skeleton = LoadBody(packs, body);
        var drawables = new List<Gta6Drawable>();
        var opened = new Dictionary<string, Rpf9Archive?>(StringComparer.Ordinal);
        using var grooms = new Grooms(packs);
        try
        {
            foreach (string part in parts)
            {
                Gta6Drawable? found = null;
                bool exists = false;
                foreach (string archiveName in PartArchives(part))
                {
                    if (!opened.TryGetValue(archiveName, out var archive))
                        opened[archiveName] = archive = OpenNested(packs, Models + archiveName);
                    if (archive != null && FindDrawable(archive, part) is { } entry)
                    {
                        exists = true;
                        found = ReadPart(archive, entry, grooms, issues);
                        break;
                    }
                }
                if (found != null)
                    drawables.Add(found);
                else if (!exists)
                    issues.Add($"The ped part {part} was not found.");
            }
        }
        finally
        {
            foreach (var archive in opened.Values)
                archive?.Dispose();
        }
        return WithIssues(Assemble(body, skeleton, drawables, names), issues);
    }

    // A part's drawable; a groom part (one the hair asset map links to hair setups) with its strands as cards in place of
    // its placeholder triangle. Null when it holds nothing to show.
    static Gta6Drawable? ReadPart(Rpf9Archive archive, Rpf9Entry entry, Grooms grooms, List<string> issues)
    {
        var file = Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags);
        issues.AddRange(file.Issues);
        if (file.Drawables.FirstOrDefault() is not { } drawable || IsBodyHair(drawable.Name))
            return null;
        if (entry.NameHash is not ulong hash || grooms.Hair(hash, drawable.Name, issues) is not { } layers)
            return drawable;
        return layers.Count == 0 ? null : drawable.WithGeometry(layers);
    }

    /// <summary>
    /// Whether a groom part is body hair (<c>chesthairfull_</c>, <c>leghairfull_</c>, <c>armpithairfull_</c>,
    /// <c>genitalhairfull_</c>, <c>bodyhair…</c>): fine, sparse strands the game shades nearly see-through, which as cards
    /// would cover limbs in fur and show through clothes, so they are left out.
    /// </summary>
    public static bool IsBodyHair(string part)
    {
        string kind = part.Split('_')[0].ToLowerInvariant();
        return kind.StartsWith("bodyhair", StringComparison.Ordinal) ||
            kind is "chesthairfull" or "leghairfull" or "armpithairfull" or "genitalhairfull";
    }

    /// <summary>The drawables of the ped part archives, by path hash.</summary>
    sealed class PartIndex : IDisposable
    {
        readonly List<Rpf9Archive> archives = [];
        readonly Dictionary<ulong, (Rpf9Archive, Rpf9Entry)> drawables = [];

        public PartIndex(Rpf9Archive packs)
        {
            foreach (string name in PartArchiveNames)
            {
                if (OpenNested(packs, Models + name) is not { } archive)
                    continue;
                archives.Add(archive);
                foreach (var entry in archive.Entries)
                    if (entry.NameHash is ulong hash && entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags))
                        drawables.TryAdd(hash, (archive, entry));
            }
        }

        public (Rpf9Archive Archive, Rpf9Entry Entry)? Find(ulong hash) => drawables.TryGetValue(hash, out var found) ? found : null;

        public void Dispose()
        {
            foreach (var archive in archives)
                archive.Dispose();
        }
    }

    /// <summary>
    /// The characters' hair: the secondary motion asset map, which links groom parts to their hair setups, and the setups'
    /// archive, both opened when first needed.
    /// </summary>
    sealed class Grooms(Rpf9Archive packs) : IDisposable
    {
        Gta6SecondaryMotionAssetMap? map;
        Rpf9Archive? setups;
        Dictionary<ulong, Rpf9Entry>? setupEntries;
        bool opened;

        /// <summary>The cards of a groom part's hair layers; null when the part is not a groom part.</summary>
        public IReadOnlyList<(DrawableGeometry Geometry, uint[] BoneIds)>? Hair(ulong drawable, string name, List<string> issues)
        {
            Open(issues);
            if (map == null || setupEntries == null || setups == null || map.SetupsOf(drawable) is not { Count: > 0 } layers)
                return null;
            var result = new List<(DrawableGeometry, uint[])>();
            bool hair = false;
            foreach (ulong layer in layers)
            {
                if (!setupEntries.TryGetValue(layer, out var entry))
                {
                    issues.Add($"{name}: the hair setup 0x{layer:X16} was not found.");
                    continue;
                }
                try
                {
                    if (Gta6HairSetup.Read(setups.Extract(entry), entry.ResourceFlags!.Value) is not { } setup)
                        continue;
                    hair = true;
                    result.AddRange(setup.ToCards(0));
                }
                catch (InvalidDataException error)
                {
                    issues.Add($"{name}: hair setup 0x{layer:X16}: {error.Message}");
                }
            }
            return hair || result.Count > 0 ? result : null;
        }

        void Open(List<string> issues)
        {
            if (opened)
                return;
            opened = true;
            using (var maps = OpenNested(packs, HairAssetMap))
                if (maps?.Entries.FirstOrDefault(entry => entry.IsResource && entry.Flags == Gta6SecondaryMotionAssetMap.ResourceKind) is { } entry)
                    try
                    {
                        map = Gta6SecondaryMotionAssetMap.Load(maps.Extract(entry), entry.ResourceFlags!.Value);
                    }
                    catch (InvalidDataException error)
                    {
                        issues.Add($"The hair asset map: {error.Message}");
                    }
            if (map == null)
                return;
            setups = OpenNested(packs, HairSetups);
            setupEntries = [];
            foreach (var entry in setups?.Entries ?? [])
                if (entry.NameHash is ulong hash && entry.IsResource && entry.Flags == Gta6HairSetup.ResourceKind)
                    setupEntries.TryAdd(hash, entry);
        }

        public void Dispose() => setups?.Dispose();
    }

    static Rpf9Archive? OpenNested(Rpf9Archive top, string path)
    {
        ulong hash = Rpf9Names.Hash(path);
        return top.Entries.FirstOrDefault(entry => entry.IsArchive && entry.NameHash == hash) is { } nested ? top.OpenNested(nested) : null;
    }

    // Entries are hashed without their extension; a part shares its hash with its facial rig (.zfid), so the drawable is
    // the one wanted.
    static Rpf9Entry? FindDrawable(Rpf9Archive archive, string name)
    {
        ulong hash = Rpf9Names.Hash(name);
        return archive.Entries.FirstOrDefault(entry => entry.NameHash == hash && entry.IsResource && Gta6DrawableFile.IsDrawableKind(entry.Flags));
    }

    /// <summary>
    /// Binds part drawables to a body skeleton. A bone a part is skinned to is the body bone with its id; a garment bone the
    /// body lacks follows the body bone named like it (<c>GM_L01_L_Calf02_CB</c> follows <c>SKEL_L_Calf</c>), or else the
    /// body bone nearest to the vertices it moves. Parts skinned straight to their own skeleton (shoes on helper bones) have
    /// those bones matched the same way.
    /// </summary>
    public static Gta6Ped Assemble(string name, Gta6Skeleton skeleton, IEnumerable<Gta6Drawable> parts, Gta6BoneNames? names = null) =>
        Assemble(name, skeleton, parts, names, null, null);

    // As above; body parts (by their kit categories, one per part) lose the triangles the garments' masks hide.
    static Gta6Ped Assemble(string name, Gta6Skeleton skeleton, IEnumerable<Gta6Drawable> parts, Gta6BoneNames? names,
        Gta6BodyMasks? masks, IReadOnlyList<uint>? categories, float size = 1)
    {
        var view = skeleton.ToSkeleton();
        var segments = BoneSegments(skeleton, view);
        var boneNames = new Gta6BoneNames();
        if (names != null)
            boneNames.Add(names);
        var partList = parts.ToList();
        foreach (var part in partList)
            boneNames.Add(part.Skeleton);
        var bound = new HashSet<uint>();
        var proxies = new Dictionary<uint, int>();
        var issues = new List<string>();
        var drawables = new List<Drawable>();
        for (int partIndex = 0; partIndex < partList.Count; partIndex++)
        {
            var part = partList[partIndex];
            int maskChannel = masks != null && categories != null && partIndex < categories.Count ? Gta6BodyMasks.Channel(categories[partIndex]) : -1;
            var model = part.Model;
            var copy = new Drawable
            {
                Name = model.Name,
                BoundsMin = model.BoundsMin,
                BoundsMax = model.BoundsMax,
                EmbeddedTextures = model.EmbeddedTextures,
                Skeleton = view,
            };
            copy.DictionaryHash = model.DictionaryHash;
            copy.Shaders.AddRange(model.Shaders);
            for (int lod = 0; lod < model.Lods.Length; lod++)
                foreach (var geometry in model.Lods[lod])
                {
                    if (!part.SkinBoneIds.TryGetValue(geometry, out var ids))
                    {
                        // Skinned straight to the part's own bones (helper bones such as MH_L_Foot on shoes): each is
                        // matched to the body like a garment bone, so the part follows the body instead of staying put.
                        if (part.Skeleton is not { Bones.Count: > 0 } own || geometry.OffsetOf(1) < 0 || geometry.OffsetOf(2) < 0)
                        {
                            copy.Lods[lod].Add(geometry);
                            continue;
                        }
                        ids = geometry.BonePalette.Length > 0
                            ? [.. geometry.BonePalette.ToArray().Select(index => index < own.Bones.Count ? own.Bones[index].Id : 0u)]
                            : [.. own.Bones.Select(bone => bone.Id)];
                    }
                    var palette = new ushort[ids.Length];
                    for (int slot = 0; slot < ids.Length; slot++)
                    {
                        int bone = skeleton.IndexOf(ids[slot]);
                        if (bone >= 0)
                            bound.Add(ids[slot]);
                        else if (!proxies.TryGetValue(ids[slot], out bone))
                        {
                            bone = ProxyBone(boneNames.Find(ids[slot]), skeleton, view, segments, geometry, slot);
                            proxies.Add(ids[slot], bone);
                        }
                        palette[slot] = (ushort)bone;
                    }
                    var indices = maskChannel >= 0 ? masks!.Cull(geometry, part.MaskTexCoords.GetValueOrDefault(geometry), maskChannel) : geometry.Indices;
                    if (indices.Length == 0)
                        continue;
                    copy.Lods[lod].Add(new DrawableGeometry
                    {
                        ShaderIndex = geometry.ShaderIndex,
                        VertexCount = geometry.VertexCount,
                        Stride = geometry.Stride,
                        ComponentFlags = geometry.ComponentFlags,
                        ComponentTypes = geometry.ComponentTypes,
                        Vertices = geometry.Vertices,
                        Indices = indices,
                        BonePalette = palette,
                    });
                }
            drawables.Add(copy);
        }
        Gta6Fur.ColourFromSkin(partList, drawables);
        return new Gta6Ped(name, skeleton, view, drawables, partList.Select(part => part.Name).ToArray(), bound.Count, proxies.Count, issues,
            partList) { Size = size };
    }

    // A body bone as a line from its joint to its first child's, which the bone moves; garment bones without a known name
    // follow the one closest to their vertices. Only the main deforming bones (SKEL_*) take part.
    readonly record struct Segment(int Bone, Vector3 Start, Vector3 End);

    static Segment[] BoneSegments(Gta6Skeleton skeleton, Skeleton view)
    {
        var result = new List<Segment>();
        foreach (var bone in skeleton.Bones)
        {
            if (!bone.Name.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase) || bone.Parent < 0)
                continue;
            var start = view.Bones[bone.Index].Global.Translation;
            var child = skeleton.Bones.FirstOrDefault(other => other.Parent == bone.Index && other.Name.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase));
            result.Add(new Segment(bone.Index, start, child == null ? start : view.Bones[child.Index].Global.Translation));
        }
        return [.. result];
    }

    static int ProxyBone(string? boneName, Gta6Skeleton skeleton, Skeleton view, Segment[] segments, DrawableGeometry geometry, int slot)
    {
        var centre = VertexCentre(geometry, slot);
        var nearest = centre is { } point && segments.Length > 0 ? segments.MinBy(segment => DistanceToSegment(point, segment.Start, segment.End)) : (Segment?)null;
        foreach (string candidate in ProxyNames(boneName).Concat(ProxyNames(Mirrored(boneName))))
        {
            if (skeleton.IndexOf(Hashing.GtaHash.Joaat(candidate)) is not (>= 0 and var named))
                continue;
            // A name is trusted only where the bone's vertices are: some parts' helper bones are named for the other side
            // (the canvas shoes' MH_L_* bones move the right shoe), and following the name would stretch them across.
            if (centre is not { } at || nearest is not { } best || Array.FindIndex(segments, segment => segment.Bone == named) is not (>= 0 and var index) ||
                DistanceToSegment(at, segments[index].Start, segments[index].End) <= DistanceToSegment(at, best.Start, best.End) + NameTolerance)
                return named;
        }
        return nearest?.Bone ?? 0;
    }

    /// <summary>The bone name for the other side (<c>MH_L_Foot</c> for <c>MH_R_Foot</c>); null when it names no side.</summary>
    static string? Mirrored(string? boneName)
    {
        if (boneName == null)
            return null;
        var tokens = boneName.Split('_');
        int side = Array.FindIndex(tokens, token => token is "L" or "R");
        if (side < 0)
            return null;
        tokens[side] = tokens[side] == "L" ? "R" : "L";
        return string.Join('_', tokens);
    }

    // How much farther than the nearest body bone a named one may lie from the vertices it moves, in metres.
    const float NameTolerance = 0.1f;

    /// <summary>The centre of the vertices a palette slot moves, weighted by how much; null when it moves none.</summary>
    static Vector3? VertexCentre(DrawableGeometry geometry, int slot)
    {
        int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
        if (weights < 0 || slots < 0)
            return null;
        var positions = geometry.Positions();
        Vector3 sum = Vector3.Zero;
        float total = 0;
        for (int i = 0; i < geometry.VertexCount; i++)
            for (int k = 0; k < 4; k++)
            {
                int at = i * geometry.Stride;
                if (geometry.Vertices[at + slots + k] == slot && geometry.Vertices[at + weights + k] is > 0 and var weight)
                {
                    sum += positions[i] * weight;
                    total += weight;
                }
            }
        return total == 0 ? null : sum / total;
    }

    static float DistanceToSegment(Vector3 point, Vector3 start, Vector3 end)
    {
        var line = end - start;
        float length = line.LengthSquared();
        float t = length > 0 ? Math.Clamp(Vector3.Dot(point - start, line) / length, 0, 1) : 0;
        return Vector3.Distance(point, start + line * t);
    }

    /// <summary>
    /// Body bones a garment bone's name points at, most likely first: <c>GM_U01_C_Spine3_LB</c> lies on
    /// <c>SKEL_Spine3</c>, <c>GM_L01_R_Thigh02_CF</c> on <c>SKEL_R_Thigh</c>, <c>GM_U01_L_Delt_F</c> on
    /// <c>SKEL_L_UpperArm</c>. Empty when the name says nothing.
    /// </summary>
    public static IReadOnlyList<string> ProxyNames(string? boneName)
    {
        if (boneName == null)
            return [];
        var tokens = boneName.Split('_');
        int sideAt = Array.FindIndex(tokens, token => token is "L" or "R" or "C");
        if (sideAt < 0 || sideAt + 1 >= tokens.Length)
            return [];
        string side = tokens[sideAt];
        string part = tokens[sideAt + 1];
        string segment = part.TrimEnd("0123456789".ToCharArray());
        int number = int.TryParse(part.AsSpan(segment.Length), out int value) ? value : 0;
        string limb(string bone) => side == "C" ? "" : $"SKEL_{side}_{bone}";
        string[] names = segment.ToLowerInvariant() switch
        {
            "spine" => [$"SKEL_Spine{number}", "SKEL_Spine_Root"],
            "neck" => [$"SKEL_Neck{number}", "SKEL_Neck0"],
            "pelvis" or "hip" or "hips" => ["SKEL_Pelvis"],
            "head" => ["SKEL_Head"],
            "thigh" or "thighbutt" or "butt" => [limb("Thigh"), "SKEL_Pelvis"],
            "knee" or "calf" or "shin" => [limb("Calf")],
            "foot" or "ankle" or "heel" => [limb("Foot")],
            "toe" or "hitoe" or "midtoe" or "lotoe" => [limb("Toe0"), limb("Foot")],
            "shoelace" or "lace" or "sole" => [limb("Foot")],
            "delt" or "upperarm" or "bicep" or "shoulder" or "armpit" => [limb("UpperArm"), limb("Clavicle")],
            "elbow" or "forearm" => [limb("Forearm")],
            "wrist" or "hand" => [limb("Hand")],
            "trap" or "clavicle" => side == "C" ? ["SKEL_Neck0", "SKEL_Spine5"] : [limb("Clavicle")],
            _ => [],
        };
        return names.Where(name => name.Length > 0).ToArray();
    }
}
