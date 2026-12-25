using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>The game's weapons for scenes, each put together from the parts it comes with. What is read of the game is read once.</summary>
public sealed class Gta6SceneWeapons
{
    /// <summary>What every weapon's name starts with; people may leave it out.</summary>
    public const string Prefix = "weapon_";

    // What the game's data has nowhere that is known, by the second word of a weapon's name: the flash (the data has it by the ammunition and what is
    // fitted to the muzzle), how a shot pushes the hand, and the kinds of grip its hands have.
    sealed record Family(string? Flash, Gta6Recoil Recoil, string? FirstGrip, string? SecondGrip);

    static readonly Dictionary<string, Family> Families = new(StringComparer.Ordinal)
    {
        ["pistol"] = new("weap_muz_handgun", new(0.03f, 0.02f, 8), Gta6WeaponGrip.Pistol, Gta6WeaponGrip.Pistol),
        ["revolver"] = new("weap_muz_handgun", new(0.04f, 0.035f, 13), Gta6WeaponGrip.Pistol, Gta6WeaponGrip.Pistol),
        ["special"] = new("weap_muz_handgun", new(0.03f, 0.025f, 9), Gta6WeaponGrip.Pistol, Gta6WeaponGrip.Pistol),
        ["smg"] = new("weap_muz_handgun", new(0.012f, 0.005f, 1.5f), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["shotgun"] = new("weap_muz_shotgun", new(0.06f, 0.02f, 6), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["sniper"] = new("weap_muz_rifle", new(0.05f, 0.015f, 4), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["autorifle"] = new("weap_muz_rifle", new(0.015f, 0.005f, 1.5f), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["tacrifle"] = new("weap_muz_rifle", new(0.03f, 0.01f, 3), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["heavy"] = new("weap_muz_rifle", new(0.02f, 0.005f, 1.5f), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["launched"] = new("weap_muz_grenade_launcher", new(0.04f, 0.02f, 5), Gta6WeaponGrip.LongGun, Gta6WeaponGrip.LongGun),
        ["melee"] = new(null, default, Gta6WeaponGrip.Shaft, null),
        ["tool"] = new(null, default, Gta6WeaponGrip.Shaft, null),
        ["thrown"] = new(null, default, Gta6WeaponGrip.Ball, null),
    };

    // Those that differ from the rest of their family, by their whole names.
    static readonly Dictionary<string, Func<Family, Family>> Others = new(StringComparer.Ordinal)
    {
        ["weapon_launched_rpg"] = family => family with { Flash = "weap_muz_rpg" },
        ["weapon_launched_speargun"] = family => family with { Flash = "weap_muz_speargun" },
        ["weapon_special_stungun"] = family => family with { Flash = "weap_muz_stungun", Recoil = new(0.004f, 0, 1) },
    };

    // The weapons whose grip is another one than the rest of their family's, by their names without what all have in common: the fingers of these clips come closest to
    // their surface, as measured with the game's models.
    static readonly Dictionary<string, string> Grips = new (string Kind, string Weapons)[]
    {
        (Gta6WeaponGrip.Box, "autorifle_bullpup autorifle_special shotgun_assault smg_heavy smg_micro smg_tactical sniper_service"),
        (Gta6WeaponGrip.Stock, "launched_compactgl shotgun_double shotgun_pumpaction shotgun_sbs shotgun_semiauto tacrifle_carbine tacrifle_marksman tacrifle_sporting"),
        (Gta6WeaponGrip.Slim, "launched_speargun sniper_country sniper_hunter tool_detector"),
        (Gta6WeaponGrip.Rod, "melee_baton melee_knife_spring melee_knuckle tool_fuelcan"),
        (Gta6WeaponGrip.Shaft, "sports_fishingrod sports_tennis_racket thrown_flashbang thrown_molotov"),
        (Gta6WeaponGrip.Tube, "launched_rpg"), (Gta6WeaponGrip.Lamp, "tool_flashlight"), (Gta6WeaponGrip.Camera, "tool_camera"), (Gta6WeaponGrip.Binoculars, "tool_binoculars"),
    }.SelectMany(grip => grip.Weapons.Split(' '), (grip, weapon) => (weapon, grip.Kind)).ToDictionary(StringComparer.Ordinal);

    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly Lazy<(IReadOnlyList<Gta6StandardWeapon> Weapons, IReadOnlyDictionary<uint, string> Titles, Dictionary<ulong, (ulong File, uint HangsFrom)> Models)> stock;

    public Gta6SceneWeapons(string gameFolder, Rpf9Keys keys)
    {
        (this.gameFolder, this.keys) = (gameFolder, keys);
        stock = new(() =>
        {
            var weapons = Gta6WeaponMetadata.Standard(Path.Combine(gameFolder, "packs.rpf"), keys, Gta6ItemCatalog.Extract(Path.Combine(gameFolder, Gta6ItemCatalog.Archive), keys));
            return (weapons, Titles(weapons.Select(weapon => weapon.Spec).ToHashSet()), Gta6WeaponModels.Parts(Gta6WeaponModels.Archetypes(gameFolder, keys)));
        });
    }

    /// <summary>The weapons that show something in the hand, with the names people know them by.</summary>
    public IReadOnlyList<Gta6ModelName> Listed => [.. stock.Value.Weapons.Select(weapon => new Gta6ModelName(weapon.Name, FamilyOf(weapon.Name), stock.Value.Titles.GetValueOrDefault(weapon.Spec)))];

    /// <summary>A weapon's whole name; people may leave out what all have in common.</summary>
    public static string FullName(string name) => name.Trim().ToLowerInvariant() is var plain && plain.StartsWith(Prefix, StringComparison.Ordinal) ? plain : Prefix + plain;

    static string FamilyOf(string name) => name.Split('_')[1];

    /// <summary>A weapon as it comes; says so when the game has none of that name.</summary>
    /// <param name="prop">The model of the game's prop with such a hash of its name, null for none: a crowbar or a fuel can is one that lies about too, and has no model of its own.</param>
    public Gta6SceneModel Read(string name, Func<ulong, Gta6Drawable?> prop)
    {
        string wanted = FullName(name);
        var weapon = stock.Value.Weapons.FirstOrDefault(weapon => weapon.Name == wanted) ?? throw new ArgumentException($"The game has no weapon \"{name}\". anim-weapons lists them.");
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        using var archive = data.OpenNested(data.Entries.First(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(Gta6WeaponModels.NestedPath)));
        var models = stock.Value.Models;
        var parts = weapon.Parts.Where(part => models.ContainsKey(part.Model)).Select(part => (Part: part, Model: Gta6WeaponModels.Load(archive, models[part.Model].File))).Where(part => part.Model != null)
            .Select(part => new Gta6HungPart(part.Model!, part.Part.Scale, part.Part.IsRoot, models[part.Part.Model].HangsFrom, [.. part.Part.Others.Where(models.ContainsKey).Select(other => models[other].HangsFrom)])).ToList();
        if (parts.Count == 0)
            parts.AddRange(weapon.Parts.Select(part => (Part: part, Model: prop(part.Model))).Where(part => part.Model != null).Select(part => new Gta6HungPart(part.Model!, part.Part.Scale, part.Part.IsRoot, 0, [])));
        var (model, isFrontHandle) = Gta6HungPart.Assemble(weapon.Name, parts);
        if (!model.Spots.ContainsKey(Gta6SceneWeapon.FirstSpot))
            model = model with { Spots = new Dictionary<string, Gta6Placement>(model.Spots, StringComparer.OrdinalIgnoreCase) { [Gta6SceneWeapon.FirstSpot] = GripWithoutBone(model) } };
        var family = Families.GetValueOrDefault(FamilyOf(weapon.Name)) ?? new Family(null, default, null, null);
        if (Others.TryGetValue(weapon.Name, out var differ))
            family = differ(family);
        return model with
        {
            Weapon = new Gta6SceneWeapon(weapon.Spec, weapon.TwoHanded, weapon.Automatic, weapon.ShotInterval, weapon.Damage, family.Flash == null ? null : MuzzleOf(model), family.Flash, family.Recoil,
                Grips.GetValueOrDefault(weapon.Name[Prefix.Length..], family.FirstGrip!), isFrontHandle ? Gta6WeaponGrip.FrontHandle : family.SecondGrip),
        };
    }

    // Where a hand is on what has no bone for it (a crowbar, a mine, a ball): round the lower end of something long, as on the game's hammer and racket, and
    // with the palm on the side of everything else.
    static Gta6Placement GripWithoutBone(Gta6SceneModel model)
    {
        const float FromTheEnd = 0.08f, Long = 3;
        var size = model.High - model.Low;
        var middle = (model.High + model.Low) / 2;
        return new Gta6Placement(size.Z > Long * Math.Max(size.X, size.Y) ? new Vector3(0, 0, model.Low.Z + FromTheEnd) : middle with { Y = model.High.Y }, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2));
    }

    // The end of what is fitted to the barrel, or of the barrel, or where something could be fitted.
    static Vector3? MuzzleOf(Gta6SceneModel model) => new[] { "wpn_vfx_muzzle", "wpn_vfx_barrel", "wap_muzzle" }.Where(model.Spots.ContainsKey).Select(spot => (Vector3?)model.Spots[spot].Position).FirstOrDefault();

    // What people know the weapons by, in English. The game's texts have a weapon's name under its spec.
    IReadOnlyDictionary<uint, string> Titles(IReadOnlySet<uint> specs)
    {
        const string English = "data/lang/american_final";
        using var data = Rpf9Archive.Open(Path.Combine(gameFolder, "data.rpf"), keys, Rpf9Names.Shared());
        var titles = new Dictionary<uint, string>();
        if (data.Entries.FirstOrDefault(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(English)) is not { } language)
            return titles;
        using var texts = data.OpenNested(language);
        foreach (var entry in texts.Entries.Where(entry => entry.IsResource))
            foreach (var (label, text) in Texts(texts, entry).Where(text => specs.Contains(text.Hash)))
                titles.TryAdd(label, text);
        return titles;
    }

    static IReadOnlyList<(uint Hash, string Text)> Texts(Rpf9Archive archive, Rpf9Entry entry)
    {
        try
        {
            return Gta6TextDatabase.TryRead(Gta6Pso.LoadResource(archive.Extract(entry), entry.ResourceFlags!.Value))?.Entries ?? [];
        }
        catch (InvalidDataException)
        {
            // Not all of the archive's files are texts.
            return [];
        }
    }
}

/// <summary>A part of a weapon with the bone of another part that it hangs from (its joaat, 0 for none).</summary>
/// <param name="Others">The bones that what else could be in its place hangs from.</param>
sealed record Gta6HungPart(Gta6Drawable Model, float Scale, bool IsRoot, uint HangsFrom, IReadOnlyList<uint> Others)
{
    // Handles for the second hand, unlike a handguard.
    static readonly uint[] FrontGrips = [GtaHash.Joaat("WAP_FGrip"), GtaHash.Joaat("WAP_FrontGrip")];

    /// <summary>Puts parts together to one model that is in one piece. What hangs from nothing that is there is left out.</summary>
    /// <returns>The model, and whether the second hand is on a handle.</returns>
    public static (Gta6SceneModel Model, bool IsFrontHandle) Assemble(string name, IReadOnlyList<Gta6HungPart> parts)
    {
        var first = parts.FirstOrDefault(part => part.IsRoot) ?? parts.FirstOrDefault() ?? throw new InvalidDataException($"{name} has nothing to show.");
        var placed = new List<(Gta6HungPart Part, Matrix4x4 Place)> { (first, Matrix4x4.CreateScale(first.Scale)) };
        var waiting = parts.Where(part => part != first).ToList();
        Matrix4x4? On(uint bone) => placed.Select(carrier => carrier.Part.Socket(bone) is { } socket ? socket * carrier.Place : (Matrix4x4?)null).FirstOrDefault(place => place != null);
        // When no part has the bone, the place is where the others for it hang: a rifle has none for its scope, but the one of the rail that a dot sight is on.
        foreach (bool byOthers in new[] { false, true })
            for (int before = 0; before != placed.Count;)
            {
                before = placed.Count;
                foreach (var part in waiting.ToArray())
                    if ((byOthers ? part.Others.Prepend(part.HangsFrom) : [part.HangsFrom]).Select(On).FirstOrDefault(found => found != null) is { } place)
                    {
                        placed.Add((part, Matrix4x4.CreateScale(part.Scale) * place));
                        waiting.Remove(part);
                    }
            }
        // The second hand is on a handle rather than on the handguard that this is on.
        placed = [.. placed.OrderBy(part => !FrontGrips.Contains(part.Part.HangsFrom))];
        uint second = GtaHash.Joaat(Gta6SceneWeapon.SecondSpot);
        // A root has a rough shape of the whole weapon too. It isn't what is seen in the hand: that of the heavy revolver lies on its side.
        bool hasParts = placed.Exists(part => !part.Part.IsRoot && part.Part.Model.Model.Lods.Any(lod => lod.Count > 0));
        return (Gta6SceneModel.Of(name, placed.Select(part => (part.Part.Model, part.Place, !hasParts || !part.Part.IsRoot))),
            placed.Find(part => part.Part.Model.Skeleton?.IndexOf(second) >= 0).Part is { } on && FrontGrips.Contains(on.HangsFrom));
    }

    // A bone's place in the part, by its joaat. A receiver may call the bone of the pistol grip by another name than the grip does.
    Matrix4x4? Socket(uint bone)
    {
        if (Model.Skeleton is not { } skeleton || bone == 0)
            return null;
        int index = skeleton.IndexOf(bone);
        if (index < 0 && bone == Gta6WeaponMetadata.GripSocket)
            index = skeleton.IndexOf(Gta6WeaponMetadata.OtherGripSocket);
        return index < 0 ? null : skeleton.ToSkeleton().Bones[index].Global;
    }
}
