using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Tests;

/// <summary>A column read once for all entries, against <see cref="Rpf9Archive.RowsOf"/> asked for each.</summary>
public class Rpf9ColumnRowsTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6DataFactAttribute : FactAttribute
    {
        public Gta6DataFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // How the entries were found by joaat before: the first entry of each, every row asked for on its own.
    static Dictionary<uint, Rpf9Entry> OneByOne(Rpf9Archive archive)
    {
        var entries = new Dictionary<uint, Rpf9Entry>();
        foreach (var entry in archive.Entries)
            if (archive.RowsOf(entry).TryGetValue(Rpf9Addition.JoaatColumn, out var row) && row.Length >= 4)
                entries.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(row), entry);
        return entries;
    }

    const int RecordsAt = 0x170, RecordSize = 24, DescriptionsAt = 0x10, DescriptionSize = 24, Kept = 0, KeptElsewhere = 1;

    /// <summary>
    /// An archive whose joaat column has rows for some entries only, in another order than the entries, with hashes that
    /// several share, an entry listed twice and rows past the table's end; with <paramref name="secondRowSize"/> a second
    /// column of the same id after it.
    /// </summary>
    static Rpf9Archive Open(int count, int secondRowSize)
    {
        const int schedule = 3;
        // (Without paths the table has only the records; the chunk lists make room for the columns written below.)
        var payloads = Enumerable.Range(0, count)
            .Select(i => new Rpf9ArchiveTests.Payload([(byte)i, .. new byte[15]], 16, Chunks: new byte[32])).ToArray();
        byte[] bytes = Rpf9ArchiveTests.BuildArchive(schedule, 0x1122334455667788, payloads);
        byte[] table;
        using (var plain = Rpf9Archive.Open(new MemoryStream(bytes), "plain.rpf", Rpf9ArchiveTests.Synthetic.Value))
            table = plain.DecryptedTable();
        byte[] records = table.AsSpan(RecordsAt, count * RecordSize).ToArray();
        Array.Clear(table);

        var columns = new List<(ulong Id, int RowSize, int Flags, byte[] Rows, Func<int, int> RowOf)>
        {
            // The tenth entry is listed as the ninth again, with another hash.
            (Rpf9Addition.FileColumn, RecordSize, Kept, records, i => i == 9 ? 8 : i),
            (Rpf9Addition.JoaatColumn, 4, KeptElsewhere, new byte[count * 4], i => i),
            (Rpf9Addition.JoaatColumn, 4, Kept, Joaats(count, 4, 0x1000), i => i % 3 == 1 ? -1 : i == 6 ? count + 25_000 : count - 1 - i),
        };
        if (secondRowSize > 0)
            columns.Add((Rpf9Addition.JoaatColumn, secondRowSize, Kept, Joaats(count, secondRowSize, 0x2000), i => i % 4 == 0 ? i : -1));

        int width = count < 0xFF ? 1 : 2, none = count < 0xFF ? 0xFF : 0xFFFF;
        int at = DescriptionsAt + columns.Count * DescriptionSize;
        var kept = columns.Where(column => column.Flags == Kept).ToList();
        for (int entry = 0; entry < count; entry++)
            foreach (var column in kept)
            {
                int row = column.RowOf(entry);
                // (A row past the end only fits the wide list.)
                int value = row < 0 || width == 1 && row >= none ? none : Math.Min(row, none - 1);
                if (width == 1)
                    table[at] = (byte)value;
                else
                    BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(at), (ushort)value);
                at += width;
            }
        int data = (at + 7) & ~7, offset = 0;
        for (int i = 0; i < columns.Count; i++)
        {
            var (id, rowSize, flags, rows, _) = columns[i];
            var description = table.AsSpan(DescriptionsAt + i * DescriptionSize, DescriptionSize);
            BinaryPrimitives.WriteUInt64LittleEndian(description, id);
            BinaryPrimitives.WriteUInt32LittleEndian(description[8..], (uint)count);
            BinaryPrimitives.WriteUInt32LittleEndian(description[12..], (uint)offset);
            BinaryPrimitives.WriteUInt16LittleEndian(description[16..], (ushort)rowSize);
            BinaryPrimitives.WriteUInt16LittleEndian(description[18..], (ushort)flags);
            if (flags != Kept)
                continue;
            rows.CopyTo(table, data + offset);
            offset += rows.Length;
        }
        Rpf9ArchiveTests.EncryptCbc(table, schedule);
        table.CopyTo(bytes, Rpf9Header.Size);
        return Rpf9Archive.Open(new MemoryStream(bytes), "columns.rpf", Rpf9ArchiveTests.Synthetic.Value);
    }

    // Rows of hashes from `first` on, every two the same.
    static byte[] Joaats(int count, int rowSize, int first)
    {
        var rows = new byte[count * rowSize];
        for (int i = 0; i < count; i++)
            BitConverter.GetBytes(first + i / 2).AsSpan(0, Math.Min(4, rowSize)).CopyTo(rows.AsSpan(i * rowSize));
        return rows;
    }

    [Theory]
    [InlineData(40, 0)]
    [InlineData(40, 4)]
    [InlineData(40, 2)]
    [InlineData(300, 0)]
    [InlineData(300, 4)]
    [InlineData(300, 2)]
    [InlineData(300, 8)]
    public void AColumnReadOnceHasWhatEachEntryGivesAlone(int count, int secondRowSize)
    {
        using var archive = Open(count, secondRowSize);
        Assert.Equal(count, archive.Entries.Count);

        var rows = archive.ColumnRows(Rpf9Addition.JoaatColumn);
        foreach (var entry in archive.Entries)
            Assert.Equal(archive.RowsOf(entry).GetValueOrDefault(Rpf9Addition.JoaatColumn), rows.GetValueOrDefault(entry.Index));
        Assert.InRange(rows.Count, 1, count - 1);

        var expected = OneByOne(archive);
        var found = archive.EntriesByJoaat();
        Assert.Equal(expected.Select(pair => (pair.Key, pair.Value.Index)), found.Select(pair => (pair.Key, pair.Value.Index)));
        // Some hashes are shared, so the first entry counts.
        Assert.True(found.Count < rows.Count);
    }

    [Fact]
    public void AnArchiveWithoutEntriesHasNoneByJoaat()
    {
        using var archive = Rpf9Archive.Open(new MemoryStream(Rpf9ArchiveTests.BuildArchive(3, 1)), "empty.rpf", Rpf9ArchiveTests.Synthetic.Value);
        Assert.Empty(OneByOne(archive));
        Assert.Empty(archive.EntriesByJoaat());
    }

    [Fact]
    public void AnIdWithoutAColumnGivesNoRows()
    {
        using var archive = Open(40, 0);
        Assert.Empty(archive.ColumnRows(0x0123456789ABCDEF));
    }

    // Every 25th entry only: asking for each on its own is what made installs slow.
    [Gta6DataFact]
    public void TheGamesVehicleMetadataIsFoundAsBefore()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), keys);
        using var archive = packs.OpenNested(packs.Entries.First(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(Gta6VehicleMetadata.NestedPath)));
        var rows = archive.ColumnRows(Rpf9Addition.JoaatColumn);
        Assert.NotEmpty(rows);
        foreach (var entry in archive.Entries.Where((_, i) => i % 25 == 0))
            Assert.Equal(archive.RowsOf(entry).GetValueOrDefault(Rpf9Addition.JoaatColumn), rows.GetValueOrDefault(entry.Index));
    }
}
