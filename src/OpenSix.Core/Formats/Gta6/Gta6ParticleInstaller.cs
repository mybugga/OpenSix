using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Finds the game's particle dictionaries, and adds addon ones to a mods folder: the dictionary goes into the folder's
/// <c>data.rpf</c>, a manifest file of its own has the larp plugin add it to <c>fxlists.rpf</c>, and its effects go into the
/// list the in-game menu and console read.
/// </summary>
public static class Gta6ParticleInstaller
{
    /// <summary>The path, in <c>data.rpf</c>, of the archive of particle dictionaries.</summary>
    public const string ArchivePath = "data/effects/ptfx/fxlists";
    public const string GroupPrefix = "particle ";
    const string Archive = "data.rpf";

    /// <summary>An installed effect, as the in-game menu lists it.</summary>
    public sealed record Installed(string Dictionary, string Effect, string Label);

    /// <summary>Every particle dictionary of the game that reads.</summary>
    public static IEnumerable<Gta6ParticleEffects> ReadAll(string gameFolder, Rpf9Keys keys)
    {
        using var archive = Rpf9Archive.Open(Path.Combine(gameFolder, Archive), keys);
        using var particles = archive.OpenNested(ParticleArchive(archive));
        foreach (var entry in particles.Entries.Where(IsDictionary))
            yield return Gta6ParticleEffects.Load(particles.Extract(entry), entry.ResourceFlags!.Value);
    }

    /// <summary>A particle dictionary of the game by its name: its inflated data and page flags.</summary>
    public static (byte[] Data, ulong Flags) Extract(string gameFolder, Rpf9Keys keys, string dictionary)
    {
        using var archive = Rpf9Archive.Open(Path.Combine(gameFolder, Archive), keys);
        using var particles = archive.OpenNested(ParticleArchive(archive));
        ulong hash = Rpf9Names.Hash(dictionary.ToLowerInvariant());
        var entry = particles.Entries.FirstOrDefault(entry => IsDictionary(entry) && entry.NameHash == hash)
            ?? throw new ArgumentException($"The game has no particle dictionary {dictionary}.");
        return (particles.Extract(entry), entry.ResourceFlags!.Value);
    }

    /// <summary>Refuses a name one of the game's own dictionaries has: an addon never takes the place of one.</summary>
    public static void RequireNewName(string gameFolder, Rpf9Keys keys, string dictionary)
    {
        using var archive = Rpf9Archive.Open(Path.Combine(gameFolder, Archive), keys);
        using var particles = archive.OpenNested(ParticleArchive(archive));
        RequireNewName(particles, dictionary);
    }

    static void RequireNewName(Rpf9Archive particles, string dictionary)
    {
        ulong hash = Rpf9Names.Hash(dictionary);
        if (particles.Entries.Any(entry => entry.NameHash == hash) || particles.HasJoaat(GtaHash.Joaat(dictionary)))
            throw new ArgumentException($"The game already has a particle dictionary {dictionary}: choose another name.");
    }

    static bool IsDictionary(Rpf9Entry entry) => entry is { IsResource: true, Flags: Gta6ParticleEffects.ResourceKind };

    static Rpf9Entry ParticleArchive(Rpf9Archive data) =>
        data.Entries.FirstOrDefault(entry => entry.IsArchive && entry.NameHash == Rpf9Names.Hash(ArchivePath))
            ?? throw new InvalidDataException($"{data.Name} has no {ArchivePath}.rpf.");

    /// <summary>Adds a dictionary to the mods folder, in place of an earlier one of the same name.</summary>
    /// <param name="label">What the in-game menu calls its effects; with several, each one's name follows.</param>
    public static IReadOnlyList<string> Install(string modsFolder, Rpf9Keys keys, Gta6BuiltParticles built, string label)
    {
        Gta6ParticleAddon.ValidateName(built.Dictionary, "dictionary");
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        string path = Path.Combine(modsFolder, Archive), owner = GroupPrefix + built.Dictionary;
        if (!File.Exists(path))
            throw new FileNotFoundException($"The mods folder has no {Archive} copy to add the effect to (copy the game's {Archive} into it first).", path);
        ulong nameHash = Rpf9Names.Hash(built.Dictionary);
        var files = Rpf9Manifest.Read(modsFolder);
        if (files.FirstOrDefault(file => file.Owner != owner && file.Lines.Any(line => Adds(line, nameHash))) is { } other)
            throw new InvalidOperationException($"{other.Owner} already adds something named {built.Dictionary}: choose another name.");
        RequireRoom(path, keys, built.Dictionary, files.SelectMany(file => file.Lines));

        bool replacing = files.Any(file => file.Owner == owner);
        using (var rewind = Gta6ModsRewind.BeginKeepingOld(modsFolder, keys, path, owner))
        {
            Rpf9Addition addition;
            using (var archives = new Gta6NestedArchives(path, keys))
                addition = Gta6AddonParts.AddEntry(archives, ArchivePath, archive => archive.Entries.FirstOrDefault(entry => IsDictionary(entry) && !entry.IsEncrypted),
                    built.Dictionary, built.Data, built.Flags, Gta6ParticleEffects.ResourceKind, joaat: true);
            // The plugin finds new entries by name only in sections with this title (plugins/larp/larp_addons.cpp).
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.AssetAddons, owner, [new Rpf9ManifestSection(Gta6AssetAddons.Group, [addition.ToLine()])]);
            rewind.Finish();
        }
        WriteCatalog(modsFolder, built.Dictionary, [.. built.Effects.Select(effect => new Installed(built.Dictionary, effect,
            built.Effects.Count == 1 ? label : $"{label} ({effect})"))]);
        log.Add($"{(replacing ? "Replaced" : "Added")} the particle dictionary {built.Dictionary}: {string.Join(", ", built.Effects)}.");
        return log;
    }

    /// <summary>Takes a dictionary <see cref="Install"/> added out of the mods folder.</summary>
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, string dictionary)
    {
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        string path = Path.Combine(modsFolder, Archive), owner = GroupPrefix + dictionary;
        if (Rpf9Manifest.Read(modsFolder).All(file => file.Owner != owner))
            throw new ArgumentException($"No particle dictionary {dictionary} was installed with OpenSix's particle tools.");
        if (File.Exists(path))
        {
            using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, path, o => o == owner);
            Rpf9Manifest.Remove(modsFolder, owner);
            rewind.Finish();
        }
        else
            Rpf9Manifest.Remove(modsFolder, owner);
        WriteCatalog(modsFolder, dictionary, []);
        log.Add($"Took the particle dictionary {dictionary} out.");
        return log;
    }

    /// <summary>The addon effects in the mods folder, whichever tool added them.</summary>
    public static IReadOnlyList<Installed> List(string modsFolder)
    {
        string path = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.AssetCatalog);
        return File.Exists(path)
            ? [.. Entries(JsonNode.Parse(File.ReadAllText(path))).Select(entry => new Installed(Text(entry, "dictionary"), Text(entry, "effect"), Text(entry, "label")))]
            : [];
    }

    /// <summary>
    /// Has the in-game console know the game's effects by name (<c>particle list</c>, Tab), with the other names its
    /// <c>names.txt</c> has.
    /// </summary>
    public static void WriteConsoleNames(string modsFolder, IEnumerable<Gta6ParticleEffects> dictionaries)
    {
        const string kind = "particle ";
        string path = Path.Combine(modsFolder, Gta6ModsPaths.Console, "names.txt");
        var lines = File.Exists(path) ? File.ReadAllLines(path).Where(line => !line.StartsWith(kind, StringComparison.OrdinalIgnoreCase)) : [];
        var effects = dictionaries.SelectMany(dictionary => dictionary.EffectRules.Select(rule => $"{kind}{dictionary.Name} {rule.Name}"));
        string[] all = [.. lines, .. effects.Order(StringComparer.Ordinal)];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, all);
    }

    // The dictionary's name must be new, and the plugin's table must have room for it.
    static void RequireRoom(string path, Rpf9Keys keys, string dictionary, IEnumerable<string> lines)
    {
        using var archive = Rpf9Archive.Open(path, keys);
        using var particles = archive.OpenNested(ParticleArchive(archive));
        ulong nameHash = Rpf9Names.Hash(dictionary), id = particles.Header.ArchiveId;
        RequireNewName(particles, dictionary);
        uint stock = particles.Header.EntryCount;
        int others = lines.Count(line => line.StartsWith($"add {id:X16} ", StringComparison.Ordinal) && !Adds(line, nameHash));
        if (stock + others + 1 >= (stock < 0xFF ? 0xFF : 0xFFFF))
            throw new InvalidDataException("The game's particle archive has no room left for another dictionary.");
    }

    static bool Adds(string line, ulong nameHash) => line.StartsWith("add ", StringComparison.Ordinal) &&
        line.Contains($"{Rpf9Addition.NameColumn:X16}={Convert.ToHexString(BitConverter.GetBytes(nameHash))}", StringComparison.Ordinal);

    static IEnumerable<JsonNode> Entries(JsonNode? catalog) => (catalog?["particles"]?.AsArray() ?? []).OfType<JsonNode>();

    static string Text(JsonNode entry, string field) => (string?)entry[field] ?? "";

    // The other kinds in the list, and other dictionaries' effects, stay as they are.
    static void WriteCatalog(string modsFolder, string dictionary, IReadOnlyList<Installed> effects)
    {
        string path = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.AssetCatalog);
        var catalog = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        var particles = new JsonArray();
        foreach (var entry in Entries(catalog).Where(entry => Text(entry, "dictionary") != dictionary))
            particles.Add(entry.DeepClone());
        foreach (var effect in effects)
            particles.Add(new JsonObject { ["dictionary"] = effect.Dictionary, ["effect"] = effect.Effect, ["label"] = effect.Label });
        catalog["particles"] = particles;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, catalog.ToJsonString(Gta6ObjectPort.CatalogJson));
    }
}
