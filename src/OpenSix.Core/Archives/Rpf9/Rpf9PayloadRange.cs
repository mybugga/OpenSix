using System.Buffers.Binary;
using System.Globalization;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>
/// Where the data a manifest line points at lies (<see cref="Rpf9Redirect"/>, <see cref="Rpf9Addition"/>): the archive it
/// belongs to and the byte range from that archive's start. Only the record's offset depends on where the data is (chunk
/// items count from the entry, and an encrypted file is encrypted by length), so the data can be moved within the file by
/// rewriting that offset (<see cref="WithOffset"/>).
/// </summary>
/// <param name="ArchiveId">The archive's id (header +0x10).</param>
/// <param name="Offset">Where the data starts, in bytes from the archive's start.</param>
/// <param name="Length">The stored bytes the record covers.</param>
public sealed record Rpf9PayloadRange(ulong ArchiveId, long Offset, long Length)
{
    /// <summary>The range of a <c>redirect</c> or <c>add</c> line; null for any other line, or an add line without a record.</summary>
    public static Rpf9PayloadRange? Of(string line)
    {
        if (Record(line) is not var (archiveId, record, _))
            return null;
        if (record.Length == Rpf9Archive.ResourceRecordSize)
            return new(archiveId, BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(12)) * 16L,
                BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) * 16L);
        return new(archiveId, (long)(BinaryPrimitives.ReadUInt64LittleEndian(record) & 0xFF_FFFF_FFFFUL) * 16,
            checked((long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(8)) * 16));
    }

    /// <summary>The line with its data at <paramref name="offset"/> (bytes from the archive's start, 16-byte aligned).</summary>
    public static string WithOffset(string line, long offset)
    {
        if (offset % 16 != 0)
            throw new ArgumentException("Archive data starts on a 16-byte boundary.", nameof(offset));
        if (Record(line) is not var (_, record, (field, start)))
            throw new FormatException($"Not a line with a record: {line}");
        if (record.Length == Rpf9Archive.ResourceRecordSize)
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), checked((uint)(offset / 16)));
        else
        {
            ulong location = BinaryPrimitives.ReadUInt64LittleEndian(record);
            if ((ulong)(offset / 16) > 0xFF_FFFF_FFFFUL)
                throw new OverflowException("The offset doesn't fit a file record.");
            BinaryPrimitives.WriteUInt64LittleEndian(record, (location & ~0xFF_FFFF_FFFFUL) | (ulong)(offset / 16));
        }
        var fields = line.Split(' ');
        fields[field] = fields[field][..start] + Convert.ToHexString(record);
        return string.Join(' ', fields);
    }

    // The line's archive id and record (a resource record of 20 bytes or a file record of 24), and where the record's hex is
    // in the line (field index, start in that field).
    static (ulong ArchiveId, byte[] Record, (int Field, int Start) Where)? Record(string line)
    {
        var fields = line.Split(' ');
        if (fields.Length < 3 || !ulong.TryParse(fields[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong archiveId))
            return null;
        if (fields[0] == "redirect" && fields.Length == 7 && TryHex(fields[4], out var record) &&
            record.Length is Rpf9Archive.ResourceRecordSize or Rpf9Archive.RecordSize)
            return (archiveId, record, (4, 0));
        if (fields[0] != "add")
            return null;
        string resource = $"{Rpf9Addition.ResourceColumn:X16}=", file = $"{Rpf9Addition.FileColumn:X16}=";
        for (int i = 4; i < fields.Length; i++)
        {
            int size = fields[i].StartsWith(resource, StringComparison.Ordinal) ? Rpf9Archive.ResourceRecordSize
                : fields[i].StartsWith(file, StringComparison.Ordinal) ? Rpf9Archive.RecordSize : 0;
            if (size > 0 && TryHex(fields[i][17..], out var row) && row.Length == size)
                return (archiveId, row, (i, 17));
        }
        return null;
    }

    static bool TryHex(string text, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromHexString(text);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }
}
