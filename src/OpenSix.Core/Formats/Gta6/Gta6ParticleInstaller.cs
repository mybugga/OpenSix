using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;
using OpenSix.Core.Mods;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Why the game has no room for more particle dictionaries (<see cref="Gta6ParticleInstaller.Refusal"/>).</summary>
/// <param name="Loader">The oldest mod loader with which there is room; null when none has it.</param>
public sealed record Gta6ParticleRefusal(string Message, Version? Loader);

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

    // The game's store of particle dictionaries has 240 places, the game has 226 of its own, and it stops while it starts
    // when one finds no place. The mod loader makes a place for each added one, but not one from before that.
    internal const int MostWithOldLoader = 14;
    internal static Version LoaderForMore { get; } = new(0, 9, 0);
    const int MostNamed = 12;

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

    /// <summary>The addon dictionary of a project, whose name must be new to the game.</summary>
    public static Gta6BuiltParticles Build(string gameFolder, Rpf9Keys keys, Gta6ParticleProject project)
    {
        RequireNewName(gameFolder, keys, project.Name);
        var (data, flags) = Extract(gameFolder, keys, project.Dictionary);
        return project.Build(data, flags);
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
        if (!Rpf9Overlay.Exists(path))
            throw new FileNotFoundException($"The mods folder has no {Archive} copy to add the effect to (copy the game's {Archive} into it first).", path);
        ulong nameHash = Rpf9Names.Hash(built.Dictionary);
        var files = Rpf9Manifest.Read(modsFolder);
        if (files.FirstOrDefault(file => file.Owner != owner && file.Lines.Any(line => Adds(line, nameHash))) is { } other)
            throw new InvalidOperationException($"{other.Owner} already adds something named {built.Dictionary}: choose another name.");
        using (var archive = Rpf9Archive.Open(path, keys))
        using (var particles = archive.OpenNested(ParticleArchive(archive)))
        {
            RequireNewName(particles, built.Dictionary);
            if (Refusal(particles.Header, modsFolder, [built.Dictionary], []) is { } refusal)
                throw new InvalidOperationException(refusal.Message);
        }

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
        WriteCatalog(modsFolder, [built.Dictionary], [.. built.Effects.Select(effect => new Installed(built.Dictionary, effect,
            built.Effects.Count == 1 ? label : $"{label} ({effect})"))]);
        log.Add($"{(replacing ? "Replaced" : "Added")} the particle dictionary {built.Dictionary}: {string.Join(", ", built.Effects)}.");
        return log;
    }

    /// <summary>Takes a dictionary <see cref="Install"/> added out of the mods folder.</summary>
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, string dictionary) => Uninstall(modsFolder, keys, [dictionary]);

    /// <summary>Takes these dictionaries out at once: what lies behind them in the archive is moved one time, not once for each.</summary>
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> dictionaries)
    {
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        string path = Path.Combine(modsFolder, Archive);
        var installed = OfTools(modsFolder);
        if (dictionaries.FirstOrDefault(dictionary => !installed.Contains(dictionary)) is { } unknown)
            throw new ArgumentException($"No particle dictionary {unknown} was installed with OpenSix's particle tools.");
        var owners = dictionaries.Select(dictionary => GroupPrefix + dictionary).ToHashSet();
        if (Rpf9Overlay.Exists(path))
        {
            using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, path, owners.Contains);
            Rpf9Manifest.Remove(modsFolder, owners);
            rewind.Finish();
        }
        else
            Rpf9Manifest.Remove(modsFolder, owners);
        WriteCatalog(modsFolder, dictionaries, []);
        log.AddRange(dictionaries.Select(dictionary => $"Took the particle dictionary {dictionary} out."));
        return log;
    }

    /// <summary>The dictionaries <see cref="Install"/> added, which <see cref="Uninstall(string, Rpf9Keys, string)"/> takes out.</summary>
    internal static IReadOnlySet<string> OfTools(string modsFolder) =>
        Rpf9Manifest.Owners(modsFolder, GroupPrefix).Select(owner => owner[GroupPrefix.Length..]).ToHashSet();

    /// <summary>
    /// Takes those of these dictionaries off the menu's list that nothing adds to the game any more: an uninstall that was
    /// interrupted leaves them there.
    /// </summary>
    internal static void Unlist(string modsFolder, IReadOnlyCollection<string> dictionaries)
    {
        var listed = List(modsFolder).Select(effect => effect.Dictionary).Where(dictionaries.Contains).ToHashSet();
        if (listed.Count == 0)
            return;
        var lines = Rpf9Manifest.AllLines(modsFolder).ToList();
        listed.RemoveWhere(dictionary => lines.Any(line => Adds(line, Rpf9Names.Hash(dictionary))));
        if (listed.Count > 0)
            WriteCatalog(modsFolder, listed, []);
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
    /// Why these dictionaries don't fit into the game beside the ones the mods folder has; null when they do. One it has
    /// already takes the place of that.
    /// </summary>
    /// <param name="leaving">Ones the mods folder has that come out first, as those of a package's earlier version.</param>
    public static Gta6ParticleRefusal? Refusal(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> adding,
        IReadOnlyCollection<string>? leaving = null)
    {
        string copy = Path.Combine(modsFolder, Archive);
        using var archive = Rpf9Archive.Open(Rpf9Overlay.Exists(copy) ? copy : Path.Combine(gameFolder, Archive), keys);
        using var particles = archive.OpenNested(ParticleArchive(archive));
        return Refusal(particles.Header, modsFolder, adding, leaving ?? []);
    }

    internal static Gta6ParticleRefusal? Refusal(Rpf9Header table, string modsFolder, IReadOnlyCollection<string> adding, IReadOnlyCollection<string> leaving)
    {
        var going = adding.Concat(leaving).ToHashSet(StringComparer.Ordinal);
        var hashes = going.Select(name => Rpf9Names.Hash(name)).ToList();
        string start = $"add {table.ArchiveId:X16} ";
        int count = adding.Count + Rpf9Manifest.AllLines(modsFolder)
            .Count(line => line.StartsWith(start, StringComparison.Ordinal) && !hashes.Any(hash => Adds(line, hash)));
        // The mod loader keeps the width of the table's indexes, whose largest value stands for none.
        long most = (table.EntryCount < 0xFF ? 0xFE : 0xFFFE) - table.EntryCount;
        if (count > most)
            return new($"The game's archive has room for {most} added particle dictionaries, and there would be {count}: take some out first{Staying()}.", null);
        if (count > MostWithOldLoader && ModsFolder.RecordedRunner(modsFolder) is { } runner &&
            ModsFolder.KeepsStoreSizes(Path.Combine(runner, ModsFolder.RunnerPluginFile)))
            return new($"With {count} added particle dictionaries the game would stop while it starts: your mod loader has room for {MostWithOldLoader}. " +
                $"Update it to {LoaderForMore} or newer in OpenSix, or take some out first{Staying()}.", LoaderForMore);
        return null;

        string Staying()
        {
            var names = List(modsFolder).Select(effect => effect.Dictionary).Distinct().Where(name => !going.Contains(name)).ToList();
            return names.Count == 0 ? ""
                : $" (installed: {string.Join(", ", names.Take(MostNamed))}{(names.Count > MostNamed ? $" and {names.Count - MostNamed} more" : "")})";
        }
    }

    /// <summary>Refuses dictionaries that don't fit (<see cref="Refusal"/>), before anything is installed.</summary>
    public static void RequireRoom(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> adding)
    {
        if (Refusal(gameFolder, modsFolder, keys, adding) is { } refusal)
            throw new InvalidOperationException(refusal.Message);
    }

    static bool Adds(string line, ulong nameHash) => line.StartsWith("add ", StringComparison.Ordinal) &&
        line.Contains($"{Rpf9Addition.NameColumn:X16}={Convert.ToHexString(BitConverter.GetBytes(nameHash))}", StringComparison.Ordinal);

    static IEnumerable<JsonNode> Entries(JsonNode? catalog) => (catalog?["particles"]?.AsArray() ?? []).OfType<JsonNode>();

    static string Text(JsonNode entry, string field) => (string?)entry[field] ?? "";

    // The other kinds in the list, and other dictionaries' effects, stay as they are.
    static void WriteCatalog(string modsFolder, IReadOnlyCollection<string> dictionaries, IReadOnlyList<Installed> effects)
    {
        string path = Gta6ModsPaths.In(modsFolder, Gta6ModsPaths.AssetCatalog);
        var catalog = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : [];
        var particles = new JsonArray();
        foreach (var entry in Entries(catalog).Where(entry => !dictionaries.Contains(Text(entry, "dictionary"))))
            particles.Add(entry.DeepClone());
        foreach (var effect in effects)
            particles.Add(new JsonObject { ["dictionary"] = effect.Dictionary, ["effect"] = effect.Effect, ["label"] = effect.Label });
        catalog["particles"] = particles;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, catalog.ToJsonString(Gta6ObjectPort.CatalogJson));
    }
}
