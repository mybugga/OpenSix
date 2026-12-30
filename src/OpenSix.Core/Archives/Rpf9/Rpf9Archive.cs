using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSix.Core.Archives.Rpf9;

public enum Rpf9Compression
{
    None,
    Zlib,
    /// <summary>
    /// One raw DEFLATE stream with no zlib header, as older tables (version 4) store files whose record flags have bit
    /// 0x100 set (0x10B where the others have 0x0B).
    /// </summary>
    Deflate,
    /// <summary>
    /// The table gives a larger size than is stored, but the data is not (or not only) zlib: the game also uses a
    /// compression OpenSix does not identify yet. Such entries are read as they are stored.
    /// </summary>
    Unknown,
}

public sealed class Rpf9Entry
{
    /// <summary>The record's position in the archive's table.</summary>
    public int Index { get; }
    /// <summary>
    /// The entry's path in the archive. The table keeps paths only as hashes: an entry whose hash a
    /// <see cref="Rpf9Names"/> list knows gets its real path, and the others are named as forge9 extracts them, by the
    /// payload offset in hex and an extension recognized from the content.
    /// </summary>
    public string Path { get; internal set; } = "";
    /// <summary>The extension recognized from the content, such as <c>rpf</c>, <c>psin</c> or <c>bin</c>.</summary>
    public string DetectedExtension { get; internal set; } = "bin";
    public long Offset { get; internal set; }
    /// <summary>The offset the archive's own table gives, which an entry without a known name is called by.</summary>
    internal long NameOffset { get; init; }
    public long StoredSize { get; }
    /// <summary>The size the table gives, which for compressed entries is the inflated size.</summary>
    public long DeclaredSize { get; }
    /// <summary>
    /// The bits above the offset in a file record (0xFF or 0x0B in most archives, 0 for nested archives), or a resource
    /// record's kind: RAGE's resource type ID (see <see cref="Rpf9Archive.ResourceExtension"/>).
    /// </summary>
    public uint Flags { get; }
    /// <summary>
    /// For an entry from a resource record, the resource's two page-flag words (low word first), from which its inflated
    /// size is computed. Null for file records.
    /// </summary>
    public ulong? ResourceFlags { get; internal init; }
    public bool IsResource => ResourceFlags != null;
    /// <summary>Where what is stored of it starts, which is <see cref="Offset"/> but for a resource.</summary>
    internal long StoredAt => Offset - (IsResource ? Rpf9Archive.ResourcePrefixSize : 0);
    /// <summary>
    /// How parts of the payload are encrypted (compiled scripts, settings, many meta files), from the entry's row in the
    /// table's crypt column; null for a plain payload. Reading decrypts them when the keys hold the payload cipher.
    /// </summary>
    public Rpf9PayloadEncryption? Encryption { get; internal set; }
    public bool IsEncrypted => Encryption != null;
    public Rpf9Compression Compression { get; internal set; }
    public bool IsArchive { get; internal set; }
    /// <summary>
    /// The table's hash of the entry's path: MurmurHash3 (x64, 128-bit, first half) of the lower-case path from the
    /// mount root, such as <c>data/version.txt</c>. Null when the table has no name column.
    /// </summary>
    public ulong? NameHash { get; internal set; }
    /// <summary>True when <see cref="Path"/> is the entry's real path, found from its hash.</summary>
    public bool IsNamed { get; internal set; }
    /// <summary>Where the entry's record is in the decrypted table; -1 for an entry found by scanning.</summary>
    internal int RecordAt { get; set; } = -1;
    /// <summary>
    /// Whose change the entry shows, in an archive opened with the changes of a mods folder: the owner of the list
    /// (<see cref="Rpf9ManifestFile.Owner"/>) that the game takes it from. Null for the archive's own contents.
    /// </summary>
    public string? ChangedBy { get; internal init; }
    /// <summary>For a changed file, the entry as the archive itself has it: the game's own contents.</summary>
    public Rpf9Entry? Original { get; internal init; }
    /// <summary>For a changed file, the chunks its data is stored in (<see cref="Rpf9Redirect.FileChunkItem"/>).</summary>
    internal byte[]? Chunks { get; init; }

    /// <summary>The number of bytes reading the entry gives.</summary>
    public long Size => Compression is Rpf9Compression.Zlib or Rpf9Compression.Deflate ? DeclaredSize : Math.Min(DeclaredSize, StoredSize);

    internal Rpf9Entry(int index, long offset, long storedSize, long declaredSize, uint flags)
    {
        Index = index;
        Offset = NameOffset = offset;
        StoredSize = storedSize;
        DeclaredSize = declaredSize;
        Flags = flags;
    }
}

/// <summary>
/// A read-only GTA VI (Xbox Series) RPF9 archive. The table region after the header is encrypted with one of nine key
/// schedules, chosen by which one decrypts to a valid table; the payloads are plain or zlib. Nested archives share the
/// parent's file stream, so archives of any size are read in place. Based on forge9 by nineforge0 (MIT, see
/// THIRD-PARTY-NOTICES.md).
/// </summary>
public sealed partial class Rpf9Archive : IDisposable
{
    public const uint Magic = Rpf9Header.Magic;
    internal const int RecordSize = 24;
    internal const int MemoryDecodeLimit = 64 * 1024 * 1024;
    const int MaxTableLength = 64 * 1024 * 1024;
    const int SalvageEntryLimit = 200_000;

    readonly Stream stream;
    readonly object streamLock;
    // The file an archive read from disk is in (with the archives stored in it as they are): opening reads the first
    // bytes of every entry, which for long tables go through a second handle that reads in parallel.
    readonly string? diskPath;
    readonly long start;
    // Where reads end: with the archive, or with the file it is in, where the data of changed entries lies.
    readonly long end;
    readonly bool ownsStream;
    readonly Rpf9Keys keys;
    readonly Rpf9Names? names;
    readonly Rpf9Changes? changes;

    public string Name { get; }
    public long Length { get; }
    public Rpf9Header Header { get; }
    /// <summary>The key schedule (0..8) that decrypted the table, or -1 when the table could not be decrypted.</summary>
    public int KeySchedule { get; }
    /// <summary>
    /// True when no key schedule decrypted the table and the entries were instead recovered by scanning the plaintext
    /// data region. Such a listing is partial: only zlib-compressed files are found, by their position, and named by it.
    /// </summary>
    public bool IsSalvaged { get; }
    public IReadOnlyList<Rpf9Entry> Entries { get; }

    public static bool IsArchiveName(string name) => name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase);

    public static bool HasMagic(string path)
    {
        using var input = Rpf9Overlay.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return input.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) == magic.Length && Rpf9Header.HasMagic(magic);
    }

    internal Rpf9Keys Keys => keys;

    /// <summary>
    /// Opens an archive file; entries whose path hash <paramref name="names"/> knows get their real paths. With the
    /// <paramref name="changes"/> of a mods folder, the entries it changes (also in the archives stored in this one) are as
    /// the game then loads them (<see cref="Rpf9Entry.ChangedBy"/>); without, they are the archive's own, which in a mods
    /// folder include those of <see cref="Rpf9ManifestLayer.Base"/>.
    /// </summary>
    /// <param name="salvage">Whether one whose table can't be read is opened with what is found in its data (<see cref="IsSalvaged"/>),
    /// which is all searched for it: minutes for the largest. Otherwise it isn't opened.</param>
    public static Rpf9Archive Open(string path, Rpf9Keys keys, Rpf9Names? names = null, Rpf9Changes? changes = null, bool salvage = true)
    {
        var own = Rpf9Manifest.OwnChanges(path);
        var input = Rpf9Overlay.OpenRead(path);
        // (The plugin leaves out what was made for another version of the game's archive.)
        return OpenOwned(input, System.IO.Path.GetFileName(path), keys, names, Rpf9Overlay.DiskPath(path),
            input is Rpf9OverlayStream { IsOutdated: true } ? null : changes?.Over(own) ?? own, salvage);
    }

    /// <summary>Opens an archive held in a stream, which the archive then owns.</summary>
    public static Rpf9Archive Open(Stream input, string name, Rpf9Keys keys, Rpf9Names? names = null) => OpenOwned(input, name, keys, names);

    static Rpf9Archive OpenOwned(Stream input, string name, Rpf9Keys keys, Rpf9Names? names, string? diskPath = null, Rpf9Changes? changes = null, bool salvage = true)
    {
        try
        {
            return new Rpf9Archive(input, 0, input.Length, name, true, new object(), diskPath, keys, names, changes, salvage);
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    Rpf9Archive(Stream stream, long start, long length, string name, bool ownsStream, object streamLock, string? diskPath,
        Rpf9Keys keys, Rpf9Names? names, Rpf9Changes? changes, bool salvage = true)
    {
        ArgumentNullException.ThrowIfNull(keys);
        this.keys = keys;
        this.stream = stream;
        this.diskPath = diskPath;
        this.start = start;
        this.changes = changes;
        end = changes == null ? length : stream.Length - start;
        this.ownsStream = ownsStream;
        this.streamLock = streamLock;
        this.names = names;
        Name = name;
        Length = length;

        if (length < Rpf9Header.Size || !Rpf9Header.HasMagic(Read(0, sizeof(uint))))
            throw new InvalidDataException($"{name} is not an RPF9 archive.");
        Header = Rpf9Header.Parse(Read(0, Rpf9Header.Size));
        long tableEnd = Header.PayloadStart;
        if (tableEnd <= Rpf9Header.Size || tableEnd > length || tableEnd - Rpf9Header.Size > MaxTableLength)
            throw new InvalidDataException($"{name} has an invalid RPF9 header.");
        long dataEnd = Header.TrailerSize < length - tableEnd ? length - Header.TrailerSize : length;

        var records = new List<Rpf9Entry>();
        KeySchedule = -1;
        if (Header.EntryCount > 0)
        {
            byte[] encrypted = Read(Rpf9Header.Size, (int)(tableEnd - Rpf9Header.Size));
            var table = new byte[encrypted.Length];
            int first = keys.PreferredSchedule;
            int schedule = -1;
            for (int attempt = 0; attempt < Rpf9Keys.ScheduleCount && schedule < 0; attempt++)
            {
                int candidate = (first + attempt) % Rpf9Keys.ScheduleCount;
                encrypted.CopyTo(table, 0);
                keys.Cipher(candidate).DecryptCbc(table);
                if (FindRecords(table, Header.EntryCount, tableEnd, dataEnd, Header.ColumnCount) is { } found)
                {
                    schedule = candidate;
                    records = found;
                }
            }
            if (schedule < 0 && !salvage)
                throw new InvalidDataException($"The list of files of {name} can't be read: it is damaged, or from a version of the game that OpenSix doesn't know.");
            if (schedule < 0)
            {
                // The table of many nested archives is keyed by a schedule not shipped in the executable (the key is
                // derived per archive). The data region is still plain, so the compressed files in it are recovered by
                // scanning. See docs/FEATURES.md.
                IsSalvaged = true;
                records = Salvage(tableEnd, dataEnd);
            }
            else
            {
                keys.PreferredSchedule = schedule;
                KeySchedule = schedule;
            }
        }
        Entries = records;
        NameEntries(records);
        if (ownsStream && stream is Rpf9OverlayStream shown)
            foreach (var entry in records.Where(entry => entry.IsArchive))
                entry.Offset = shown.PlaceOf(entry.Offset);
    }

    /// <summary>
    /// Finds the records in a decrypted table: consecutive 24-byte file records of three 64-bit values, the offset / 16
    /// (40 bits, with flags above), the stored size / 16 and the size, and 20-byte resource records (see
    /// <see cref="ReadResourceRecord"/>), every one inside the payload. A wrong key yields random bytes, which never pass,
    /// so finding them also confirms the key schedule.
    /// </summary>
    /// <remarks>
    /// The table is a set of columns, each described by a name hash, a count, an offset and a record size. The header's
    /// entry count includes folders; the columns' own counts are used when their descriptions are found. Many nested
    /// archives have only a resource column, and some both; earlier versions of OpenSix looked only for file records and
    /// took those tables for ones no key decrypts. forge9 matches the file records 8 bytes earlier, reading the end of
    /// the previous record as a size hint; this alignment gives each entry's stored and inflated sizes directly.
    /// </remarks>
    internal static List<Rpf9Entry>? FindRecords(ReadOnlySpan<byte> table, uint declaredCount, long payloadStart, long dataEnd, int columnCount = int.MaxValue)
    {
        var fileColumn = FindColumn(table, FileColumnHash, RecordSize);
        var resourceColumn = FindColumn(table, ResourceColumnHash, ResourceRecordSize);
        uint resourceCount = resourceColumn?.Count ?? 0;
        // A table with only resource records has no file column; without either description the header's count is used.
        uint fileCount = fileColumn is { } described && described.Count <= declaredCount ? described.Count
            : resourceColumn != null ? 0 : declaredCount;
        if (fileCount + (long)resourceCount > declaredCount)
            return null;
        // Resource records are numbered after the file records, in the order of the name column.
        ReadRecordAt readResource = (record, index, start, end) => ReadResourceRecord(record, (int)fileCount + index, start, end);

        int fileAt = -1;
        long resourceAt = -1;
        // The column data begins after the column descriptions and an index list whose size they give. Small tables of
        // few records would also match records found by scanning by chance, so the described place is tried first.
        if (DescribedColumnData(table, (fileColumn ?? resourceColumn)?.At, declaredCount, columnCount) is { } columnStart
            && (fileCount == 0 || (fileColumn is { } describedFiles
                && IsRun(table, columnStart + describedFiles.Offset, fileCount, RecordSize, payloadStart, dataEnd, ReadRecord)))
            && (resourceCount == 0 || IsRun(table, columnStart + resourceColumn!.Value.Offset, resourceCount, ResourceRecordSize, payloadStart, dataEnd, readResource)))
        {
            if (fileCount > 0)
                fileAt = (int)(columnStart + fileColumn!.Value.Offset);
            if (resourceCount > 0)
                resourceAt = columnStart + resourceColumn!.Value.Offset;
        }
        else if (fileCount > 0)
        {
            if (FindRun(table, fileCount, RecordSize, payloadStart, dataEnd, ReadRecord, 0) is not { } first)
                return null;
            fileAt = first;
            // The resource records share the column data with the file records. With both columns described, the run of
            // file records that puts valid resource records where their column says is taken: a lone file record is a
            // weak match on its own.
            if (fileColumn is { } files && resourceColumn is { } resources && resourceCount > 0)
                for (int? at = first; at is { } candidate; at = FindRun(table, fileCount, RecordSize, payloadStart, dataEnd, ReadRecord, candidate + 4))
                    if (IsRun(table, candidate - files.Offset + resources.Offset, resourceCount, ResourceRecordSize, payloadStart, dataEnd, readResource))
                    {
                        fileAt = candidate;
                        resourceAt = candidate - files.Offset + resources.Offset;
                        break;
                    }
        }
        if (resourceCount > 0 && resourceAt < 0)
        {
            if (FindRun(table, resourceCount, ResourceRecordSize, payloadStart, dataEnd, readResource, 0) is not { } found)
                return null;
            resourceAt = found;
        }

        var entries = new List<Rpf9Entry>((int)(fileCount + resourceCount));
        for (int index = 0; index < fileCount; index++)
        {
            var entry = ReadRecord(table.Slice(fileAt + index * RecordSize, RecordSize), index, payloadStart, dataEnd)!;
            entry.RecordAt = fileAt + index * RecordSize;
            entries.Add(entry);
        }
        for (int index = 0; index < resourceCount; index++)
        {
            int at = (int)resourceAt + index * ResourceRecordSize;
            var entry = readResource(table.Slice(at, ResourceRecordSize), index, payloadStart, dataEnd)!;
            entry.RecordAt = at;
            entries.Add(entry);
        }
        long columnData = resourceAt >= 0 ? resourceAt - resourceColumn!.Value.Offset
            : fileAt >= 0 && fileColumn is { } fileDescription ? fileAt - fileDescription.Offset : -1;
        if (columnData >= 0)
        {
            ReadNameHashes(table, declaredCount, columnCount, columnData, entries, (int)fileCount);
            ReadEncryption(table, declaredCount, columnCount, columnData, entries, (int)fileCount);
        }
        return entries;
    }

    // The crypt column: a 64-byte row for each entry whose payload is partly encrypted (see Rpf9PayloadEncryption).
    static ReadOnlySpan<byte> CryptColumnHash => [0xFB, 0x89, 0xA7, 0x58, 0xA3, 0x30, 0x60, 0x28];

    /// <summary>
    /// Gives each entry with a row in the crypt column its encryption. Unlike the name column, the crypt column has rows
    /// only for some entries: the index list after the column descriptions gives each table entry its row in every
    /// column kept in the table (all ones for none), which also says which file or resource record the entry is.
    /// </summary>
    static void ReadEncryption(ReadOnlySpan<byte> table, uint declaredCount, int columnCount, long columnData, List<Rpf9Entry> entries, int fileCount)
    {
        if (FindColumn(table, CryptColumnHash, Rpf9PayloadEncryption.RowSize) is not { } crypt)
            return;
        foreach (var (index, rowAt) in EntryRows(table, declaredCount, columnCount, columnData, crypt, Rpf9PayloadEncryption.RowSize, entries.Count, fileCount) ?? [])
            entries[index].Encryption = Rpf9PayloadEncryption.Parse(table.Slice((int)rowAt, Rpf9PayloadEncryption.RowSize));
    }

    /// <summary>
    /// For each entry with a row in <paramref name="column"/>, the entry (files first, then resources, as read) and where
    /// its row is, from the index list after the column descriptions: for every entry of the header, its row in each
    /// column kept in the table. Null when the table has no index list to read.
    /// </summary>
    static List<(int Index, long RowAt)>? EntryRows(ReadOnlySpan<byte> table, uint declaredCount, int columnCount, long columnData, Column column,
        int rowSize, int entryCount, int fileCount)
    {
        var (first, end) = Descriptions(table, column.At, declaredCount, columnCount);
        var columns = new List<int>();
        for (int at = first; at < end; at += 24)
            if (IsKeptInTable(table, at))
                columns.Add(at);
        int width = declaredCount < 0xFF ? 1 : declaredCount < 0xFFFF ? 2 : 4;
        int target = columns.IndexOf(column.At);
        if (target < 0 || end + (long)declaredCount * columns.Count * width > table.Length)
            return null;
        int fileColumn = -1, resourceColumn = -1;
        for (int i = 0; i < columns.Count; i++)
        {
            var hash = table.Slice(columns[i], 8);
            if (hash.SequenceEqual(FileColumnHash))
                fileColumn = i;
            else if (hash.SequenceEqual(ResourceColumnHash))
                resourceColumn = i;
        }
        var rows = new List<(int, long)>();
        for (long entry = 0; entry < declaredCount; entry++)
        {
            long row = IndexRow(table, end, columns.Count, width, entry, target);
            if (row < 0)
                continue;
            long file = IndexRow(table, end, columns.Count, width, entry, fileColumn);
            long resource = IndexRow(table, end, columns.Count, width, entry, resourceColumn);
            int index = file >= 0 && file < fileCount ? (int)file : resource >= 0 ? fileCount + (int)resource : -1;
            long rowAt = columnData + column.Offset + row * rowSize;
            if (index >= 0 && index < entryCount && rowAt >= 0 && rowAt + rowSize <= table.Length)
                rows.Add((index, rowAt));
        }
        return rows;
    }

    /// <summary>An entry's row in one column, from the index list at <paramref name="list"/>; -1 for none.</summary>
    static long IndexRow(ReadOnlySpan<byte> table, int list, int columns, int width, long entry, int column)
    {
        if (column < 0)
            return -1;
        int at = list + (int)((entry * columns + column) * width);
        long row = width switch
        {
            1 => table[at],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(table[at..]),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(table[at..]),
        };
        long none = width == 1 ? 0xFF : width == 2 ? 0xFFFF : 0xFFFFFFFF;
        return row == none ? -1 : row;
    }

    delegate Rpf9Entry? ReadRecordAt(ReadOnlySpan<byte> record, int index, long payloadStart, long dataEnd);

    /// <summary>The position of the first run of <paramref name="count"/> valid records from <paramref name="from"/>, on 4-byte steps.</summary>
    static int? FindRun(ReadOnlySpan<byte> table, uint count, int recordSize, long payloadStart, long dataEnd, ReadRecordAt read, int from)
    {
        if ((long)count * recordSize > table.Length)
            return null;
        for (int at = from; at + (long)count * recordSize <= table.Length; at += 4)
            if (IsRun(table, at, count, recordSize, payloadStart, dataEnd, read))
                return at;
        return null;
    }

    static bool IsRun(ReadOnlySpan<byte> table, long at, uint count, int recordSize, long payloadStart, long dataEnd, ReadRecordAt read)
    {
        if (at < 0 || at + (long)count * recordSize > table.Length)
            return false;
        for (int index = 0; index < count; index++)
            if (read(table.Slice((int)at + index * recordSize, recordSize), index, payloadStart, dataEnd) == null)
                return false;
        return true;
    }

    // Column descriptions: a 64-bit name hash, then the record count, the offset from the start of the column data, the
    // record size and flags (bit 0 set for columns kept elsewhere), each 24 bytes.
    static ReadOnlySpan<byte> FileColumnHash => [0x89, 0x09, 0xC5, 0xF2, 0xFA, 0x0D, 0xF7, 0x33];
    // The path hashes, one 64-bit value per file record in the same order.
    static ReadOnlySpan<byte> NameColumnHash => [0x1F, 0xF1, 0x74, 0xCE, 0x2D, 0xB7, 0xBC, 0x73];
    const int NameHashSize = 8;
    // Resource records, which many nested archives hold instead of (or besides) file records: 20 bytes each.
    static ReadOnlySpan<byte> ResourceColumnHash => [0x4B, 0x1B, 0x2D, 0x23, 0xFB, 0x0A, 0x18, 0xBA];
    internal const int ResourceRecordSize = 20;
    // A resource's stored data begins with 16 zero bytes before its zlib chain.
    internal const int ResourcePrefixSize = 16;

    readonly record struct Column(uint Count, long Offset, int At);

    /// <summary>
    /// Where the column data begins, from the run of column descriptions around <paramref name="described"/>: after the
    /// descriptions comes an index list holding, for each of the header's entries, its row in every column kept in the
    /// table (flag bit 0 clear), as bytes when the entries number fewer than 255 and 16-bit values otherwise (all ones
    /// marking a column the entry has no row in); the column data follows at the next 8-byte boundary.
    /// </summary>
    static long? DescribedColumnData(ReadOnlySpan<byte> table, int? described, uint declaredCount, int columnCount)
    {
        if (described is not { } one)
            return null;
        var (first, end) = Descriptions(table, one, declaredCount, columnCount);
        int columns = 0;
        for (int at = first; at < end; at += 24)
            if (IsKeptInTable(table, at))
                columns++;
        int width = declaredCount < 0xFF ? 1 : declaredCount < 0xFFFF ? 2 : 4;
        long start = (end + (long)declaredCount * columns * width + 7) & ~7L;
        return start < table.Length ? start : null;
    }

    /// <summary>
    /// The run of column descriptions around <paramref name="described"/>, no more than the header counts: the index list
    /// after them can look like one more (in five of the game's archives, all of six entries).
    /// </summary>
    static (int First, int End) Descriptions(ReadOnlySpan<byte> table, int described, uint declaredCount, int columnCount)
    {
        int first = described;
        while (first >= 24 && IsDescription(table, first - 24, declaredCount))
            first -= 24;
        int end = first;
        for (int column = 0; column < columnCount && IsDescription(table, end, declaredCount); column++)
            end += 24;
        return (first, end);
    }

    static bool IsKeptInTable(ReadOnlySpan<byte> table, int description) =>
        (BinaryPrimitives.ReadUInt16LittleEndian(table[(description + 18)..]) & 1) == 0;

    static bool IsDescription(ReadOnlySpan<byte> table, int at, uint declaredCount)
    {
        if (at < 0 || at + 24 > table.Length)
            return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(table[(at + 8)..]);
        ushort recordSize = BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 16)..]);
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 18)..]);
        return count > 0 && count <= declaredCount && recordSize is > 0 and <= 1024 && flags <= 1
            && BinaryPrimitives.ReadUInt32LittleEndian(table[(at + 20)..]) == 0;
    }

    static Column? FindColumn(ReadOnlySpan<byte> table, ReadOnlySpan<byte> hash, int recordSize)
    {
        for (int at = table.IndexOf(hash); at >= 0 && at + 24 <= table.Length;)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 16)..]) == recordSize
                && IsKeptInTable(table, at))
                return new Column(BinaryPrimitives.ReadUInt32LittleEndian(table[(at + 8)..]), BinaryPrimitives.ReadUInt32LittleEndian(table[(at + 12)..]), at);
            int next = table[(at + 1)..].IndexOf(hash);
            at = next < 0 ? -1 : at + 1 + next;
        }
        return null;
    }

    /// <summary>Gives each entry its path hash from the name column, which sits in the same column data as the records.</summary>
    /// <summary>
    /// Gives each entry its path hash from the name column. The column's rows follow the table's index list, which gives
    /// every entry its row in each column, not the order of the record columns: in an archive of resources and one
    /// plain file, the file's name comes after the resources'. Tables without an index list are read in record order.
    /// </summary>
    static void ReadNameHashes(ReadOnlySpan<byte> table, uint declaredCount, int columnCount, long columnData, List<Rpf9Entry> entries, int fileCount)
    {
        if (FindColumn(table, NameColumnHash, NameHashSize) is not { } names || columnData < 0)
            return;
        if (EntryRows(table, declaredCount, columnCount, columnData, names, NameHashSize, entries.Count, fileCount) is { Count: > 0 } rows)
        {
            foreach (var (index, rowAt) in rows)
                entries[index].NameHash = BinaryPrimitives.ReadUInt64LittleEndian(table[(int)rowAt..]);
            return;
        }
        long start = columnData + names.Offset;
        int count = (int)Math.Min(names.Count, (uint)entries.Count);
        if (start < 0 || start + (long)count * NameHashSize > table.Length)
            return;
        for (int index = 0; index < count; index++)
            entries[index].NameHash = BinaryPrimitives.ReadUInt64LittleEndian(table[(int)(start + index * NameHashSize)..]);
    }

    static Rpf9Entry? ReadRecord(ReadOnlySpan<byte> record, int index, long payloadStart, long dataEnd)
    {
        ulong location = BinaryPrimitives.ReadUInt64LittleEndian(record);
        ulong storedUnits = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]);
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(record[16..]);
        ulong units = location & 0xFF_FFFF_FFFF;
        // Sizes past a terabyte only come from random bytes, which is how a wrong key shows.
        if (units == 0 || storedUnits >= 1UL << 36 || size >= 1UL << 40)
            return null;
        long offset = (long)units * 16;
        long stored = (long)storedUnits * 16;
        if (offset < payloadStart || offset > dataEnd - stored || (stored == 0 && size != 0))
            return null;
        return new Rpf9Entry(index, offset, stored, (long)size, (uint)(location >> 40));
    }

    /// <summary>
    /// Reads a 20-byte resource record: the two 32-bit page-flag words of a RAGE resource, whose sizes with the low four
    /// bits cleared add up to the inflated size (as in RDR2's RPF8), then the stored size / 16, the offset / 16 and a kind.
    /// The stored data is 16 zero bytes followed by the zlib chain; the entry covers the chain.
    /// </summary>
    static Rpf9Entry? ReadResourceRecord(ReadOnlySpan<byte> record, int index, long payloadStart, long dataEnd)
    {
        ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(record);
        long stored = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]) * 16L;
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]) * 16L;
        uint kind = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        long size = (long)(flags & 0xFFFFFFF0) + (long)((flags >> 32) & 0xFFFFFFF0);
        // A kind is a one-byte resource type ID (2 to 115 seen); random bytes from a wrong position fail one of these checks.
        if (size == 0 || kind > 0xFF || stored <= ResourcePrefixSize || offset < payloadStart || offset > dataEnd - stored)
            return null;
        return new Rpf9Entry(index, offset + ResourcePrefixSize, stored - ResourcePrefixSize, size, kind) { ResourceFlags = flags };
    }

    /// <summary>
    /// Recovers entries from an archive whose table no key schedule decrypts, by scanning the plain data region for the
    /// zlib chains the game stores files as. Each chain becomes one entry, named by its offset like forge9's. Raw or
    /// otherwise-compressed files have no marker to find and are not recovered. The region is read in windows, and only
    /// 16-byte boundaries (where every RAGE stream starts) are tested, so a wrong guess costs a two-byte check.
    /// </summary>
    List<Rpf9Entry> Salvage(long payloadStart, long dataEnd)
    {
        var entries = new List<Rpf9Entry>();
        if (dataEnd <= payloadStart)
            return entries;
        const int window = 1 << 20;
        var buffer = new byte[window];
        long at = (payloadStart + 15) & ~15L;
        int index = 0;
        while (at + 2 <= dataEnd && entries.Count < SalvageEntryLimit)
        {
            int want = (int)Math.Min(window, dataEnd - at);
            Read(at, buffer.AsSpan(0, want));
            bool consumed = false;
            for (int i = 0; i + 2 <= want; i += 16)
            {
                if (!Rpf9Zlib.IsHeader(buffer.AsSpan(i, 2)))
                    continue;
                if (Rpf9Zlib.TryChain(Read, at + i, dataEnd - (at + i)) is not { } chain)
                    continue;
                entries.Add(new Rpf9Entry(index++, at + i, chain.Stored, chain.Inflated, 0));
                at += i + chain.Stored;
                consumed = true;
                break;
            }
            if (!consumed)
                at += want;
        }
        return entries;
    }

    // Tables with at least this many entries have them recognized in parallel.
    const int ParallelRecognizeCount = 256;

    void NameEntries(List<Rpf9Entry> entries)
    {
        // Reading the first bytes of every entry is most of what opening a big archive costs, a small read each, scattered
        // through the archive (and often not cached yet). Each entry is read on its own, so long tables are read in
        // parallel, from disk through a handle for overlapped reads: reads through the archive's own handle take turns.
        if (entries.Count < ParallelRecognizeCount)
        {
            Span<byte> head = stackalloc byte[16];
            var sample = new byte[HeadSampleSize];
            foreach (var entry in entries)
                Recognize(entry, head, sample, Read);
        }
        else
        {
            using var handle = diskPath == null ? null
                : File.OpenHandle(diskPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
            ArchivePayloadRead read = handle == null ? Read : (offset, data) => ReadFrom(handle, offset, data);
            try
            {
                Parallel.ForEach(Partitioner.Create(0, entries.Count, 64), range =>
                {
                    Span<byte> head = stackalloc byte[16];
                    var sample = new byte[HeadSampleSize];
                    for (int index = range.Item1; index < range.Item2; index++)
                        Recognize(entries[index], head, sample, read);
                });
            }
            catch (AggregateException e)
            {
                ExceptionDispatchInfo.Throw(e.InnerExceptions[0]);
            }
        }
        ApplyChanges(entries);
        AssignPaths(entries);
    }

    // An entry that a mods folder's list gives another record is read from there, as the game does. One whose new data
    // can't be read keeps its own: the plugin leaves out a list whose data is missing.
    void ApplyChanges(List<Rpf9Entry> entries)
    {
        if (changes?.In(Header.ArchiveId) is not { } changed)
            return;
        Span<byte> head = stackalloc byte[16];
        var sample = new byte[HeadSampleSize];
        for (int i = 0; i < entries.Count; i++)
        {
            if (!changed.TryGetValue(entries[i].RecordAt, out var change) || Changed(entries[i], change.Redirect, change.Owner) is not { } entry)
                continue;
            try
            {
                Recognize(entry, head, sample, Read);
                entries[i] = entry;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
            }
        }
    }

    Rpf9Entry? Changed(Rpf9Entry own, Rpf9Redirect redirect, string owner)
    {
        if (redirect.Record.Length != (own.IsResource ? ResourceRecordSize : RecordSize))
            return null;
        var read = own.IsResource ? ReadResourceRecord(redirect.Record, own.Index, Header.PayloadStart, end) : ReadRecord(redirect.Record, own.Index, Header.PayloadStart, end);
        return read == null ? null : new Rpf9Entry(own.Index, read.Offset, read.StoredSize, read.DeclaredSize, read.Flags)
        {
            NameOffset = own.NameOffset, NameHash = own.NameHash, RecordAt = own.RecordAt, ResourceFlags = read.ResourceFlags, Encryption = own.Encryption,
            Compression = own.Compression, Chunks = own.IsResource || redirect.Items.Length == 0 ? null : redirect.Items, ChangedBy = owner, Original = own,
        };
    }

    void Recognize(Rpf9Entry entry, Span<byte> head, byte[] sample, ArchivePayloadRead read)
    {
        int length = ReadHead(entry, head, sample, read);
        // A resource's data starts with its page map, not a magic, but its record gives its type.
        string extension = entry.IsResource ? ResourceExtension(entry.Flags) : Extension(head[..length]);
        entry.DetectedExtension = extension;
        entry.IsArchive = extension == "rpf";
    }

    void AssignPaths(IReadOnlyList<Rpf9Entry> entries)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            string extension = entry.DetectedExtension;
            if (entry.NameHash is ulong hash && names?.Find(hash) is { } path && used.Add(path = RealPath(path, extension)))
            {
                entry.Path = path;
                entry.IsNamed = true;
                continue;
            }
            entry.IsNamed = false;
            string name = $"{entry.NameOffset:x8}.{extension}";
            if (!used.Add(name))
                used.Add(name = $"{entry.NameOffset:x8}_{entry.Index}.{extension}");
            entry.Path = name;
        }
        foreach (var entry in entries)
            if (entry.Original is { } original)
                (original.Path, original.IsNamed) = (entry.Path, entry.IsNamed);
    }

    /// <summary>
    /// Gives entries the paths their name list has learned since the archive was opened (names found in the
    /// background); true when any entry got one.
    /// </summary>
    public bool ApplyNewNames()
    {
        if (names == null || !Entries.Any(entry => !entry.IsNamed && entry.NameHash is ulong hash && names.Contains(hash)))
            return false;
        AssignPaths(Entries);
        return true;
    }

    /// <summary>
    /// The entry shown as <paramref name="path"/>, or shown so once the name list has its path: found by its hash too, as only
    /// the app builds that list. The table's name may lack the extension the path ends with (<see cref="RealPath"/>). Null
    /// when there is none.
    /// </summary>
    public Rpf9Entry? Find(string path)
    {
        ulong whole = Rpf9Names.Hash(path), bare = Rpf9Names.Hash(System.IO.Path.ChangeExtension(path, null));
        string extension = System.IO.Path.GetExtension(path).TrimStart('.');
        return Entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase))
            ?? Entries.FirstOrDefault(e => e.NameHash == whole)
            ?? Entries.FirstOrDefault(e => e.NameHash == bare && e.DetectedExtension.Equals(extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The name list this archive (and those nested in it) takes paths from.</summary>
    public Rpf9Names? Names => names;

    /// <summary>
    /// A found path as it is shown. Nested archives are named without ".rpf" (some with dots, as
    /// <c>audio/sfx/story000.speech.player</c>) and most meta files without any extension, so ".rpf" is added to every
    /// archive and the recognized extension to other names without one, except for unrecognized content.
    /// </summary>
    internal static string RealPath(string path, string extension)
    {
        if (extension == "rpf")
            return path.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase) ? path : path + ".rpf";
        int slash = path.LastIndexOf('/');
        bool hasExtension = path.IndexOf('.', slash + 1) > slash + 1;
        return hasExtension || extension is "bin" or "txt" ? path : $"{path}.{extension}";
    }

    // The stored bytes read to recognize an entry.
    const int HeadSampleSize = 2048;

    /// <summary>
    /// Reads an entry's first bytes, inflated when compressed, and settles how the entry is stored. The stored bytes are
    /// read into <paramref name="buffer"/> (<see cref="HeadSampleSize"/> bytes) through <paramref name="read"/>.
    /// </summary>
    int ReadHead(Rpf9Entry entry, Span<byte> head, byte[] buffer, ArchivePayloadRead read)
    {
        if (entry.StoredSize == 0)
            return 0;
        int sample = (int)Math.Min(entry.StoredSize, HeadSampleSize);
        PayloadRead(entry, read)(entry.Offset, buffer.AsSpan(0, sample));
        if (entry.Chunks is { } items)
        {
            var chunks = Rpf9Redirect.FileChunks(items).ToList();
            entry.Compression = chunks.Any(chunk => chunk.IsCompressed) ? Rpf9Compression.Zlib : Rpf9Compression.None;
            if (chunks[0].IsCompressed)
                return Rpf9Zlib.InflateHead(buffer, sample, head[..Math.Min(head.Length, chunks[0].Inflated)]);
        }
        // (A changed entry is stored the way its own data is, however little that saves.)
        else if (entry.DeclaredSize > entry.StoredSize || entry.Compression != Rpf9Compression.None || IsSmallStream(entry, buffer, sample))
        {
            int expected = (int)Math.Min(head.Length, entry.DeclaredSize);
            int inflated = Rpf9Zlib.IsHeader(buffer.AsSpan(0, sample)) ? Rpf9Zlib.InflateHead(buffer, sample, head) : 0;
            if (inflated == expected)
            {
                entry.Compression = Rpf9Compression.Zlib;
                return inflated;
            }
            if (!entry.IsResource && (entry.Flags & RawDeflateFlag) != 0 && Rpf9Zlib.InflateHead(buffer, sample, head, raw: true) == expected)
            {
                entry.Compression = Rpf9Compression.Deflate;
                return expected;
            }
            entry.Compression = Rpf9Compression.Unknown;
        }
        int count = (int)Math.Min(head.Length, Math.Min(entry.Size, sample));
        buffer.AsSpan(0, count).CopyTo(head);
        return count;
    }

    // Padded to 16 bytes, a small file's zlib stream can take as much room as the file itself, so its sizes don't tell
    // that it is one. (989 files of the game's levels.rpf and core packs are stored so, the largest of 1,548 bytes.)
    static bool IsSmallStream(Rpf9Entry entry, byte[] stored, int count) =>
        !entry.IsResource && entry.DeclaredSize > 0 && count == entry.StoredSize && Rpf9Zlib.IsHeader(stored.AsSpan(0, count))
        && Rpf9Zlib.InflateHead(stored, count, new byte[entry.DeclaredSize + 1]) == entry.DeclaredSize;

    // The record flag of a file stored as one raw DEFLATE stream (older tables).
    const uint RawDeflateFlag = 0x100;

    // The game's own names for its resource types, from the two tables of its executable (0x1462FCD30 for IDs 0 to 18,
    // 0x14618D9E0 for 64 to 115), which the engine reads with platform 0: "z" where GTA V and RDR2 have "y". The IDs
    // are numbered as in RDR2's RPF8.
    static readonly string[] BaseResourceExtensions =
        ["rpf", "zmf", "zdr", "zft", "zdd", "ztd", "zbn", "zbd", "zpd", "zbs", "zsd", "zmt", "zsc", "zcs", "zdatb", "zbdr",
         "zbdd", "zbft", "zvert"];
    static readonly string[] ExtraResourceExtensions =
        ["mrf", "cut", "gfx", "zcd", "zld", "zpmd", "zpm", "zed", "zpt", "zmap", "ztyp", "zch", "zldb", "zjd", "zad", "znv",
         "znvs", "zpl", "znd", "zvr", "zwr", "znh", "zfd", "zas", "zsm", "zscript", "zascript", "zsma", "iasf", "zfc",
         "zlfc", "zcg", "zasd", "rdb", "zfbs", "zcps", "zsp", "ztsl", "zmmd", "zfid", "zmsk", "zhdat", "znmd", "zsmm",
         "zascd", "zrd", "zsmam", "zldbmt", "znmd", "zkit", "zcgc", "zcov"];

    /// <summary>
    /// The extension for a resource record's kind, which is RAGE's resource type ID: the name the game itself gives the
    /// type (<c>zdr</c> drawables, <c>ztd</c> textures, <c>zcd</c> clips, <c>zmap</c>, <c>ztyp</c>, <c>zscript</c>, ...),
    /// checked against resolved names (clips under <c>ambient@scenarios@...</c> are 67, <c>*_metadata</c> archetypes 74,
    /// the <c>ocean_control_maps</c> textures 5). An ID outside the tables is shown by number, as <c>ext0F</c>.
    /// </summary>
    internal static string ResourceExtension(uint kind) => kind switch
    {
        < 19 => BaseResourceExtensions[kind],
        >= 64 and < 116 => ExtraResourceExtensions[kind - 64],
        _ => $"ext{kind:X2}",
    };

    /// <summary>forge9's extension for a payload's first bytes, plus plain text, which OpenSix's viewers can show.</summary>
    internal static string Extension(ReadOnlySpan<byte> head)
    {
        if (head.Length < 4)
            return "bin";
        if (head.StartsWith("9FPR"u8))
            return "rpf";
        if (head.StartsWith("PSIN"u8))
            return "psin";
        if (head.StartsWith("RBF0"u8))
            return "rbf";
        if (head.StartsWith("ADAT"u8))
            return "awc";
        if (head.StartsWith("SGD5"u8))
            return "sgd5";
        if (head.StartsWith("RDS5"u8))
            return "rds5";
        if (head.StartsWith("GFX\0"u8) || head.StartsWith("CFX\0"u8))
            return "gfx";
        if (head.StartsWith("<?xm"u8) || head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF, (byte)'<']))
            return "xml";
        if (head.StartsWith("0DRP"u8))
            return "ydr";
        if (head.StartsWith("KB2"u8))
            return "bk2";
        if (head.StartsWith("DDS "u8))
            return "dds";
        if (head.StartsWith("PNG"u8))
            return "png";
        foreach (byte value in head)
            if (value is not ((>= 0x20 and < 0x7F) or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return "bin";
        return head[0] == '<' ? "xml" : "txt";
    }

    public Rpf9Archive OpenNested(Rpf9Entry entry)
    {
        if (!entry.IsArchive)
            throw new ArgumentException("The entry is not a nested RPF9 archive.", nameof(entry));
        // An archive stored as it is is read in place, unless its payload is encrypted.
        if (entry.Compression == Rpf9Compression.None && !entry.IsEncrypted)
            return new Rpf9Archive(stream, start + entry.Offset, entry.Size, System.IO.Path.GetFileName(entry.Path), false, streamLock, diskPath, keys, names, changes);
        return OpenOwned(OpenFile(entry), System.IO.Path.GetFileName(entry.Path), keys, names);
    }

    /// <summary>
    /// Reads an entry into memory, inflated. An entry whose blocks are not all zlib is given as it is stored, and is
    /// marked <see cref="Rpf9Compression.Unknown"/> from then on.
    /// </summary>
    public byte[] Extract(Rpf9Entry entry)
    {
        if (entry.Size > Array.MaxLength)
            throw new InvalidDataException("This RPF9 entry is too large to read into memory.");
        if (entry.Compression is Rpf9Compression.Zlib or Rpf9Compression.Deflate)
        {
            var output = new MemoryStream((int)entry.Size);
            if (Decode(entry, output))
                return output.GetBuffer().Length == output.Length ? output.GetBuffer() : output.ToArray();
            entry.Compression = Rpf9Compression.Unknown;
        }
        var data = new byte[entry.Size];
        PayloadRead(entry)(entry.Offset, data);
        return data;
    }

    /// <summary>
    /// Reads a resource's system (virtual) section: the first of its two sections, whose size the low page-flag word
    /// gives, holding its structures and names; the graphics section after it (vertex and texture data) is not inflated.
    /// At most <paramref name="limit"/> bytes are read. Empty for a resource not stored as zlib.
    /// </summary>
    public byte[] ReadResourceSystemData(Rpf9Entry entry, int limit)
    {
        if (entry.ResourceFlags is not ulong flags || entry.Compression != Rpf9Compression.Zlib)
            return [];
        int count = (int)Math.Min(Math.Min(flags & 0xFFFFFFF0, (ulong)entry.Size), (ulong)limit);
        return count == 0 ? [] : Rpf9Zlib.DecodePrefix(PayloadRead(entry), entry.Offset, entry.StoredSize, entry.Size, count);
    }

    /// <summary>
    /// Opens an entry as a seekable stream. Stored entries are read in place; large compressed ones are inflated to a
    /// temporary file. Keep the archive open while the stream is in use.
    /// </summary>
    public Stream OpenFile(Rpf9Entry entry)
    {
        bool compressed = entry.Compression is Rpf9Compression.Zlib or Rpf9Compression.Deflate;
        if (compressed && entry.Size < MemoryDecodeLimit)
        {
            byte[] data = Extract(entry);
            return new MemoryStream(data, 0, data.Length, writable: false, publiclyVisible: true);
        }
        if (compressed)
        {
            var output = new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"opensix-rpf9-{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
            try
            {
                if (Decode(entry, output))
                {
                    output.Position = 0;
                    return output;
                }
                entry.Compression = Rpf9Compression.Unknown;
                output.Dispose();
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }
        return new ArchiveEntryStream(PayloadRead(entry), entry.Offset, entry.Size, [], null);
    }

    /// <summary>
    /// Writes a compressed entry's <see cref="Rpf9Entry.Size"/> decoded bytes; false, having written part of them, when
    /// the data does not decode to that size.
    /// </summary>
    bool Decode(Rpf9Entry entry, Stream destination)
    {
        try
        {
            if (entry.Chunks is { } chunks)
                return DecodeChunks(entry, chunks, destination);
            if (entry.Compression == Rpf9Compression.Zlib)
                return Rpf9Zlib.Decode(PayloadRead(entry), entry.Offset, entry.StoredSize, entry.Size, destination);
            using var deflate = new DeflateStream(new ArchiveEntryStream(PayloadRead(entry), entry.Offset, entry.StoredSize, [], null),
                CompressionMode.Decompress);
            var buffer = new byte[64 * 1024];
            long produced = 0;
            int count;
            while (produced < entry.Size && (count = deflate.Read(buffer, 0, (int)Math.Min(buffer.Length, entry.Size - produced))) > 0)
            {
                destination.Write(buffer, 0, count);
                produced += count;
            }
            return produced == entry.Size;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    bool DecodeChunks(Rpf9Entry entry, byte[] items, Stream destination)
    {
        var read = PayloadRead(entry);
        long produced = 0;
        foreach (var (at, stored, inflated, isCompressed) in Rpf9Redirect.FileChunks(items))
        {
            if (at + stored > entry.StoredSize)
                return false;
            var data = new byte[stored];
            read(entry.Offset + at, data);
            if (isCompressed)
            {
                var output = new byte[inflated];
                if (Rpf9Zlib.InflateHead(data, stored, output) != inflated)
                    return false;
                data = output;
            }
            destination.Write(data);
            produced += data.Length;
        }
        return produced == entry.DeclaredSize;
    }

    /// <summary>
    /// Reads an entry's payload, decrypting the ranges its encryption covers; offsets are the archive's, as for the
    /// archive's own reads. Without the payload cipher's keys the bytes are given as they are stored.
    /// </summary>
    ArchivePayloadRead PayloadRead(Rpf9Entry entry, ArchivePayloadRead? read = null)
    {
        read ??= Read;
        if (entry.Encryption is not { } encryption || keys.PayloadCipher(encryption.KeyId) is not { } cipher)
            return read;
        return (offset, buffer) =>
        {
            read(offset, buffer);
            long from = offset - entry.Offset;
            foreach (var (rangeStart, rangeEnd) in encryption.Ranges(entry.StoredSize, from, from + buffer.Length))
                cipher.Apply(encryption.Iv, rangeStart, buffer.Slice((int)(rangeStart - from), (int)(rangeEnd - rangeStart)));
        };
    }

    byte[] Read(long offset, int count)
    {
        var data = new byte[count];
        Read(offset, data);
        return data;
    }

    void Read(long offset, Span<byte> data)
    {
        if (offset < 0 || offset > end - data.Length)
            throw new InvalidDataException($"Data in {Name} lies outside the RPF9 archive.");
        lock (streamLock)
        {
            stream.Position = start + offset;
            stream.ReadExactly(data);
        }
    }

    /// <summary>Reads as <see cref="Read(long, Span{byte})"/> does, from another handle to the archive's file if the data is in it.</summary>
    void ReadFrom(SafeFileHandle handle, long offset, Span<byte> data)
    {
        if (offset < 0 || offset > Length - data.Length)
            throw new InvalidDataException($"Data in {Name} lies outside the RPF9 archive.");
        if ((stream is Rpf9OverlayStream overlay ? overlay.InArchive(start + offset, data.Length) : start + offset) is not long place)
        {
            Read(offset, data);
            return;
        }
        for (int done = 0; done < data.Length;)
        {
            int count = RandomAccess.Read(handle, data[done..], place + done);
            if (count == 0)
                throw new EndOfStreamException();
            done += count;
        }
    }

    public void Dispose()
    {
        if (ownsStream)
            stream.Dispose();
    }
}
