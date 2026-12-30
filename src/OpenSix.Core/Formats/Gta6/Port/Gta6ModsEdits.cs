using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A file of a GTA VI archive replaced through the "mods" folder (see <see cref="Gta6ModsEdits"/>).</summary>
/// <param name="Archive">The archive file, relative to the mods folder (<c>packs.rpf</c>; OpenSix before 0.10 also replaced files
/// of the game's own archives, <c>..\audio.rpf</c>).</param>
/// <param name="Location">The entry: its index in <see cref="Archive"/>, or the nested archive's index there and the entry's in it.</param>
/// <param name="Name">The entry's name, for people.</param>
/// <param name="Data">The new contents, relative to the mods folder (<see cref="Gta6ModsPaths.EditData"/>, kept so the edit
/// can be written again).</param>
/// <param name="Flags">A resource's page flags (its section sizes); null for a file.</param>
/// <param name="At">Where the contents were added to the archive (an offset in it, as the game sees it).</param>
/// <param name="Line">The redirect line the larp plugin applies (<see cref="Rpf9Redirect.ToLine"/>).</param>
/// <param name="Kind">A resource's type, when the new one differs from the entry's.</param>
/// <param name="Owner">The manifest owner the edit is listed under when it isn't the user's (<see cref="Gta6ModsEdits.Owner"/>): a mod
/// package's, <c>package:&lt;id&gt;</c>.</param>
/// <param name="Layer">That owner's layer.</param>
/// <param name="Path">The way to the entry in <see cref="Archive"/>, as <see cref="Gta6ArchivePath"/> takes it: through the nested
/// archive, by hash where a name isn't known. It leads to the same file in another version of the game, whose places differ.</param>
/// <param name="Original">SHA-256 of what the archive itself has there.</param>
/// <param name="Made">When the contents were given.</param>
/// <param name="Waits">The game has another version of the archive than <paramref name="Location"/>, <paramref name="At"/> and
/// <paramref name="Line"/> are for, or the Legacy copy that these are for is gone: the edit isn't in the game until it is put in
/// again.</param>
public sealed record Gta6ModsEdit(string Archive, int[] Location, string Name, string Data, ulong? Flags, long At, string Line, uint? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Owner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rpf9ManifestLayer? Layer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Original = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? Made = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Waits = false);

/// <summary>New contents for an entry of an archive (<see cref="Gta6ModsEdits.Replace(string, string, IReadOnlyList{Gta6NewContents}, Rpf9Keys, string, Rpf9ManifestLayer)"/>).</summary>
/// <param name="Location">The entry, as <see cref="Gta6ModsEdit.Location"/>.</param>
/// <param name="Flags">A resource's page flags, when they aren't to stay as they are.</param>
/// <param name="Kind">A resource's type, when it isn't to stay as it is.</param>
public sealed record Gta6NewContents(IReadOnlyList<int> Location, byte[] Data, ulong? Flags = null, uint? Kind = null)
{
    /// <summary>The edit that waited, when it is put in again with this.</summary>
    internal Gta6ModsEdit? Waited { get; init; }
}

/// <summary>What became of edits that waited (<see cref="Gta6ModsEdits.Renew"/>).</summary>
/// <param name="PutIn">Those that are in the game again.</param>
/// <param name="Changed">Those whose files an update changed too, or may have (OpenSix before 0.10 didn't note what was there);
/// they wait still, as they would take that back.</param>
/// <param name="Lost">Those whose files the game doesn't have any more, or whose new contents are gone; they wait still.</param>
public sealed record Gta6RenewedEdits(IReadOnlyList<Gta6ModsEdit> PutIn, IReadOnlyList<Gta6ModsEdit> Changed, IReadOnlyList<Gta6ModsEdit> Lost);

/// <summary>
/// The user's replacements of files in GTA VI archives, of any size and without changing the game's archives or their
/// tables: the new contents are added to the archive as the game sees it (<see cref="Gta6ModsArchive"/>), and the larp
/// plugin points the entry at them once the game mounts it (<see cref="Rpf9Redirect"/>). Listed in
/// <see cref="Gta6ModsPaths.Edits"/>, with each edit's contents in <see cref="Gta6ModsPaths.EditData"/>, and in their own
/// manifest file (owner <see cref="Owner"/>, loaded last so the user's edits win). Mod packages' replacements are made the
/// same way under owners and a layer of their own (<see cref="Gta6ModsEdit.Owner"/>), so an entry can have one of each and
/// the user's wins. A tool that rebuilds a Legacy copy moves the edits' data out of its way and back
/// (<see cref="Gta6ModsRewind"/>), which updates this list (<see cref="Moved"/>).
/// </summary>
public static class Gta6ModsEdits
{
    public const string ListName = Gta6ModsPaths.Edits;
    public const string DataFolder = Gta6ModsPaths.EditData;
    public const string Owner = "edits";
    /// <summary>The owner of what was changed inside a Legacy copy before it was converted.</summary>
    public const string LegacyOwner = "legacy";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // How the list names the game's own archives, which OpenSix before 0.10 added data to.
    const string InGameFile = @"..\";

    /// <summary>The owner an edit is listed under.</summary>
    internal static string OwnerOf(Gta6ModsEdit edit) => edit.Owner ?? Owner;

    static bool IsIn(Gta6ModsEdit edit, string archive) => string.Equals(ArchiveOf(edit.Archive), ArchiveOf(archive), StringComparison.OrdinalIgnoreCase);

    static bool IsOf(Gta6ModsEdit edit, string archive, IReadOnlyList<int> location) => !edit.Waits && IsIn(edit, archive) && edit.Location.SequenceEqual(location);

    static bool SameEntry(Gta6ModsEdit a, Gta6ModsEdit b) => OwnerOf(a) == OwnerOf(b) && (!a.Waits && !b.Waits ? IsOf(a, b.Archive, b.Location)
        : IsIn(a, b.Archive) && (a.Path != null && b.Path != null ? Gta6ArchivePath.IsSame(a.Path, b.Path) : a.Name == b.Name && ArchiveIdOf(a) == ArchiveIdOf(b)));

    static ulong? ArchiveIdOf(Gta6ModsEdit edit) => Rpf9PayloadRange.Of(edit.Line)?.ArchiveId;

    /// <summary>The game's archive that <see cref="Gta6ModsEdit.Archive"/> stands for, relative to the game folder.</summary>
    public static string ArchiveOf(string archive) => archive.StartsWith(InGameFile, StringComparison.Ordinal) ? archive[InGameFile.Length..] : archive;

    public static IReadOnlyList<Gta6ModsEdit> Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, ListName);
        return File.Exists(path) ? JsonSerializer.Deserialize<List<Gta6ModsEdit>>(File.ReadAllText(path), Json) ?? [] : [];
    }

    // The list as the game has it now: what is in an archive that it has another version of waits, noted already or not, and
    // what was in a copy that is gone.
    static IReadOnlyList<Gta6ModsEdit> LoadNow(string modsFolder)
    {
        var edits = Load(modsFolder);
        var outdated = Rpf9Overlay.Outdated(modsFolder);
        var left = edits.DistinctBy(edit => (edit.Archive, OwnerOf(edit))).Where(edit => IsOut(modsFolder, edit, outdated)).Select(edit => (edit.Archive, OwnerOf(edit))).ToHashSet();
        return [.. edits.Select(edit => left.Contains((edit.Archive, OwnerOf(edit))) ? edit with { Waits = true } : edit)];
    }

    static bool IsOut(string modsFolder, Gta6ModsEdit edit, IReadOnlySet<string> outdated) => IsDirect(modsFolder, edit) ? outdated.Contains(edit.Archive)
        : !edit.Archive.StartsWith(InGameFile, StringComparison.Ordinal) && !File.Exists(Path.Combine(modsFolder, edit.Archive));

    /// <summary>Whether an edit was made without a copy of its archive: its list names that then. The others of a mods folder are in copies.</summary>
    internal static bool IsDirect(string modsFolder, Gta6ModsEdit edit) =>
        Rpf9Manifest.ArchivesOf(modsFolder, LayerOf(edit), OwnerOf(edit)).Contains(edit.Archive, StringComparer.OrdinalIgnoreCase);

    static void Save(string modsFolder, IEnumerable<Gta6ModsEdit> edits) => WholeFile.Write(Path.Combine(modsFolder, ListName), TextOf(edits));

    internal static string TextOf(IEnumerable<Gta6ModsEdit> edits) => JsonSerializer.Serialize(edits.ToList(), Json);

    /// <summary>Writes the user's edits' manifest file from the list (none when there are no edits).</summary>
    public static void WriteManifest(string modsFolder) => WriteManifest(modsFolder, Owner, Rpf9ManifestLayer.Edits);

    static void WriteManifest(string modsFolder, string owner, Rpf9ManifestLayer layer) =>
        Rpf9Manifest.Write(modsFolder, layer, owner, [new Rpf9ManifestSection(owner, [.. Load(modsFolder).Where(edit => OwnerOf(edit) == owner && !edit.Waits).Select(edit => edit.Line)])]);

    /// <summary>
    /// Has the edits wait that are out of the game now, and writes the lists of whoever has such edits without them. Gives all
    /// that wait.
    /// </summary>
    internal static IReadOnlyList<Gta6ModsEdit> Wait(string modsFolder)
    {
        var edits = LoadNow(modsFolder);
        var waiting = edits.Where(edit => edit.Waits).ToList();
        if (waiting.Count > 0)
            Save(modsFolder, edits);
        foreach (var owner in waiting.GroupBy(OwnerOf))
            WriteManifest(modsFolder, owner.Key, LayerOf(owner.First()));
        return waiting;
    }

    /// <summary>The edits that are out of the game (<see cref="Gta6ModsEdit.Waits"/>).</summary>
    internal static IEnumerable<Gta6ModsEdit> Waiting(string modsFolder) => LoadNow(modsFolder).Where(edit => edit.Waits);

    static Rpf9ManifestLayer LayerOf(Gta6ModsEdit edit) => edit.Layer ?? Rpf9ManifestLayer.Edits;

    /// <summary>
    /// Puts the edits that wait in again, each in the same file of the game's version now. One whose file an update changed too,
    /// or may have, goes on waiting unless it is among <paramref name="anyway"/>. A mod's go in together or not at all, as a
    /// part of them is of no use.
    /// </summary>
    internal static Gta6RenewedEdits Renew(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<Gta6ModsEdit>? anyway)
    {
        var given = (anyway ?? []).Select(edit => edit.Data).ToHashSet();
        var (found, changed, lost) = (new List<(Gta6ModsEdit Edit, int[] Location)>(), new List<Gta6ModsEdit>(), new List<Gta6ModsEdit>());
        foreach (var group in Waiting(modsFolder).GroupBy(edit => edit.Archive, StringComparer.OrdinalIgnoreCase))
            foreach (var (edit, location, original) in Look(Path.Combine(gameFolder, group.Key), keys, group))
                if (location == null || !File.Exists(Path.Combine(modsFolder, edit.Data)))
                    lost.Add(edit);
                else if (original == edit.Original || given.Contains(edit.Data))
                    found.Add((edit, location));
                else
                    changed.Add(edit);
        var incomplete = changed.Concat(lost).Select(OwnerOf).Where(owner => !IsUsers(owner)).ToHashSet();
        found.RemoveAll(x => incomplete.Contains(OwnerOf(x.Edit)));
        var made = new List<Gta6ModsEdit>();
        foreach (var group in found.GroupBy(x => (x.Edit.Archive, Owner: OwnerOf(x.Edit))))
            made.AddRange(Replace(modsFolder, Gta6ModsArchive.Ready(gameFolder, modsFolder, group.Key.Archive, keys),
                [.. group.Select(x => new Gta6NewContents(x.Location, File.ReadAllBytes(Path.Combine(modsFolder, x.Edit.Data)), x.Edit.Flags, x.Edit.Kind) { Waited = x.Edit })],
                keys, group.Key.Owner, LayerOf(group.First().Edit)));
        return new(made, changed, lost);
    }

    // Where the game's archive has the files of edits now (null for one that is gone), and the SHA-256 of what is in them.
    static List<(Gta6ModsEdit Edit, int[]? Location, string? Original)> Look(string gameArchive, Rpf9Keys keys, IEnumerable<Gta6ModsEdit> edits)
    {
        if (!File.Exists(gameArchive))
            return [.. edits.Select(edit => (edit, (int[]?)null, (string?)null))];
        using var archive = Rpf9Archive.Open(gameArchive, keys, Rpf9Names.Shared());
        var starts = new Lazy<IReadOnlyDictionary<ulong, long>>(() => Gta6ModsRewind.NestedStarts(gameArchive, keys));
        var nested = new Dictionary<int, Rpf9Archive>();
        Rpf9Archive Open(Rpf9Archive holder, Rpf9Entry entry) => nested.TryGetValue(entry.Index, out var opened) ? opened : nested[entry.Index] = holder.OpenNested(entry);
        var found = new List<(Gta6ModsEdit, int[]?, string?)>();
        try
        {
            foreach (var edit in edits)
                try
                {
                    var way = edit.Path == null ? OldWay(archive, starts.Value, edit, Open) : Gta6ArchivePath.Follow(archive, edit.Path, Open);
                    string original = HashOf(way[^1].Archive, way[^1].Entry);
                    // (One without a name is known by its place alone, which another file can have now.)
                    bool isIt = edit.Path == null || original == edit.Original || way.All(step => step.Entry.NameHash != null);
                    found.Add((edit, isIt ? [.. way.Select(step => step.Entry.Index)] : null, original));
                }
                catch (FileNotFoundException)
                {
                    found.Add((edit, null, null));
                }
        }
        finally
        {
            foreach (var opened in nested.Values)
                opened.Dispose();
        }
        return found;
    }

    // The way to the file of an edit that OpenSix before 0.10 made: it noted only which archive that is in, where, and its name.
    // One without a name is called after where its data is, so it is the same while that and its place are.
    static IReadOnlyList<(Rpf9Archive Archive, Rpf9Entry Entry)> OldWay(Rpf9Archive archive, IReadOnlyDictionary<ulong, long> starts, Gta6ModsEdit edit, Func<Rpf9Archive, Rpf9Entry, Rpf9Archive> open)
    {
        if (ArchiveIdOf(edit) is { } id && starts.TryGetValue(id, out long start))
        {
            var holder = start == 0 ? null : archive.Entries.First(entry => entry.Offset == start);
            var inside = holder == null ? archive : open(archive, holder);
            bool IsUnnamed(Rpf9Entry entry) => edit.Name.Split('.', '_')[0] == entry.NameOffset.ToString("x8", CultureInfo.InvariantCulture);
            if (inside.Find(edit.Name) is { } named && !IsUnnamed(named))
                return holder == null ? [(inside, named)] : [(archive, holder), (inside, named)];
            if (inside.Entries.ElementAtOrDefault(edit.Location[^1]) is { } there && IsUnnamed(there))
                return holder == null ? [(inside, there)] : [(archive, holder), (inside, there)];
        }
        throw new FileNotFoundException($"{edit.Archive} has no {edit.Name}.");
    }

    static string HashOf(Rpf9Archive archive, Rpf9Entry entry) => Convert.ToHexString(SHA256.HashData(archive.Extract(entry)));

    /// <summary>The owners the list has edits of.</summary>
    public static IReadOnlySet<string> Owners(string modsFolder) => Load(modsFolder).Select(OwnerOf).ToHashSet();

    /// <summary>Another tool moved edits' data (old line -> new line and where the data is now in its archive file).</summary>
    public static void Moved(string modsFolder, IReadOnlyDictionary<string, (string Line, long At)> moved)
    {
        var edits = Load(modsFolder).Select(edit => moved.TryGetValue(edit.Line, out var now) ? edit with { Line = now.Line, At = now.At } : edit).ToList();
        Save(modsFolder, edits);
    }

    /// <summary>
    /// Replaces an entry of an archive in the mods folder (<see cref="Gta6ModsArchive.Ready"/>). A resource keeps its page flags
    /// unless <paramref name="flags"/> gives new ones. The edit is the user's unless <paramref name="owner"/> and
    /// <paramref name="layer"/> name another owner's; it takes the place of that owner's earlier edit of the entry only.
    /// </summary>
    public static Gta6ModsEdit Replace(string modsFolder, string archivePath, IReadOnlyList<int> location, byte[] data,
        Rpf9Keys keys, ulong? flags = null, uint? kind = null, string owner = Owner, Rpf9ManifestLayer layer = Rpf9ManifestLayer.Edits) =>
        Replace(modsFolder, archivePath, [new Gta6NewContents(location, data, flags, kind)], keys, owner, layer).Single();

    /// <summary>The same for many entries of an archive at once.</summary>
    public static IReadOnlyList<Gta6ModsEdit> Replace(string modsFolder, string archivePath, IReadOnlyList<Gta6NewContents> contents, Rpf9Keys keys,
        string owner = Owner, Rpf9ManifestLayer layer = Rpf9ManifestLayer.Edits)
    {
        string full = Path.GetFullPath(archivePath);
        if (!InFolder(modsFolder, full))
            throw new ArgumentException($"{full} is not in the mods folder.", nameof(archivePath));
        Gta6ModsLayout.Prepare(modsFolder);
        var made = new List<Gta6ModsEdit>();
        foreach (var (content, entry, start, path, original) in Encode(full, keys, contents))
        {
            var (redirect, at) = entry.AppendTo(full, start);
            string dataFile = Path.Combine(DataFolder, $"{Guid.NewGuid():N}.bin");
            WholeFile.Write(Path.Combine(modsFolder, dataFile), content.Data);
            made.Add(new Gta6ModsEdit(Path.GetRelativePath(modsFolder, full), [.. content.Location], entry.Name, dataFile, entry.Flags, at, redirect.ToLine(), content.Kind,
                owner == Owner ? null : owner, owner == Owner ? null : layer, path, original, content.Waited?.Made ?? DateTime.Now));
        }
        var waited = contents.Select(content => content.Waited?.Data).ToHashSet();
        var edits = Load(modsFolder).Where(e => !waited.Contains(e.Data) && !made.Any(edit => SameEntry(e, edit))).Concat(made).ToList();
        Save(modsFolder, edits);
        DeleteUnused(modsFolder, edits);
        WriteManifest(modsFolder, owner, layer);
        Rpf9Overlay.Collect(modsFolder);
        return made;
    }

    /// <summary>An owner's edit of an entry (the user's unless <paramref name="owner"/> says), if it has one.</summary>
    public static Gta6ModsEdit? Find(string modsFolder, string archivePath, IReadOnlyList<int> location, string owner = Owner)
    {
        string archive = Path.GetRelativePath(modsFolder, Path.GetFullPath(archivePath));
        return Load(modsFolder).FirstOrDefault(edit => OwnerOf(edit) == owner && IsOf(edit, archive, location));
    }

    /// <summary>
    /// The edits that are the user's to take back: those made by hand, not a mod package's or an imported ped's. Those wait
    /// (<see cref="Gta6ModsEdit.Waits"/>) that are out of the game.
    /// </summary>
    public static IReadOnlyList<Gta6ModsEdit> Users(string modsFolder) => [.. LoadNow(modsFolder).Where(edit => IsUsers(OwnerOf(edit)))];

    /// <summary>Whether what an owner changes (<see cref="Rpf9Entry.ChangedBy"/>) is the user's to take back.</summary>
    public static bool IsUsers(string? owner) => owner is Owner or LegacyOwner or Gta6AddonPeds.Owner;

    /// <summary>The user's edits of an entry.</summary>
    public static IReadOnlyList<Gta6ModsEdit> Users(string modsFolder, string archivePath, IReadOnlyList<int> location)
    {
        string archive = Path.GetRelativePath(modsFolder, Path.GetFullPath(archivePath));
        return [.. Users(modsFolder).Where(edit => IsOf(edit, archive, location))];
    }

    /// <summary>What was replaced in one of the game's own archives (its path in the game folder) by adding to it; null for nothing.</summary>
    internal static Rpf9Changes? InGame(string modsFolder, string archive) =>
        Load(modsFolder).Where(edit => string.Equals(edit.Archive, InGameFile + archive, StringComparison.OrdinalIgnoreCase)).Select(edit => edit.Line).ToList()
            is { Count: > 0 } lines ? Rpf9Changes.Of(lines, Owner) : null;

    /// <summary>Takes edits back: their entries read the archive's own contents again (or another owner's edit of them).</summary>
    public static void Remove(string modsFolder, params IReadOnlyCollection<Gta6ModsEdit> gone)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        // (One that waits and was made before 0.10 has nothing else that tells which it is.)
        var data = gone.Select(edit => edit.Data).ToHashSet();
        var edits = Load(modsFolder).Where(edit => !data.Contains(edit.Data) && !gone.Any(other => SameEntry(edit, other))).ToList();
        Save(modsFolder, edits);
        DeleteUnused(modsFolder, edits);
        foreach (var owner in gone.GroupBy(OwnerOf))
            WriteManifest(modsFolder, owner.Key, LayerOf(owner.First()));
        Rpf9Overlay.Collect(modsFolder);
    }

    /// <summary>
    /// Takes every edit of an owner back, and its data out of the archives in the mods folder (in Legacy copies, other
    /// owners' data after it is moved back in its place, <see cref="Gta6ModsRewind"/>).
    /// </summary>
    public static void RemoveOwner(string modsFolder, string owner, Rpf9Keys keys)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        var all = Load(modsFolder);
        foreach (string archive in all.Where(e => OwnerOf(e) == owner && !e.Waits).Select(e => Path.GetFullPath(Path.Combine(modsFolder, e.Archive)))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => Rpf9Overlay.Exists(path) && InFolder(modsFolder, path)))
        {
            using var rewind = Gta6ModsRewind.Begin(modsFolder, keys, archive, o => o == owner);
            rewind.Finish();
        }
        var edits = Load(modsFolder).Where(e => OwnerOf(e) != owner).ToList();
        Save(modsFolder, edits);
        DeleteUnused(modsFolder, edits);
        Rpf9Manifest.Remove(modsFolder, owner);
        Rpf9Overlay.Collect(modsFolder);
    }

    // Only archives of the mods folder are changed: an earlier edit of one of the game's own (..\audio.rpf) stays as it is.
    static bool InFolder(string modsFolder, string path) =>
        Path.GetRelativePath(modsFolder, path) is var relative && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);

    /// <summary>Deletes the contents of edits that are gone.</summary>
    internal static void DeleteUnused(string modsFolder, IEnumerable<Gta6ModsEdit> edits)
    {
        string folder = Path.Combine(modsFolder, DataFolder);
        if (!Directory.Exists(folder))
            return;
        var used = edits.Select(e => Path.GetFullPath(Path.Combine(modsFolder, e.Data))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(folder, "*.bin"))
            if (!used.Contains(Path.GetFullPath(file)))
                File.Delete(file);
    }

    // Everything as it goes into the archive, before any of it does: files of the archive itself, or of an archive stored in
    // it as it is (one level), with where the archive that a file is in starts.
    static (Gta6NewContents Content, Gta6StoredEntry Entry, long Start, string Path, string Original)[] Encode(string archivePath, Rpf9Keys keys, IReadOnlyList<Gta6NewContents> contents)
    {
        if (contents.Any(content => content.Location.Count is not (1 or 2)))
            throw new NotSupportedException("Only files of an archive, or of an archive stored in it, can be replaced this way.");
        var encoded = new (Gta6NewContents, Gta6StoredEntry, long, string, string)[contents.Count];
        using var top = Rpf9Archive.Open(archivePath, keys, Rpf9Names.Shared());
        using var own = Rpf9Archive.Open(File.OpenRead(Rpf9Overlay.DiskPath(archivePath)), top.Name, keys);
        foreach (var group in contents.Index().GroupBy(x => x.Item.Location.Count == 2 ? x.Item.Location[0] : -1))
        {
            var holder = group.Key < 0 ? null : top.Entries[group.Key];
            if (holder is { } and not { IsArchive: true, Compression: Rpf9Compression.None, IsEncrypted: false })
                throw new NotSupportedException($"{holder.Path} is not an archive stored as it is; its files can't be replaced this way.");
            using var nested = holder == null ? null : top.OpenNested(holder);
            using var nestedOwn = holder == null ? null : own.OpenNested(own.Entries[holder.Index]);
            var archive = nested ?? top;
            var original = nestedOwn ?? own;
            foreach (var (index, content) in group)
            {
                var entry = archive.Entries[content.Location[^1]];
                encoded[index] = (content, Gta6StoredEntry.Of(archive, entry, content.Data, content.Flags, content.Kind), holder?.Offset ?? 0,
                    WayTo(holder, entry), HashOf(original, original.Entries[entry.Index]));
            }
        }
        return encoded;
    }

    /// <summary>
    /// Page flags for a resource whose new contents are <paramref name="length"/> bytes: the system (first) section takes
    /// the change and the graphics section keeps its size, as when an edit adds structures or names. Throws when the length
    /// can't be split so.
    /// </summary>
    public static ulong GrownFlags(ulong flags, long length)
    {
        long system = (long)(flags & 0xFFFFFFF0), graphics = (long)(flags >> 32 & 0xFFFFFFF0), grown = length - graphics;
        if (length % 16 != 0 || grown <= 0 || grown > 0xFFFFFFF0)
            throw new InvalidDataException($"A resource of {length:N0} bytes can't keep its {graphics:N0}-byte graphics section (it had {system + graphics:N0} bytes).");
        return (flags & 0xFFFFFFFF0000000FUL) | (ulong)grown;
    }

    /// <summary>The way to an entry (<see cref="Gta6ModsEdit.Path"/>), through the archive that holds the one it is in, if any does.</summary>
    internal static string WayTo(Rpf9Entry? holder, Rpf9Entry entry) => holder == null ? Way(entry) : $"{Way(holder)}/{Way(entry)}";

    static string Way(Rpf9Entry entry) => entry.IsNamed ? entry.Path
        : entry.NameHash is ulong hash ? string.Create(CultureInfo.InvariantCulture, $"0x{hash:X16}") : string.Create(CultureInfo.InvariantCulture, $"#{entry.Index}");
}
