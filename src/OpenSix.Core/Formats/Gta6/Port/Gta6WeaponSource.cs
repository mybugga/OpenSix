using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A weapon a GTA V weapon mod defines (a <c>CWeaponInfo</c> of its weapons meta).</summary>
/// <param name="Name">The weapon's name (<c>WEAPON_*</c>).</param>
/// <param name="Group">Its weapon group (<c>GROUP_PISTOL</c>...), which picks the GTA VI donor.</param>
/// <param name="Model">Its model's name.</param>
/// <param name="DisplayName">The name the mod's text gives it (its <c>HumanNameHash</c> label), else one made from its name.</param>
/// <param name="Range">Its range in metres (<c>WeaponRange</c>), when the meta gives one.</param>
/// <param name="Audio">Its audio item (<c>Audio</c>), the sounds GTA V plays for it.</param>
/// <param name="Stats">Its damage, magazine and rate of fire (<c>Damage</c>, <c>ClipSize</c>, <c>DamageFallOff*</c>, <c>TimeBetweenShots</c>,
/// the flag <c>Automatic</c>).</param>
public sealed record Gta6WeaponSourceWeapon(string Name, string Group, string Model, string DisplayName, float? Range, string? Audio, Gta6WeaponStats Stats)
{
    /// <summary>The model a variant the weapon comes with (a default <c>CWeaponComponentVariantModelInfo</c>) shows in place of <see cref="Model"/>.</summary>
    public string? VariantModel { get; init; }
    /// <summary>Whether it is held with both hands (the flag <c>TwoHanded</c>).</summary>
    public bool TwoHanded { get; init; }
    /// <summary>How wide its shots spread (<c>AccuracySpread</c>); null when its info gives none, or 0.</summary>
    public float? Spread { get; init; }
    /// <summary>The parts the weapon comes with, models of their own (its default components).</summary>
    public IReadOnlyList<Gta6WeaponSourcePart> Parts { get; init; } = [];
}

/// <summary>A part a GTA V weapon comes with: a component its weapon info lists as default (its magazine, barrel, sights, stock...).</summary>
/// <param name="Model">The part's model.</param>
/// <param name="Bone">The weapon's bone it hangs from (<c>WAPClip</c>).</param>
/// <param name="PartBone">Its own bone that goes there (<c>AAPClip</c>).</param>
/// <param name="Magazine">Whether it is the weapon's magazine (a <c>CWeaponComponentClipInfo</c>).</param>
public sealed record Gta6WeaponSourcePart(string Model, string Bone, string PartBone, bool Magazine);

/// <summary>
/// Reads GTA V weapon mods as the weapon porter takes them: an add-on <c>dlc.rpf</c>, a .zip of one or more (or of loose
/// files), or a folder. The weapons are the <c>CWeaponInfo</c> items of every meta it holds (any file name: mods ship
/// <c>weapons.meta</c>, <c>weaponpistol44.meta</c>...); their names come from the mod's text (<c>.gxt2</c>, in its
/// <c>americandlc.rpf</c> or loose). A replace mod (models only, for a weapon GTA V already has) defines no weapon: GTA V's
/// own definition of the weapon that has the model is taken for it (<see cref="GameWeapons"/>).
/// </summary>
public static class Gta6WeaponSource
{
    /// <summary>Every weapon <paramref name="source"/> defines.</summary>
    public static IReadOnlyList<Gta6WeaponSourceWeapon> Read(string source, GtaVKeys? gtavKeys = null)
    {
        var metas = new List<XDocument>();
        var texts = new Dictionary<uint, string>();
        VisitSource(source, gtavKeys, models: false, (name, data) => Take(name, data, metas, texts));
        return Weapons(metas, texts);
    }

    /// <summary>
    /// The weapons of GTA V itself whose model is one of <paramref name="models"/> (names without extension), as its installation
    /// in <paramref name="gtavFolder"/> defines them: in update.rpf, for its own weapons and those of its DLC packs.
    /// </summary>
    public static IReadOnlyList<Gta6WeaponSourceWeapon> GameWeapons(string gtavFolder, GtaVKeys? keys, IReadOnlySet<string> models)
    {
        var (metas, texts) = GameData(gtavFolder, keys);
        return [.. Weapons(metas, texts).Where(weapon => weapon.Group.Length > 0 && models.Contains(weapon.Model)).DistinctBy(weapon => weapon.Model, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The usual spread of GTA V's own guns of each group: the middle one of those that have a model and any spread.</summary>
    public static IReadOnlyDictionary<string, float> UsualSpreads(string gtavFolder, GtaVKeys? keys)
    {
        var (metas, texts) = GameData(gtavFolder, keys);
        return Weapons(metas, texts).Where(weapon => weapon is { Group.Length: > 0, Model.Length: > 0, Spread: not null }).GroupBy(weapon => weapon.Group, weapon => weapon.Spread!.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Order().ElementAt(group.Count() / 2), StringComparer.OrdinalIgnoreCase);
    }

    // The files of GTA V's own that define its weapons, and the texts that name them.
    static (List<XDocument> Metas, Dictionary<uint, string> Texts) GameData(string gtavFolder, GtaVKeys? keys)
    {
        var metas = new List<XDocument>();
        var texts = new Dictionary<uint, string>();
        // update.rpf's text has what was added or changed since, the game's own archive the rest.
        foreach (string path in new[] { Path.Combine(gtavFolder, "update", "update.rpf"), Path.Combine(gtavFolder, "x64b.rpf") }.Where(File.Exists))
        {
            using var archive = Rpf7Archive.Open(path, keys);
            foreach (var entry in archive.Entries.OfType<Rpf7BinaryFile>())
                if (entry.Path.Contains(@"data\ai\", StringComparison.OrdinalIgnoreCase) && entry.Name.StartsWith("weapon", StringComparison.OrdinalIgnoreCase)
                    && !entry.Name.StartsWith("weaponanimations", StringComparison.OrdinalIgnoreCase))
                    Take(entry.Name, () => archive.Extract(entry), metas, texts);
                else if (entry.Path.Contains(@"data\lang\american", StringComparison.OrdinalIgnoreCase) && Rpf7Archive.IsArchiveName(entry.Name))
                {
                    using var language = archive.OpenNested(entry);
                    foreach (var text in language.Entries.OfType<Rpf7File>().Where(file => file.Name.Equals("global.gxt2", StringComparison.OrdinalIgnoreCase)))
                        Take(text.Name, () => language.Extract(text), metas, texts);
                }
        }
        return (metas, texts);
    }

    // Keeps a file that defines weapons or their names.
    static void Take(string name, Func<byte[]> data, List<XDocument> metas, Dictionary<uint, string> texts)
    {
        if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                metas.Add(XDocument.Parse(System.Text.Encoding.UTF8.GetString(data()).TrimStart('﻿')));
            }
            catch (System.Xml.XmlException)
            {
            }
        }
        else if (name.EndsWith(".gxt2", StringComparison.OrdinalIgnoreCase) && data() is var bytes && Gxt2File.IsGxt2(bytes))
            foreach (var (hash, text) in Gxt2File.Load(bytes).Entries)
                texts.TryAdd(hash, text);
    }

    // The weapons `metas` define, with the names `texts` give them.
    static List<Gta6WeaponSourceWeapon> Weapons(List<XDocument> metas, Dictionary<uint, string> texts)
    {
        var components = metas.SelectMany(meta => meta.Descendants("Item"))
            .Where(item => ((string?)item.Attribute("type"))?.StartsWith("CWeaponComponent", StringComparison.Ordinal) == true && Text(item, "Name") != null)
            .GroupBy(item => Text(item, "Name")!, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var weapons = new List<Gta6WeaponSourceWeapon>();
        foreach (var info in metas.SelectMany(meta => meta.Descendants("Item")).Where(item => (string?)item.Attribute("type") == "CWeaponInfo"))
        {
            string? name = Text(info, "Name");
            if (name == null || weapons.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;
            string? label = Text(info, "HumanNameHash");
            string display = label != null && texts.TryGetValue(LabelHash(label), out var text) && text.Length > 0 ? text : Readable(name);
            var (variant, parts) = Parts(info, components);
            var flags = (Text(info, "WeaponFlags") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            weapons.Add(new Gta6WeaponSourceWeapon(name.ToUpperInvariant(), Text(info, "Group") ?? "", Text(info, "Model") ?? "", display,
                Value(info, "WeaponRange"), Text(info, "Audio"),
                new Gta6WeaponStats(Value(info, "Damage"), (int?)Value(info, "ClipSize"), Value(info, "DamageFallOffRangeMin") ?? 0,
                    Value(info, "DamageFallOffRangeMax") ?? 0, Value(info, "DamageFallOffModifier") ?? 1,
                    Value(info, "TimeBetweenShots") is > 0 and var interval ? interval : null,
                    flags.Length == 0 ? null : flags.Contains("Automatic")))
                { VariantModel = variant, TwoHanded = flags.Contains("TwoHanded"), Parts = parts, Spread = Value(info, "AccuracySpread") is > 0 and var spread ? spread : null });
        }
        return weapons;
    }

    // What the weapon `info` comes with: the default components of its attach points, among `components`. A variant (a
    // component that only changes models) gives the weapon's own model and those of the components it lists.
    static (string? Variant, IReadOnlyList<Gta6WeaponSourcePart> Parts) Parts(XElement info, IReadOnlyDictionary<string, XElement> components)
    {
        string? variant = null;
        var replaced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<(string Name, string Bone, XElement Component)>();
        foreach (var point in info.Element("AttachPoints")?.Elements("Item") ?? [])
            foreach (var item in point.Element("Components")?.Elements("Item") ?? [])
            {
                if ((string?)item.Element("Default")?.Attribute("value") != "true" || Text(item, "Name") is not { } name || !components.TryGetValue(name, out var component))
                    continue;
                if ((string?)component.Attribute("type") != "CWeaponComponentVariantModelInfo")
                {
                    found.Add((name, Text(point, "AttachBone") ?? "", component));
                    continue;
                }
                variant ??= Text(component, "Model");
                foreach (var extra in component.Element("ExtraComponents")?.Elements("Item") ?? [])
                    if (Text(extra, "ComponentName") is { } of && Text(extra, "ComponentModel") is { } model)
                        replaced[of] = model;
            }
        var parts = found.Select(part => (part.Bone, Model: replaced.GetValueOrDefault(part.Name) ?? Text(part.Component, "Model"), part.Component))
            .Where(part => part.Model != null)
            .Select(part => new Gta6WeaponSourcePart(part.Model!, part.Bone, Text(part.Component, "AttachBone") ?? "",
                (string?)part.Component.Attribute("type") == "CWeaponComponentClipInfo")).ToList();
        // Weapons without parts share one empty list, so that they compare equal.
        return (variant, parts.Count == 0 ? Array.Empty<Gta6WeaponSourcePart>() : (IReadOnlyList<Gta6WeaponSourcePart>)parts);
    }

    /// <summary>The model files (<c>.ydr</c>, <c>.ytd</c>) of <paramref name="source"/> by lower-case name, wherever it keeps them.</summary>
    public static IReadOnlyDictionary<string, byte[]> ModelFiles(string source, GtaVKeys? gtavKeys = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        VisitSource(source, gtavKeys, models: true, (name, data) =>
        {
            if (name.EndsWith(".ydr", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
                files.TryAdd(name.ToLowerInvariant(), data());
        });
        return files;
    }

    /// <summary>
    /// The models named <paramref name="models"/> that GTA V itself has, with their texture dictionaries, by lower-case file
    /// name: a mod's weapon may come with a part of the game's, which the mod doesn't ship. Weapon models are in the
    /// archives <c>models\cdimages\weapons.rpf</c> of update.rpf's patches, the DLC packs and the game folder's x64 archives;
    /// the first that has a file gives it.
    /// </summary>
    public static IReadOnlyDictionary<string, byte[]> GameFiles(string gtavFolder, GtaVKeys? keys, IEnumerable<string> models)
    {
        var missing = models.Select(model => model.ToLowerInvariant()).ToHashSet();
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (missing.Count == 0)
            return files;
        var packs = new[] { Path.Combine(gtavFolder, "update", "x64", "dlcpacks"), Path.Combine(gtavFolder, "x64", "dlcpacks") }.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateDirectories(folder).OrderDescending(StringComparer.OrdinalIgnoreCase)).Select(pack => Path.Combine(pack, "dlc.rpf"));
        foreach (string path in packs.Prepend(Path.Combine(gtavFolder, "update", "update.rpf")).Concat(Directory.EnumerateFiles(gtavFolder, "x64*.rpf").Order(StringComparer.OrdinalIgnoreCase)))
        {
            if (missing.Count == 0)
                break;
            if (!File.Exists(path))
                continue;
            try
            {
                using var archive = Rpf7Archive.Open(path, keys);
                foreach (var nested in archive.Entries.OfType<Rpf7BinaryFile>().Where(e => e.Path.EndsWith(@"cdimages\weapons.rpf", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    using var weapons = archive.OpenNested(nested);
                    var entries = weapons.Entries.OfType<Rpf7File>().GroupBy(e => e.Name.ToLowerInvariant()).ToDictionary(group => group.Key, group => group.First());
                    foreach (string model in missing.Where(model => entries.ContainsKey(model + ".ydr")).ToList())
                    {
                        foreach (string name in new[] { model + ".ydr", model + ".ytd", model + "+hi.ytd" })
                            if (entries.TryGetValue(name, out var entry))
                                files[name] = weapons.Extract(entry);
                        missing.Remove(model);
                    }
                }
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
            {
                // An archive OpenSix can't read (no keys for it): its models count as missing.
            }
        }
        return files;
    }

    /// <summary>The audio metadata (<c>.dat151.rel</c> game objects, <c>.dat54.rel</c> sounds) <paramref name="source"/> ships, whose audio items its weapons may name.</summary>
    public static IReadOnlyList<GtavAudioRel> AudioFiles(string source, GtaVKeys? gtavKeys = null)
    {
        var files = new List<GtavAudioRel>();
        VisitSource(source, gtavKeys, models: false, (name, data) =>
        {
            if (!name.EndsWith(".dat151.rel", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".dat54.rel", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                files.Add(GtavAudioRel.Load(data()));
            }
            catch (InvalidDataException)
            {
            }
        });
        return files;
    }

    /// <summary>
    /// Every file of <paramref name="source"/>, archives opened (<see cref="Gta6ModArchive"/> and .rpf): of nested archives only the model ones
    /// (<paramref name="models"/> true), only the others (false), or all (null).
    /// </summary>
    internal static void VisitSource(string source, GtaVKeys? keys, bool? models, Action<string, Func<byte[]>> take)
    {
        if (Directory.Exists(source))
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                Visit(file, Path.GetFileName(file), () => File.ReadAllBytes(file), keys, models, take);
        else if (File.Exists(source))
            Visit(source, Path.GetFileName(source), () => File.ReadAllBytes(source), keys, models, take);
        else
            throw new FileNotFoundException($"{source} is neither a file nor a folder.");
    }

    // Each file: an archive is opened and its files visited in turn, whatever its kind; anything else is taken as it is.
    static void Visit(string path, string name, Func<byte[]> data, GtaVKeys? keys, bool? models, Action<string, Func<byte[]>> take)
    {
        if (Gta6ModArchive.IsZip(name))
        {
            using var zip = new ZipArchive(new MemoryStream(data()));
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
                Visit(entry.FullName, entry.Name, () => Read(entry), keys, models, take);
        }
        else if (Gta6ModArchive.IsArchive(name))
            OnDisk(path, name, data, file => Gta6ModArchive.Unpacked(file, folder => VisitSource(folder, keys, models, take)));
        else if (Rpf7Archive.IsArchiveName(name))
            OnDisk(path, name, data, file =>
            {
                using var archive = Rpf7Archive.Open(file, keys);
                VisitArchive(archive, keys, models, take);
            });
        else
            take(name, data);
    }

    static void VisitArchive(Rpf7Archive archive, GtaVKeys? keys, bool? models, Action<string, Func<byte[]>> take)
    {
        foreach (var entry in archive.Entries.OfType<Rpf7File>())
        {
            if (entry is Rpf7BinaryFile nested && Rpf7Archive.IsArchiveName(entry.Name))
            {
                // Model archives (models/cdimages) hold the models, the language archives the text: only what is read.
                if (models is { } wanted && entry.Path.Contains("cdimages", StringComparison.OrdinalIgnoreCase) != wanted)
                    continue;
                using var inner = archive.OpenNested(nested);
                VisitArchive(inner, keys, models, take);
            }
            else
                take(entry.Name, () => archive.Extract(entry));
        }
    }

    static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    // A file inside another archive is written out while it is read.
    static void OnDisk(string path, string name, Func<byte[]> data, Action<string> read)
    {
        if (File.Exists(path))
        {
            read(path);
            return;
        }
        string file = Path.Combine(Path.GetTempPath(), $"opensix-weapon-{Guid.NewGuid():N}{Path.GetExtension(name)}");
        File.WriteAllBytes(file, data());
        try
        {
            read(file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    static string? Text(XElement item, string name) => item.Element(name)?.Value.Trim() is { Length: > 0 } text ? text : null;

    static float? Value(XElement item, string name) =>
        float.TryParse((string?)item.Element(name)?.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : null;

    // A label as GTA V metas write it: a name (hashed) or a 0x-prefixed hash.
    static uint LabelHash(string label) =>
        label.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(label[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash)
            ? hash : GtaHash.Joaat(label);

    // WEAPON_PISTOL44 -> "Pistol44".
    static string Readable(string name) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Replace("WEAPON_", "", StringComparison.OrdinalIgnoreCase).Replace('_', ' ').ToLowerInvariant());
}
