using System.Buffers.Binary;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A file of a GTA VI archive copy in the "mods" folder replaced by the user (see <see cref="Gta6ModsEdits"/>).</summary>
/// <param name="Archive">The archive file, relative to the mods folder (<c>packs.rpf</c>, or <c>..\audio.rpf</c> for one of the
/// game's own archives).</param>
/// <param name="Location">The entry: its index in <see cref="Archive"/>, or the nested archive's index there and the entry's in it.</param>
/// <param name="Name">The entry's name, for people.</param>
/// <param name="Data">The new contents, relative to the mods folder (kept so the edit can be written again).</param>
/// <param name="Flags">A resource's page flags (its section sizes); null for a file.</param>
/// <param name="At">Where the contents were appended to the archive file (an offset in it).</param>
/// <param name="Line">The redirect line the larp plugin applies (<see cref="Rpf9Redirect.ToLine"/>).</param>
/// <param name="Kind">A resource's type, when the new one differs from the entry's.</param>
public sealed record Gta6ModsEdit(string Archive, int[] Location, string Name, string Data, ulong? Flags, long At, string Line, uint? Kind = null);

/// <summary>
/// The user's replacements of files in GTA VI archive copies in the "mods" folder, made with no size limit and without
/// rewriting the archive's table: the new contents are appended to the copy and the larp plugin points the entry at them
/// once the game mounts the archive (<see cref="Rpf9Redirect"/>). Listed in <c>mods\opensix-edits.json</c>, with each
/// edit's contents in <c>mods\opensix-edits\</c>, so they outlive the addon installer, which cuts packs.rpf back and
/// rewrites the redirect manifest each time (<see cref="Reapply"/> puts them back).
/// </summary>
public static class Gta6ModsEdits
{
    public const string ListName = "opensix-edits.json";
    public const string DataFolder = "opensix-edits";
    public const string Group = "edits";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IReadOnlyList<Gta6ModsEdit> Load(string modsFolder)
    {
        string path = Path.Combine(modsFolder, ListName);
        return File.Exists(path) ? JsonSerializer.Deserialize<List<Gta6ModsEdit>>(File.ReadAllText(path), Json) ?? [] : [];
    }

    static void Save(string modsFolder, IEnumerable<Gta6ModsEdit> edits) =>
        File.WriteAllText(Path.Combine(modsFolder, ListName), JsonSerializer.Serialize(edits.ToList(), Json));

    /// <summary>
    /// Replaces an entry of an archive copy in the mods folder: <paramref name="data"/> is appended to the copy and the
    /// entry redirected to it (a resource keeps its page flags unless <paramref name="flags"/> gives new ones). Gives the
    /// edit and, when the entry's chunk list is too short for the new data, a note: the plugin then puts the chunk list in
    /// memory of its own, which can fail on some machines (the entry keeps its old contents there).
    /// </summary>
    public static (Gta6ModsEdit Edit, string? Note) Replace(string modsFolder, string archivePath, IReadOnlyList<int> location, byte[] data,
        Rpf9Keys keys, ulong? flags = null, uint? kind = null)
    {
        string full = Path.GetFullPath(archivePath), archive = Path.GetRelativePath(modsFolder, full);
        var (redirect, at, name, usedFlags, note) = Build(full, keys, location, data, flags, kind);
        var edits = Load(modsFolder).Where(e => !(string.Equals(e.Archive, archive, StringComparison.OrdinalIgnoreCase) && e.Location.SequenceEqual(location))).ToList();
        Directory.CreateDirectory(Path.Combine(modsFolder, DataFolder));
        string dataFile = Path.Combine(DataFolder, $"{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(Path.Combine(modsFolder, dataFile), data);
        var edit = new Gta6ModsEdit(archive, [.. location], name, dataFile, usedFlags, at, redirect.ToLine(), kind);
        edits.Add(edit);
        Save(modsFolder, edits);
        DeleteUnused(modsFolder, edits);
        Rpf9Redirect.Save(modsFolder, [redirect]);
        return (edit, note);
    }

    /// <summary>
    /// The redirects of every edit, for the addon installer's manifest: an edit whose appended contents are gone (its
    /// archive was cut back or restored below <see cref="Gta6ModsEdit.At"/>) is written again.
    /// </summary>
    public static IReadOnlyList<Rpf9Redirect> Reapply(string modsFolder, Rpf9Keys keys, List<string>? log = null)
    {
        var edits = Load(modsFolder).ToList();
        var redirects = new List<Rpf9Redirect>();
        for (int i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];
            string archive = Path.Combine(modsFolder, edit.Archive), dataFile = Path.Combine(modsFolder, edit.Data);
            if (!File.Exists(archive) || !File.Exists(dataFile))
            {
                log?.Add($"{edit.Name}: its archive or contents are missing; the edit is dropped.");
                edits.RemoveAt(i--);
                continue;
            }
            if (Rpf9Redirect.DataEnd(archive) > edit.At)
            {
                redirects.Add(Rpf9Redirect.Parse(edit.Line));
                continue;
            }
            var (redirect, at, _, _, _) = Build(archive, keys, edit.Location, File.ReadAllBytes(dataFile), edit.Flags, edit.Kind);
            edits[i] = edit with { At = at, Line = redirect.ToLine() };
            redirects.Add(redirect);
            log?.Add($"{edit.Name}: written again in {edit.Archive}.");
        }
        Save(modsFolder, edits);
        return redirects;
    }

    /// <summary>The edit of an entry, if it has one.</summary>
    public static Gta6ModsEdit? Find(string modsFolder, string archivePath, IReadOnlyList<int> location)
    {
        string archive = Path.GetRelativePath(modsFolder, Path.GetFullPath(archivePath));
        return Load(modsFolder).FirstOrDefault(e => string.Equals(e.Archive, archive, StringComparison.OrdinalIgnoreCase) && e.Location.SequenceEqual(location));
    }

    /// <summary>Takes an edit back: the entry reads the archive's own contents again.</summary>
    public static void Remove(string modsFolder, Gta6ModsEdit edit)
    {
        var edits = Load(modsFolder).Where(e => e != edit && !(e.Archive == edit.Archive && e.Location.SequenceEqual(edit.Location))).ToList();
        Save(modsFolder, edits);
        DeleteUnused(modsFolder, edits);
        string manifest = Path.Combine(modsFolder, Rpf9Redirect.ManifestName);
        if (File.Exists(manifest))
            File.WriteAllLines(manifest, File.ReadAllLines(manifest).Where(line => line != edit.Line));
    }

    static void DeleteUnused(string modsFolder, List<Gta6ModsEdit> edits)
    {
        string folder = Path.Combine(modsFolder, DataFolder);
        if (!Directory.Exists(folder))
            return;
        var used = edits.Select(e => Path.GetFullPath(Path.Combine(modsFolder, e.Data))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(folder, "*.bin"))
            if (!used.Contains(Path.GetFullPath(file)))
                File.Delete(file);
    }

    // The new contents appended to the archive file and the redirect to them, for an entry of the archive itself or of an
    // archive stored in it as it is (one level).
    static (Rpf9Redirect Redirect, long At, string Name, ulong? Flags, string? Note) Build(string archivePath, Rpf9Keys keys,
        IReadOnlyList<int> location, byte[] data, ulong? flags, uint? kind)
    {
        if (location.Count is not (1 or 2))
            throw new NotSupportedException("Only files of an archive, or of an archive stored in it, can be replaced this way.");
        byte[] blob, items, record;
        long baseOffset = 0;
        Rpf9TablePlace place;
        ulong archiveId;
        string name;
        ulong? usedFlags = null;
        bool resource;
        using (var top = Rpf9Archive.Open(archivePath, keys, Rpf9Names.TryLoad(Rpf9Names.DefaultFile)))
        {
            Rpf9Archive? nested = null;
            var archive = top;
            if (location.Count == 2)
            {
                var holder = top.Entries[location[0]];
                if (!holder.IsArchive || holder.Compression != Rpf9Compression.None || holder.IsEncrypted)
                    throw new NotSupportedException($"{holder.Path ?? "The archive"} is not an archive stored as it is; its files can't be replaced this way.");
                baseOffset = holder.Offset;
                archive = nested = top.OpenNested(holder);
            }
            try
            {
                var entry = archive.Entries[location[^1]];
                name = entry.Path ?? $"0x{entry.NameHash:X16}";
                place = archive.TablePlace(entry);
                // A file stored as it is (sound banks) has no chunk list: its record alone is redirected.
                if (place.ChunkRowAt < 0 && (entry.IsResource || entry.Compression != Rpf9Compression.None))
                    throw new NotSupportedException($"{name} has no chunk list.");
                archiveId = archive.Header.ArchiveId;
                resource = entry.IsResource;
                var table = archive.DecryptedTable();
                if (resource)
                {
                    if (entry.Encryption != null)
                        throw new NotSupportedException($"{name} is an encrypted resource; it can't be replaced this way yet.");
                    ulong pages = flags ?? entry.ResourceFlags ?? throw new InvalidDataException($"{name} has no page flags.");
                    long size = (long)(pages & 0xFFFFFFF0) + (long)((pages >> 32) & 0xFFFFFFF0);
                    if (size != data.LongLength)
                        throw new InvalidDataException($"The new contents are {data.LongLength:N0} bytes; {name}'s sections are {size:N0}. " +
                            "A resource is replaced by one with the same section sizes, such as a copy exported from OpenSix and edited.");
                    var (chain, streams) = Gta6AddonParts.Chain(data, pages);
                    blob = [.. archive.ReadStored(entry.Offset - 16, 16), .. chain];
                    items = [.. streams.SelectMany(s => Rpf9Redirect.ChunkItem(s.Inflated, s.Stored))];
                    record = table.AsSpan(place.RecordAt, Rpf9Archive.ResourceRecordSize).ToArray();
                    BinaryPrimitives.WriteUInt64LittleEndian(record, pages);
                    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), checked((uint)(blob.Length / 16)));
                    if (kind is uint type)
                        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), type);
                    usedFlags = pages;
                }
                else
                {
                    if (entry.Compression == Rpf9Compression.Zlib)
                        (blob, items) = Gta6AddonParts.FileChain(data);
                    else if (entry.Compression == Rpf9Compression.None && place.ChunkRowAt < 0)
                        (blob, items) = ([.. data, .. new byte[(16 - data.Length % 16) % 16]], []);
                    else
                        throw new NotSupportedException($"{name} is stored as {entry.Compression}; it can't be replaced this way.");
                    // An encrypted file keeps its crypt row: the ranges it gives are laid over the stored bytes by their size,
                    // so the new stored bytes are encrypted the same way, with the entry's key and IV.
                    if (entry.Encryption is { } encryption)
                    {
                        var cipher = keys.PayloadCipher(encryption.KeyId)
                            ?? throw new NotSupportedException($"{name} is encrypted with a key OpenSix doesn't have.");
                        foreach (var (start, end) in encryption.Ranges(blob.LongLength, 0, blob.LongLength))
                            cipher.Apply(encryption.Iv, start, blob.AsSpan((int)start, (int)(end - start)));
                    }
                    record = table.AsSpan(place.RecordAt, Rpf9Archive.RecordSize).ToArray();
                    BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), (ulong)(blob.Length / 16));
                    BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16), (ulong)data.Length);
                }
            }
            finally
            {
                nested?.Dispose();
            }
        }
        long at = Rpf9Redirect.Append(archivePath, blob);
        if (resource)
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), checked((uint)((at - baseOffset) / 16)));
        else
        {
            ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(record);
            BinaryPrimitives.WriteUInt64LittleEndian(record, (offset & ~0xFF_FFFF_FFFFUL) | (ulong)((at - baseOffset) / 16));
        }
        string? note = items.Length / 8 > place.Items.Length / 8
            ? $"{name}: the new contents take {items.Length / 8} chunks where the entry lists {place.Items.Length / 8}; the plugin puts the list " +
              "in memory of its own, which may fail on some machines (the file then keeps its old contents in the game)."
            : null;
        return (new Rpf9Redirect(archiveId, place.RecordAt, place.ChunkRowAt, record, place.Row.Length > 7 ? place.Row[7] : (byte)0, items),
            at, name, usedFlags, note);
    }
}
