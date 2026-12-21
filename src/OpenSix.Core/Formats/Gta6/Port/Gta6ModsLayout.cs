using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Brings a GTA VI mods folder written by an older OpenSix to the current layout (<see cref="Gta6ModsPaths"/>): OpenSix's
/// files move from the mods folder itself into <c>mods\opensix</c>, and the single <c>opensix-redirects.txt</c> is split into
/// one manifest file per owner (<see cref="Rpf9Manifest"/>). Nothing in the archives changes. Run before anything reads or
/// writes the folder (<see cref="Prepare"/>); it does nothing once the folder is current.
/// </summary>
public static class Gta6ModsLayout
{
    const string LegacyManifest = "opensix-redirects.txt";

    // Old place (in the mods folder) -> new place.
    static readonly (string From, string To)[] MovedFiles =
    [
        ("opensix-addons.json", Gta6ModsPaths.PedState),
        ("opensix-vehicle-addons.json", Gta6ModsPaths.VehicleState),
        ("opensix-edits.json", Gta6ModsPaths.Edits),
        ("opensix-ped-import.json", Gta6ModsPaths.PedImport),
        ("opensix-vehicles.txt", Gta6ModsPaths.VehicleNames),
        ("opensix-watch.txt", Gta6ModsPaths.Dev + @"\watch.txt"),
        ("opensix-vehicles-ownlook.txt", Gta6ModsPaths.Dev + @"\vehicles-ownlook.txt"),
        ("opensix-animation-addons.json", Gta6ModsPaths.AnimationCatalog),
        ("opensix-asset-addons.json", Gta6ModsPaths.AssetCatalog),
    ];

    // The ped installer's records beside its texture database copies (moved under backups\ttdb).
    static readonly string[] TextureBackupSuffixes = [Gta6AddonParts.BeforeAddonsSuffix, Gta6AddonParts.AddonShiftSuffix];

    static readonly (string From, string To)[] MovedFolders =
    [
        ("opensix-addons", Gta6ModsPaths.Packs),
        ("opensix-edits", Gta6ModsPaths.EditData),
    ];

    /// <summary>Migrates the folder if it needs it and finishes an interrupted rebuild (<see cref="Gta6ModsRewind.Recover"/>).</summary>
    public static IReadOnlyList<string> Prepare(string modsFolder)
    {
        var log = NeedsMigration(modsFolder) ? Migrate(modsFolder) : [];
        Gta6ModsRewind.Recover(modsFolder);
        return log;
    }

    static bool NeedsMigration(string modsFolder) =>
        Directory.Exists(modsFolder) && (File.Exists(Path.Combine(modsFolder, LegacyManifest))
            || MovedFiles.Any(m => File.Exists(Path.Combine(modsFolder, m.From)))
            || MovedFolders.Any(m => Directory.Exists(Path.Combine(modsFolder, m.From)))
            || Directory.EnumerateFiles(modsFolder, LegacyManifest + ".bak*").Any()
            || LooseTextureBackups(modsFolder).Any());

    static IEnumerable<string> LooseTextureBackups(string modsFolder)
    {
        string data = Path.Combine(modsFolder, "data");
        return Directory.Exists(data)
            ? TextureBackupSuffixes.SelectMany(suffix => Directory.EnumerateFiles(data, "*" + suffix, SearchOption.AllDirectories))
            : [];
    }

    /// <summary>Moves the files and splits the old manifest. Safe to run again.</summary>
    public static IReadOnlyList<string> Migrate(string modsFolder)
    {
        var log = new List<string>();
        foreach (var (from, to) in MovedFolders)
        {
            string source = Path.Combine(modsFolder, from), target = Path.Combine(modsFolder, to);
            if (!Directory.Exists(source))
                continue;
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(source))
                File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            if (!Directory.EnumerateFileSystemEntries(source).Any())
                Directory.Delete(source);
            log.Add($"{from}\\ moved to {to}\\.");
        }
        foreach (var (from, to) in MovedFiles)
        {
            string source = Path.Combine(modsFolder, from), target = Path.Combine(modsFolder, to);
            if (!File.Exists(source))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target, overwrite: true);
            log.Add($"{from} moved to {to}.");
        }
        foreach (string file in LooseTextureBackups(modsFolder).ToList())
        {
            string relative = Path.GetRelativePath(modsFolder, file);
            string suffix = TextureBackupSuffixes.First(s => relative.EndsWith(s, StringComparison.OrdinalIgnoreCase));
            File.Move(file, Gta6ModsPaths.TextureBackup(modsFolder, relative[..^suffix.Length], suffix), overwrite: true);
            log.Add($"{relative} moved to {Gta6ModsPaths.Backups}\\ttdb\\.");
        }
        RewritePaths(Path.Combine(modsFolder, Gta6ModsPaths.PedState), "packs");
        RewritePaths(Path.Combine(modsFolder, Gta6ModsPaths.VehicleState), "vehicles");
        RewriteEditData(Path.Combine(modsFolder, Gta6ModsPaths.Edits));

        string backups = Path.Combine(modsFolder, Gta6ModsPaths.Backups, "redirects");
        foreach (string backup in Directory.EnumerateFiles(modsFolder, LegacyManifest + ".bak*"))
        {
            Directory.CreateDirectory(backups);
            File.Move(backup, Path.Combine(backups, Path.GetFileName(backup)), overwrite: true);
        }

        string legacy = Path.Combine(modsFolder, LegacyManifest);
        if (File.Exists(legacy))
        {
            log.AddRange(Split(modsFolder, File.ReadAllLines(legacy)));
            Directory.CreateDirectory(backups);
            string kept = Path.Combine(backups, $"legacy-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.Move(legacy, kept);
            log.Add($"{LegacyManifest} split into {Rpf9Manifest.Folder}\\ (the old file is {Path.GetRelativePath(modsFolder, kept)}).");
        }
        return log;
    }

    // The old manifest's sections, each to its owner's file. The pack installer's sections (its packs and the shared
    // models / parts / textures / outfits redirects) make one "peds" file; each vehicle, animation and the asset addons
    // keep their own; Edit mode's lines come from its list (they used to land in whatever section came last); anything
    // else is kept as "dev:legacy". An owner that already has a file (the folder was migrated before) keeps it.
    static List<string> Split(string modsFolder, IEnumerable<string> lines)
    {
        var log = new List<string>();
        var sections = new List<(string Group, List<string> Lines)>();
        var current = (Group: "", Lines: new List<string>());
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("# pack ", StringComparison.Ordinal))
            {
                sections.Add(current);
                current = (line["# pack ".Length..], []);
            }
            else if (line.StartsWith("redirect ", StringComparison.Ordinal) || line.StartsWith("add ", StringComparison.Ordinal))
                current.Lines.Add(line);
        }
        sections.Add(current);

        var editLines = Gta6ModsEdits.Load(modsFolder).Select(edit => edit.Line).ToHashSet();
        var peds = Gta6AddonInstaller.Load(modsFolder).Packs.Select(pack => pack.Name).ToHashSet();
        string[] pedShared = ["models", "parts", "textures", "outfits"];
        var owners = new Dictionary<string, (Rpf9ManifestLayer Layer, List<Rpf9ManifestSection> Sections)>();
        foreach (var (group, groupLines) in sections)
        {
            var kept = groupLines.Where(line => !editLines.Contains(line)).ToList();
            if (kept.Count == 0 || group == Gta6ModsEdits.Owner)
                continue;
            var (layer, owner) = group switch
            {
                _ when peds.Contains(group) || pedShared.Contains(group) => (Rpf9ManifestLayer.Peds, Gta6AddonInstaller.Owner),
                _ when group.StartsWith("vehicle:", StringComparison.Ordinal) => (Rpf9ManifestLayer.Vehicles, group),
                _ when group.StartsWith(Gta6AnimationImporter.GroupPrefix, StringComparison.Ordinal) => (Rpf9ManifestLayer.Animations, group),
                Gta6AssetAddons.Group => (Rpf9ManifestLayer.AssetAddons, group),
                _ => (Rpf9ManifestLayer.Dev, "dev:legacy"),
            };
            if (!owners.TryGetValue(owner, out var entry))
                owners[owner] = entry = (layer, []);
            entry.Sections.Add(new Rpf9ManifestSection(group.Length > 0 ? group : owner, kept));
        }
        var existing = Rpf9Manifest.Read(modsFolder).Select(file => file.Owner).ToHashSet();
        foreach (var (owner, (layer, ownerSections)) in owners)
        {
            if (existing.Contains(owner))
            {
                log.Add($"{owner}: already has its own file; the old manifest's lines for it are left in the backup.");
                continue;
            }
            Rpf9Manifest.Write(modsFolder, layer, owner, ownerSections);
            if (owner == "dev:legacy")
                log.Add($"{ownerSections.Sum(s => s.Lines.Count)} line(s) no tool owns ({string.Join(", ", ownerSections.Select(s => s.Group))}) kept as dev:legacy.");
        }
        if (!existing.Contains(Gta6ModsEdits.Owner))
            Gta6ModsEdits.WriteManifest(modsFolder);
        return log;
    }

    // Pack files listed as "opensix-addons\<name>" now live in opensix\packs.
    static void RewritePaths(string stateFile, string list)
    {
        if (!File.Exists(stateFile) || JsonNode.Parse(File.ReadAllText(stateFile)) is not JsonObject state)
            return;
        bool changed = false;
        foreach (var property in state.Where(p => p.Key.Equals(list, StringComparison.OrdinalIgnoreCase)).ToList())
            foreach (var item in property.Value?.AsArray() ?? [])
                if (item is JsonObject pack && pack.FirstOrDefault(p => p.Key.Equals("file", StringComparison.OrdinalIgnoreCase)) is { Value: { } value } file
                    && value.GetValue<string>() is var path && path.StartsWith("opensix-addons", StringComparison.OrdinalIgnoreCase))
                {
                    pack[file.Key] = Path.Combine(Gta6ModsPaths.Packs, Path.GetFileName(path));
                    changed = true;
                }
        if (changed)
            File.WriteAllText(stateFile, state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    // Edit contents listed as "opensix-edits\<id>.bin" now live in opensix\edits.
    static void RewriteEditData(string editsFile)
    {
        if (!File.Exists(editsFile) || JsonNode.Parse(File.ReadAllText(editsFile)) is not JsonArray edits)
            return;
        bool changed = false;
        foreach (var edit in edits.OfType<JsonObject>())
            if (edit["data"]?.GetValue<string>() is { } data && data.StartsWith("opensix-edits", StringComparison.OrdinalIgnoreCase))
            {
                edit["data"] = Path.Combine(Gta6ModsPaths.EditData, Path.GetFileName(data));
                changed = true;
            }
        if (changed)
            File.WriteAllText(editsFile, edits.ToJsonString(new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }
}
