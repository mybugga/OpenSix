using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>One imported clip: where it came from and how much of its skeleton was matched.</summary>
/// <param name="ForPed">Whether a ped can play it; an object's clip moves that object alone.</param>
public sealed record Gta6ImportedClip(string Name, string Source, int Frames, float Seconds, int Mapped, IReadOnlyList<string> Unmapped, bool ForPed = true);

/// <summary>One dictionary to install: its data and resource flags, the clips the menu lists and its scene file, if any.</summary>
/// <param name="NestedArchive">The path of the clip archive inside anim.rpf to add it to; null to have it chosen.</param>
public sealed record Gta6AnimationAddon(string Dictionary, byte[] Data, ulong Flags, IReadOnlyList<(string Clip, string Label)> Clips,
    string? NestedArchive = null, string? Scene = null);

/// <summary>
/// Imports animations from outside files (see <see cref="Gta6AnimationReaders"/>) into a GTA VI clip dictionary: each
/// animation retargeted onto a GTA VI ped skeleton (<see cref="Gta6AnimationRetarget"/>) and written as one clip
/// (<see cref="Gta6ClipDictionaryWriter"/>), then optionally installed into a larp mods folder as an addon dictionary the
/// menu lists under Animations → Addons.
/// </summary>
public static class Gta6AnimationImporter
{
    public const string CatalogName = Port.Gta6ModsPaths.AnimationCatalog;
    /// <summary>The start of an installed dictionary's manifest owner (<c>anim &lt;dictionary&gt;</c>).</summary>
    public const string GroupPrefix = "anim ";

    /// <summary>
    /// The menu labels of the clips peds can play: each clip name without <paramref name="clipPrefix"/>, its words capitalised
    /// (<c>my_dance_loop</c> is "My Dance Loop"), after <paramref name="labelPrefix"/>.
    /// </summary>
    public static IReadOnlyList<(string Clip, string Label)> Catalog(IEnumerable<Gta6ImportedClip> clips, string labelPrefix, string clipPrefix) =>
        [.. clips.Where(clip => clip.ForPed).Select(clip => (clip.Name, labelPrefix + string.Join(' ', clip.Name[(clipPrefix.Length > 0 && clip.Name.StartsWith(clipPrefix, StringComparison.Ordinal) ? clipPrefix.Length : 0)..]
            .Split('_', StringSplitOptions.RemoveEmptyEntries).Select(word => char.ToUpperInvariant(word[0]) + word[1..]))))];

    /// <summary>The supported input files: the files given, and those inside the folders given.</summary>
    public static IReadOnlyList<string> Inputs(IEnumerable<string> paths)
    {
        var supported = Gta6AnimationReaders.NativeExtensions.Concat(Gta6AnimationReaders.BlenderExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (string path in paths)
        {
            if (Directory.Exists(path))
                files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(f => supported.Contains(Path.GetExtension(f))).Order(StringComparer.OrdinalIgnoreCase));
            else if (File.Exists(path))
                files.Add(path);
            else
                throw new FileNotFoundException($"Not found: {path}", path);
        }
        return files.Count > 0 ? files : throw new InvalidDataException("No animation files were given (glTF, GLB, BVH, PSA, YCD, FBX, DAE...).");
    }

    /// <summary>The dictionary built from every animation of the inputs, its page flags and what each clip came from.</summary>
    public static (byte[] Data, ulong Flags, IReadOnlyList<Gta6ImportedClip> Clips) Build(string dictionary, IReadOnlyList<string> inputs,
        Gta6TargetSkeleton target, Gta6RetargetOptions? options = null, string? blender = null, string? clipPrefix = null,
        Func<Gtav.Skeleton>? gtavSkeleton = null)
    {
        Gtav.Skeleton? loaded = null;
        Func<Gtav.Skeleton>? skeleton = gtavSkeleton == null ? null : () => loaded ??= gtavSkeleton();
        options ??= new Gta6RetargetOptions();
        var clips = new List<Gta6ClipSource>();
        var report = new List<Gta6ImportedClip>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string input in inputs)
            foreach (var source in Gta6AnimationReaders.Read(input, blender, skeleton))
            {
                string name = UniqueName((clipPrefix ?? "") + ClipName(source.Name), used);
                var (clip, mapped, unmapped) = Gta6AnimationRetarget.Run(source, target, name, options);
                clips.Add(clip);
                report.Add(new Gta6ImportedClip(name, $"{Path.GetFileName(input)}{(source.Name != Path.GetFileNameWithoutExtension(input) ? $" / {source.Name}" : "")}",
                    clip.FrameCount, (clip.FrameCount - 1) / clip.FramesPerSecond, mapped, unmapped));
            }
        var (data, flags) = Write(dictionary, clips);
        return (data, flags, report);
    }

    /// <summary>The dictionary of an animation made in the Scene Builder: a clip for each of its peds, and for each object whose parts move.</summary>
    public static (byte[] Data, ulong Flags, IReadOnlyList<Gta6ImportedClip> Clips) Build(string dictionary, Gta6AnimationProject project, Gta6SceneAssets assets)
    {
        var clips = new Gta6Scene(project, assets).ToClips();
        var (data, flags) = Write(dictionary, [.. clips.Select(made => made.Clip)]);
        return (data, flags, [.. clips.Select(made => new Gta6ImportedClip(made.Clip.Name, "Scene Builder", made.Clip.FrameCount, project.Duration, made.Part.Keys.Count, [], made.Part is Gta6ScenePed))]);
    }

    static (byte[] Data, ulong Flags) Write(string dictionary, IReadOnlyList<Gta6ClipSource> clips)
    {
        var (data, flags) = Gta6ClipDictionaryWriter.Write(dictionary, clips);
        // The game reads it as OpenSix does: check the result before it goes anywhere.
        var check = Gta6ClipDictionary.Load(data, flags);
        if (check.Clips.Count != clips.Count)
            throw new InvalidDataException("The written clip dictionary does not read back.");
        return (data, flags);
    }

    /// <summary>A clip name from a source name: lower case letters, digits and underscores.</summary>
    public static string ClipName(string source)
    {
        var chars = source.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray();
        string name = string.Join('_', new string(chars).Split('_', StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? "clip" : name;
    }

    static string UniqueName(string name, HashSet<string> used)
    {
        string result = name;
        for (int n = 2; !used.Add(result); n++)
            result = $"{name}_{n}";
        return result;
    }

    /// <summary>
    /// Installs the dictionary into a mods folder's anim.rpf as an addon entry of a nested clip archive: its data added to the
    /// archive (in place of an earlier version's), its "add" line in its own manifest file (owner <c>anim &lt;name&gt;</c>), and its
    /// clips in the menu's animation catalog with their labels.
    /// </summary>
    public static IReadOnlyList<string> Install(string modsFolder, Rpf9Keys keys, string dictionary, byte[] data, ulong flags,
        IReadOnlyList<(string Clip, string Label)> catalog, string? nestedArchive = null, string? scene = null) =>
        Install(modsFolder, keys, [new Gta6AnimationAddon(dictionary, data, flags, catalog, nestedArchive, scene)]);

    /// <summary>
    /// Installs these dictionaries at once: what is in the mods folder is read, and other dictionaries' data moved, one time and
    /// not once for each.
    /// </summary>
    /// <param name="starting">Called when nothing stands in their way and earlier versions are out, before the first is written.</param>
    public static IReadOnlyList<string> Install(string modsFolder, Rpf9Keys keys, IReadOnlyList<Gta6AnimationAddon> addons, Action? starting = null)
    {
        var log = new List<string>(Port.Gta6ModsLayout.Prepare(modsFolder));
        string anim = Path.Combine(modsFolder, "anim.rpf");
        if (!Rpf9Overlay.Exists(anim))
            throw new FileNotFoundException("The mods folder has no anim.rpf to add the dictionary to.", anim);
        var files = Rpf9Manifest.Read(modsFolder);
        var places = ChooseArchives(modsFolder, anim, keys, addons, files);
        var owners = addons.Select(addon => GroupPrefix + addon.Dictionary).ToHashSet();
        var replaced = files.Select(file => file.Owner).Where(owners.Contains).ToHashSet();
        var others = files.SelectMany(file => file.Lines.Select(line => (file.Owner, Added(line)?.Name))).Where(other => other.Name != null).Distinct()
            .ToLookup(other => other.Name, other => other.Owner);
        using (var rewind = Port.Gta6ModsRewind.Begin(modsFolder, keys, anim, owners.Contains))
        {
            starting?.Invoke();
            foreach (var (addon, place) in addons.Zip(places))
            {
                string owner = GroupPrefix + addon.Dictionary;
                foreach (string other in others[Rpf9Names.Hash(addon.Dictionary)].Where(other => other != owner))
                    log.Add($"{other} adds an entry named {addon.Dictionary} too; the one loaded later wins in the game.");
                var (addition, at, stored) = Append(anim, addon, place);
                Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Animations, owner, [new Rpf9ManifestSection(owner, [addition.ToLine()])], files);
                log.Add($"Added {addon.Dictionary} ({(addon.Clips.Count == 0 ? "" : $"{addon.Clips.Count} clips for peds, ")}{addon.Data.Length} bytes, {stored} stored) to anim.rpf archive {place.Id:X16} at {at}.");
                log.Add(replaced.Contains(owner) ? $"Replaced the earlier {addon.Dictionary} entry." : $"Registered {addon.Dictionary} as a new entry.");
                log.Add($"Wrote its manifest file (owner '{owner}') and {CatalogName}.");
            }
            rewind.Finish();
        }
        WriteCatalog(modsFolder, [.. addons.Select(addon => addon.Dictionary)], [.. addons.SelectMany(addon => addon.Clips.Select(clip =>
            new JsonObject { ["dictionary"] = addon.Dictionary, ["clip"] = clip.Clip, ["label"] = clip.Label }))]);
        foreach (var addon in addons)
            Gta6SceneFile.Install(modsFolder, addon.Dictionary, addon.Scene);
        return log;
    }

    // The dictionary's data at the end of anim.rpf, and the entry that points at it.
    static (Rpf9Addition Addition, long At, int Stored) Append(string anim, Gta6AnimationAddon addon, (ulong Id, long Offset) place)
    {
        var (chain, streams) = Gta6AddonParts.Chain(addon.Data, addon.Flags);
        byte[] payload = [.. new byte[16], .. chain];
        var record = new byte[Rpf9Archive.ResourceRecordSize];
        BinaryPrimitives.WriteUInt64LittleEndian(record, addon.Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)(payload.Length / 16)));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), Gta6ClipDictionary.ResourceKind);
        long at = Rpf9Redirect.Append(anim, payload, record, place.Offset);
        return (new Rpf9Addition(place.Id, 2, [.. streams.SelectMany(s => Rpf9Redirect.ChunkItem(s.Inflated, s.Stored))],
            [(Rpf9Addition.NameColumn, BitConverter.GetBytes(Rpf9Names.Hash(addon.Dictionary))), (Rpf9Addition.JoaatColumn, BitConverter.GetBytes(GtaHash.Joaat(addon.Dictionary))),
             (Rpf9Addition.ResourceColumn, record)]), at, payload.Length);
    }

    /// <summary>The clip dictionaries installed into a larp mods folder.</summary>
    public static IReadOnlyList<string> Installed(string modsFolder) =>
        [.. Rpf9Manifest.Read(modsFolder).Select(file => file.Owner).OfType<string>().Where(owner => owner.StartsWith(GroupPrefix, StringComparison.Ordinal))
            .Select(owner => owner[GroupPrefix.Length..]).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>
    /// Takes an installed dictionary out of a larp mods folder: its data out of anim.rpf (other dictionaries' data after it
    /// moved back in its place by <see cref="Port.Gta6ModsRewind"/>), its manifest file, and its clips out of the menu's
    /// animation catalog.
    /// </summary>
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, string dictionary) => Uninstall(modsFolder, keys, [dictionary]);

    /// <summary>
    /// Takes these dictionaries out at once: the other dictionaries' data is moved one time, not once for each that goes.
    /// </summary>
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, IReadOnlyCollection<string> dictionaries)
    {
        var log = new List<string>(Port.Gta6ModsLayout.Prepare(modsFolder));
        string anim = Path.Combine(modsFolder, "anim.rpf");
        var owners = dictionaries.Select(dictionary => GroupPrefix + dictionary).ToHashSet();
        if (Rpf9Overlay.Exists(anim))
        {
            using var rewind = Port.Gta6ModsRewind.Begin(modsFolder, keys, anim, owners.Contains);
            Rpf9Manifest.Remove(modsFolder, owners);
            rewind.Finish();
        }
        else
            Rpf9Manifest.Remove(modsFolder, owners);
        WriteCatalog(modsFolder, dictionaries, []);
        foreach (string dictionary in dictionaries)
        {
            Gta6SceneFile.Install(modsFolder, dictionary, null);
            log.Add($"Took {dictionary} out of anim.rpf and {CatalogName}.");
        }
        return log;
    }

    // The nested archive to add each dictionary to: the one named, else the one an earlier version (or the catalog's other
    // dictionaries) went to, else the first clip archive. None may collide with a stock entry there, and all must have room.
    static List<(ulong Id, long Offset)> ChooseArchives(string modsFolder, string anim, Rpf9Keys keys, IReadOnlyList<Gta6AnimationAddon> addons,
        IReadOnlyList<Rpf9ManifestFile> files)
    {
        var added = files.SelectMany(file => file.Lines).Select(Added).OfType<(ulong Archive, ulong? Name)>().ToList();
        var previous = new Dictionary<ulong, ulong>();
        foreach (var (id, name) in added)
            if (name is { } known)
                previous.TryAdd(known, id);
        ulong? beside = CatalogArchive(modsFolder, previous);

        using var archive = Rpf9Archive.Open(anim, keys, Rpf9Names.Shared());
        var nested = archive.Entries.Where(e => e.IsArchive).ToList();
        var tables = new Dictionary<long, (ulong Id, uint Entries, HashSet<ulong?> Names)>();
        (ulong Id, uint Entries, HashSet<ulong?> Names) Table(Rpf9Entry entry)
        {
            if (tables.TryGetValue(entry.Offset, out var table))
                return table;
            using var inner = archive.OpenNested(entry);
            return tables[entry.Offset] = (inner.Header.ArchiveId, inner.Header.EntryCount, [.. inner.Entries.Select(e => e.NameHash)]);
        }
        Rpf9Entry Choose(string? named, ulong? id)
        {
            if (named != null)
                return nested.FirstOrDefault(e => string.Equals(e.Path, named, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"anim.rpf has no nested archive '{named}'.");
            return (id == null ? nested.FirstOrDefault(e => e.Path.Contains("clip", StringComparison.OrdinalIgnoreCase)) : nested.FirstOrDefault(e => Table(e).Id == id))
                ?? throw new InvalidDataException("Choose the nested clip archive to add the dictionary to with --archive <path inside anim.rpf>.");
        }

        var places = new List<(ulong Id, long Offset)>();
        foreach (var addon in addons)
        {
            ulong hash = Rpf9Names.Hash(addon.Dictionary);
            var entry = Choose(addon.NestedArchive, previous.TryGetValue(hash, out ulong earlier) ? earlier : beside);
            var table = Table(entry);
            if (table.Names.Contains(hash))
                throw new InvalidDataException($"'{addon.Dictionary}' collides with a stock entry of {entry.Path}.");
            places.Add((table.Id, entry.Offset));
            if (addon.Clips.Count > 0)
                beside ??= table.Id;
        }
        var arriving = addons.Select(addon => (ulong?)Rpf9Names.Hash(addon.Dictionary)).ToHashSet();
        foreach (var place in places.GroupBy(place => place))
        {
            uint entries = tables[place.Key.Offset].Entries;
            int additions = added.Count(line => line.Archive == place.Key.Id && !arriving.Contains(line.Name));
            if (entries + additions + place.Count() >= (entries < 0xFF ? 0xFF : 0xFFFF))
                throw new InvalidDataException($"The nested archive {place.Key.Id:X16} has no room left in the larp additions table.");
        }
        return places;
    }

    // The archive an "add" line adds to and the name hash it gives the entry; null for another line.
    static (ulong Archive, ulong? Name)? Added(string line)
    {
        if (!line.StartsWith("add ", StringComparison.Ordinal) || !ulong.TryParse(line.Split(' ')[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong archive))
            return null;
        string column = $"{Rpf9Addition.NameColumn:X16}=";
        int at = line.IndexOf(column, StringComparison.Ordinal) + column.Length;
        return (archive, at >= column.Length && at + 16 <= line.Length && ulong.TryParse(line.AsSpan(at, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong name)
            ? BinaryPrimitives.ReverseEndianness(name) : null);
    }

    // Where the catalog's other addon dictionaries were added: the archive of the first of them that has a line.
    static ulong? CatalogArchive(string modsFolder, Dictionary<ulong, ulong> added)
    {
        string path = Path.Combine(modsFolder, CatalogName);
        if (!File.Exists(path))
            return null;
        foreach (string dictionary in (JsonNode.Parse(File.ReadAllText(path))?["animations"]?.AsArray() ?? []).Select(a => a?["dictionary"]?.GetValue<string>()).OfType<string>().Distinct())
            if (added.TryGetValue(Rpf9Names.Hash(dictionary), out ulong id))
                return id;
        return null;
    }

    // The clips in place of those the dictionaries had; other dictionaries' stay as they are.
    static void WriteCatalog(string modsFolder, IReadOnlyCollection<string> dictionaries, IReadOnlyCollection<JsonObject> clips)
    {
        string path = Path.Combine(modsFolder, CatalogName);
        if (!File.Exists(path) && clips.Count == 0)
            return;
        var replaced = dictionaries.ToHashSet<string?>();
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new JsonObject() : new JsonObject();
        var animations = root["animations"]?.AsArray() ?? new JsonArray();
        var kept = animations.Where(a => !replaced.Contains(a?["dictionary"]?.GetValue<string>())).Select(a => a!.DeepClone());
        root["animations"] = new JsonArray([.. kept, .. clips]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Port.Gta6ObjectPort.CatalogJson));
    }
}
