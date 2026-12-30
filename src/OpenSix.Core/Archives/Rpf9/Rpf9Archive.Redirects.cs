using System.Buffers.Binary;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Where an entry's table data sits, for patching the game's decrypted copy of the table at run time
/// (<see cref="Rpf9Redirect"/>): offsets are from the table's start (header + 0x40), which the game keeps right after a
/// copy of the header in the same allocation.
/// </summary>
/// <param name="RecordAt">The entry's 20-byte resource record (u64 page flags, u32 stored size / 16, u32 offset / 16 from
/// the archive's start, u32 kind) or 24-byte file record.</param>
/// <param name="ChunkRowAt">Its row in the chunk-list column (0xE0C12D7A5D4884C5): u32 offset of the chunk items from the
/// row's own address, u16 item count, u8 item size (8), u8 2 for resources / 3 for files; -1 when it has none.</param>
/// <param name="Items">The chunk items, 8 bytes each (see <see cref="Rpf9Redirect.ChunkItem"/>).</param>
public sealed record Rpf9TablePlace(int RecordAt, int ChunkRowAt, byte[] Row, byte[] Items);

public sealed partial class Rpf9Archive
{
    static ReadOnlySpan<byte> ChunkColumnHash => [0xC5, 0x84, 0x48, 0x5D, 0x7A, 0x2D, 0xC1, 0xE0];
    static ReadOnlySpan<byte> JoaatColumnHash => [0xB5, 0x5F, 0xD3, 0x45, 0x62, 0x6B, 0x07, 0xB7];

    internal bool HasJoaat(uint hash)
    {
        var table = DecryptedTable();
        if (FindColumn(table, JoaatColumnHash, sizeof(uint)) is not { } column
            || DescribedColumnData(table, column.At, Header.EntryCount, Header.ColumnCount) is not long start)
            return false;
        start += column.Offset;
        if (start < 0 || start + column.Count * 4L > table.Length)
            throw new InvalidDataException($"{Name}'s joaat column is outside its table.");
        for (long index = 0; index < column.Count; index++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan((int)(start + index * sizeof(uint)))) == hash)
                return true;
        return false;
    }

    /// <summary>Bytes of the archive as they are stored, from <paramref name="offset"/> (from the archive's start).</summary>
    public byte[] ReadStored(long offset, int count) => Read(offset, count);

    /// <summary>The decrypted table (header + 0x40 to the payload).</summary>
    public byte[] DecryptedTable()
    {
        if (KeySchedule < 0)
            throw new InvalidOperationException($"{Name}'s table can't be decrypted.");
        byte[] table = Read(Rpf9Header.Size, (int)(Header.PayloadStart - Rpf9Header.Size));
        keys.Cipher(KeySchedule).DecryptCbc(table);
        return table;
    }

    /// <summary>
    /// The entry's row in each column kept in the table (by column id), as the index list gives them: what a new entry
    /// modelled on this one copies (see <see cref="Rpf9Addition"/>).
    /// </summary>
    public IReadOnlyDictionary<ulong, byte[]> RowsOf(Rpf9Entry entry)
    {
        var table = DecryptedTable();
        var result = new Dictionary<ulong, byte[]>();
        foreach (var (id, rowSize, rows) in KeptColumns(table))
        {
            int match = rows.FindIndex(row => row.Index == entry.Index);
            if (match >= 0)
                result[id] = table.AsSpan((int)rows[match].RowAt, rowSize).ToArray();
        }
        return result;
    }

    /// <summary>
    /// Every entry's row in the column <paramref name="id"/>, by the entry's index: what <see cref="RowsOf"/> gives for each,
    /// from one reading of the table (which it reads again for every entry).
    /// </summary>
    internal IReadOnlyDictionary<int, byte[]> ColumnRows(ulong id)
    {
        var table = DecryptedTable();
        var result = new Dictionary<int, byte[]>();
        foreach (var (_, rowSize, rows) in KeptColumns(table, id))
            foreach (var (index, rowAt) in rows.DistinctBy(row => row.Index))
                result[index] = table.AsSpan((int)rowAt, rowSize).ToArray();
        return result;
    }

    /// <summary>The entries by the joaat of their names, the first of those that share one; entries without one are left out.</summary>
    internal IReadOnlyDictionary<uint, Rpf9Entry> EntriesByJoaat()
    {
        var entries = new Dictionary<uint, Rpf9Entry>();
        if (Entries.Count == 0)
            return entries;
        var rows = ColumnRows(Rpf9Addition.JoaatColumn);
        foreach (var entry in Entries)
            if (rows.TryGetValue(entry.Index, out var row) && row.Length >= sizeof(uint))
                entries.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(row), entry);
        return entries;
    }

    // The columns kept in the table (or only those of one id), each with its entries' rows.
    IEnumerable<(ulong Id, int RowSize, List<(int Index, long RowAt)> Rows)> KeptColumns(byte[] table, ulong? only = null)
    {
        uint declared = Header.EntryCount;
        var described = FindColumn(table, FileColumnHash, RecordSize) ?? FindColumn(table, ResourceColumnHash, ResourceRecordSize)
            ?? throw new InvalidDataException($"{Name} has no record columns.");
        if (DescribedColumnData(table, described.At, declared, Header.ColumnCount) is not { } columnData)
            throw new InvalidDataException($"{Name} has no index list.");
        var (first, end) = Descriptions(table, described.At, declared, Header.ColumnCount);
        int fileCount = Entries.Count(e => !e.IsResource && e.RecordAt >= 0);
        for (int at = first; at < end; at += 24)
        {
            if (!IsKeptInTable(table, at))
                continue;
            ulong id = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(at));
            if (only is { } wanted && id != wanted)
                continue;
            int rowSize = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(at + 16));
            var column = new Column(BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at + 8)), BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at + 12)), at);
            yield return (id, rowSize, EntryRows(table, declared, Header.ColumnCount, columnData, column, rowSize, Entries.Count, fileCount) ?? []);
        }
    }

    /// <summary>The redirect that has the game read an entry where the table itself has it.</summary>
    internal Rpf9Redirect RedirectTo(Rpf9Entry entry)
    {
        var place = TablePlace(entry);
        byte[] record = DecryptedTable().AsSpan(place.RecordAt, entry.IsResource ? ResourceRecordSize : RecordSize).ToArray();
        return new(Header.ArchiveId, place.RecordAt, place.ChunkRowAt, record, place.Row.Length > 7 ? place.Row[7] : (byte)0, place.Items);
    }

    /// <summary>Where <paramref name="entry"/>'s record and chunk list are in the table.</summary>
    public Rpf9TablePlace TablePlace(Rpf9Entry entry)
    {
        if (entry.RecordAt < 0)
            throw new InvalidOperationException($"{entry.Path} has no record in the table.");
        var table = DecryptedTable();
        uint declared = Header.EntryCount;
        var fileColumn = FindColumn(table, FileColumnHash, RecordSize);
        var resourceColumn = FindColumn(table, ResourceColumnHash, ResourceRecordSize);
        var described = fileColumn ?? resourceColumn ?? throw new InvalidDataException($"{Name} has no record columns.");
        int fileCount = Entries.Count(e => !e.IsResource && e.RecordAt >= 0);
        if (DescribedColumnData(table, described.At, declared, Header.ColumnCount) is not { } columnData
            || FindColumn(table, ChunkColumnHash, 8) is not { } chunks)
            return new Rpf9TablePlace(entry.RecordAt, -1, [], []);
        var rows = EntryRows(table, declared, Header.ColumnCount, columnData, chunks, 8, Entries.Count, fileCount) ?? [];
        int match = rows.FindIndex(row => row.Index == entry.Index);
        long rowAt = match >= 0 ? rows[match].RowAt : -1;
        if (rowAt < 0)
            return new Rpf9TablePlace(entry.RecordAt, -1, [], []);
        byte[] row = table.AsSpan((int)rowAt, 8).ToArray();
        long itemsAt = rowAt + BinaryPrimitives.ReadUInt32LittleEndian(row);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(4));
        if (row[6] != 8 || itemsAt + count * 8L > table.Length)
            throw new InvalidDataException($"{entry.Path}'s chunk list is not laid out as expected.");
        return new Rpf9TablePlace(entry.RecordAt, (int)rowAt, row, table.AsSpan((int)itemsAt, count * 8).ToArray());
    }
}
