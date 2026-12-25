using System.Buffers.Binary;
using System.Text.Json.Nodes;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>One imported clip: where it came from and how much of its skeleton was matched.</summary>
/// <param name="ForPed">Whether a ped can play it; an object's clip moves that object alone.</param>
public sealed record Gta6ImportedClip(string Name, string Source, int Frames, float Seconds, int Mapped, IReadOnlyList<string> Unmapped, bool ForPed = true);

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
    /// Installs the dictionary into a larp mods folder's copy of anim.rpf as an addon entry of a nested clip archive: its
    /// data appended to the archive file (in place of an earlier version's, other dictionaries' data moved out of the way and
    /// back by <see cref="Port.Gta6ModsRewind"/>), its "add" line in its own manifest file (owner <c>anim &lt;name&gt;</c>), and its
    /// clips in the menu's animation catalog with their labels.
    /// </summary>
    public static IReadOnlyList<string> Install(string modsFolder, Rpf9Keys keys, string dictionary, byte[] data, ulong flags,
        IReadOnlyList<(string Clip, string Label)> catalog, string? nestedArchive = null, string? scene = null)
    {
        var log = new List<string>(Port.Gta6ModsLayout.Prepare(modsFolder));
        string anim = Path.Combine(modsFolder, "anim.rpf");
        if (!File.Exists(anim))
            throw new FileNotFoundException("The mods folder has no anim.rpf copy to add the dictionary to (copy the game's anim.rpf into it first).", anim);
        string owner = GroupPrefix + dictionary;
        ulong nameHash = Rpf9Names.Hash(dictionary);
        uint joaat = GtaHash.Joaat(dictionary);
        var files = Rpf9Manifest.Read(modsFolder);
        var lines = files.SelectMany(file => file.Lines).ToList();

        var (archiveId, nestedOffset, entryCount) = ChooseArchive(anim, keys, nestedArchive, PreviousArchive(lines, nameHash) ?? CatalogArchive(modsFolder, lines),
            nameHash, dictionary);
        int additions = lines.Count(line => line.StartsWith($"add {archiveId:X16} ", StringComparison.Ordinal) && !IsLineFor(line, nameHash));
        if (entryCount + additions + 1 >= (entryCount < 0xFF ? 0xFF : 0xFFFF))
            throw new InvalidDataException($"The nested archive {archiveId:X16} has no room left in the larp additions table.");

        bool replacing = files.Any(file => file.Owner == owner);
        foreach (var other in files.Where(file => file.Owner != owner && file.Lines.Any(line => IsLineFor(line, nameHash))))
            log.Add($"{other.Owner} adds an entry named {dictionary} too; the one loaded later wins in the game.");
        using var rewind = Port.Gta6ModsRewind.Begin(modsFolder, keys, anim, o => o == owner);
        var (chain, streams) = Gta6AddonParts.Chain(data, flags);
        byte[] payload = [.. new byte[16], .. chain];
        long at = Rpf9Redirect.Append(anim, payload);
        var record = new byte[Rpf9Archive.ResourceRecordSize];
        BinaryPrimitives.WriteUInt64LittleEndian(record, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)(payload.Length / 16)));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), checked((uint)((at - nestedOffset) / 16)));
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), Gta6ClipDictionary.ResourceKind);
        var addition = new Rpf9Addition(archiveId, 2, [.. streams.SelectMany(s => Rpf9Redirect.ChunkItem(s.Inflated, s.Stored))],
            [(Rpf9Addition.NameColumn, BitConverter.GetBytes(nameHash)), (Rpf9Addition.JoaatColumn, BitConverter.GetBytes(joaat)),
             (Rpf9Addition.ResourceColumn, record)]);

        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Animations, owner, [], [addition]);
        rewind.Finish();
        WriteCatalog(modsFolder, dictionary, catalog);
        Gta6SceneFile.Install(modsFolder, dictionary, scene);
        log.Add($"Added {dictionary} ({(catalog.Count == 0 ? "" : $"{catalog.Count} clips for peds, ")}{data.Length} bytes, {payload.Length} stored) to anim.rpf archive {archiveId:X16} at {at}.");
        log.Add(replacing ? $"Replaced the earlier {dictionary} entry." : $"Registered {dictionary} as a new entry.");
        log.Add($"Wrote its manifest file (owner '{owner}') and {CatalogName}.");
        return log;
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
    public static IReadOnlyList<string> Uninstall(string modsFolder, Rpf9Keys keys, string dictionary)
    {
        var log = new List<string>(Port.Gta6ModsLayout.Prepare(modsFolder));
        string anim = Path.Combine(modsFolder, "anim.rpf"), owner = GroupPrefix + dictionary;
        if (File.Exists(anim))
        {
            using var rewind = Port.Gta6ModsRewind.Begin(modsFolder, keys, anim, o => o == owner);
            Rpf9Manifest.Remove(modsFolder, owner);
            rewind.Finish();
        }
        else
            Rpf9Manifest.Remove(modsFolder, owner);
        WriteCatalog(modsFolder, dictionary, []);
        Gta6SceneFile.Install(modsFolder, dictionary, null);
        log.Add($"Took {dictionary} out of anim.rpf and {CatalogName}.");
        return log;
    }

    // The nested archive to add to: the one named, else the one an earlier version (or the catalog's other dictionaries) went
    // to, else the first clip archive. The dictionary must not collide with a stock entry there.
    static (ulong Id, long Offset, uint Entries) ChooseArchive(string anim, Rpf9Keys keys, string? nestedArchive, ulong? previous, ulong nameHash,
        string dictionary)
    {
        using var archive = Rpf9Archive.Open(anim, keys, Rpf9Names.Shared());
        var candidates = archive.Entries.Where(e => e.IsArchive).ToList();
        if (nestedArchive != null)
            candidates = [candidates.FirstOrDefault(e => string.Equals(e.Path, nestedArchive, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"anim.rpf has no nested archive '{nestedArchive}'.")];
        else if (previous == null)
            candidates = [.. candidates.Where(e => e.Path.Contains("clip", StringComparison.OrdinalIgnoreCase)).Take(1)];
        foreach (var entry in candidates)
        {
            using var inner = archive.OpenNested(entry);
            if (nestedArchive == null && previous is { } id && inner.Header.ArchiveId != id)
                continue;
            if (inner.Entries.Any(e => e.NameHash == nameHash))
                throw new InvalidDataException($"'{dictionary}' collides with a stock entry of {entry.Path}.");
            return (inner.Header.ArchiveId, entry.Offset, inner.Header.EntryCount);
        }
        throw new InvalidDataException("Choose the nested clip archive to add the dictionary to with --archive <path inside anim.rpf>.");
    }

    // An "add" line whose name column is the dictionary's.
    static bool IsLineFor(string line, ulong nameHash) => line.StartsWith("add ", StringComparison.Ordinal) &&
        line.Contains($"{Rpf9Addition.NameColumn:X16}={Convert.ToHexString(BitConverter.GetBytes(nameHash))}", StringComparison.Ordinal);

    static ulong? PreviousArchive(List<string> lines, ulong nameHash)
    {
        string? line = lines.FirstOrDefault(l => IsLineFor(l, nameHash));
        return line == null ? null : Convert.ToUInt64(line.Split(' ')[1], 16);
    }

    // Where the catalog's other addon dictionaries were added: the archive of the first "add" line naming one of them.
    static ulong? CatalogArchive(string modsFolder, List<string> lines)
    {
        string path = Path.Combine(modsFolder, CatalogName);
        if (!File.Exists(path))
            return null;
        var dictionaries = (JsonNode.Parse(File.ReadAllText(path))?["animations"]?.AsArray() ?? [])
            .Select(a => a?["dictionary"]?.GetValue<string>()).OfType<string>().Distinct();
        foreach (string dictionary in dictionaries)
            if (PreviousArchive(lines, Rpf9Names.Hash(dictionary)) is { } id)
                return id;
        return null;
    }

    static void WriteCatalog(string modsFolder, string dictionary, IReadOnlyList<(string Clip, string Label)> clips)
    {
        string path = Path.Combine(modsFolder, CatalogName);
        if (!File.Exists(path) && clips.Count == 0)
            return;
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new JsonObject() : new JsonObject();
        var animations = root["animations"]?.AsArray() ?? new JsonArray();
        var kept = animations.Where(a => a?["dictionary"]?.GetValue<string>() != dictionary).Select(a => a!.DeepClone()).ToList();
        var list = new JsonArray();
        foreach (var node in kept)
            list.Add(node);
        foreach (var (clip, label) in clips)
            list.Add(new JsonObject { ["dictionary"] = dictionary, ["clip"] = clip, ["label"] = label });
        root["animations"] = list;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(Port.Gta6ObjectPort.CatalogJson));
    }
}
