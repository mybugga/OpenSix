using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An installed addon weapon.</summary>
public sealed class Gta6WeaponAddon
{
    /// <summary>Its weapon info's name (<c>WEAPON_*</c>), as the GTA V mod names it.</summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// The GTA VI weapon it is made from (<c>WEAPON_PISTOL_SERVICE</c>...): the most like it of its kind with room. It keeps it
    /// when it is installed again, as long as there is room.
    /// </summary>
    public string Donor { get; set; } = "";
    /// <summary>The donor the user gave (--donor), which it is always made from; null to take one of its kind.</summary>
    public string? ChosenDonor { get; set; }
    public string DisplayName { get; set; } = "";
    /// <summary>Its place in the weapon wheel's order (its slot's).</summary>
    public int Order { get; set; }
    public float? Range { get; set; }
    /// <summary>Its own damage, magazine and rate of fire; null (installed before they were kept) has its donor's.</summary>
    public Gta6WeaponStats? Stats { get; set; }
    /// <summary>The GTA V group it had (<c>GROUP_PISTOL</c>...).</summary>
    public string Group { get; set; } = "";
    public string Source { get; set; } = "";
    /// <summary>Whether it is fed by a box magazine: it is then made from a weapon that is too, when its kind has one.</summary>
    public bool BoxMagazine { get; set; }
    /// <summary>Whether it is held with both hands, as the weapon it is made from then is, when its kind has one.</summary>
    public bool TwoHanded { get; set; }
    /// <summary>Its own magazine, which decides its rounds; null (installed before it had one) leaves it its donor's.</summary>
    public Gta6WeaponMagazine? Magazine { get; set; }
    /// <summary>Whether its animations are its donor's own where the donor also falls back to another weapon's; false for one installed before that was known.</summary>
    public bool DonorsBranch { get; set; }
    /// <summary>Its own model's name (built under <see cref="Gta6ModsPaths.WeaponModels"/>); null when it has the donor's look.</summary>
    public string? Model { get; set; }
    /// <summary>The page flags of each of the model's levels (<see cref="Gta6WeaponModels.Levels"/>).</summary>
    public List<ulong> ModelFlags { get; set; } = [];
    public float[] ModelMinimum { get; set; } = [];
    public float[] ModelMaximum { get; set; } = [];
    /// <summary>The page flags of each level of its magazine's own model (<see cref="Gta6WeaponMagazine.Model"/>, kept beside its own), and its bounding box; empty when it has none.</summary>
    public List<ulong> MagazineFlags { get; set; } = [];
    public float[] MagazineMinimum { get; set; } = [];
    public float[] MagazineMaximum { get; set; } = [];
    /// <summary>
    /// The Core.Resident bank of its own gunshot (<see cref="Gta6WeaponSounds"/>), built from GTA V's when it is installed and
    /// kept under the mods folder; null when it sounds like its donor.
    /// </summary>
    public string? Sound { get; set; }
    /// <summary>
    /// Whether its pack brings a gunshot (<see cref="Gta6WeaponSounds.ShotFile"/>): one given for it when it was packed, as GTA V's
    /// can't be shared. Its bank is built from that when the pack is installed.
    /// </summary>
    public bool OwnShot { get; set; }
    /// <summary>Whether it has pictures of its own (<see cref="Gta6WeaponPictures"/>), drawn when it is installed and kept beside its model; else it shows its donor's.</summary>
    public bool Pictures { get; set; }

    public string Spec => SpecOf(Name);
    public string Slot => "SLOT_" + Stem(Name);

    public static string SpecOf(string name) => $"WEAPONSPEC_{Stem(name)}_DEFAULT";

    static string Stem(string name) => name.StartsWith("WEAPON_", StringComparison.OrdinalIgnoreCase) ? name[7..] : name;
}

/// <summary>What makes a weapon handle like another: how it is held, fed and fired.</summary>
public readonly record struct Gta6WeaponHandling(bool TwoHanded, bool BoxMagazine, bool Automatic)
{
    /// <summary>How like <paramref name="other"/> it is: the hands count more than the magazine, and that more than the trigger.</summary>
    public int Likeness(Gta6WeaponHandling other) =>
        (TwoHanded == other.TwoHanded ? 4 : 0) + (BoxMagazine == other.BoxMagazine ? 2 : 0) + (Automatic == other.Automatic ? 1 : 0);
}

public sealed class Gta6WeaponAddonState
{
    public List<Gta6WeaponAddon> Weapons { get; set; } = [];
}

/// <summary>
/// The weapon porter: GTA V weapon mods (<see cref="Gta6WeaponSource"/>) as addon weapons of GTA VI, each made from a GTA VI
/// weapon of its kind (<see cref="Donors"/>). Each is these things in the mods folder, all rebuilt from the game's own
/// files whenever a weapon is installed or removed, so nothing piles up:
/// <list type="bullet">
/// <item>its weapon info, spec and slot, copied into its donor's weapon file (<see cref="Gta6WeaponMetadata"/>), and its
/// place in the decision trees that pick its animations (<see cref="Gta6WeaponDecisionTrees"/>), without which it is
/// never raised, aimed or fired: redirected in packs.rpf (owner <see cref="MetadataOwner"/>);</item>
/// <item>its item in the story mode catalog (<see cref="Gta6ItemCatalog"/>), without which the inventory drops it,
/// put there with the other addons' (<see cref="Gta6ItemInstaller"/>);</item>
/// <item>its name and description in every language's item text (<see cref="TextOwner"/>);</item>
/// <item>its own model (<see cref="Gta6WeaponModels"/>), built for the donor it is placed on when it is installed and
/// kept in the mods folder: its three files added to <c>data.rpf/models/weapons.rpf</c> and its archetype to the
/// archive's weapons.psin (owner <see cref="ModelsOwner"/>), and its magazine's likewise, a model of its own that the hand
/// takes out and puts in;</item>
/// <item>its own gunshot (<see cref="Gta6WeaponSounds"/>), GTA V's played offline when it is installed (given the GTA V
/// folder) and kept in the mods folder: its bank added to <c>audio.rpf/sfx/core.resident</c> and registered, its records in
/// the GameObjects and Sounds modules of <c>core.metadata</c> (owner <see cref="SoundsOwner"/>);</item>
/// <item>its pictures for the weapon wheel (<see cref="Gta6WeaponPictures"/>), drawn from its model when it is installed and
/// kept in the mods folder: added to a small texture database, and named by its catalog item.</item>
/// </list>
/// </summary>
public static partial class Gta6WeaponPort
{
    public const string StateFile = Gta6ModsPaths.WeaponState;
    public const string OwnerPrefix = "weapon:";
    public const string MetadataOwner = OwnerPrefix + "meta", TextOwner = OwnerPrefix + "text";
    public const string ModelsOwner = OwnerPrefix + "models", SoundsOwner = OwnerPrefix + "sounds";
    /// <summary>The manifest section whose name turns on the plugin's lookup of added entries by name (larp_addons.cpp).</summary>
    const string NamedLookupSection = "asset-addons";
    /// <summary>How far (metres) a magazine hangs under its weapon to be a box magazine, not a tube's shells.</summary>
    const float BoxMagazineDepth = 0.05f;
    /// <summary>The first addon slot's place in the weapon wheel's order: after the game's (which end at 700).</summary>
    const int FirstOrder = 900;

    /// <summary>
    /// The GTA VI weapons each GTA V weapon group is made from. A weapon goes on the one that handles most like it
    /// (<see cref="Gta6WeaponHandling"/>; the first of equals) whose file still fits its chunks with it
    /// (<see cref="Gta6WeaponMetadata.FitsChunks"/>). The long revolver and the marksman rifle are left out: neither their frame
    /// nor their grip tells where the hand holds them.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Donors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["GROUP_PISTOL"] = ["WEAPON_PISTOL_SERVICE", "WEAPON_PISTOL_POLYMER", "WEAPON_PISTOL_MILITARY", "WEAPON_PISTOL_CIVILIAN", "WEAPON_PISTOL_TACTICAL", "WEAPON_PISTOL_FIFTYCAL",
            "WEAPON_REVOLVER_HEAVY", "WEAPON_REVOLVER_MAGNUM", "WEAPON_REVOLVER_CIVILIAN", "WEAPON_REVOLVER_COMPACT"],
        ["GROUP_SMG"] = ["WEAPON_SMG_MICRO", "WEAPON_SMG_TACTICAL", "WEAPON_SMG_MACHINE", "WEAPON_SMG_COMBATPDW", "WEAPON_SMG_ASSAULT", "WEAPON_SMG_HEAVY", "WEAPON_SMG_COMPACT"],
        ["GROUP_RIFLE"] = ["WEAPON_AUTORIFLE_CARBINE", "WEAPON_AUTORIFLE_ASSAULT", "WEAPON_AUTORIFLE_BATTLE", "WEAPON_AUTORIFLE_BULLPUP", "WEAPON_AUTORIFLE_SPECIAL",
            "WEAPON_TACRIFLE_CARBINE", "WEAPON_TACRIFLE_HUNTING", "WEAPON_TACRIFLE_SPORTING"],
        ["GROUP_MG"] = ["WEAPON_HEAVY_COMBATMG", "WEAPON_HEAVY_GPMG"],
        ["GROUP_SHOTGUN"] = ["WEAPON_SHOTGUN_PUMPACTION", "WEAPON_SHOTGUN_COMBAT", "WEAPON_SHOTGUN_SEMIAUTO", "WEAPON_SHOTGUN_ASSAULT", "WEAPON_SHOTGUN_AUTO", "WEAPON_SHOTGUN_SBS"],
        ["GROUP_SNIPER"] = ["WEAPON_SNIPER_HUNTER", "WEAPON_SNIPER_SERVICE", "WEAPON_SNIPER_HEAVY", "WEAPON_SNIPER_COUNTRY"],
        ["GROUP_HEAVY"] = ["WEAPON_LAUNCHED_RPG", "WEAPON_LAUNCHED_GRENADE"],
        ["GROUP_MELEE"] = ["WEAPON_MELEE_BAT", "WEAPON_MELEE_BATON", "WEAPON_MELEE_CROWBAR", "WEAPON_MELEE_HAMMER", "WEAPON_MELEE_KNIFE"],
    };

    public static Gta6WeaponAddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, StateFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6WeaponAddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new() : new();
    }

    static void Save(string modsFolder, Gta6WeaponAddonState state)
    {
        string path = Path.Combine(modsFolder, StateFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(state, Gta6PortOptions.Json));
    }

    /// <summary>
    /// Installs every weapon the mods <paramref name="sources"/> define (or only <paramref name="only"/>), each on the donor
    /// of its group unless <paramref name="donor"/> names one, then rebuilds all addon weapons once. With
    /// <paramref name="gtavFolder"/> (a GTA V installation) each gets the gunshot its mod gives it, and the parts it comes
    /// with that are GTA V's own; a replace mod, which has only models, gives the GTA V weapons they are for. With
    /// <paramref name="shot"/> (a WAV file) that is their gunshot instead, in a pack too. With
    /// <paramref name="buildOnly"/> their models, pictures and gunshots are only made, in that folder; with
    /// <paramref name="pack"/> only a pack of them to share (<see cref="Gta6WeaponPack"/>), without the gunshots and parts that
    /// are GTA V's own.
    /// </summary>
    public static IReadOnlyList<string> Install(IReadOnlyList<string> sources, string gameFolder, string modsFolder, Rpf9Keys keys, GtaVKeys? gtavKeys = null,
        string? donor = null, string? only = null, string? gtavFolder = null, string? buildOnly = null, Action<Gta6PortStage>? watch = null, string? pack = null,
        string? shot = null)
    {
        if (pack != null)
            return MakePack(pack, folder => Port(sources, gameFolder, modsFolder, keys, gtavKeys, donor, only, gtavFolder, folder, watch, new(), sharing: true, shot));
        return Port(sources, gameFolder, modsFolder, keys, gtavKeys, donor, only, gtavFolder, buildOnly, watch, Load(modsFolder), sharing: false, shot).Log;
    }

    // What is GTA V's own (parts, gunshots) is left out of weapons for `sharing`.
    static (IReadOnlyList<string> Log, IReadOnlyList<Gta6WeaponAddon> Added) Port(IReadOnlyList<string> sources, string gameFolder, string modsFolder, Rpf9Keys keys, GtaVKeys? gtavKeys,
        string? donor, string? only, string? gtavFolder, string? buildOnly, Action<Gta6PortStage>? watch, Gta6WeaponAddonState state, bool sharing, string? shot)
    {
        var ownShot = shot == null ? null : Gta6WeaponSounds.OwnShot(File.ReadAllBytes(shot));
        var log = new List<string>(buildOnly == null ? Gta6ModsLayout.Prepare(modsFolder) : []);
        string built = buildOnly ?? modsFolder;
        var told = watch == null ? null : new Gta6PortWatch(watch, log);
        string? partsFolder = sharing ? null : gtavFolder;
        var mods = new List<(string Source, IReadOnlyDictionary<string, byte[]> Files, List<(Gta6WeaponAddon Addon, Gta6WeaponSourceWeapon Weapon)> Added)>();
        var usual = new Lazy<IReadOnlyDictionary<string, float>?>(() => gtavFolder == null ? null : Gta6WeaponSource.UsualSpreads(gtavFolder, gtavKeys));
        foreach (string source in sources)
        {
            var models = Gta6WeaponSource.ModelFiles(source, gtavKeys);
            var weapons = WeaponsOf(source, models, gtavFolder, gtavKeys, log)
                .Where(w => only == null || string.Equals(w.Name, only, StringComparison.OrdinalIgnoreCase)).Select(w => WithSpread(w, usual, log)).ToList();
            var files = WithGameParts(models, weapons, partsFolder, gtavKeys, log);
            mods.Add((source, files, AddWeapons(source, weapons, files, state, donor, only, log)));
        }
        if (buildOnly == null)
            Gta6ModsArchive.Need(modsFolder, Archives(state.Weapons.Any(w => w.Sound != null) || ownShot != null || (partsFolder != null && mods.Any(mod => mod.Added.Any(a => a.Weapon.Audio != null)))));
        var stock = new Gta6StockWeapons(gameFolder, keys);
        var originals = Place(stock, state).Originals;
        var drawn = new List<(Gta6WeaponAddon Addon, IReadOnlyList<Gta6WeaponPiece> Pieces)>();
        foreach (var (source, files, added) in mods)
        {
            foreach (var (addon, weapon) in added.Where(a => a.Addon.Model != null))
                if (BuildModel(addon, addon.Model!, weapon.Parts, files, partsFolder, stock, gameFolder, built, keys, log, told, sharing) is { } pieces)
                    drawn.Add((addon, pieces));
            if (ownShot != null)
                GiveShot([.. added.Select(a => a.Addon)], ownShot, sharing, gameFolder, built, keys, log);
            else if (sharing)
                log.AddRange(added.Where(a => a.Weapon.Audio != null).Select(a => $"{a.Addon.Name}: its gunshot is GTA V's own, which a pack can't share: with the pack it sounds like {a.Addon.Donor}."));
            else
                BuildSounds(added, source, gtavFolder, gtavKeys, gameFolder, built, keys, log);
        }
        BuildPictures(drawn, originals, gameFolder, built, keys, log);
        var ported = mods.SelectMany(mod => mod.Added.Select(a => a.Addon)).ToList();
        if (buildOnly != null)
            return (log, ported);
        log.AddRange(Rebuild(stock, gameFolder, modsFolder, keys, state));
        Save(modsFolder, state);
        return (log, ported);
    }

    /// <summary>The game's archives that installed weapons change, with gunshots of their own or without.</summary>
    public static string[] Archives(bool sounding) => ["packs.rpf", "data.rpf", Gta6ItemCatalog.Archive, .. sounding ? ["audio.rpf"] : Array.Empty<string>()];

    // `weapon` with its spread against that of GTA V's usual gun of its group, which its donor's is scaled by.
    static Gta6WeaponSourceWeapon WithSpread(Gta6WeaponSourceWeapon weapon, Lazy<IReadOnlyDictionary<string, float>?> usual, List<string> log)
    {
        if (weapon.Spread is not { } spread)
            return weapon;
        if (usual.Value?.TryGetValue(weapon.Group, out float normal) == true)
            return weapon with { Stats = weapon.Stats with { SpreadRatio = spread / normal } };
        log.Add($"{weapon.Name}: its spread is its donor's ({(usual.Value == null ? "--gtav gives GTA V's guns, which its own is compared with" : $"GTA V has no guns of {weapon.Group} to compare it with")}).");
        return weapon;
    }

    // The weapons a mod defines, or those of GTA V whose models it replaces.
    internal static IReadOnlyList<Gta6WeaponSourceWeapon> WeaponsOf(string source, IReadOnlyDictionary<string, byte[]> files, string? gtavFolder, GtaVKeys? gtavKeys, List<string> log)
    {
        var weapons = Gta6WeaponSource.Read(source, gtavKeys);
        var models = files.Keys.Where(file => file.EndsWith(".ydr", StringComparison.Ordinal)).Select(file => file[..^4]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (weapons.Count > 0 || models.Count == 0)
            return weapons;
        string name = Path.GetFileName(source.TrimEnd('/', '\\'));
        if (gtavFolder == null)
            throw new InvalidDataException($"{name} is a replace mod: it has models for weapons of GTA V ({Some(models)}) and defines none itself. "
                + "Give your GTA V folder with --gtav, and it is brought over as the GTA V weapon it is for.");
        weapons = Gta6WeaponSource.GameWeapons(gtavFolder, gtavKeys, models);
        if (weapons.Count == 0)
            throw new InvalidDataException($"{name} is a replace mod, and none of its models ({Some(models)}) is a weapon's in {gtavFolder}.");
        foreach (var weapon in weapons)
            log.Add($"{name} is a replace mod for GTA V's {weapon.DisplayName}: added here as a new weapon, {weapon.Name}, with that gun's values and the mod's model "
                + $"({weapon.Model.ToLowerInvariant()}; the first, if it has several versions: give the folder of another to have that). Nothing of GTA VI's is replaced.");
        return weapons;

        static string Some(IEnumerable<string> models) =>
            string.Join(", ", models.Where(model => !model.EndsWith("_hi", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(4));
    }

    // A mod's model files with those of its weapons' parts it leaves to GTA V.
    static IReadOnlyDictionary<string, byte[]> WithGameParts(IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<Gta6WeaponSourceWeapon> weapons, string? gtavFolder,
        GtaVKeys? gtavKeys, List<string> log)
    {
        var missing = weapons.SelectMany(w => w.Parts).Select(part => part.Model.ToLowerInvariant()).Distinct().Where(model => !files.ContainsKey(FileOf(model))).ToList();
        if (missing.Count == 0 || gtavFolder == null)
            return files;
        var all = new Dictionary<string, byte[]>(files, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, data) in Gta6WeaponSource.GameFiles(gtavFolder, gtavKeys, missing))
            all.TryAdd(name, data);
        if (missing.Where(model => all.ContainsKey(FileOf(model))).ToList() is { Count: > 0 } found)
            log.Add($"Parts taken from GTA V, which the mod leaves to it: {string.Join(", ", found)}.");
        return all;
    }

    // Whether the magazine `model` hangs under its weapon, as a box magazine does.
    static bool HangsBelow(IReadOnlyDictionary<string, byte[]> files, string model)
    {
        try
        {
            return files.TryGetValue(FileOf(model), out var ydr) && Gtav.Drawable.LoadAll(ydr, FileOf(model))[0].BoundsMin.Z < -BoxMagazineDepth;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    static string FileOf(string model) => model.ToLowerInvariant() + ".ydr";

    // Puts the weapons a mod defines in `state` (replacing earlier ones of their names), each with what the mod says of it.
    static List<(Gta6WeaponAddon Addon, Gta6WeaponSourceWeapon Weapon)> AddWeapons(string source, IReadOnlyList<Gta6WeaponSourceWeapon> weapons, IReadOnlyDictionary<string, byte[]> files,
        Gta6WeaponAddonState state, string? donor, string? only, List<string> log)
    {
        if (weapons.Count == 0)
            throw new InvalidDataException(only == null
                ? $"{Path.GetFileName(source)} has neither a weapon (a weapons meta) nor a weapon's model."
                : $"{Path.GetFileName(source)} defines no weapon {only}.");
        var added = new List<(Gta6WeaponAddon, Gta6WeaponSourceWeapon)>();
        foreach (var weapon in weapons)
        {
            if (donor == null && !Donors.ContainsKey(weapon.Group))
                throw new NotSupportedException($"{weapon.Name}: no GTA VI weapon to make a {weapon.Group} weapon from yet; give one with --donor.");
            var existing = state.Weapons.FirstOrDefault(w => string.Equals(w.Name, weapon.Name, StringComparison.OrdinalIgnoreCase));
            int order = existing?.Order ?? state.Weapons.Select(w => w.Order).DefaultIfEmpty(FirstOrder - 1).Max() + 1;
            state.Weapons.RemoveAll(w => string.Equals(w.Name, weapon.Name, StringComparison.OrdinalIgnoreCase));
            var addon = new Gta6WeaponAddon
            {
                Name = weapon.Name, ChosenDonor = donor?.ToUpperInvariant(), Donor = existing is { ChosenDonor: null } ? existing.Donor : "", TwoHanded = weapon.TwoHanded, DisplayName = weapon.DisplayName, Order = order,
                Range = weapon.Range, Stats = weapon.Stats, Group = weapon.Group, Source = Path.GetFileName(source), DonorsBranch = true,
                Magazine = weapon.Stats?.ClipSize is int rounds and > 0 ? new Gta6WeaponMagazine(rounds) : null,
            };
            // Placed with a layout of its own when the mod has its model, so the model is built for the donor it lands on.
            // A variant it comes with (a gold finish) shows its own model.
            if (new[] { weapon.VariantModel, weapon.Model }.FirstOrDefault(model => model != null && files.ContainsKey(FileOf(model))) is { } shown)
                addon.Model = shown.ToLowerInvariant();
            else
                log.Add($"{weapon.Name}: the mod has no model {weapon.Model.ToLowerInvariant()}.ydr; it keeps its donor's look.");
            addon.BoxMagazine = weapon.Parts.Any(part => part.Magazine && HangsBelow(files, part.Model));
            state.Weapons.Add(addon);
            added.Add((addon, weapon));
            log.Add($"{weapon.Name} \"{weapon.DisplayName}\" ({weapon.Group}).");
        }
        return added;
    }

    // The weapon's own model with the parts it comes with, and its magazine's, built from the mod's for the donor it is placed
    // on and kept under the mods folder; the donor's look when it can't be built. The magazine is part of the weapon's model
    // when the donor has none to take the place of. Gives all it is made of; null when it can't be built.
    static List<Gta6WeaponPiece>? BuildModel(Gta6WeaponAddon addon, string model, IReadOnlyList<Gta6WeaponSourcePart> parts, IReadOnlyDictionary<string, byte[]> files, string? gtavFolder,
        Gta6StockWeapons stock, string gameFolder, string modsFolder, Rpf9Keys keys, List<string> log, Gta6PortWatch? watch, bool sharing)
    {
        string name = model.ToLowerInvariant();
        try
        {
            var dictionaries = files.Where(file => file.Key.EndsWith(".ytd", StringComparison.Ordinal))
                .Select(file => (Name: file.Key[..^4], Textures: Gtav.TextureDictionary.Load(file.Value))).ToList();
            // A model's textures are in the dictionary of its name (the larger ones in its +hi), then in the weapon's, then in any.
            Gta6WeaponPiece Piece(string of, string? bone = null, string? own = null) => new(of, Gtav.Drawable.LoadAll(files[FileOf(of)], FileOf(of))[0],
                [.. dictionaries.OrderBy(d => d.Name == of + "+hi" ? 0 : d.Name == of ? 1 : d.Name == name + "+hi" ? 2 : d.Name == name ? 3
                    : d.Name.StartsWith(of, StringComparison.Ordinal) ? 4 : 5).Select(d => d.Textures)], bone, own);
            var pieces = new List<Gta6WeaponPiece> { Piece(name) };
            var all = pieces.ToList();
            string folder = Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, addon.Name);
            Directory.CreateDirectory(folder);
            var donorMagazine = addon.Magazine == null ? null : DonorMagazine(addon, stock, gameFolder, keys);
            Vector3? hangs = null;
            foreach (var part in parts)
            {
                if (files.ContainsKey(FileOf(part.Model)))
                {
                    var piece = Piece(part.Model.ToLowerInvariant(), part.Bone, part.PartBone);
                    all.Add(piece);
                    if (part.Magazine && hangs == null && donorMagazine is { } donor
                        && Gta6WeaponModels.BuildMagazine(gameFolder, keys, pieces[0].Model, piece, name + "_mag", donor, log, watch) is { } magazine)
                    {
                        hangs = magazine.Hangs;
                        addon.Magazine = addon.Magazine! with { Model = magazine.Model.Name };
                        (addon.MagazineFlags, addon.MagazineMinimum, addon.MagazineMaximum) = Keep(magazine.Model);
                    }
                    else
                        pieces.Add(piece);
                }
                else
                    log.Add($"{addon.Name}: its part {part.Model.ToLowerInvariant()} is not in the mod{(sharing ? ", and GTA V's own can't be shared in a pack"
                        : gtavFolder == null ? " (GTA V's own are taken with --gtav)" : " or in GTA V")}; it is left out.");
            }
            (addon.ModelFlags, addon.ModelMinimum, addon.ModelMaximum) = Keep(Gta6WeaponModels.Build(gameFolder, keys, pieces, name, log, DonorGrips(addon, stock, gameFolder, keys), hangs, watch));
            addon.Model = name;
            return all;

            (List<ulong> Flags, float[] Minimum, float[] Maximum) Keep(Gta6WeaponModel built)
            {
                for (int i = 0; i < built.Levels.Count; i++)
                    File.WriteAllBytes(Path.Combine(folder, built.Name + Gta6WeaponModels.Levels[i] + ".zdr"), built.Levels[i].Data);
                return ([.. built.Levels.Select(level => level.Flags)], [built.Minimum.X, built.Minimum.Y, built.Minimum.Z], [built.Maximum.X, built.Maximum.Y, built.Maximum.Z]);
            }
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            addon.Model = null;
            addon.Magazine = addon.Magazine == null ? null : addon.Magazine with { Model = null };
            addon.MagazineFlags = [];
            log.Add($"{addon.Name}: its model could not be built ({error.Message}); it keeps the donor's look.");
            return null;
        }
    }

    // Draws each weapon's own pictures from its model, as its donor's are framed; the donor's when they can't be drawn.
    static void BuildPictures(IReadOnlyList<(Gta6WeaponAddon Addon, IReadOnlyList<Gta6WeaponPiece> Pieces)> weapons, Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals,
        string gameFolder, string modsFolder, Rpf9Keys keys, List<string> log)
    {
        if (weapons.Count == 0)
            return;
        var donors = DonorPictures(gameFolder, keys, weapons.Select(w => w.Addon), originals);
        foreach (var (addon, pieces) in weapons)
            try
            {
                Gta6WeaponPictures.Draw(gameFolder, Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, addon.Name), pieces, donors[addon.Donor]);
                addon.Pictures = true;
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or KeyNotFoundException)
            {
                log.Add($"{addon.Name}: its pictures could not be drawn ({error.Message}); the weapon wheel shows its donor's.");
            }
    }

    // The pictures the catalog gives the donors of `weapons`.
    static Dictionary<string, List<Gta6CatalogPicture>> DonorPictures(string gameFolder, Rpf9Keys keys, IEnumerable<Gta6WeaponAddon> weapons,
        Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals)
    {
        var specs = weapons.Select(w => w.Donor).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(donor => donor, donor => Gta6WeaponMetadata.Spec(originals[donor].Data, GtaHash.Joaat(donor)), StringComparer.OrdinalIgnoreCase);
        var pictures = Gta6ItemCatalog.Pictures(Gta6ItemCatalog.Extract(Path.Combine(gameFolder, Gta6ItemCatalog.Archive), keys), specs.Values.ToHashSet());
        return specs.Where(spec => pictures.ContainsKey(spec.Value)).ToDictionary(spec => spec.Key, spec => pictures[spec.Value], StringComparer.OrdinalIgnoreCase);
    }

    // The addons' pictures in their texture database (as it was before them, when none has any).
    internal static void RebuildPictures(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6WeaponAddonState state,
        Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals, List<string> log)
    {
        Gta6TextureBackups.DropOutdated(modsFolder, Gta6WeaponPictures.Database);
        Gta6WeaponPictures.Restore(modsFolder);
        var weapons = state.Weapons.Where(w => w.Pictures).ToList();
        try
        {
            if (weapons.Count > 0)
            {
                var donors = DonorPictures(gameFolder, keys, weapons, originals);
                log.AddRange(Gta6WeaponPictures.Install(gameFolder, modsFolder, [.. weapons.Select(w =>
                    (w.Spec, Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, w.Name), donors[w.Donor]))]));
            }
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or KeyNotFoundException or FileNotFoundException)
        {
            Gta6WeaponPictures.Restore(modsFolder);
            log.Add($"The weapons' own pictures were left out ({error.Message}); the weapon wheel shows their donors'.");
        }
        Gta6TextureEdits.PutIn(gameFolder, modsFolder, Gta6WeaponPictures.Database, log);
    }

    // Each weapon's own gunshot, GTA V's (the mod's audio metadata before the game's) in a bank of its own kept under the
    // mods folder; the donor's when there is no GTA V folder or the shot can't be made.
    static void BuildSounds(IReadOnlyList<(Gta6WeaponAddon Addon, Gta6WeaponSourceWeapon Weapon)> weapons, string source, string? gtavFolder, GtaVKeys? gtavKeys,
        string gameFolder, string modsFolder, Rpf9Keys keys, List<string> log)
    {
        var sounding = weapons.Where(w => w.Weapon.Audio != null).ToList();
        if (sounding.Count == 0)
            return;
        if (gtavFolder == null)
        {
            log.Add("Without a GTA V folder (--gtav) the weapons sound like their donors.");
            return;
        }
        byte[] template = Gta6WeaponSounds.Template(gameFolder, keys);
        using var gtav = GtavAudioFolder.Open(gtavFolder, gtavKeys);
        foreach (var rel in Gta6WeaponSource.AudioFiles(source, gtavKeys))
            gtav.Prefer(rel);
        foreach (var (addon, weapon) in sounding)
        {
            if (Gta6WeaponSounds.RenderShot(gtav, weapon.Audio!, addon.Name, log) is not { } shot)
                continue;
            addon.Sound = Gta6WeaponSounds.BankName(addon.Name);
            KeepSound(modsFolder, addon.Name, addon.Sound + ".awc", Gta6WeaponSounds.Bank(template, shot));
        }
    }

    // The gunshot given for these weapons: in a bank of its own for each, or for `sharing` as it is.
    static void GiveShot(IReadOnlyList<Gta6WeaponAddon> weapons, Gta6Sound shot, bool sharing, string gameFolder, string modsFolder, Rpf9Keys keys, List<string> log)
    {
        byte[] data = sharing ? Gta6WeaponSounds.Wave(shot) : Gta6WeaponSounds.Bank(Gta6WeaponSounds.Template(gameFolder, keys), shot);
        foreach (var addon in weapons)
        {
            if (sharing)
                addon.OwnShot = true;
            else
                addon.Sound = Gta6WeaponSounds.BankName(addon.Name);
            KeepSound(modsFolder, addon.Name, sharing ? Gta6WeaponSounds.ShotFile : addon.Sound + ".awc", data);
            log.Add($"{addon.Name}: its gunshot is the one given, {shot.Frames / (double)shot.Rate:0.00} s.");
        }
    }

    static void KeepSound(string modsFolder, string weapon, string file, byte[] data)
    {
        Directory.CreateDirectory(KeptFolder(modsFolder, weapon));
        File.WriteAllBytes(Path.Combine(KeptFolder(modsFolder, weapon), file), data);
    }

    // Where the hand holds the weapon's model: its donor's grip.
    static Gta6WeaponGrips? DonorGrips(Gta6WeaponAddon addon, Gta6StockWeapons stock, string gameFolder, Rpf9Keys keys) =>
        HeldParts(stock, addon.Donor) is { } parts ? Gta6WeaponModels.DonorGrips(gameFolder, keys, parts) : null;

    // The box magazine its donor shows; null when the donor has none (a tube, a revolver's loader).
    static Gta6DonorMagazine? DonorMagazine(Gta6WeaponAddon addon, Gta6StockWeapons stock, string gameFolder, Rpf9Keys keys)
    {
        uint donor = GtaHash.Joaat(addon.Donor);
        return stock.FileOf(donor) is { } file
            && Gta6WeaponMetadata.MagazineModel(stock.Data(file), donor, stock.Elements) is { } model
            && Gta6WeaponModels.Bounds(stock.Archetypes, model) is { } bounds && bounds.Minimum.Z < -BoxMagazineDepth
                ? new Gta6DonorMagazine(bounds.Minimum, bounds.Maximum, Gta6WeaponModels.MagazineHand(gameFolder, keys, stock.Archetypes, model)) : null;
    }

    // The parts the GTA VI weapon `donor` is held by, from its weapon file.
    static Gta6HeldParts? HeldParts(Gta6StockWeapons stock, string donor)
    {
        uint weapon = GtaHash.Joaat(donor);
        return stock.FileOf(weapon) is { } file ? Gta6WeaponMetadata.HeldParts(stock.Data(file), weapon, stock.Elements) : null;
    }

    /// <summary>Removes the addon weapon <paramref name="name"/> and rebuilds the others.</summary>
    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys) =>
        Uninstall([name], gameFolder, modsFolder, keys);

    /// <summary>Removes the addon weapons <paramref name="names"/> with their kept files and rebuilds the others once.</summary>
    public static IReadOnlyList<string> Uninstall(IReadOnlyCollection<string> names, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = Gta6ModsLayout.Prepare(modsFolder).ToList();
        var state = Load(modsFolder);
        var gone = state.Weapons.Where(w => names.Contains(w.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (gone.Count == 0)
            throw new InvalidOperationException($"No addon weapon {string.Join(", ", names)} is installed.");
        state.Weapons.RemoveAll(gone.Contains);
        log.AddRange(Rebuild(new Gta6StockWeapons(gameFolder, keys), gameFolder, modsFolder, keys, state));
        Save(modsFolder, state);
        foreach (var weapon in gone)
        {
            DeleteKept(modsFolder, weapon.Name);
            log.Add($"{weapon.Name} removed.");
        }
        return log;
    }

    static string KeptFolder(string modsFolder, string weapon) => Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, weapon);

    static void DeleteKept(string modsFolder, string weapon)
    {
        if (Directory.Exists(KeptFolder(modsFolder, weapon)))
            Directory.Delete(KeptFolder(modsFolder, weapon), recursive: true);
    }

    /// <summary>
    /// Rebuilds only the addon weapons' gunshots, on the addon sounds installed now: to be run after sounds were added or
    /// removed, since the weapons' audio modules load after the others' and are made from them. When it fails, everything is
    /// as it was.
    /// </summary>
    public static IReadOnlyList<string> RebuildSounds(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = Gta6ModsLayout.Prepare(modsFolder);
        var state = Load(modsFolder);
        if (!HasSounds(modsFolder, state))
            return [.. log, "No addon weapon has a gunshot of its own: nothing to rebuild."];
        try
        {
            return [.. log, .. RebuildSounds(gameFolder, modsFolder, keys, state, Place(new Gta6StockWeapons(gameFolder, keys), state).Originals)];
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException
            or NotSupportedException or KeyNotFoundException)
        {
            string left = Directory.Exists(Path.Combine(modsFolder, Gta6ModsPaths.Rewind))
                ? "their old data comes back the next time OpenSix uses the mods folder"
                : "they are as they were";
            throw new InvalidOperationException($"The addon weapons' gunshots could not be rebuilt; {left}. Addon sounds installed since the last " +
                $"rebuild stay silent until it works. {error.Message}", error);
        }
    }

    /// <summary>
    /// Whether the weapons' audio modules in the mods folder are the ones made from the addon sounds installed now, so none of
    /// those is hidden by them; null when no addon weapon has a gunshot of its own.
    /// </summary>
    public static bool? SoundsAreCurrent(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var state = Load(modsFolder);
        if (!HasSounds(modsFolder, state))
            return null;
        string audio = Path.Combine(modsFolder, "audio.rpf");
        if (!Rpf9Overlay.Exists(audio) || Rpf9Manifest.Find(modsFolder, SoundsOwner) is not { } installed)
            return false;
        var (_, modules) = SoundData(gameFolder, modsFolder, audio, keys, state, Place(new Gta6StockWeapons(gameFolder, keys), state).Originals);
        return modules.Count > 0 && modules.All(module => Gta6AddonParts.RedirectedNestedFile(audio, keys, Gta6WeaponSounds.MetadataArchive, module.Path, installed.Lines)
            is { } data && data.AsSpan().SequenceEqual(module.Data));
    }

    static bool HasSounds(string modsFolder, Gta6WeaponAddonState state) =>
        state.Weapons.Any(w => w.Sound != null) || Rpf9Manifest.Find(modsFolder, SoundsOwner) != null;

    // Puts each addon on a donor whose file, with it, keeps its chunks (setting its Donor): the one it has, else the one of its
    // kind that handles most like it. Gives the donors' files as the game has them, and as edited.
    internal static (Dictionary<string, List<Gta6WeaponAddon>> Placed, Dictionary<string, byte[]> Edits,
        Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> Originals, IReadOnlyList<Gta6WeaponMetadata.TimingFile> Timings, Gta6WeaponMetadata.AccuracyFile? Accuracies) Place(Gta6StockWeapons stock, Gta6WeaponAddonState state)
    {
        var timings = stock.Timings;
        var timed = timings.SelectMany(file => file.ShotIntervals.Keys).ToHashSet();
        var accuracies = stock.Accuracies;
        var accurate = accuracies?.Spreads.Keys.ToHashSet();
        var known = stock.Files.SelectMany(f => f.Weapons).ToHashSet();
        foreach (var weapon in state.Weapons.Where(w => known.Contains(GtaHash.Joaat(w.Name))))
            throw new InvalidOperationException($"{weapon.Name} is a weapon GTA VI already has; install it under another name.");

        var originals = new Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)>(StringComparer.OrdinalIgnoreCase);
        (Gta6WeaponMetadata.WeaponFile File, byte[] Data) Original(string donor)
        {
            if (originals.TryGetValue(donor, out var known))
                return known;
            var file = stock.FileOf(GtaHash.Joaat(donor)) ?? throw new InvalidDataException($"GTA VI has no weapon {donor}.");
            return originals[donor] = (file, stock.Data(file));
        }
        var handlings = new Dictionary<string, Gta6WeaponHandling>(StringComparer.OrdinalIgnoreCase);
        Gta6WeaponHandling Handling(string donor) => handlings.TryGetValue(donor, out var known) ? known
            : handlings[donor] = HandlingOf(Original(donor).Data, GtaHash.Joaat(donor), stock.Elements, stock.Archetypes);
        // The donor it has first, and the others only when that has no room.
        IEnumerable<string> Candidates(Gta6WeaponAddon weapon)
        {
            if ((weapon.ChosenDonor ?? weapon.Donor) is { Length: > 0 } own)
                yield return own;
            if (weapon.ChosenDonor != null)
                yield break;
            var wanted = new Gta6WeaponHandling(weapon.TwoHanded, weapon.BoxMagazine, weapon.Stats?.Automatic ?? false);
            foreach (string donor in Donors[weapon.Group].OrderByDescending(donor => wanted.Likeness(Handling(donor))).Where(donor => donor != weapon.Donor).ToList())
                yield return donor;
        }
        static Gta6WeaponClone Clone(Gta6WeaponAddon w) => new(w.Name, w.Spec, w.Slot, w.Order, w.Range, w.Model, w.Stats,
            w.Sound != null ? GtaHash.Joaat(w.Name) : null, w.Magazine);
        var placed = new Dictionary<string, List<Gta6WeaponAddon>>(StringComparer.OrdinalIgnoreCase);
        var edits = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var weapon in state.Weapons)
        {
            var tried = new List<string>();
            string? home = null;
            foreach (string donor in Candidates(weapon))
            {
                tried.Add(donor);
                var (_, data) = Original(donor);
                var list = placed.GetValueOrDefault(donor) ?? [];
                var edited = Gta6WeaponMetadata.AddWeapons(data, GtaHash.Joaat(donor), [.. list.Append(weapon).Select(Clone)], stock.Looks, timed, accurate);
                if (!Gta6WeaponMetadata.FitsChunks(data, edited))
                    continue;
                placed[donor] = [.. list, weapon];
                edits[donor] = edited;
                home = donor;
                break;
            }
            weapon.Donor = home ?? throw new InvalidOperationException(
                $"{weapon.Name}: no room left in the weapon files of {string.Join(", ", tried)} (each would need another 64 KB chunk).");
        }

        return (placed, edits, originals, timings, accuracies);
    }

    /// <summary>How <paramref name="weapon"/> of <paramref name="file"/> handles: its flags, and whether its standard magazine hangs under it.</summary>
    internal static Gta6WeaponHandling HandlingOf(byte[] file, uint weapon, IReadOnlyDictionary<uint, ulong> elements, byte[] archetypes) =>
        new(Gta6WeaponMetadata.TwoHanded(file, weapon), MagazineBounds(file, weapon, elements, archetypes) is { } magazine && magazine.Minimum.Z < -BoxMagazineDepth,
            Gta6WeaponMetadata.Automatic(file, weapon));

    static (Vector3 Minimum, Vector3 Maximum)? MagazineBounds(byte[] file, uint weapon, IReadOnlyDictionary<uint, ulong> elements, byte[] archetypes) =>
        Gta6WeaponMetadata.MagazineModel(file, weapon, elements) is { } model ? Gta6WeaponModels.Bounds(archetypes, model) : null;

    static List<string> Rebuild(Gta6StockWeapons stock, string gameFolder, string modsFolder, Rpf9Keys keys, Gta6WeaponAddonState state)
    {
        var log = new List<string>();
        string packs = Gta6ModsArchive.Ready(gameFolder, modsFolder, "packs.rpf", keys);
        var (placed, edits, originals, timings, accuracies) = Place(stock, state);

        var redirects = new List<Rpf9Redirect>();
        using (var rewind = Gta6ModsRewind.Begin(modsFolder, keys, packs, owner => owner == MetadataOwner))
        {
            foreach (var (donor, weapons) in placed)
            {
                var (file, data) = originals[donor];
                redirects.Add(Gta6AddonParts.RedirectNestedFile(packs, keys, Gta6WeaponMetadata.NestedPath, file.Path, edits[donor]).Redirect);
                log.Add($"{donor}'s weapon file ({data.Length:N0} -> {edits[donor].Length:N0} bytes): {string.Join(", ", weapons.Select(w => w.Name))}.");
                bool automatic = Gta6WeaponMetadata.Automatic(data, GtaHash.Joaat(donor));
                foreach (var weapon in weapons.Where(w => w.Stats?.Automatic is bool own && own != automatic))
                    log.Add($"{weapon.Name} fires {(automatic ? "one shot a pull" : "on while the trigger is held")}, unlike its donor.");
            }
            foreach (var file in timings)
            {
                var own = placed.SelectMany(p => p.Value.Where(w => w.Stats?.ShotInterval > 0)
                    .Select(w => (Weapon: w.Name, Stock: Gta6WeaponMetadata.Timing(originals[p.Key].Data, GtaHash.Joaat(p.Key)), Interval: w.Stats!.ShotInterval!.Value)))
                    .Where(w => file.ShotIntervals.ContainsKey(w.Stock)).ToList();
                if (own.Count == 0)
                    continue;
                var edited = Gta6WeaponMetadata.AddTimings(file.Data, own);
                if (!Gta6WeaponMetadata.FitsChunks(file.Data, edited))
                    throw new InvalidOperationException("The game's file of weapon timings has no room for more weapons.");
                redirects.Add(Gta6AddonParts.RedirectNestedFile(packs, keys, Gta6WeaponMetadata.NestedPath, file.Path, edited).Redirect);
                log.Add("Seconds between shots: " + string.Join(", ", own.Select(w =>
                    FormattableString.Invariant($"{w.Weapon} {w.Interval:0.###} (its donor's {file.ShotIntervals[w.Stock]:0.###})"))) + ".");
            }
            if (accuracies != null && Spreads(placed, originals, accuracies, log) is { Count: > 0 } spreads)
            {
                var edited = Gta6WeaponMetadata.AddAccuracies(accuracies.Data, spreads);
                if (!Gta6WeaponMetadata.FitsChunks(accuracies.Data, edited))
                    throw new InvalidOperationException("The game's file of weapon accuracies has no room for more weapons.");
                redirects.Add(Gta6AddonParts.RedirectNestedFile(packs, keys, Gta6WeaponMetadata.NestedPath, accuracies.Path, edited).Redirect);
            }
            var addons = state.Weapons.Select(w => new Gta6WeaponDecisionTrees.Addon(GtaHash.Joaat(w.Name), GtaHash.Joaat(w.Donor), w.DonorsBranch)).ToList();
            foreach (string path in Gta6WeaponDecisionTrees.Paths)
            {
                var original = Gta6WeaponDecisionTrees.Extract(Path.Combine(gameFolder, "packs.rpf"), keys, path);
                var (edited, added) = Gta6WeaponDecisionTrees.AddWeapons(original, addons);
                if (added == 0)
                    continue;
                if (!Gta6WeaponMetadata.FitsChunks(original, edited))
                    throw new InvalidOperationException($"{Path.GetFileName(path)} has no room for more weapons.");
                redirects.Add(Gta6AddonParts.RedirectFile(packs, keys, path, edited).Redirect);
                log.Add($"{Path.GetFileName(path)}: {added} animation choice(s) for the addon weapons.");
            }
            Write(modsFolder, MetadataOwner, redirects);
            rewind.Finish();
        }
        log.AddRange(RebuildModels(stock, gameFolder, modsFolder, keys, state));
        log.AddRange(RebuildSounds(gameFolder, modsFolder, keys, state, originals));
        RebuildPictures(gameFolder, modsFolder, keys, state, originals, log);
        var items = Items(state, donor => originals[donor].Data, Gta6WeaponPictures.Installed(modsFolder));
        log.AddRange(Gta6ItemInstaller.Rebuild(gameFolder, modsFolder, keys, [.. items.Select(item => item.Catalog)]));
        log.AddRange(RebuildText(gameFolder, modsFolder, keys, items));
        stock.Held();
        return log;
    }

    // The spread of each addon that has one of its own: its donor's, scaled, within those of the donor's group.
    static List<(string Weapon, uint Stock, float Spread)> Spreads(Dictionary<string, List<Gta6WeaponAddon>> placed,
        Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals, Gta6WeaponMetadata.AccuracyFile accuracies, List<string> log)
    {
        var spreads = new List<(string Weapon, uint Stock, float Spread)>();
        foreach (var (donor, weapons) in placed)
        {
            var (stock, group) = Gta6WeaponMetadata.Accuracy(originals[donor].Data, GtaHash.Joaat(donor));
            if (!accuracies.Spreads.TryGetValue(stock, out float usual))
                continue;
            foreach (var weapon in weapons)
                if (weapon.Stats?.SpreadRatio is > 0 and float ratio)
                {
                    float spread = accuracies.Scaled(stock, group, ratio);
                    spreads.Add((weapon.Name, stock, spread));
                    log.Add(FormattableString.Invariant($"{weapon.Name}: its shots spread {spread:0.##} (its donor's {usual:0.##}); in GTA V {ratio:0.##} times its usual gun of the kind")
                        + (Math.Abs(spread - usual * ratio) < 0.005f ? "." : ", but GTA VI's own of the kind go no further."));
                }
        }
        return spreads;
    }

    /// <summary>A weapon's or a magazine's item: its name, the stock item it is copied from, its texts, and a weapon's own magazine and pictures.</summary>
    internal sealed record WeaponItem(string Name, uint Donor, string DisplayName, string Description, Gta6CatalogMagazine? Magazine = null, Gta6CatalogPictures? Pictures = null)
    {
        public Gta6CatalogItem Catalog
        {
            get
            {
                var (fullName, description) = Gta6ItemCatalog.Labels(Name);
                return new Gta6CatalogItem(Donor, GtaHash.Joaat(Name), fullName, description, Magazine: Magazine, Pictures: Pictures);
            }
        }
    }

    /// <summary>The items of the addon weapons installed, for the item catalog (<see cref="Gta6ItemInstaller"/>).</summary>
    internal static IReadOnlyList<Gta6CatalogItem> CatalogItems(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var state = Load(modsFolder);
        if (state.Weapons.Count == 0)
            return [];
        var stock = new Gta6StockWeapons(gameFolder, keys);
        var donors = state.Weapons.Select(w => w.Donor).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(donor => donor, donor =>
            stock.Data(stock.FileOf(GtaHash.Joaat(donor)) ?? throw new InvalidDataException($"GTA VI has no weapon {donor}.")), StringComparer.OrdinalIgnoreCase);
        return [.. Items(state, donor => donors[donor], Gta6WeaponPictures.Installed(modsFolder)).Select(item => item.Catalog)];
    }

    // The items of the weapons, then of their magazines. `donorFile` gives a donor's weapon file as the game has it, `pictures` the textures installed.
    internal static List<WeaponItem> Items(Gta6WeaponAddonState state, Func<string, byte[]> donorFile, IReadOnlySet<ulong> pictures)
    {
        var weapons = new List<WeaponItem>();
        var magazines = new List<WeaponItem>();
        foreach (var weapon in state.Weapons)
        {
            byte[] file = donorFile(weapon.Donor);
            uint donor = GtaHash.Joaat(weapon.Donor);
            Gta6CatalogMagazine? own = null;
            if (weapon is { Model: not null, Magazine: { } magazine } && Gta6WeaponMetadata.StandardMagazine(file, donor) is { } standard)
            {
                string name = Gta6WeaponMetadata.MagazineOf(weapon.Name);
                own = new Gta6CatalogMagazine(Gta6WeaponMetadata.Magazines(file, donor), GtaHash.Joaat(name));
                magazines.Add(new WeaponItem(name, standard, $"{weapon.DisplayName} Magazine",
                    $"The {magazine.Rounds}-round magazine of the {weapon.DisplayName}."));
            }
            var pictured = Gta6WeaponPictures.NamesOf(weapon.Spec);
            weapons.Add(new WeaponItem(weapon.Spec, Gta6WeaponMetadata.Spec(file, donor), weapon.DisplayName,
                $"{weapon.DisplayName}, a GTA V weapon brought over by OpenSix.", own, weapon.Pictures && pictures.Contains(Rpf9Names.Hash(pictured.Colour)) ? pictured : null));
        }
        return [.. weapons, .. magazines];
    }

    // The addons' own models: their files added to models/weapons.rpf (in data.rpf, found by name through
    // the plugin's named lookup) and their archetypes to its weapons.psin.
    static List<string> RebuildModels(Gta6StockWeapons stock, string gameFolder, string modsFolder, Rpf9Keys keys, Gta6WeaponAddonState state)
    {
        var log = new List<string>();
        var models = state.Weapons.Where(w => w.Model != null).ToList();
        if (models.Count == 0 && Rpf9Manifest.Find(modsFolder, ModelsOwner) == null)
            return log;
        string data = Gta6ModsArchive.Ready(gameFolder, modsFolder, "data.rpf", keys);
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, data, owner => owner == ModelsOwner);
        var lines = new List<string>();
        if (models.Count > 0)
        {
            byte[] psin = stock.Archetypes;
            // A model hangs where its donor's frame (or receiver) does.
            uint AttachBone(Gta6WeaponAddon w) =>
                HeldParts(stock, w.Donor) is { } parts && Gta6WeaponModels.AttachBone(psin, parts.Frame) is { } bone ? bone : Gta6WeaponModels.FrameBone;
            Gta6WeaponModel Kept(Gta6WeaponAddon w, string name, List<ulong> flags, float[] minimum, float[] maximum, uint attachBone) => new(name,
                [.. Gta6WeaponModels.Levels.Select((level, i) => (File.ReadAllBytes(Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, w.Name, name + level + ".zdr")), flags[i]))],
                new(minimum), new(maximum), attachBone);
            var built = models.DistinctBy(w => w.Model).Select(w => Kept(w, w.Model!, w.ModelFlags, w.ModelMinimum, w.ModelMaximum, AttachBone(w)))
                .Concat(models.Where(w => w.MagazineFlags.Count > 0).DistinctBy(w => w.Magazine!.Model)
                    .Select(w => Kept(w, w.Magazine!.Model!, w.MagazineFlags, w.MagazineMinimum, w.MagazineMaximum, Gta6WeaponModels.MagazineBone))).ToList();
            var edited = Gta6WeaponModels.AddArchetypes(psin, built);
            if (!Gta6WeaponMetadata.FitsChunks(psin, edited))
                throw new InvalidOperationException($"{Gta6WeaponModels.ArchetypeFile} has no room left for {built.Count} more weapon models.");
            lines.Add(Gta6AddonParts.RedirectNestedFile(data, keys, Gta6WeaponModels.NestedPath, Gta6WeaponModels.ArchetypeFile, edited).Redirect.ToLine());
            using (var archives = new Gta6NestedArchives(data, keys))
                foreach (var model in built)
                    for (int i = 0; i < Gta6WeaponModels.Levels.Length; i++)
                    {
                        string level = Gta6WeaponModels.Levels[i];
                        lines.Add(Gta6AddonParts.AddEntry(archives, Gta6WeaponModels.NestedPath,
                            a => a.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6WeaponModels.Template + level)),
                            model.Name + level, model.Levels[i].Data, model.Levels[i].Flags, Gta6DrawableFile.DrawableKind).ToLine());
                    }
            log.Add($"Weapon models: {string.Join(", ", built.Select(m => m.Name))} added to {Gta6WeaponModels.NestedPath}.rpf.");
        }
        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Weapons, ModelsOwner, [new Rpf9ManifestSection(NamedLookupSection, lines)]);
        rewind.Finish();
        return log;
    }

    // The addons' own gunshots: their banks added to audio.rpf's sfx/core.resident (found by name through the plugin's named
    // lookup) and registered in the AudioConfig module, their records in the GameObjects and Sounds modules.
    static List<string> RebuildSounds(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6WeaponAddonState state,
        Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals)
    {
        var log = new List<string>();
        if (!HasSounds(modsFolder, state))
            return log;
        string audio = Gta6ModsArchive.Ready(gameFolder, modsFolder, "audio.rpf", keys);
        // Read before the rewind takes the other owners' data out of the archive.
        var (banks, modules) = SoundData(gameFolder, modsFolder, audio, keys, state, originals);
        using var rewind = Gta6ModsRewind.BeginKeepingOld(modsFolder, keys, audio, SoundsOwner);
        var lines = new List<string>();
        foreach (var (path, data) in modules)
            lines.Add(Gta6AddonParts.RedirectNestedFile(audio, keys, Gta6WeaponSounds.MetadataArchive, path, data).Redirect.ToLine());
        foreach (var (bank, data) in banks)
            lines.Add(Gta6AddonParts.AddFile(audio, keys, Gta6WeaponSounds.ResidentArchive, Gta6WeaponSounds.FindTemplate, bank + ".awc", data).ToLine());
        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.WeaponSounds, SoundsOwner, [new Rpf9ManifestSection(NamedLookupSection, lines)]);
        rewind.Finish();
        if (banks.Count > 0)
            log.Add($"Weapon sounds: {string.Join(", ", state.Weapons.Where(w => w.Sound != null).Select(w => w.Name))} fire their own gunshots.");
        foreach (var (_, owners) in Rpf9Manifest.Conflicts(modsFolder).Where(conflict => conflict.Owners.Contains(SoundsOwner) && conflict.Owners[^1] != SoundsOwner))
            log.Add($"Warning: {owners[^1]} changes an audio module after the weapons, whose gunshots may be silent.");
        return log;
    }

    // The weapons' banks, and the audio modules with their gunshots made on the other owners' as installed now (none of either
    // when no weapon has its own).
    static (List<(string Name, byte[] Data)> Banks, IReadOnlyList<(string Path, byte[] Data)> Modules) SoundData(string gameFolder, string modsFolder, string audio,
        Rpf9Keys keys, Gta6WeaponAddonState state, Dictionary<string, (Gta6WeaponMetadata.WeaponFile File, byte[] Data)> originals)
    {
        var sounding = state.Weapons.Where(w => w.Sound != null).ToList();
        if (sounding.Count == 0)
            return ([], []);
        var banks = sounding.Select(w => (Name: w.Sound!, Data: File.ReadAllBytes(Path.Combine(modsFolder, Gta6ModsPaths.WeaponModels, w.Name, w.Sound + ".awc")))).ToList();
        var weapons = sounding.Zip(banks, (w, bank) => new Gta6WeaponSound(w.Name, Gta6WeaponMetadata.Audio(originals[w.Donor].Data, GtaHash.Joaat(w.Donor)),
            bank.Name, Gta6WeaponSounds.Boost(bank.Data), w.Stats?.ShotInterval, w.Stats?.Automatic == false)).ToList();
        var before = Rpf9Manifest.Read(modsFolder).Where(file => file.Owner != SoundsOwner && Rpf9Manifest.LayerOf(file.Path) < Rpf9ManifestLayer.WeaponSounds)
            .SelectMany(file => file.Lines).ToList();
        return (banks, Gta6WeaponSounds.Edit(gameFolder, audio, before, keys, weapons, banks));
    }

    // The addons' names and descriptions in every language's item text (the text database of data.rpf/data/lang/
    // <language>_final.rpf that holds the donors' item names: the game's items are labelled by their spec).
    static List<string> RebuildText(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyList<WeaponItem> items)
    {
        var log = new List<string>();
        if (items.Count == 0 && Rpf9Manifest.Find(modsFolder, TextOwner) == null)
            return log;
        string data = Gta6ModsArchive.Ready(gameFolder, modsFolder, "data.rpf", keys);
        using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, data, owner => owner == TextOwner);
        var redirects = new List<Rpf9Redirect>();
        if (items.Count > 0)
        {
            var labels = new Dictionary<uint, string>();
            foreach (var item in items)
            {
                var (fullName, description) = Gta6ItemCatalog.Labels(item.Name);
                labels[GtaHash.Joaat(item.Name)] = labels[fullName] = item.DisplayName;
                labels[description] = item.Description;
            }
            uint marker = items[0].Donor;
            var found = new List<(string Nested, string Path, byte[] Text, ulong Flags, uint Kind)>();
            int hint = -1;
            using (var archive = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared()))
                foreach (var (path, nested) in Gta6TextDatabase.LanguageArchives(archive))
                {
                    using var language = archive.OpenNested(nested);
                    if (ItemText(language, marker, hint) is { } entry)
                    {
                        hint = entry.Index;
                        found.Add((path, entry.Path, language.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF));
                    }
                }
            foreach (var (nested, path, text, flags, kind) in found)
            {
                byte[] edited;
                ulong editedFlags;
                try
                {
                    (edited, editedFlags) = Gta6TextDatabase.AddLabels(text, flags, labels);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException)
                {
                    log.Add($"Weapon names: {nested} left as it is ({error.Message})");
                    continue;
                }
                redirects.Add(Gta6AddonParts.RedirectEntry(data, keys, nested,
                    a => a.Entries.FirstOrDefault(e => e.IsResource && e.Path == path), edited, editedFlags, kind, wholeChunks: true).Redirect);
            }
            log.Add($"Weapon names: {items.Count} item(s) named in {redirects.Count} of {found.Count} languages' item text.");
        }
        Write(modsFolder, TextOwner, redirects);
        rewind.Finish();
        return log;
    }

    // The language's text database that holds the label `marker` (a donor's item name): the entry at `hint` (where the last
    // language had it, as every language lists the same databases) first.
    static Rpf9Entry? ItemText(Rpf9Archive language, uint marker, int hint)
    {
        var candidates = language.Entries.Where(e => e.IsResource && (e.Path ?? "").EndsWith(".zldbmt", StringComparison.OrdinalIgnoreCase));
        foreach (var entry in candidates.OrderBy(e => e.Index == hint ? 0 : 1))
        {
            Gta6TextDatabase? text;
            try
            {
                text = Gta6TextDatabase.TryRead(Gta6Pso.LoadResource(language.Extract(entry), entry.ResourceFlags!.Value));
            }
            catch (InvalidDataException)
            {
                // Some text databases hold entries the reader doesn't take; the item text is not among them.
                continue;
            }
            if (text != null && text.Entries.Any(e => e.Hash == marker))
                return entry;
        }
        return null;
    }

    static void Write(string modsFolder, string owner, List<Rpf9Redirect> redirects)
    {
        if (redirects.Count == 0)
            Rpf9Manifest.Remove(modsFolder, owner);
        else
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Weapons, owner, redirects);
    }
}
