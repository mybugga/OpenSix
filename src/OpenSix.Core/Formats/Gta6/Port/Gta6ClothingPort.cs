using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>What a clothing port is told.</summary>
public sealed class Gta6ClothingOptions
{
    /// <summary>The pack's name; the names of everything it adds start with it.</summary>
    public string Name { get; set; } = "";
    /// <summary>Its name in menus; null for one made from <see cref="Name"/>.</summary>
    public string? Label { get; set; }
    /// <summary><c>jason</c>, <c>lucia</c>, <c>male</c> or <c>female</c>: whom it is fitted to. Null: by the mod's folder names, else Jason.</summary>
    public string? Wearer { get; set; }
    /// <summary>What it is worn as (<see cref="Gta6ClothingPort.Kinds"/>), when its slot doesn't say.</summary>
    public string? Kind { get; set; }
    /// <summary>The GTA VI part to model it on; null for the one nearest its shape.</summary>
    public string? Donor { get; set; }
    /// <summary>
    /// Null adds the garment as a new one. A part's name makes it take that garment's place, in all its colours; empty, the
    /// place of what the wearer has on by default.
    /// </summary>
    public string? Replace { get; set; }
    /// <summary>Only these drawables of the mod (<c>uppr_004_u</c>); all when empty.</summary>
    public List<string> Only { get; set; } = [];
    /// <summary>Keep the bare skin the mod brings (<see cref="Gta6GarmentSkin"/>).</summary>
    public bool KeepSkin { get; set; }
    /// <summary>
    /// Whether the garment takes its donor's body masks, which mark the skin it covers: too large a mask marks bare skin
    /// covered. Null: when a top or trousers cover about what the donor covers.
    /// </summary>
    public bool? DonorMasks { get; set; }
    /// <summary>Use the mod's own normal maps rather than the game's plain one.</summary>
    public bool OwnNormals { get; set; } = true;
    /// <summary>Largest side of a colour map.</summary>
    public int MaxTexture { get; set; } = 2048;
    /// <summary>Told of each garment's steps; stops the port by throwing <see cref="OperationCanceledException"/>.</summary>
    public Action<Gta6PortStage>? Watch { get; set; }
}

/// <summary>
/// Ports GTA V clothes into GTA VI: tops, trousers, shoes, hair, hats, glasses and other props, each as a pack
/// (<see cref="Gta6ModelPack"/>) that <see cref="Gta6AddonInstaller"/> puts in the mods folder beside the peds. A garment
/// becomes a new part, fitted from GTA V's body to GTA VI's (<see cref="Gta6PedRetarget"/>; no Blender) and drawn by the
/// legacy peds' template, which shows a colour map as it is. Each of its colours becomes a kit of the shared kit library
/// (<see cref="Gta6ClothingKits"/>), which anyone can wear, or takes over the kits of a garment the game has.
/// </summary>
public static class Gta6ClothingPort
{
    /// <summary>A sort of garment: the GTA V slots it comes from, the kit categories it is worn in, and the parts to model it on.</summary>
    sealed record Sort(string Kind, string[] Slots, string[] Categories, string[] Male, string[] Female, string? Anchor = null, float? Clearance = null, bool Head = false, bool Shoes = false)
    {
        /// <summary>Whether it hangs on the body's skin; the rest sits on one bone (hats, watches) or by itself (hair, bags).</summary>
        public bool FollowsSkin => Anchor == null && !Head && Slots.Length > 0;

        /// <summary>Whether it sits on the face, by the nose, and whether on the top of the head.</summary>
        public bool OnFace => Kind is "glasses" or "mask" or "earrings";
        public bool OnCrown => Kind is "hat" or "hair" or "headphones";

        /// <summary>Whether it hangs on the shoulders by straps.</summary>
        public bool OnShoulders => Kind is "vest" or "bag";
    }

    static readonly Sort[] Sorts =
    [
        new("top", ["uppr", "jbib"], ["TSHIRTS", "shirts", "Hoodies", "jackets", "0x3F50F104", "0x690FFEE0"],
            ["player_story000_01_tshirtcrewneck_mr1_001_slim_cc_un_short_full", "tshirtsports_mr1_001_loose_cc_un_short_full", "tshirtcrewneck_mr1_000_slim_cc_un_long_full",
                "tanktopcasual_mr1_001_regular_un_full", "sweatshirtcrewneck_mr1_003_disheveled_cc_un_long_full", "hoodiepullover_mr1_003_regular_c_hd_long_full",
                "shirtcasual_mr1_001_slim_c_oc_un_long_full", "jackettrack_mr1_004_slim_c_hl_long_full"],
            ["tshirtscoop_fr1_000_slim_cc_un_short_full", "tshirtvneck_fr1_000_regular_cc_un_short_full", "tanktopcasual_fr1_001_regular_un_full",
                "tshirtcrop_fr1_001_slim_cc_un_long_full", "player_story000_00_sweatshirtcrewneck_fr1_000_loose_cc_un_long_full", "hoodiepullover_fr1_000_slim_c_hd_long_full",
                "player_story000_00_shirtcrop_fr1_002_regular_c_oc_un_long_full", "jackettrack_fr1_001_regular_o_hl_long_full"]),
        new("bottom", ["lowr"], ["pants", "shorts", "skirts"],
            ["pantsjeans_mr1_001_slim_lw_long_full", "pantschinos_mr1_001_loose_hw_long_full", "pantstrack_mr1_001_regular_lw_long_full", "pantscargo_mr1_005_slim_mw_mid_full",
                "shortscargo_mr1_009_regular_lw_long_full", "shortschinos_mr1_002_slim_mw_high_full"],
            ["pantsjeans_fr1_000_slim_mw_long_full", "pantscargo_fr1_003_regular_mw_long_full", "pantstrack_fr1_002_regular_mw_long_full", "pantsleggings_fr1_001_slim_mw_mid_full",
                "shortscargo_fr1_005_regular_mw_mid_full", "shortsjeans_fr1_008_disheveled_hw_high_full"]),
        new("shoes", ["feet"], ["shoes", "boots"],
            ["shoessneakers_mr1_050_mid_fh_full", "shoesmoccasin_mr1_001_low_fh_full", "bootsankle_mr1_000_mid_fh_full", "bootscowboy_mr1_001_calf_fh_full"],
            ["shoessneakers_fr1_016_low_fh_full", "shoesmoccasin_fr1_001_low_fh_full", "bootsankle_fr1_003_mid_hh_full", "bootscowboy_fr1_002_calf_mh_full"], Shoes: true),
        new("hair", ["hair"], ["hair"],
            ["hairbuzzcut_mr1_000_straight_l02_non_non_n_full", "hairbob_mr1_022_straight_l03_non_non_m_full", "hairbob_mr1_000_wavy_l07_non_sm_m_full"],
            ["hairbob_fr1_001_straight_l05_non_sm_n_full", "hairbob_fr1_006_wavy_l06_non_sl_m_full", "hairbun_fr1_004_wavy_l06_non_non_m_full"], Clearance: 0.002f, Head: true),
        new("hat", ["p_head"], ["hats", "Helmets"],
            ["hatcapcasual_mr1_000_regular_ws00_full", "hatbeanie_mr1_001_regular_ws00_full", "hatcowboy_mr1_006_large_ws00_full", "helmetmotor_mr1_000_regular_ws00_full"],
            ["hatcapcasual_fr1_001_regular_ws00_full", "hatbeanie_fr1_000_regular_ws00_full", "hatcowboy_fr1_001_regular_ws00_full"], "SKEL_Head", 0.006f, true),
        new("glasses", ["p_eyes"], ["shades", "0xAA762282"],
            ["shadesaviators_mr1_001_regular_ws00_full", "specsrectangle_mr1_003_regular_ws00_full"],
            ["shadeswrap_fr1_007_regular_ws00_full", "specsrectangle_fr1_003_regular_ws00_full"], "SKEL_Head", 0.001f, true),
        new("earrings", ["p_ears"], ["0x1B2AE76C", "0xCC2298F7"], ["piercinginvearlobeshoop_mr1_000_regular_base_full"], ["piercingshoop_fr1_003_ear_c_ws00_full"], "SKEL_Head"),
        new("watch", ["p_lwrist"], ["WATCHES"], ["watchcasual_mr1_001_regular_ws00_full"], ["s01_watchsmart_fr1_000_regular_ws00_full"], "SKEL_L_Hand", 0.002f),
        new("mask", ["berd"], ["masks"], ["maskstactical_mr1_000_fc_un_full", "wrapbandana_mr1_000_regular_ws00_full"],
            ["maskstactical_fr1_000_fc_un_full", "wrapbandana_fr1_000_regular_ws00_full"], Clearance: 0.003f, Head: true),
        new("gloves", ["hand"], ["GLOVES"], ["glovestactical_mr1_000_regular_short_full"], ["glovestactical_fr1_000_regular_short_full"], Clearance: 0.003f),
        new("necklace", ["teef"], ["0x284F1925"], ["necklacechain_mr1_000_regular_ws03_full"], ["necklacechain_fr1_012_regular_ws02_full"], Clearance: 0.003f),
        new("headphones", [], ["Headphones"], ["headphonesover_mr1_000_regular_ws00_full"], ["headphonesover_fr1_000_regular_ws00_full"], "SKEL_Head", 0.003f, true),
        new("bracelet", ["p_rwrist"], ["Bracelets"], ["braceletchain_mr1_006_regular_ws00_full"], ["braceletchain_fr1_001_regular_ws00_full"], "SKEL_R_Hand", 0.002f),
        new("vest", ["task"], ["0xAC641C9A", "vests"], ["gilettactical_mr1_000_regular_c_full"], ["gilettactical_fr1_000_regular_c_full"]),
        new("bag", [], ["0x36F78B53"], ["bagstrapbackpack_mr1_000_regular_ws00_full"], ["bagstrapbackpack_fr1_000_regular_ws00_full"]),
    ];

    /// <summary>The head things are fitted to.</summary>
    internal static string HeadOf(bool female) => female ? "player_story000_00_head_fr1_lat_000_m" : "player_story000_01_head_mr1_cau_000_m";

    /// <summary>What a garment can be worn as.</summary>
    public static readonly IReadOnlyList<string> Kinds = [.. Sorts.Select(s => s.Kind)];

    // How much of a piece of the head has to be covered for it to be hidden: the game's full masks cover nearly all they hide
    // by this much, its half masks at most half of the pieces round the eyes. A piece too few hidden doesn't show, one too many does.
    const float HiddenHead = 0.95f;
    // A garment that covers this much of the skin its donor covers takes its body masks: a loose shirt 0.91 and jeans 0.95 of
    // theirs do, and look right with them; a crop top has 0.80 of a cropped shirt's, the loose shirt 0.74 of a long-sleeved top's.
    const float MaskShare = 0.85f, MaskDoubt = 0.06f;
    // The donors of the garments tried so far lie within 0.09 of them (metres, by the corners of their boxes).
    const float FarDonor = 0.2f;
    // Heads lie within 5 cm of each other on their bones; further apart, the mod's is no head as others are (a helmet, an alien).
    const float FarHead = 0.1f;

    // The template embeds the colour map too; the kit's is the one worn, so a smaller copy will do there.
    const int EmbeddedTexture = 1024;

    /// <summary>A pack name made from a mod's file name (<c>b8474d-loose_shirt.rar</c> -> <c>loose_shirt</c>).</summary>
    public static string PackName(string source)
    {
        string name = Regex.Replace(Path.GetFileNameWithoutExtension(source.TrimEnd('\\', '/')), "^[0-9a-f]{6}-", "");
        name = Gta6PortSource.ModelName(name);
        return name.Length == 0 ? "clothing" : Gta6AddonInstaller.SharedGroups.Contains(name) ? name + "_pack" : name;
    }

    /// <summary>Builds a pack from a GTA V clothing mod; gives what was done, line by line.</summary>
    public static IReadOnlyList<string> Build(string source, Gta6ClothingOptions options, string gameFolder, Rpf9Keys keys, string work, string packPath, GtaVKeys? gtavKeys = null)
    {
        var log = new List<string>();
        Directory.CreateDirectory(work);
        var garments = Gta6ClothingSource.Read(source, work, gtavKeys, log);
        if (options.Only.Count > 0)
            garments = [.. garments.Where(g => options.Only.Contains(g.Name, StringComparer.OrdinalIgnoreCase))];
        if (options.Name.Length == 0)
            options.Name = PackName(source);
        if (Gta6AddonInstaller.SharedGroups.Contains(options.Name))
            throw new InvalidOperationException($"A pack can't be named {options.Name}: choose another name (--name).");
        if (garments.Count == 0)
            throw new InvalidDataException(string.Join(" ", [$"No garment was found in {Path.GetFileName(source)}.", .. log]));

        var manifest = new Gta6PackManifest { Format = 2, Name = options.Name, Donor = "" };
        manifest.Options.Name = options.Name;
        manifest.Options.Source = Path.GetFileName(source.TrimEnd('\\', '/'));
        var files = new Dictionary<string, byte[]>();
        var builder = new Builder(options, gameFolder, keys, manifest, files, log);
        // Folders of a mod can each hold a uppr_000_u: the second of a name gets a number.
        var taken = new HashSet<string>();
        foreach (var garment in garments)
        {
            string name = garment.Name;
            for (int n = 2; !taken.Add(name); n++)
                name = $"{garment.Name}_{n}";
            builder.Add(garment, name);
        }
        if (manifest.Garments.Count == 0)
            throw new InvalidDataException(string.Join(" ", ["Nothing of the mod could be ported.", .. log]));
        Gta6ModelPack.Write(packPath, manifest, files);
        log.Add($"{manifest.Garments.Count} garment(s) in {manifest.Garments.Sum(g => g.Colours.Count)} colour(s) packed into {packPath}.");
        return log;
    }

    /// <summary>What Lucia wears beneath her tops.</summary>
    internal const string Underwear = "player_story000_00_brabustier_fr1_000_large_ws00_full";

    /// <summary>
    /// Whether a top has cloth over all the front of the chest pieces of what is worn beneath it. The game's closed shirts do and
    /// hide those pieces; its open shirts leave 3 or 4 % free and don't. Some of its sleeveless tops cover them and hide nothing;
    /// a ported one hides them all the same, or they could come out through its cloth.
    /// </summary>
    internal static bool CoversChest(Gta6Drawable top, Gta6Drawable underwear)
    {
        const float covered = 0.98f;
        ReadOnlySpan<byte> chest = [2, 7];
        var fronts = new List<(Vector3, Vector3)>();
        foreach (var geometry in MostDetailed(underwear))
            if (geometry.Normals() is { } normals && underwear.Pieces.TryGetValue(geometry, out var pieces))
            {
                var positions = geometry.Positions();
                for (int v = 0; v < positions.Length; v++)
                    if (normals[v].Y < -0.5f && chest.Contains(pieces[v]))
                        fronts.Add((positions[v], normals[v]));
            }
        return Gta6PedPartConverter.Covered([.. MostDetailed(top).Select(g => ((IReadOnlyList<Vector3>)[.. g.Positions()], (IReadOnlyList<int>)[.. g.Indices.Select(i => (int)i)]))], fronts) > covered;
    }

    /// <summary>The numbered pieces of a head that a thing worn on it covers, so that they may be hidden under it.</summary>
    internal static List<int> CoveredHead(Gta6Drawable worn, Gta6Drawable head) =>
        [.. HeadCover(worn, head).Where(piece => piece.Share >= HiddenHead).Select(piece => piece.Piece).Order()];

    /// <summary>How much of each piece of a head has a thing worn on it over it.</summary>
    internal static IEnumerable<(int Piece, float Share)> HeadCover(Gta6Drawable worn, Gta6Drawable head)
    {
        var places = new List<(Vector3, Vector3)>();
        var numbers = new List<int>();
        foreach (var geometry in MostDetailed(head))
            if (geometry.Normals() is { } normals && head.Pieces.TryGetValue(geometry, out var pieces))
            {
                places.AddRange(geometry.Positions().Zip(normals));
                numbers.AddRange(pieces.Select(piece => (int)piece));
            }
        var cover = Gta6PedPartConverter.CoverOf([.. MostDetailed(worn).Select(g => ((IReadOnlyList<Vector3>)g.Positions(), (IReadOnlyList<int>)[.. g.Indices.Select(i => (int)i)]))], places);
        return numbers.Select((piece, i) => (Piece: piece, Covered: cover[i] != Gta6PedPartConverter.Cover.None))
            .GroupBy(at => at.Piece).Select(piece => (piece.Key, piece.Count(at => at.Covered) / (float)piece.Count()));
    }

    internal static List<DrawableGeometry> MostDetailed(Gta6Drawable drawable) => drawable.Model.Lods.First(lod => lod.Count > 0);

    /// <summary>Whether a garment is fitted to a woman, and whether that is only a guess: nothing given, and the mod's folders don't say.</summary>
    internal static (bool Female, bool Guessed) WearerOf(string? given, bool? named) =>
        given != null ? (given is "lucia" or "female", false) : (named ?? false, named == null);

    /// <summary>The hash a garment's kit is worn by.</summary>
    public static uint KitHash(string kit) => GtaHash.Joaat(kit);

    sealed class Builder(Gta6ClothingOptions options, string gameFolder, Rpf9Keys keys, Gta6PackManifest manifest, Dictionary<string, byte[]> files, List<string> log)
    {
        readonly Dictionary<bool, Gta6Skeleton> bodies = [];
        readonly Dictionary<(bool, bool), IReadOnlyList<DrawableGeometry>> skins = [];
        readonly Dictionary<bool, Gta6BodySkin> bodySkins = [];
        readonly Dictionary<string, (byte[] Data, ulong Flags, uint Kind)?> parts = [];
        readonly Dictionary<string, Gta6Drawable> drawables = [];
        readonly Dictionary<string, Skeleton?> peds = [];
        readonly Gta6PortWatch? watch = options.Watch is { } told ? new(told, log) : null;

        public void Add(Gta6SourceGarment garment, string name)
        {
            var sort = options.Kind is { } kind ? Sorts.FirstOrDefault(s => s.Kind == kind) ?? throw new InvalidOperationException($"{kind} is no sort of garment ({string.Join(", ", Kinds)}).")
                : Sorts.FirstOrDefault(s => s.Slots.Contains(garment.Slot));
            bool byPlace = options.Kind == null && Gta6ClothingPlace.SaysLittle(garment.Slot);
            if (sort == null && !byPlace)
            {
                log.Add($"{garment.Name}: {garment.Slot} is not a slot of clothes with a place in GTA VI; left out (choose one with --as).");
                return;
            }
            var (female, guessed) = WearerOf(options.Wearer, garment.Female);
            var source = Drawable.LoadAll(File.ReadAllBytes(garment.File), Path.GetFileName(garment.File)) is [var first, ..] ? first
                : throw new InvalidDataException($"{Path.GetFileName(garment.File)} holds no drawable.");
            if (garment.Colours.Count == 0)
            {
                log.Add($"{garment.Name}: left out, its colours are missing: there is no {Gta6ClothingSource.ColourFileName(garment.Name)} beside it" +
                    $"{(source.Shaders.Select(s => s.DiffuseTexture).FirstOrDefault(t => t != null) is { } texture ? $" (its mesh shows {texture})" : "")}. Put that file beside the .ydd and port it again.");
                return;
            }
            var geometries = source.Lods.FirstOrDefault(lod => lod.Count > 0)?.ToList() ?? [];
            if (geometries.Count == 0)
            {
                log.Add($"{garment.Name}: it has no mesh; left out.");
                return;
            }
            var skeleton = PedBindPose.Complete(source.Skeleton, PedOf(garment));
            var doubts = new List<string>();
            if (byPlace)
                sort = ByPlace(garment, Gta6ClothingPlace.Of(geometries, source.Shaders, skeleton, garment.Slot), doubts);
            if (sort == null)
                return;
            Matrix4x4? placement = null;
            if (garment.IsProp && sort.Anchor is { } anchor)
            {
                // A prop is modelled in the space of the bone it hangs on.
                int bone = skeleton.Bones.FindIndex(b => string.Equals(b.Name, anchor, StringComparison.OrdinalIgnoreCase));
                foreach (var geometry in geometries.Where(g => g.OffsetOf(1) < 0 || g.OffsetOf(2) < 0))
                    geometry.RigidBoneIndex = bone;
                placement = skeleton.Bones[bone].Global;
            }

            var maps = Colours(garment, source, geometries, name);
            watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Read, [geometries], maps.Shown([.. Enumerable.Range(0, geometries.Count)])));
            int triangles = geometries.Sum(g => g.Indices.Length);
            geometries = Trim(garment, source, geometries, maps.OfGeometry, skeleton, sort, out var kept);
            if (geometries.Count == 0)
            {
                log.Add($"{garment.Name}: nothing is left of it without the bare skin; left out.");
                return;
            }
            if (geometries.Sum(g => g.Indices.Length) != triangles)
                watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Trimmed, [geometries], maps.Shown(kept)));
            var looks = maps.Finish(kept, ref geometries, options.MaxTexture);
            watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Coloured, [geometries], [.. looks.Select(look => Gta6PortWatch.Look(look.Letter, [look.Texture]))]));

            if (!bodies.TryGetValue(female, out var body))
                bodies[female] = body = Gta6PedAssembly.LoadBodySkeleton(gameFolder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
            if (guessed)
                doubts.Add("the mod doesn't say whom it is made for: fitted to Jason as a guess (--for lucia if it is a woman's)");
            var shift = sort.OnFace || sort.OnCrown ? OntoHead(garment, sort, skeleton, body, female, doubts) : Vector3.Zero;
            string donor = options.Donor ?? Nearest(female ? sort.Female : sort.Male, geometries, skeleton, body, placement, shift, doubts);
            string? replaces = options.Replace switch { null => null, "" => WornByDefault(female, sort), var chosen => chosen };
            string part = $"{manifest.Name}__{name}";
            var shown = looks[0].Texture with { Name = $"{part}_a" };
            var mesh = new Drawable { Name = part, Skeleton = skeleton, BoundsMin = source.BoundsMin, BoundsMax = source.BoundsMax };
            mesh.Lods[0].AddRange(geometries);
            var fitting = new Gta6PedPartConverter.Fitting(mesh);
            string archive;
            try
            {
                archive = BuildLevels(part, donor, fitting, skeleton, body, placement, shift, sort, female, shown,
                    reached: watch == null ? null : (step, mesh) =>
                        watch.Try(name, () => watch.Reached(name, step, [Gta6PortWatch.Geometries(mesh.Positions, mesh.Normals, mesh.TexCoords, mesh.Triangles)])));
            }
            catch (Gta6PedPartConverter.PartTooLargeException e)
            {
                log.Add($"{garment.Name}: {e.Message} Left out.");
                return;
            }
            watch?.Try(name, () => watch.Reached(name, Gta6PortStep.Finished,
                Levels.Where(level => drawables.ContainsKey(part + level)).Select(level => MostDetailed(drawables[part + level]))));
            string? under = sort.Kind == "top" ? $"{part}_under" : null;
            if (under != null)
                BuildLevels(under, donor, fitting, skeleton, body, placement, shift, sort, female, shown, under: true);
            bool overUnderwear = female && sort.Kind == "top" && CoversUnderwear(part);
            if (overUnderwear)
                log.Add($"{garment.Name}: closed over the chest; underwear beneath it is hidden, as under the game's own closed tops.");
            bool masks = options.DonorMasks ?? CoversAsDonor(garment.Name, part, donor, sort, female, doubts);
            string? normal = options.OwnNormals && maps.Single ? Normal(garment, part, archive) : null;
            var colours = new List<Gta6PackColour>();
            string label = options.Label ?? Title(manifest.Name);
            if (taken++ > 0)
                label += $" {taken}";
            foreach (var look in looks)
            {
                string albedo = $"{part}_{look.Letter}";
                AddTexture(albedo, look.Pixels, look.Width, look.Height, false, archive);
                colours.Add(new Gta6PackColour($"{part}_{look.Letter}", looks.Count > 1 ? $"{label} {look.Letter.ToUpperInvariant()}" : label, albedo, normal));
            }
            manifest.Garments.Add(new Gta6PackGarment(part, label, sort.Kind, female ? "female" : "male", donor, replaces, colours, under, masks, overUnderwear,
                sort.Head && sort.Kind != "hair" ? CoveredHead(DrawableOf(part), DrawableOf(HeadOf(female))) : null));
            log.Add($"{garment.Name}: a {sort.Kind} for {(female ? "women" : "men")} modelled on {donor}, {colours.Count} colour(s)" + (replaces != null ? $", in place of {replaces}." : "."));
            Check(garment.Name, part, masks ? donor : null, sort, female, body, doubts);
        }

        // The sort of a garment whose slot doesn't tell it; null when it is nothing to wear.
        Sort? ByPlace(Gta6SourceGarment garment, Gta6ClothingPlace.Found found, List<string> doubts)
        {
            if (found.Kind == null)
            {
                log.Add($"{garment.Name}: {found.Nothing}; left out (choose a kind with --as).");
                return null;
            }
            log.Add($"{garment.Name}: taken for a {found.Kind} by where it sits on the body, as its slot ({garment.Slot}) doesn't tell (--as decides it).");
            if (found.Or != null)
                doubts.Add($"by where it sits it is more likely a {found.Kind} than a {found.Or}, but not surely (--as {found.Or} if it is one)");
            return Sorts.First(s => s.Kind == found.Kind);
        }

        // The skeleton of the ped a garment was made for, when the mod brings that ped.
        Skeleton? PedOf(Gta6SourceGarment garment)
        {
            if (garment.Ped is not { } file)
                return null;
            if (peds.TryGetValue(file, out var ped))
                return ped;
            try
            {
                ped = Drawable.LoadAll(File.ReadAllBytes(file), Path.GetFileName(file)).Select(d => d.Skeleton).FirstOrDefault(s => s is { Bones.Count: > 0 });
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or IndexOutOfRangeException or ArgumentException)
            {
                log.Add($"{Path.GetFileName(file)}: the ped's skeleton could not be read ({error.Message}); GTA V's usual one is taken.");
            }
            if (ped != null && PedBindPose.HasOwnPose(ped))
                log.Add($"{Path.GetFileName(file)}: this ped is modelled in a pose or size of its own; its clothes are moved from there.");
            return peds[file] = ped;
        }

        // Whether the garment covers about the skin its donor covers, so the donor's body masks fit it.
        bool CoversAsDonor(string name, string part, string donor, Sort sort, bool female, List<string> doubts)
        {
            if (sort.Kind is not ("top" or "bottom"))
                return false;
            float share = Gta6ClothingCheck.CoversSkinOf(DrawableOf(part), DrawableOf(donor), BodySkin(female));
            log.Add($"{name}: covers {share:P0} of the skin {donor} covers; its marks for covered skin are {(share > MaskShare ? "taken over" : "not taken over")} (--donor-masks and --no-donor-masks decide it).");
            if (MathF.Abs(share - MaskShare) < MaskDoubt)
                doubts.Add($"whether those marks fit was a close call ({share:P0}, the limit is {MaskShare:P0}): bare skin that looks wrong near the edges of the garment would be the sign");
            return share > MaskShare;
        }

        // What can be told of the result, and what only the game shows.
        void Check(string name, string part, string? hides, Sort sort, bool female, Gta6Skeleton body, List<string> doubts)
        {
            var unmeasured = new List<string>();
            var geometries = MostDetailed(DrawableOf(part));
            var positions = geometries.SelectMany(g => g.Positions()).ToList();
            int first = 0;
            var triangles = new List<int>();
            foreach (var geometry in geometries)
            {
                triangles.AddRange(geometry.Indices.Select(index => first + index));
                first += geometry.VertexCount;
            }
            if (Gta6ClothingCheck.Misplaced(sort.Kind, positions, triangles, [.. Skin(female, head: false).SelectMany(g => g.Positions())],
                    [.. Skin(female, head: true).SelectMany(g => g.Positions())]) is { } misplaced)
                doubts.Add(misplaced);
            if (sort is { FollowsSkin: true, Shoes: false })
            {
                var report = Gta6ClothingCheck.Of(DrawableOf(part), BodySkin(female), body, hides != null ? DrawableOf(hides) : null);
                doubts.AddRange(report.Found);
                unmeasured.AddRange(report.Unmeasured);
            }
            else
                unmeasured.Add("the fit (it is measured for clothes on the skin only)");
            unmeasured.Add("shading, colours and how it moves");
            log.AddRange(doubts.Select(doubt => $"{name}: look at this: {doubt}."));
            log.Add($"{name}: {(doubts.Count > 0 ? $"{doubts.Count} thing(s) to look at in the game" : "nothing found wrong in what was measured")}; not measured: {string.Join("; ", unmeasured)}.");
        }

        int taken;

        // A part's geometry addresses 65,536 vertices; the fitting and the coarser levels need no more than this.
        const int MostCutVertices = 40000;

        // Bare skin and see-through triangles out. Gives which geometries are left.
        List<DrawableGeometry> Trim(Gta6SourceGarment garment, Drawable source, List<DrawableGeometry> geometries, Func<int, (byte[] Pixels, int Width, int Height)> map,
            Skeleton skeleton, Sort sort, out List<int> kept)
        {
            var dressed = new List<(int Index, DrawableGeometry Geometry, (byte[], int, int)? Map)>();
            int skin = 0, total = 0;
            for (int i = 0; i < geometries.Count; i++)
            {
                var geometry = geometries[i];
                total += geometry.Indices.Length / 3;
                var (pixels, width, height) = map(i);
                DrawableGeometry? left = geometry;
                // (Leather can have the colour of skin: gloves are searched only when they come in skin tones, as the name's r says.)
                bool mayBeSkin = sort.Kind is "top" or "bottom" || sort.Kind == "gloves" && Regex.IsMatch(garment.Name, @"_r(_\d+)?$");
                if (!options.KeepSkin && mayBeSkin && !garment.IsProp)
                {
                    (left, int dropped) = Gta6GarmentSkin.Cut(geometry, skeleton, pixels, width, height);
                    skin += dropped;
                }
                bool seeThrough = geometry.ShaderIndex >= source.Shaders.Count || geometry.ShaderIndex < 0 || Gta6PortColours.MaySeeThrough(source.Shaders[geometry.ShaderIndex].NameHash);
                if (left != null)
                    dressed.Add((i, left, seeThrough && Gta6AddonParts.AnyClear(pixels) ? (pixels, width, height) : null));
            }
            var cut = Gta6AlphaCut.Cut([.. dressed.Select(d => (d.Geometry, d.Map))], MostCutVertices);
            var result = cut.OfType<DrawableGeometry>().ToList();
            kept = [.. dressed.Where((_, i) => cut[i] != null).Select(d => d.Index)];
            int cutFrom = dressed.Where(d => d.Map != null).Sum(d => d.Geometry.Indices.Length / 3), cutTo = cut.Where((_, i) => dressed[i].Map != null).Sum(g => (g?.Indices.Length ?? 0) / 3);
            if (skin > 0)
                log.Add($"{garment.Name}: {skin:N0} of {total:N0} triangles are the wearer's bare skin in GTA V; left out, as GTA VI draws its own.");
            if (cutFrom > 0)
                log.Add($"{garment.Name}: {cutFrom:N0} triangles cut along the see-through parts of its colour map ({cutTo:N0} left).");
            return result;
        }

        // How far a thing worn on the head is moved from where the head bone puts it: heads stand differently on that bone, so
        // the face it was made for is laid on the wearer's, nose on nose, or the crown on the crown. (Carl Johnson's nose is
        // 4 cm higher than those of GTA V's own: his glasses sat on Jason's forehead, 2026-12-23.)
        Vector3 OntoHead(Gta6SourceGarment garment, Sort sort, Skeleton skeleton, Gta6Skeleton body, bool female, List<string> doubts)
        {
            if (garment.Head is not { } file)
                return Vector3.Zero;
            List<Vector3> made;
            try
            {
                made = [.. Drawable.LoadAll(File.ReadAllBytes(file), Path.GetFileName(file))[0].Lods.First(lod => lod.Count > 0).SelectMany(g => g.Positions())];
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException or InvalidOperationException or IndexOutOfRangeException or ArgumentException)
            {
                doubts.Add($"the head it was made for ({Path.GetFileName(file)}) could not be read, so how high it sits is a guess");
                return Vector3.Zero;
            }
            var retarget = new Gta6PedRetarget(skeleton, body);
            (int, float)[] head = [(skeleton.Bones.FindIndex(b => string.Equals(b.Name, "SKEL_Head", StringComparison.OrdinalIgnoreCase)), 1)];
            var wearer = Skin(female, head: true).SelectMany(g => g.Positions()).ToList();
            if (Gta6HeadFit.Apart([.. made.Select(p => retarget.MapPosition(p, head))], wearer) is not var (face, crown) || face.Length() > FarHead || MathF.Abs(crown) > FarHead)
            {
                doubts.Add($"the head it was made for ({Path.GetFileName(file)}) is not shaped as others are, so how high it sits is a guess");
                return Vector3.Zero;
            }
            var shift = sort.OnFace ? face : new Vector3(0, 0, crown);
            log.Add($"{garment.Name}: moved {shift.Z * 100:+0.0;-0.0} cm up and {-shift.Y * 100:+0.0;-0.0} cm forward, from the head it was made for ({Path.GetFileName(file)}) onto the wearer's.");
            return shift;
        }

        // The donor whose box is nearest the garment's on the body: a long-sleeved top is modelled on a long-sleeved one.
        string Nearest(string[] candidates, List<DrawableGeometry> geometries, Skeleton skeleton, Gta6Skeleton body, Matrix4x4? placement, Vector3 shift, List<string> doubts)
        {
            var (low, high) = Gta6PedPartConverter.MappedBounds(geometries, skeleton, body, placement);
            (low, high) = (low + shift, high + shift);
            var (nearest, distance) = candidates.Where(c => Part(c) != null).Select(candidate =>
            {
                var points = MostDetailed(DrawableOf(candidate)).SelectMany(g => g.Positions()).ToList();
                return (Name: candidate, Distance: Vector3.Distance(low, points.Aggregate(new Vector3(float.MaxValue), Vector3.Min)) + Vector3.Distance(high, points.Aggregate(new Vector3(float.MinValue), Vector3.Max)));
            }).DefaultIfEmpty().MinBy(candidate => candidate.Distance);
            if (nearest == null)
                throw new InvalidDataException("None of the parts to model the garment on is in this game's packs.rpf.");
            if (distance > FarDonor)
                doubts.Add($"none of the game's parts it can be modelled on is near its shape ({nearest}, the nearest, is {distance * 100:F0} cm off; --donor names another)");
            return nearest;
        }

        // The part the wearer's default outfit has of this sort.
        string WornByDefault(bool female, Sort sort)
        {
            var categories = sort.Categories.Select(c => c.StartsWith("0x", StringComparison.Ordinal) ? uint.Parse(c[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : GtaHash.Joaat(c)).ToHashSet();
            string player = female ? "player_story000_00" : "player_story000_01";
            var worn = Gta6PedAssembly.OutfitParts(gameFolder, keys, player).Where(p => categories.Contains(p.Category)).ToList();
            var names = Rpf9Names.Shared();
            return worn.Select(p => names.Find(p.Drawable) is { } path ? Path.GetFileNameWithoutExtension(path) : $"0x{p.Drawable:X16}").FirstOrDefault()
                ?? throw new InvalidOperationException($"{(female ? "Lucia" : "Jason")} wears no {sort.Kind} by default: name the part to replace (--replace <part>).");
        }

        // A part's levels of detail by the end of their names.
        static readonly string[] Levels = ["", "+hi", "+lo"];

        string BuildLevels(string part, string donor, Gta6PedPartConverter.Fitting fitting, Skeleton skeleton, Gta6Skeleton body, Matrix4x4? placement, Vector3 shift, Sort sort,
            bool female, Texture diffuse, bool under = false, Action<Gta6PortStep, Gta6PedPartConverter.SourceMesh>? reached = null)
        {
            string legacy = Gta6PedAssembly.LegacyPedPart(female);
            string archive = Gta6PedAssembly.PartArchives(donor)[0];
            foreach (string level in Levels)
            {
                if (Part(donor + level) is null)
                    continue;
                var (data, flags, kind) = Part(legacy + level) ?? Part(legacy) ?? throw new InvalidDataException($"The legacy ped template {legacy} was not found.");
                var conversion = Gta6PedPartConverter.Convert(data, flags, kind, fitting.Source, skeleton, body, new Gta6PedPartOptions
                {
                    Fitting = fitting,
                    KeepToTemplateRegion = false,
                    // Shoes are set on the feet whole: pushed off the skin point by point, their lining tore from the outside.
                    FitOverTemplate = !sort.Shoes,
                    Shoes = sort.Shoes,
                    Top = sort.Kind == "top",
                    Bottom = sort.Kind == "bottom",
                    OnShoulders = sort.OnShoulders,
                    FitOverSkinOnly = true,
                    SkinClearance = sort.Clearance,
                    BodySurfaces = Skin(female, sort.Head),
                    TransferWeights = false,
                    SkinToFollow = sort.FollowsSkin ? BodySkin(female) : null,
                    Under = under,
                    GameFrames = true,
                    JoinVertices = true,
                    UniformTemplateElements = true,
                    SourcePlacement = placement,
                    Placement = shift != Vector3.Zero ? Matrix4x4.CreateTranslation(shift) : null,
                    Replaced = DrawableOf(donor + level),
                    Name = part,
                    Diffuse = diffuse,
                    Reached = reached,
                });
                var check = Gta6DrawableFile.Load(conversion.Data, conversion.ResourceFlags, conversion.Kind);
                if (check.Issues.Count > 0)
                    throw new InvalidDataException($"{part}{level}: the built part does not read back cleanly ({string.Join("; ", check.Issues)}).");
                drawables[part + level] = check.Drawables[0];
                string file = $"parts/{part}{level}.zdd";
                files[file] = conversion.Data;
                manifest.Parts.Add(new Gta6PackPart(archive, donor + level, file, conversion.ResourceFlags, conversion.Kind, conversion.Vertices, conversion.Triangles, part + level));
                if (level.Length == 0)
                    log.AddRange(conversion.Notes.Select(note => $"{part}: {note}"));
            }
            return archive;
        }

        bool CoversUnderwear(string part) => Part(Underwear) != null && CoversChest(DrawableOf(part), DrawableOf(Underwear));

        Gta6BodySkin BodySkin(bool female) => bodySkins.TryGetValue(female, out var known) ? known
            : bodySkins[female] = Gta6BodySkin.Of(Gta6PedAssembly.LoadBodySkinDrawables(gameFolder, keys, female));

        IReadOnlyList<DrawableGeometry> Skin(bool female, bool head)
        {
            if (skins.TryGetValue((female, head), out var known))
                return known;
            return skins[(female, head)] = !head ? Gta6PedAssembly.LoadBodySkin(gameFolder, keys, female)
                : DrawableOf(HeadOf(female)).Model.Lods.First(lod => lod.Count > 0);
        }

        (byte[] Data, ulong Flags, uint Kind)? Part(string name) =>
            parts.TryGetValue(name, out var known) ? known : parts[name] = Gta6PedAssembly.ExtractPart(gameFolder, keys, name);

        Gta6Drawable DrawableOf(string name)
        {
            if (drawables.TryGetValue(name, out var known))
                return known;
            var (data, flags, kind) = Part(name) ?? throw new InvalidDataException($"packs.rpf has no part {name}.");
            return drawables[name] = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        }

        string? Normal(Gta6SourceGarment garment, string part, string archive)
        {
            var (file, name) = Gta6AddonParts.NormalMapOf(garment.File);
            if (file == null)
                return null;
            var texture = Drawable.LoadAll(File.ReadAllBytes(file), Path.GetFileName(file))[0].EmbeddedTextures!.Textures.First(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!SameShape(texture, garment.Colours[0].Texture))
            {
                log.Add($"{garment.Name}: its normal map ({texture.Width}x{texture.Height}) is not made for its colour map ({garment.Colours[0].Texture.Width}x{garment.Colours[0].Texture.Height}); it gets a plain one.");
                return null;
            }
            string added = $"{part}_normal";
            var pixels = Gta6AddonParts.NormalPixels(texture);
            switch (Gta6NormalMap.GreenOf(pixels, texture.Width, texture.Height))
            {
                case Gta6NormalMap.Green.Up:
                    Gta6NormalMap.TurnGreen(pixels);
                    log.Add($"{garment.Name}: its normal map has green pointing up; turned for GTA VI.");
                    break;
                case Gta6NormalMap.Green.Unclear:
                    log.Add($"{garment.Name}: can't tell which way green points in its normal map; it is left as it is.");
                    break;
            }
            AddTexture(added, pixels, texture.Width, texture.Height, true, archive);
            return added;
        }

        // Mods made from another garment's .ydd can still carry that one's normal map: a crop top had the folds and buttons of
        // a shirt on it. Two maps of one garment are laid out alike, so they have the same proportions.
        static bool SameShape(Texture a, Texture b) => (long)a.Width * b.Height == (long)a.Height * b.Width;

        void AddTexture(string name, byte[] bgra, int width, int height, bool normal, string archive)
        {
            (bgra, width, height) = Gta6ModelPort.Fit(bgra, width, height, options.MaxTexture);
            string file = $"textures/{name}.bgra";
            files[file] = bgra;
            manifest.Textures.Add(new Gta6PackTexture(name, file, width, height, normal, normal ? 0xFFFF8080u : Gta6ModelPort.Average(bgra), archive));
        }

        static string Title(string name) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace('_', ' ').Trim());

        // ------------------------------------------------------------------ colours

        GarmentColours Colours(Gta6SourceGarment garment, Drawable source, List<DrawableGeometry> geometries, string name) => new(garment, source, geometries, name);
    }

    /// <summary>A colour of a garment ready for the pack: its letter, pixels, and the smaller texture the part embeds.</summary>
    sealed record Look(string Letter, byte[] Pixels, int Width, int Height, Texture Texture);

    /// <summary>
    /// The colour maps a garment's geometries show in each of its colours. Most show the garment's own; a geometry whose
    /// shader names another texture the mod has (buttons, a badge) shows that in every colour, the two side by side in one.
    /// </summary>
    sealed class GarmentColours
    {
        readonly Gta6SourceGarment garment;
        readonly string name;
        // Per geometry, the texture it shows in every colour; null for the garment's own.
        readonly List<Texture?> fixedMaps = [];
        readonly Dictionary<Texture, byte[]> decoded = new(ReferenceEqualityComparer.Instance);

        public GarmentColours(Gta6SourceGarment garment, Drawable source, List<DrawableGeometry> geometries, string name)
        {
            (this.garment, this.name) = (garment, name);
            var others = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (var texture in source.EmbeddedTextures?.Textures ?? [])
                others.TryAdd(Path.GetFileNameWithoutExtension(texture.Name), texture);
            foreach (string file in garment.Colours.Select(c => c.File).Distinct().Where(f => f.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase)))
                foreach (var texture in Gta6AddonParts.TextureFinder.Load(file))
                    others.TryAdd(Path.GetFileNameWithoutExtension(texture.Name), texture);
            var own = garment.Colours.Select(c => Path.GetFileNameWithoutExtension(c.Texture.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var geometry in geometries)
            {
                string? wanted = (uint)geometry.ShaderIndex < (uint)source.Shaders.Count ? source.Shaders[geometry.ShaderIndex].DiffuseTexture : null;
                fixedMaps.Add(wanted != null && !own.Contains(Path.GetFileNameWithoutExtension(wanted)) && !wanted.Contains("_diff_", StringComparison.OrdinalIgnoreCase)
                    && others.TryGetValue(Path.GetFileNameWithoutExtension(wanted), out var found) ? found : null);
            }
        }

        /// <summary>Whether the garment shows one colour map only (so its own normal map fits it).</summary>
        public bool Single => fixedMaps.Distinct().Count() == 1;

        byte[] Pixels(Texture texture) => decoded.TryGetValue(texture, out var known) ? known : decoded[texture] = Imaging.BcDecoder.DecodeToBgra(texture, 0);

        /// <summary>The map a geometry shows in the garment's first colour.</summary>
        public (byte[] Pixels, int Width, int Height) OfGeometry(int geometry)
        {
            var texture = fixedMaps[geometry] ?? garment.Colours[0].Texture;
            return (Pixels(texture), texture.Width, texture.Height);
        }

        /// <summary>The colours as the mod has them, with the map of each of the geometries.</summary>
        public IReadOnlyList<Gta6PortLook> Shown(List<int> geometries) =>
            [.. garment.Colours.Select(colour => Gta6PortWatch.Look(colour.Letter, geometries.Select(i => fixedMaps[i] ?? colour.Texture)))];

        /// <summary>Each colour's map for the geometries left (<paramref name="kept"/>), their UVs moved when several maps go into one.</summary>
        public IReadOnlyList<Look> Finish(List<int> kept, ref List<DrawableGeometry> geometries, int maxSize)
        {
            var maps = kept.Select(i => fixedMaps[i]).Distinct().ToList();
            var looks = new List<Look>();
            foreach (var colour in garment.Colours)
            {
                string texture = $"{name}_{colour.Letter}";
                if (maps.Count == 1)
                {
                    var only = maps[0] ?? colour.Texture;
                    var (pixels, width, height) = Gta6ModelPort.Fit(Pixels(only), only.Width, only.Height, maxSize);
                    looks.Add(new Look(colour.Letter, pixels, width, height, Embedded(texture, pixels, width, height)));
                    continue;
                }
                var atlas = Gta6PortColours.Build([.. maps.Select(m => m ?? colour.Texture)], maxSize, texture);
                if (looks.Count == 0)
                    geometries = [.. geometries.Select((g, i) => atlas.Cells[maps.IndexOf(fixedMaps[kept[i]])] is var cell ? Gta6PortColours.IntoCell(g, cell.Offset, cell.Scale) : g)];
                looks.Add(new Look(colour.Letter, atlas.Pixels, atlas.Width, atlas.Height, Embedded(texture, atlas.Pixels, atlas.Width, atlas.Height)));
            }
            return looks;
        }

        static Texture Embedded(string name, byte[] bgra, int width, int height)
        {
            (bgra, width, height) = Gta6ModelPort.Fit(bgra, width, height, EmbeddedTexture);
            // Whole blocks, and powers of two as the template's own maps are.
            int w = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, width)), h = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, height));
            if (w != width || h != height)
                bgra = Gta6AddonParts.Resize(bgra, width, height, w, h);
            var solid = (byte[])bgra.Clone();
            for (int i = 3; i < solid.Length; i += 4)
                solid[i] = 255;
            return Imaging.TextureEncoder.Encode(name, w, h, solid, TextureFormat.DXT1, Math.Max(1, BitOperations.Log2((uint)Math.Min(w, h)) - 1));
        }
    }
}
