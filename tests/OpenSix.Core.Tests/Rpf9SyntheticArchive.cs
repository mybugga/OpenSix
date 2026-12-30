using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

/// <summary>
/// Small archives with entries of every kind GTA VI has: files as they are, in 64 KB chunks and as one deflate stream,
/// resources, encrypted ones of each, and archives stored in them. Laid out as the game's, with keys that aren't its own.
/// </summary>
static class Rpf9SyntheticArchive
{
    const int Schedule = 3, DescriptionsAt = 0x10, DescriptionSize = 24;
    const uint RawDeflate = 0x10000;
    const ulong CryptColumn = 0x286030A358A789FB;

    /// <summary>An entry as it is stored. A resource has pages and a kind; <paramref name="Crypt"/> is an encrypted one's row.</summary>
    /// <param name="Path">Without its extension, as the game's tables have it.</param>
    internal sealed record Entry(string Path, byte[] Stored, long Size, uint Flags = 0, byte[]? Items = null, ulong? Pages = null, byte[]? Crypt = null);

    /// <summary>Keys with a payload cipher, for encrypted entries.</summary>
    public static Rpf9Keys Keys => keys.Value;

    static readonly Lazy<Rpf9Keys> keys = new(() =>
    {
        var random = new Random(9);
        byte[] tables = new byte[Rpf9Keys.TablesLength], schedules = new byte[Rpf9Keys.PayloadSchedulesLength];
        random.NextBytes(tables);
        random.NextBytes(schedules);
        for (int at = 0; at < schedules.Length; at += Rpf9Keys.ScheduleLength)
            new byte[] { 0x5D, 0xCE, 0x18, 0x27 }.CopyTo(schedules, at);
        var (tableTables, tableSchedules) = Rpf9ArchiveTests.TableMaterial();
        return Rpf9Keys.CreateUnverified(tableTables, tableSchedules, tables, schedules);
    });

    public static Entry Plain(string path, byte[] data, bool encrypted = false) => Encrypted(new(path, Padded(data), data.Length), encrypted);

    public static Entry Deflated(string path, byte[] data, bool encrypted = false)
    {
        var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(data);
        return Encrypted(new(path, Padded(output.ToArray()), data.Length, RawDeflate), encrypted);
    }

    public static Entry Chunked(string path, byte[] data, bool compressed = true, bool encrypted = false)
    {
        var (stored, items) = Gta6AddonParts.FileChain(data, compressed);
        return Encrypted(new(path, stored, data.Length, 0xFF00, items), encrypted);
    }

    public static Entry Resource(string path, byte[] data, ulong pages, uint kind, bool encrypted = false)
    {
        var (chain, streams) = Gta6AddonParts.Chain(data, pages, wholeChunks: false);
        var entry = Encrypted(new(path, chain, data.Length, kind, [.. streams.SelectMany(stream => Rpf9Redirect.ChunkItem(stream.Inflated, stream.Stored))], pages), encrypted);
        return entry with { Stored = [.. new byte[16], .. entry.Stored] };
    }

    public static Entry Nested(string path, ulong archiveId, params Entry[] entries)
    {
        byte[] archive = Build(archiveId, entries, trailer: 0);
        return new(path, archive, archive.Length);
    }

    static byte[] Padded(byte[] data) => [.. data, .. new byte[-data.Length & 15]];

    // The first 48 bytes, the last 16 and every other 32 between them.
    static Entry Encrypted(Entry entry, bool encrypted)
    {
        if (!encrypted)
            return entry;
        var row = new byte[Rpf9PayloadEncryption.RowSize];
        BinaryPrimitives.WriteUInt32LittleEndian(row, Rpf9PayloadEncryption.FirstKeyId + 2);
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(4), 17);
        new Random(entry.Path.Length).NextBytes(row.AsSpan(6, 16));
        foreach (var (at, value) in new[] { (24, 48UL), (32, 32UL), (40, 32UL), (48, 16UL) })
            BinaryPrimitives.WriteUInt64LittleEndian(row.AsSpan(at), value);
        var encryption = Rpf9PayloadEncryption.Parse(row)!;
        byte[] stored = [.. entry.Stored];
        foreach (var (start, end) in encryption.Ranges(stored.Length, 0, stored.Length))
            Keys.PayloadCipher(encryption.KeyId)!.Apply(encryption.Iv, start, stored.AsSpan((int)start, (int)(end - start)));
        return entry with { Stored = stored, Crypt = row };
    }

    /// <summary>Header, encrypted table, entries (the files before the resources) and trailer.</summary>
    /// <param name="version">Tells archives that are the same otherwise apart, as those of two versions of the game.</param>
    public static byte[] Build(ulong archiveId, Entry[] entries, int trailer = 0x30, int version = 1)
    {
        entries = [.. entries.OrderBy(entry => entry.Pages != null)];
        int files = entries.Count(entry => entry.Pages == null), resources = entries.Length - files;
        var chunked = entries.Where(entry => entry.Items != null).ToList();
        var encrypted = entries.Where(entry => entry.Crypt != null).ToList();
        var columns = new List<(ulong Id, int Size, int Count, Func<int, int> RowOf)>
        {
            (Rpf9Addition.FileColumn, Rpf9Archive.RecordSize, files, i => i < files ? i : -1),
            (Rpf9Addition.ResourceColumn, Rpf9Archive.ResourceRecordSize, resources, i => i - files),
            (Rpf9Addition.NameColumn, 8, entries.Length, i => i),
            (Rpf9Addition.ChunkColumn, 8, chunked.Count, i => chunked.IndexOf(entries[i])),
            (CryptColumn, Rpf9PayloadEncryption.RowSize, encrypted.Count, i => encrypted.IndexOf(entries[i])),
        };
        columns.RemoveAll(column => column.Count == 0);
        int list = DescriptionsAt + columns.Count * DescriptionSize, columnData = (list + entries.Length * columns.Count + 7) & ~7;
        var starts = new Dictionary<ulong, int>();
        int end = 0;
        foreach (var column in columns)
        {
            starts[column.Id] = end;
            end = (end + column.Size * column.Count + 7) & ~7;
        }
        var table = new byte[(Rpf9Header.Size + columnData + end + chunked.Sum(entry => entry.Items!.Length) + 0x3FF & ~0x3FF) - Rpf9Header.Size];
        for (int i = 0; i < columns.Count; i++)
        {
            var description = table.AsSpan(DescriptionsAt + i * DescriptionSize);
            BinaryPrimitives.WriteUInt64LittleEndian(description, columns[i].Id);
            BinaryPrimitives.WriteInt32LittleEndian(description[8..], columns[i].Count);
            BinaryPrimitives.WriteInt32LittleEndian(description[12..], starts[columns[i].Id]);
            BinaryPrimitives.WriteUInt16LittleEndian(description[16..], (ushort)columns[i].Size);
            for (int entry = 0; entry < entries.Length; entry++)
                table[list + entry * columns.Count + i] = (byte)columns[i].RowOf(entry);
        }
        Span<byte> Row(ulong column, int row, int size) => table.AsSpan(columnData + starts[column] + row * size, size);

        var data = new MemoryStream();
        int payload = Rpf9Header.Size + table.Length, items = columnData + end;
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            data.Write(new byte[(-(payload + data.Length)) & 0x7FF]);
            uint at = (uint)((payload + data.Length) / 16), units = (uint)(entry.Stored.Length / 16);
            data.Write(entry.Stored);
            if (entry.Pages is { } pages)
            {
                var record = Row(Rpf9Addition.ResourceColumn, i - files, Rpf9Archive.ResourceRecordSize);
                BinaryPrimitives.WriteUInt64LittleEndian(record, pages);
                BinaryPrimitives.WriteUInt32LittleEndian(record[8..], units);
                BinaryPrimitives.WriteUInt32LittleEndian(record[12..], at);
                BinaryPrimitives.WriteUInt32LittleEndian(record[16..], entry.Flags);
            }
            else
            {
                var record = Row(Rpf9Addition.FileColumn, i, Rpf9Archive.RecordSize);
                BinaryPrimitives.WriteUInt32LittleEndian(record, at);
                BinaryPrimitives.WriteUInt32LittleEndian(record[4..], entry.Flags);
                BinaryPrimitives.WriteUInt64LittleEndian(record[8..], units);
                BinaryPrimitives.WriteInt64LittleEndian(record[16..], entry.Size);
            }
            BinaryPrimitives.WriteUInt64LittleEndian(Row(Rpf9Addition.NameColumn, i, 8), Rpf9Names.Hash(entry.Path));
            if (entry.Items is { } own)
            {
                int row = chunked.IndexOf(entry);
                var chunks = Row(Rpf9Addition.ChunkColumn, row, 8);
                BinaryPrimitives.WriteInt32LittleEndian(chunks, items - (columnData + starts[Rpf9Addition.ChunkColumn] + row * 8));
                BinaryPrimitives.WriteUInt16LittleEndian(chunks[4..], (ushort)(own.Length / 8));
                (chunks[6], chunks[7]) = (8, (byte)(entry.Pages != null ? 2 : 3));
                own.CopyTo(table, items);
                items += own.Length;
            }
            if (entry.Crypt is { } crypt)
                crypt.CopyTo(Row(CryptColumn, encrypted.IndexOf(entry), crypt.Length));
        }

        var header = new byte[Rpf9Header.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rpf9Archive.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), payload);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), payload - 0x20);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x0C), trailer);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x10), archiveId);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x18), version);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x20), (ushort)columns.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x24), entries.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x2C), 1);
        Rpf9ArchiveTests.EncryptCbc(table, Schedule);
        return [.. header, .. table, .. data.ToArray(), .. Enumerable.Repeat((byte)0xEE, trailer)];
    }
}
