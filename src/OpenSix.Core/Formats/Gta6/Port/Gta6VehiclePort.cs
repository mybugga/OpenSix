using System.IO.Compression;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A built body entry of a vehicle pack: which donor entry it replaces, and its resource.</summary>
public sealed record Gta6VehiclePackEntry(string Entry, string File, ulong Flags, uint Kind);

/// <summary>
/// A ported vehicle (<c>.o6veh</c>, a zip): <c>manifest.json</c> and the built body entries. <see cref="Name"/> is the new
/// model name, built on <see cref="Donor"/> (of class <see cref="Class"/>), whose body entries the pack's replace.
/// </summary>
public sealed class Gta6VehiclePackManifest
{
    public const string Extension = ".o6veh";

    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Donor { get; set; } = "";
    public string Class { get; set; } = "";
    public string Source { get; set; } = "";
    public List<Gta6VehiclePackEntry> Entries { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    /// <summary>Whether the bodies carry the model's own wheels (the game's shared rims and tyres are then left off).</summary>
    public bool OwnWheels { get; set; }
    /// <summary>The name and make the game shows for the vehicle (its own text labels); null keeps the donor's.</summary>
    public string? DisplayName { get; set; }
    public string? MakeName { get; set; }

    public static (Gta6VehiclePackManifest Manifest, Dictionary<string, byte[]> Files) Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var manifest = JsonSerializer.Deserialize<Gta6VehiclePackManifest>(Read(zip, "manifest.json"), Gta6PortOptions.Json)
            ?? throw new InvalidDataException($"{path} has no manifest.");
        return (manifest, manifest.Entries.ToDictionary(e => e.File, e => Read(zip, e.File)));
    }

    static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = (zip.GetEntry(name) ?? throw new InvalidDataException($"The pack has no {name}.")).Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public void Write(string path, IReadOnlyDictionary<string, byte[]> files)
    {
        string temporary = path + ".tmp";
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry("manifest.json").Open())
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(this, Gta6PortOptions.Json));
            foreach (var (name, data) in files)
                using (var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
                    stream.Write(data);
        }
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>
/// Ports a GTA V vehicle (<c>.yft</c>) to GTA VI in one go: its meshes are read through Blender and Sollumz, the GTA VI
/// vehicle whose wheels and driver's seat sit most like the model's is picked as the donor, and the donor's body
/// entries (<c>&lt;donor&gt;</c>, <c>_hi</c>, <c>_mid</c>) are rebuilt with the model in them, fitted over the donor's
/// wheels. Installing adds them as the model's own entries and registers its name (the larp plugin's
/// <c>opensix-vehicles.txt</c>), with the donor's presets.
/// </summary>
public static class Gta6VehiclePort
{
    public static readonly string[] BodySuffixes = ["", "_hi", "_mid"];

    public static string NestedPath(string vehicleClass) => $"levels/americas/vehicles/vehicles_{vehicleClass}";

    /// <summary>The .yft to port: the file given, or in a folder the <c>_hi</c> one (GTA V's detailed body) when there is one.</summary>
    public static string FindModel(string source)
    {
        if (File.Exists(source))
            return source;
        if (!Directory.Exists(source))
            throw new FileNotFoundException($"{source} is neither a .yft nor a folder.");
        var models = Directory.GetFiles(source, "*.yft", SearchOption.AllDirectories);
        return models.FirstOrDefault(m => m.EndsWith("_hi.yft", StringComparison.OrdinalIgnoreCase))
            ?? models.OrderByDescending(m => new FileInfo(m).Length).FirstOrDefault()
            ?? throw new FileNotFoundException($"{source} holds no .yft.");
    }

    public static async Task<string> PortAsync(string source, string name, string gameFolder, Rpf9Keys keys, string blender, string work,
        string? donorName = null, Action<string>? log = null, CancellationToken cancellation = default, bool reuseExport = true,
        string? displayName = null, string? makeName = null)
    {
        log ??= _ => { };
        string model = FindModel(source);
        // Blender runs in its own folder: the export's paths must not be relative.
        work = Path.GetFullPath(work);
        Directory.CreateDirectory(work);
        string stem = Path.Combine(work, Path.GetFileNameWithoutExtension(model));
        // Reading and baking takes minutes: an export newer than the model and its folder's files is used again.
        var sources = Directory.GetFiles(Path.GetDirectoryName(model)!).Select(File.GetLastWriteTimeUtc).Append(File.GetLastWriteTimeUtc(BlenderRunner.ScriptPath("export_vehicle.py")));
        // (Exports from before the wheels were exported too are made again.)
        if (reuseExport && File.Exists(stem + ".json") && File.GetLastWriteTimeUtc(stem + ".json") > sources.Max()
            && File.ReadAllText(stem + ".json").Contains("\"wheels\": true", StringComparison.Ordinal))
            log($"Using the earlier export of {Path.GetFileName(model)}");
        else
        {
            log($"Reading {Path.GetFileName(model)} in Blender and baking its textures (several minutes)");
            // An earlier export must not stand in for a failed one.
            foreach (string old in new[] { ".json", ".bin", "_atlas.bgra" })
                File.Delete(stem + old);
            var output = new List<string>();
            int code = await BlenderRunner.RunAsync(blender, "export_vehicle.py", [model, stem, "--wheels"], null, output.Add, cancellation).ConfigureAwait(false);
            string? done = output.LastOrDefault(line => line.StartsWith("EXPORT_OK", StringComparison.Ordinal));
            if (code != 0 || done == null || !File.Exists(stem + ".json"))
                throw new InvalidOperationException($"Blender could not read {model}:{Environment.NewLine}{string.Join(Environment.NewLine, output.TakeLast(15))}");
            log(output.LastOrDefault(line => line.StartsWith("OCCLUSION", StringComparison.Ordinal)) is { } occlusion ? $"{done} ({occlusion.ToLowerInvariant()})" : done);
        }
        var parts = Gta6VehiclePart.Load(stem);
        var bones = Gta6VehicleDonors.ModelBones(stem);
        var textures = Gta6VehiclePart.LoadAtlas(stem) is var (bgra, width, height) ? new Gta6VehicleTextures(name, bgra, width, height) : null;
        if (Environment.GetEnvironmentVariable("OPENSIX_NOTEX") == "1")
            textures = null;

        using var levels = Rpf9Archive.Open(Path.Combine(gameFolder, "levels.rpf"), keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile));
        log("Finding the GTA VI vehicle it fits best");
        var ranked = Gta6VehicleDonors.Rank(levels, bones);
        var donor = donorName == null ? ranked.FirstOrDefault() ?? throw new InvalidDataException("No GTA VI vehicle has wheel, seat and steering wheel bones like the model's.")
            : ranked.FirstOrDefault(d => string.Equals(d.Name, donorName, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidDataException($"{donorName} is not a GTA VI vehicle with wheels, a seat and a steering wheel.");
        foreach (var other in ranked.Take(5))
            log($"  {other.Score:F2} {other.Class}/{other.Name} (stretch {other.Fit.Scale.X:F2} x {other.Fit.Scale.Y:F2})");
        log($"Donor: {donor.Name} ({donor.Class}); the model is stretched {donor.Fit.Scale.X:F2} across and {donor.Fit.Scale.Y:F2} along, " +
            $"moved {donor.Fit.Offset.Y:F2} m forward and {donor.Fit.Offset.Z:F2} m up to sit on its wheels.");

        // Opaque textured programs the donor draws only without bone indices: layouts of them with bone indices from other
        // vehicles (see Gta6VehicleBody.Build).
        var programs = new HashSet<uint>();
        using (var donorArchive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath(donor.Class)))))
            foreach (string suffix in BodySuffixes)
                if (donorArchive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(donor.Name + suffix)) is { } bodyEntry)
                    programs.UnionWith(Gta6VehicleBody.UnskinnedTexturePrograms(donorArchive.Extract(bodyEntry), bodyEntry.ResourceFlags!.Value, bodyEntry.Flags & 0xFF));
        var skinnedLayouts = programs.Count == 0 ? [] : Gta6VehicleBody.FindSkinnedLayouts(levels, programs);
        if (programs.Count > 0)
            log($"Skinned layouts found for {skinnedLayouts.Count} of {programs.Count} opaque textured programs.");

        var manifest = new Gta6VehiclePackManifest { Name = name, Donor = donor.Name, Class = donor.Class, Source = model, DisplayName = displayName, MakeName = makeName };
        var files = new Dictionary<string, byte[]>();
        ulong nestedHash = Rpf9Names.Hash(NestedPath(donor.Class));
        using var archive = levels.OpenNested(levels.Entries.First(e => e.IsArchive && e.NameHash == nestedHash));
        foreach (string suffix in BodySuffixes)
        {
            cancellation.ThrowIfCancellationRequested();
            string entryName = donor.Name + suffix;
            var entry = archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == Rpf9Names.Hash(entryName));
            if (entry == null)
                continue;
            if (entry.IsEncrypted)
                throw new NotSupportedException($"{entryName} is encrypted; encrypted vehicle bodies are not supported yet.");
            uint kind = entry.Flags & 0xFF;
            // The colour map at full size for the close body, a half and a quarter for the farther ones.
            var bodyTextures = textures == null ? null : textures with { Skip = suffix switch { "_hi" => 0, "_mid" => 1, _ => 2 } };
            var bodyParts = suffix != "_hi" && Environment.GetEnvironmentVariable("OPENSIX_LODTEST") == "onlyhi"
                ? [.. parts.Where(p => p.Bone.StartsWith("turd", StringComparison.Ordinal))] : parts;
            var audit = new List<string>();
            var built = Gta6VehicleBody.Build(archive.Extract(entry), entry.ResourceFlags!.Value, kind, bodyParts, donor.Fit, bodyTextures, bones, skinnedLayouts, audit);
            File.WriteAllLines(Path.Combine(work, entryName + ".audit.tsv"), audit);
            log($"{entryName}: {built.Notes[0]}");
            manifest.Notes.AddRange(built.Notes.Select(note => $"{entryName}: {note}"));
            manifest.OwnWheels |= built.Notes.Any(note => note.StartsWith("Wheels:", StringComparison.Ordinal));
            string file = entryName + ".bin";
            files[file] = built.Data;
            Gta6VehicleBody.WriteObj(built.Data, built.Flags, kind, Path.Combine(work, entryName + ".preview.obj"));
            manifest.Entries.Add(new Gta6VehiclePackEntry(entryName, file, built.Flags, kind));
        }
        string pack = Path.Combine(work, name + Gta6VehiclePackManifest.Extension);
        manifest.Write(pack, files);
        log($"Pack: {pack}");
        return pack;
    }
}

public sealed record Gta6InstalledVehicle(string Name, string Donor, string Class, string File);

public sealed class Gta6VehicleAddonState
{
    public int Version { get; set; } = 1;
    /// <summary>Where levels.rpf's data ended before the vehicles' was added; -1 until the first install.</summary>
    public long RegionStart { get; set; } = -1;
    /// <summary>Whether the donor's body entries are redirected to the addon's body too (until the game links the addon's own).</summary>
    public bool DonorRedirect { get; set; } = true;
    /// <summary>Where mods\packs.rpf's data ended before the vehicles' metadata was added, when no addon pack sets it; -1 until then.</summary>
    public long PacksRegionStart { get; set; } = -1;
    /// <summary>Whether addons get their own vehicleinfo listed with the merged metadata files (the game makes them), rather than the larp plugin copying their donor's at run time.</summary>
    public bool NativeMetadata { get; set; } = true;
    /// <summary>Where data.rpf's data ended before the vehicles' text was added; -1 until then.</summary>
    public long DataRegionStart { get; set; } = -1;
    public List<Gta6InstalledVehicle> Vehicles { get; set; } = [];
}

/// <summary>
/// Installs vehicle packs: each pack's body entries are appended to levels.rpf (after where its data ended before any
/// vehicle) as new entries named after the model, beside the donor's (<c># pack vehicle:&lt;name&gt;</c> "add" lines in
/// the redirect manifest); the model's name goes into <c>opensix-vehicles.txt</c> with its donor, for the larp plugin to
/// register with the donor's presets. The donor itself is not changed. Every install or
/// uninstall rebuilds all of it, so levels.rpf never grows past what the installed packs need.
/// </summary>
public static class Gta6VehicleInstaller
{
    public const string StateFile = "opensix-vehicle-addons.json", NamesFile = "opensix-vehicles.txt";

    public static Gta6VehicleAddonState Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, StateFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<Gta6VehicleAddonState>(File.ReadAllText(path), Gta6PortOptions.Json) ?? new() : new();
    }

    static void Save(string modsFolder, Gta6VehicleAddonState state) =>
        File.WriteAllText(Path.Combine(modsFolder, StateFile), JsonSerializer.Serialize(state, Gta6PortOptions.Json));

    /// <summary>levels.rpf as the game reads it: the mods folder's copy when there is one, else the game's own.</summary>
    public static string LevelsPath(string gameFolder, string modsFolder) =>
        File.Exists(Path.Combine(modsFolder, "levels.rpf")) ? Path.Combine(modsFolder, "levels.rpf") : Path.Combine(gameFolder, "levels.rpf");

    public static IReadOnlyList<string> Install(string packFile, string gameFolder, string modsFolder, Rpf9Keys keys, bool? donorRedirect = null)
    {
        var (manifest, _) = Gta6VehiclePackManifest.Read(packFile);
        var state = Load(modsFolder);
        if (donorRedirect is bool redirect)
            state.DonorRedirect = redirect;
        if (state.Vehicles.Any(v => v.Name != manifest.Name && string.Equals(v.Donor, manifest.Donor, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{manifest.Donor} already carries another installed vehicle; uninstall it first.");
        string folder = Path.Combine(modsFolder, Gta6AddonInstaller.PacksFolder);
        Directory.CreateDirectory(folder);
        string stored = Path.Combine(folder, manifest.Name + Gta6VehiclePackManifest.Extension);
        if (!string.Equals(Path.GetFullPath(stored), Path.GetFullPath(packFile), StringComparison.OrdinalIgnoreCase))
            File.Copy(packFile, stored, overwrite: true);
        state.Vehicles.RemoveAll(v => v.Name == manifest.Name);
        state.Vehicles.Add(new Gta6InstalledVehicle(manifest.Name, manifest.Donor, manifest.Class,
            Path.Combine(Gta6AddonInstaller.PacksFolder, manifest.Name + Gta6VehiclePackManifest.Extension)));
        Save(modsFolder, state);
        return Rebuild(gameFolder, modsFolder, keys);
    }

    public static IReadOnlyList<string> Uninstall(string name, string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var state = Load(modsFolder);
        if (state.Vehicles.RemoveAll(v => v.Name == name) == 0)
            throw new InvalidOperationException($"{name} is not installed.");
        Save(modsFolder, state);
        string namesPath = Path.Combine(modsFolder, NamesFile);
        if (File.Exists(namesPath))
            File.WriteAllLines(namesPath, File.ReadAllLines(namesPath).Where(line =>
                !(line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && string.Equals(first, name, StringComparison.OrdinalIgnoreCase))));
        var log = Rebuild(gameFolder, modsFolder, keys).ToList();
        log.Add($"{name} uninstalled.");
        return log;
    }

    public static IReadOnlyList<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = new List<string>();
        var state = Load(modsFolder);
        string levels = LevelsPath(gameFolder, modsFolder);
        if (state.RegionStart < 0)
        {
            state.RegionStart = Rpf9Redirect.DataEnd(levels);
            Save(modsFolder, state);
        }
        else
            Rpf9Redirect.Truncate(levels, state.RegionStart);

        var classes = state.Vehicles.GroupBy(v => v.Class, StringComparer.OrdinalIgnoreCase).ToList();
        string RegistryGroup(string vehicleClass) => $"{Rpf9Redirect.VehicleGroup}:registry:{vehicleClass.ToLowerInvariant()}";
        var installed = state.Vehicles.Select(v => Rpf9Redirect.VehicleGroup + ":" + v.Name).Concat(classes.Select(c => RegistryGroup(c.Key))).ToHashSet();
        foreach (var (group, _) in Rpf9Redirect.Groups(modsFolder))
            if (group.StartsWith(Rpf9Redirect.VehicleGroup + ":", StringComparison.Ordinal) && !installed.Contains(group))
                Rpf9Redirect.SaveGroup(modsFolder, group, [], []);

        // Each class registry with the addons' own vehicle records and archetypes (copies of their donors'), naming their
        // own body entries.
        foreach (var vehicles in classes)
        {
            string nested = Gta6VehiclePort.NestedPath(vehicles.Key), path = Gta6VehicleRegistry.EntryPath(vehicles.Key);
            byte[] original;
            using (var archive = Rpf9Archive.Open(levels, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            using (var nestedArchive = archive.OpenNested(archive.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(nested))))
                original = nestedArchive.Extract(nestedArchive.Entries.First(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)));
            var registryLog = new List<string>();
            var edited = Gta6VehicleRegistry.AddVehicles(original, [.. vehicles.Select(v => (v.Name, v.Donor))], registryLog);
            var (redirect, _) = Gta6AddonParts.RedirectNestedFile(levels, keys, nested, path, edited);
            Rpf9Redirect.SaveGroup(modsFolder, RegistryGroup(vehicles.Key), [redirect], []);
            log.AddRange(registryLog.Select(line => $"{path}: {line}"));
        }

        foreach (var vehicle in state.Vehicles)
        {
            var (manifest, files) = Gta6VehiclePackManifest.Read(Path.Combine(modsFolder, vehicle.File));
            // The model's own entries (<name>, <name>_hi, <name>_mid): the game keeps a new vehicle model only when an asset of
            // its name exists. It doesn't link that asset to geometry yet, so the addon borrows the donor's loaded model
            // (the larp plugin), and the donor's body entries are redirected to the model's body: the donor looks like it too.
            var additions = new List<Rpf9Addition>();
            var redirects = new List<Rpf9Redirect>();
            foreach (var entry in manifest.Entries)
            {
                ulong hash = Rpf9Names.Hash(entry.Entry);
                Rpf9Entry? Find(Rpf9Archive archive) => archive.Entries.FirstOrDefault(e => e.IsResource && e.NameHash == hash);
                string own = manifest.Name + entry.Entry[manifest.Donor.Length..];
                string nested = Gta6VehiclePort.NestedPath(manifest.Class);
                additions.Add(Gta6AddonParts.AddEntry(levels, keys, nested, Find, own, files[entry.File], entry.Flags, entry.Kind));
                if (!state.DonorRedirect)
                {
                    log.Add($"{manifest.Name}: {own} added ({files[entry.File].Length:N0} bytes); {entry.Entry} left as it is.");
                    continue;
                }
                var (redirect, _, chunks) = Gta6AddonParts.RedirectEntry(levels, keys, nested, Find, files[entry.File], entry.Flags, entry.Kind, wholeChunks: true);
                redirects.Add(redirect);
                log.Add($"{manifest.Name}: {own} added and {entry.Entry} redirected to it ({files[entry.File].Length:N0} bytes, {chunks} streams).");
            }
            Rpf9Redirect.SaveGroup(modsFolder, Rpf9Redirect.VehicleGroup + ":" + manifest.Name, redirects, additions);
        }

        log.Add($"{state.Vehicles.Count} vehicle pack(s) installed; levels.rpf ends at {new FileInfo(levels).Length:N0} bytes.");
        log.AddRange(RebuildPacks(gameFolder, modsFolder, keys));
        return log;
    }

    public static string MetadataGroup(string name) => $"{Rpf9Redirect.VehicleGroup}:meta:{name.ToLowerInvariant()}";

    /// <summary>
    /// The addons' own per-vehicle metadata (<see cref="Gta6VehicleMetadata"/>) in mods\packs.rpf, after the addon packs' data
    /// (the packs' rebuild cuts packs.rpf back to where they start, then calls this), and the names file the larp plugin reads:
    /// <c>&lt;name&gt; &lt;donor&gt; [&lt;donor file joaat&gt;=&lt;addon file joaat&gt;]...</c>.
    /// </summary>
    public static IReadOnlyList<string> RebuildPacks(string gameFolder, string modsFolder, Rpf9Keys keys)
    {
        var log = new List<string>();
        var state = Load(modsFolder);
        string packs = Path.Combine(modsFolder, "packs.rpf");
        var peds = Gta6AddonInstaller.Load(modsFolder);
        if (peds.Packs.Count > 0 && peds.RegionEnd < 0)
        {
            // Where the packs' data ends isn't recorded yet: their rebuild records it and calls back here.
            log.AddRange(Gta6AddonInstaller.Rebuild(gameFolder, modsFolder, keys));
            return log;
        }
        if (!File.Exists(packs))
            File.Copy(Path.Combine(gameFolder, "packs.rpf"), packs);
        long start = peds.RegionEnd >= 0 ? peds.RegionEnd : state.PacksRegionStart;
        if (start < 0)
        {
            state.PacksRegionStart = start = Rpf9Redirect.DataEnd(packs);
            Save(modsFolder, state);
        }
        if (new FileInfo(packs).Length > start)
            Rpf9Redirect.Truncate(packs, start);

        var installed = state.Vehicles.Select(v => MetadataGroup(v.Name)).ToHashSet();
        foreach (var (group, _) in Rpf9Redirect.Groups(modsFolder))
            if (group.StartsWith(Rpf9Redirect.VehicleGroup + ":meta:", StringComparison.Ordinal) && !installed.Contains(group))
                Rpf9Redirect.SaveGroup(modsFolder, group, [], []);
        var dependencies = new Dictionary<string, List<Gta6VehicleDependency>>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<string>();
        var shared = state.NativeMetadata && state.Vehicles.Count > 0 ? Gta6VehicleMetadata.SharedNames(packs, keys) : [];
        HashSet<uint>? wheelMods = null;
        var labels = new Dictionary<uint, string>();
        foreach (var vehicle in state.Vehicles)
        {
            var (additions, swaps) = Gta6VehicleMetadata.Build(packs, keys, vehicle.Name, vehicle.Donor, log);
            dependencies[vehicle.Name] = swaps;
            if (state.NativeMetadata)
            {
                // Its own vehicleinfo, listed with the merged files: the game makes the addon from it.
                var (info, flags, kind, template) = Gta6VehicleMetadata.Extract(packs, keys, $"{vehicle.Donor.ToLowerInvariant()}/vehicleinfo");
                string packFile = Path.Combine(modsFolder, vehicle.File);
                var pack = File.Exists(packFile) ? Gta6VehiclePackManifest.Read(packFile).Manifest : null;
                bool ownWheels = pack?.OwnWheels == true;
                if (pack?.DisplayName is { Length: > 0 } displayName)
                    labels[GtaHash.Joaat(vehicle.Name.ToLowerInvariant())] = displayName;
                if (pack?.MakeName is { Length: > 0 } makeName)
                    labels[GtaHash.Joaat(vehicle.Name.ToLowerInvariant() + "_make")] = makeName;
                if (ownWheels)
                    wheelMods ??= Gta6VehicleMetadata.WheelMods(packs, keys);
                var copy = Gta6VehicleInfo.Copy(info, flags, vehicle.Donor, vehicle.Name, swaps.ToDictionary(s => s.Donor, s => s.Addon), shared, log,
                    ownWheels ? wheelMods : null,
                    pack?.DisplayName is { Length: > 0 } ? GtaHash.Joaat(vehicle.Name.ToLowerInvariant()) : null,
                    pack?.MakeName is { Length: > 0 } ? GtaHash.Joaat(vehicle.Name.ToLowerInvariant() + "_make") : null);
                string entry = Gta6VehicleInfo.EntryName(vehicle.Name);
                additions.Add(Gta6AddonParts.AddEntry(packs, keys, Gta6VehicleMetadata.NestedPath, a => a.Entries.FirstOrDefault(e => e.NameHash == template),
                    entry, copy, flags, kind, joaat: true));
                merged.Add(entry);
                log.Add($"{vehicle.Name}: {entry} added ({copy.Length:N0} bytes).");
            }
            Rpf9Redirect.SaveGroup(modsFolder, MetadataGroup(vehicle.Name), [], additions);
        }
        string manifestGroup = $"{Rpf9Redirect.VehicleGroup}:meta-manifest";
        if (merged.Count > 0)
        {
            var (manifest, _, _, _) = Gta6VehicleMetadata.Extract(packs, keys, Gta6VehicleInfo.ManifestPath, resource: false);
            var edited = Gta6VehicleInfo.AddMerged(manifest, merged, log);
            var (redirect, _) = Gta6AddonParts.RedirectNestedFile(packs, keys, Gta6VehicleMetadata.NestedPath, Gta6VehicleInfo.ManifestPath, edited);
            Rpf9Redirect.SaveGroup(modsFolder, manifestGroup, [redirect], []);
        }
        else
            Rpf9Redirect.SaveGroup(modsFolder, manifestGroup, [], []);

        // The model names the larp plugin registers (each on its donor, with its own metadata files); other lines stay.
        string namesPath = Path.Combine(modsFolder, NamesFile);
        var ours = state.Vehicles.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var lines = File.Exists(namesPath) ? File.ReadAllLines(namesPath).ToList() : ["# new model, donor model, [donor file joaat=own file joaat]..."];
        lines.RemoveAll(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && ours.ContainsKey(first));
        // (An addon made from its own vehicleinfo needs nothing from the plugin.)
        if (!state.NativeMetadata)
            lines.AddRange(state.Vehicles.Select(v => string.Join(' ', new[] { v.Name, v.Donor }
                .Concat(dependencies[v.Name].Select(d => $"{d.Donor:X8}={d.Addon:X8}")))));
        File.WriteAllLines(namesPath, lines);
        log.Add($"Vehicle metadata: packs.rpf ends at {new FileInfo(packs).Length:N0} bytes.");
        log.AddRange(RebuildText(gameFolder, modsFolder, keys, state, labels));
        return log;
    }

    // The addons' names: their labels added to every language's global text (data.rpf/data/lang/<language>_final.rpf/
    // global.zldbmt, where the game finds a vehicle's name and make), appended to data.rpf after where its data ended
    // before any (truncated back on every rebuild).
    static List<string> RebuildText(string gameFolder, string modsFolder, Rpf9Keys keys, Gta6VehicleAddonState state, Dictionary<uint, string> labels)
    {
        var log = new List<string>();
        string data = File.Exists(Path.Combine(modsFolder, "data.rpf")) ? Path.Combine(modsFolder, "data.rpf") : Path.Combine(gameFolder, "data.rpf");
        string group = Rpf9Redirect.VehicleGroup + ":text";
        if (state.DataRegionStart >= 0)
            Rpf9Redirect.Truncate(data, state.DataRegionStart);
        if (labels.Count == 0)
        {
            Rpf9Redirect.SaveGroup(modsFolder, group, [], []);
            return log;
        }
        if (state.DataRegionStart < 0)
        {
            state.DataRegionStart = Rpf9Redirect.DataEnd(data);
            Save(modsFolder, state);
        }
        var languages = new List<(string Nested, byte[] Data, ulong Flags, uint Kind)>();
        using (var archive = Rpf9Archive.Open(data, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
            foreach (var nested in archive.Entries.Where(e => e.IsArchive && (e.Path ?? "").EndsWith("_final.rpf", StringComparison.OrdinalIgnoreCase)))
            {
                using var language = archive.OpenNested(nested);
                if (language.Entries.FirstOrDefault(e => e.IsResource && string.Equals(e.Path, "global.zldbmt", StringComparison.OrdinalIgnoreCase)) is { } entry)
                    languages.Add((nested.Path![..^4], language.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF));
            }
        var redirects = new List<Rpf9Redirect>();
        foreach (var (nested, text, flags, kind) in languages)
        {
            byte[] edited;
            try
            {
                edited = Gta6TextDatabase.AddLabels(text, flags, labels);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException)
            {
                log.Add($"Vehicle names: {nested} left as it is ({error.Message})");
                continue;
            }
            var (redirect, _, _) = Gta6AddonParts.RedirectEntry(data, keys, nested,
                a => a.Entries.FirstOrDefault(e => e.IsResource && string.Equals(e.Path, "global.zldbmt", StringComparison.OrdinalIgnoreCase)), edited, flags, kind, wholeChunks: true);
            redirects.Add(redirect);
        }
        Rpf9Redirect.SaveGroup(modsFolder, group, redirects, []);
        log.Add($"Vehicle names: {labels.Count} labels ({string.Join(", ", labels.Values)}) added to {redirects.Count} of {languages.Count} languages' global text.");
        return log;
    }
}
