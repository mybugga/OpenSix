using System.Buffers.Binary;
using System.Globalization;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// An entry the game reads from somewhere else, of any size: GTA VI checks an archive's signed table only when it mounts
/// it, then reads each entry's record and chunk list from its decrypted copy in memory when it loads the entry (proven
/// 2026-12-10: a deer's body redirected to another's data, different page flags, offset and streams). So new data is
/// appended to the archive file (its trailer moved to the new end, which the game accepts) and OpenSix's larp plugin
/// patches the copy once the archive is mounted (plugins/larp/larp_redirects.cpp), from the lines of
/// <c>mods\opensix-redirects.txt</c> this writes.
/// </summary>
/// <param name="ArchiveId">The archive's id (header +0x10), how the plugin recognises its table in memory.</param>
/// <param name="RecordAt">The entry's record, from the table's start.</param>
/// <param name="ChunkRowAt">The entry's chunk-list row, from the table's start; -1 for a file stored as it is, which has
/// none (the record alone says where it is: <c>-</c> in the line, for the row and the items).</param>
/// <param name="Record">The record to put there (offset counted from the archive's start, in 16-byte units).</param>
/// <param name="RowKind">The row's last byte: 2 resource, 3 file.</param>
/// <param name="Items">The chunk items (see <see cref="ChunkItem"/>), 8 bytes each.</param>
public sealed record Rpf9Redirect(ulong ArchiveId, int RecordAt, int ChunkRowAt, byte[] Record, byte RowKind, byte[] Items)
{
    public const string ManifestName = "opensix-redirects.txt";

    /// <summary>
    /// A chunk item: one zlib stream of an entry as the game requests it: u32 inflated size / 16, the stored size / 16
    /// rounded up in 24 bits (u16 then a byte; the game's own multi-megabyte streams use the high byte), and 0xC0 | the
    /// bytes the rounding added &lt;&lt; 2.
    /// </summary>
    public static byte[] ChunkItem(long inflated, long stored)
    {
        long units = (stored + 15) / 16;
        if (units >= 1 << 24)
            throw new OverflowException("A stream is stored in at most 256 MB.");
        var item = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(item, checked((uint)(inflated / 16)));
        BinaryPrimitives.WriteUInt16LittleEndian(item.AsSpan(4), (ushort)units);
        item[6] = (byte)(units >> 16);
        item[7] = (byte)(0xC0 | (int)(units * 16 - stored) << 2);
        return item;
    }

    /// <summary>
    /// A file's chunk item (files are not encoded like resources): bits 60-61 the codec (3 zlib, 0 stored as it is), 32-59
    /// where the chunk starts in the entry's stored data / 16, 16-31 minus its stored size and 0-15 minus its inflated size
    /// (both mod 65536, so a full 64 KB chunk gives 0). A chunk is never stored larger than 64 KB.
    /// </summary>
    public static byte[] FileChunkItem(long start, long stored, long inflated, bool compressed)
    {
        ulong value = (compressed ? 3UL : 0UL) << 60 | (ulong)(start / 16) << 32 | (ulong)(-stored & 0xFFFF) << 16 | (ulong)(-inflated & 0xFFFF);
        return BitConverter.GetBytes(value);
    }

    public string ToLine() => string.Create(CultureInfo.InvariantCulture,
        $"redirect {ArchiveId:X16} {RecordAt:X} {(ChunkRowAt < 0 ? "-" : ChunkRowAt.ToString("X", CultureInfo.InvariantCulture))} " +
        $"{Convert.ToHexString(Record)} {RowKind:X2} {(Items.Length == 0 ? "-" : Convert.ToHexString(Items))}");

    /// <summary>A redirect from its manifest line (<see cref="ToLine"/>).</summary>
    public static Rpf9Redirect Parse(string line)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is not ["redirect", var id, var record, var row, var bytes, var kind, var items])
            throw new FormatException($"Not a redirect line: {line}");
        return new Rpf9Redirect(ulong.Parse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            int.Parse(record, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            row == "-" ? -1 : int.Parse(row, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            Convert.FromHexString(bytes), Convert.FromHexString(kind)[0], items == "-" ? [] : Convert.FromHexString(items));
    }

    /// <summary>Adds the redirects to the mods folder's manifest, replacing earlier ones for the same entries.</summary>
    public static void Save(string modsFolder, IEnumerable<Rpf9Redirect> redirects)
    {
        string path = Path.Combine(modsFolder, ManifestName);
        var added = redirects.ToList();
        var keep = File.Exists(path)
            ? File.ReadAllLines(path).Where(line => !added.Any(r => line.StartsWith(string.Create(CultureInfo.InvariantCulture,
                $"redirect {r.ArchiveId:X16} {r.RecordAt:X} "), StringComparison.Ordinal))).ToList()
            : ["# OpenSix: archive entries the larp plugin redirects at run time. One line each:",
               "# redirect <archive id> <record at> <chunk row at> <record> <row kind> <chunk items> (- = none)"];
        File.WriteAllLines(path, [.. keep, .. added.Select(r => r.ToLine())]);
    }

    /// <summary>
    /// Writes the whole manifest: the redirects and new entries of each group (an addon pack) under a <c># pack &lt;group&gt;</c>
    /// line. Lines of other tools are not kept: the addon installer owns the file.
    /// </summary>
    public static void SaveAll(string modsFolder, IEnumerable<(string Group, Rpf9Redirect Redirect)> redirects,
        IEnumerable<(string Group, Rpf9Addition Addition)>? additions = null)
    {
        var lines = new List<string>
        {
            "# OpenSix: archive entries the larp plugin redirects or adds at run time. One line each:",
            "# redirect <archive id> <record at> <chunk row at> <record> <row kind> <chunk items> (- = none)",
            "# add <archive id> <row kind> <chunk items> <column id>=<row> ...",
        };
        var all = redirects.Select(r => (r.Group, Line: r.Redirect.ToLine()))
            .Concat((additions ?? []).Select(a => (a.Group, Line: a.Addition.ToLine())));
        foreach (var group in all.GroupBy(r => r.Group))
        {
            lines.Add($"# pack {group.Key}");
            lines.AddRange(group.Select(r => r.Line));
        }
        // Vehicle groups belong to the vehicle installer (their data is in levels.rpf, which this rebuild doesn't touch).
        foreach (var (group, groupLines) in Groups(modsFolder).Where(g => g.Group.StartsWith(VehicleGroup, StringComparison.Ordinal)))
        {
            lines.Add($"# pack {group}");
            lines.AddRange(groupLines);
        }
        File.WriteAllLines(Path.Combine(modsFolder, ManifestName), lines);
    }

    /// <summary>The start of the groups the vehicle installer owns (<c># pack vehicle...</c>).</summary>
    public const string VehicleGroup = "vehicle";

    /// <summary>The manifest's groups (<c># pack &lt;group&gt;</c> sections) and their lines.</summary>
    public static IReadOnlyList<(string Group, List<string> Lines)> Groups(string modsFolder)
    {
        string path = Path.Combine(modsFolder, ManifestName);
        var groups = new List<(string, List<string>)>();
        if (!File.Exists(path))
            return groups;
        List<string>? current = null;
        foreach (string line in File.ReadAllLines(path))
            if (line.StartsWith("# pack ", StringComparison.Ordinal))
                groups.Add((line["# pack ".Length..], current = []));
            else if (current != null && line.Length > 0 && !line.StartsWith('#'))
                current.Add(line);
        return groups;
    }

    /// <summary>Replaces one group of the manifest (none when it has no lines), keeping the others.</summary>
    public static void SaveGroup(string modsFolder, string group, IEnumerable<Rpf9Redirect> redirects, IEnumerable<Rpf9Addition>? additions = null)
    {
        string path = Path.Combine(modsFolder, ManifestName);
        var lines = new List<string>();
        bool skipping = false;
        if (File.Exists(path))
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.StartsWith("# pack ", StringComparison.Ordinal))
                    skipping = line == $"# pack {group}";
                if (!skipping)
                    lines.Add(line);
            }
        else
            lines.AddRange(["# OpenSix: archive entries the larp plugin redirects or adds at run time. One line each:",
                "# redirect <archive id> <record at> <chunk row at> <record> <row kind> <chunk items>",
                "# add <archive id> <row kind> <chunk items> <column id>=<row> ..."]);
        var added = redirects.Select(r => r.ToLine()).Concat((additions ?? []).Select(a => a.ToLine())).ToList();
        if (added.Count > 0)
        {
            lines.Add($"# pack {group}");
            lines.AddRange(added);
        }
        File.WriteAllLines(path, lines);
    }

    /// <summary>Where an archive file's data ends (its trailer starts).</summary>
    public static long DataEnd(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[Rpf9Header.Size];
        file.ReadExactly(head);
        return file.Length - Rpf9Header.Parse(head).TrailerSize;
    }

    /// <summary>
    /// Cuts an archive file back to <paramref name="dataEnd"/> (what was appended after it goes), the trailer moved back to
    /// right after it: undoes <see cref="Append"/>s made from there.
    /// </summary>
    public static void Truncate(string path, long dataEnd)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var head = new byte[Rpf9Header.Size];
        file.ReadExactly(head);
        var header = Rpf9Header.Parse(head);
        long currentEnd = file.Length - header.TrailerSize;
        if (dataEnd >= currentEnd)
            return;
        if (dataEnd < header.PayloadStart)
            throw new ArgumentOutOfRangeException(nameof(dataEnd), "The cut would remove the archive's own data.");
        var trailer = new byte[header.TrailerSize];
        file.Position = currentEnd;
        file.ReadExactly(trailer);
        file.Position = dataEnd;
        file.Write(trailer);
        file.SetLength(dataEnd + trailer.Length);
    }

    /// <summary>
    /// Appends <paramref name="blob"/> to the archive file at <paramref name="path"/> (4 KB aligned, before the trailer,
    /// which moves to the new end) and gives its offset in the file.
    /// </summary>
    public static long Append(string path, ReadOnlySpan<byte> blob)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var head = new byte[Rpf9Header.Size];
        file.ReadExactly(head);
        var header = Rpf9Header.Parse(head);
        long dataEnd = file.Length - header.TrailerSize;
        var trailer = new byte[header.TrailerSize];
        file.Position = dataEnd;
        file.ReadExactly(trailer);
        long at = (dataEnd + 0xFFF) & ~0xFFFL;
        file.Position = dataEnd;
        file.Write(new byte[at - dataEnd]);
        file.Write(blob);
        long end = (file.Position + 15) & ~15L;
        file.Write(new byte[end - file.Position]);
        file.Write(trailer);
        file.SetLength(file.Position);
        return at;
    }

    /// <summary>
    /// Test: a copy of <paramref name="source"/>'s stored data appended to packs.rpf, and <paramref name="target"/> (same
    /// nested archive, <paramref name="nested"/> = its index in packs.rpf) redirected to it.
    /// </summary>
    public static Rpf9Redirect CopyTest(string packsPath, Rpf9Keys keys, int nested, string target, string source)
    {
        Rpf9Redirect redirect;
        byte[] blob;
        long nestedStart;
        using (var top = Rpf9Archive.Open(packsPath, keys))
        {
            var archiveEntry = top.Entries[nested];
            if (!archiveEntry.IsArchive || archiveEntry.Compression != Rpf9Compression.None || archiveEntry.IsEncrypted)
                throw new InvalidOperationException($"Entry {nested} of packs.rpf is not a nested archive stored as it is.");
            nestedStart = archiveEntry.Offset;
            using var archive = top.OpenNested(archiveEntry);
            Rpf9Entry Find(string name) => archive.Entries.FirstOrDefault(e => e.NameHash == Rpf9Names.Hash(name))
                ?? throw new InvalidOperationException($"{archive.Name} has no {name}.");
            var from = Find(source);
            var to = Find(target);
            if (!from.IsResource || !to.IsResource)
                throw new InvalidOperationException("Both entries must be resources.");
            var fromPlace = archive.TablePlace(from);
            var toPlace = archive.TablePlace(to);
            if (fromPlace.ChunkRowAt < 0 || toPlace.ChunkRowAt < 0)
                throw new InvalidOperationException("The entries have no chunk lists.");
            var table = archive.DecryptedTable();
            byte[] record = table.AsSpan(fromPlace.RecordAt, Rpf9Archive.ResourceRecordSize).ToArray();
            long storedUnits = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
            long offsetUnits = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(12));
            blob = top.ReadStored(nestedStart + offsetUnits * 16, checked((int)(storedUnits * 16)));
            redirect = new Rpf9Redirect(archive.Header.ArchiveId, toPlace.RecordAt, toPlace.ChunkRowAt, record, fromPlace.Row[7], fromPlace.Items);
        }
        long at = Append(packsPath, blob);
        BinaryPrimitives.WriteUInt32LittleEndian(redirect.Record.AsSpan(12), checked((uint)((at - nestedStart) / 16)));
        return redirect;
    }
}

/// <summary>
/// A new entry of an archive, added at run time: the larp plugin gives the mounted archive's table one more entry with
/// these rows and has the game register it as it registers the archive's own (plugins/larp/larp_addons.cpp). Addon
/// models get their own kit and parts this way instead of taking over another ped's. The data is appended to the archive
/// file as for a redirect.
/// </summary>
/// <param name="ArchiveId">The archive's id (header +0x10).</param>
/// <param name="RowKind">The chunk row's last byte: 2 resource, 3 file.</param>
/// <param name="Items">The chunk items, 8 bytes each.</param>
/// <param name="Rows">The entry's row in each column but the chunk list (name, joaat, resource record...); a column not
/// listed has no row for it.</param>
public sealed record Rpf9Addition(ulong ArchiveId, byte RowKind, byte[] Items, IReadOnlyList<(ulong Column, byte[] Row)> Rows)
{
    /// <summary>The entry's path hash (<see cref="Rpf9Names.Hash"/>), 8 bytes.</summary>
    public const ulong NameColumn = 0x73BCB72DCE74F11F;
    /// <summary>The joaat of the entry's name (some archives, e.g. the kits'), 4 bytes: what the game registers it under.</summary>
    public const ulong JoaatColumn = 0xB7076B6245D35FB5;
    /// <summary>The resource record, 20 bytes.</summary>
    public const ulong ResourceColumn = 0xBA180AFB232D1B4B;
    /// <summary>The chunk list (set by the plugin from <see cref="Items"/>).</summary>
    public const ulong ChunkColumn = 0xE0C12D7A5D4884C5;

    public string ToLine() => string.Create(CultureInfo.InvariantCulture,
        $"add {ArchiveId:X16} {RowKind:X2} {Convert.ToHexString(Items)} {string.Join(" ", Rows.Select(r => $"{r.Column:X16}={Convert.ToHexString(r.Row)}"))}");
}
