using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Formats.GtaIv;

public sealed record GxtEntry(uint Hash, string Text);

public sealed record GxtTable(string Name, IReadOnlyList<GxtEntry> Entries);

/// <summary>A PC Version 4 GXT text table, with hashed keys and eight- or sixteen-bit strings.</summary>
public sealed partial class GxtFile
{
    const uint Tabl = 0x4C424154;
    const uint Tkey = 0x59454B54;
    const uint Tdat = 0x54414454;
    static readonly Encoding westernAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
    static readonly Encoding russianAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;

    public ushort Version { get; }
    public ushort CharacterBits { get; }
    public bool DecodeRussian { get; }
    public bool IsSingleTable { get; }
    public IReadOnlyList<GxtTable> Tables { get; }

    GxtFile(ushort version, ushort characterBits, bool decodeRussian, bool singleTable, IReadOnlyList<GxtTable> tables) =>
        (Version, CharacterBits, DecodeRussian, IsSingleTable, Tables) = (version, characterBits, decodeRussian, singleTable, tables);

    public static bool IsGxt(ReadOnlySpan<byte> bytes) => bytes.Length >= 12 &&
        BinaryPrimitives.ReadUInt16LittleEndian(bytes) == 4 &&
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) is 8 or 16 && UInt32(bytes, 4) is Tabl or Tkey;

    public static GxtFile Load(ReadOnlySpan<byte> bytes, bool decodeRussian = false)
    {
        if (!IsGxt(bytes))
            throw new InvalidDataException("The file is not a supported Version 4 GXT text table.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        ushort width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]);
        if (UInt32(bytes, 4) == Tkey)
            return new GxtFile(version, width, decodeRussian, true, [ReadTable(bytes, 4, "MAIN", width, decodeRussian)]);

        var records = ReadBlock(bytes, 4, Tabl, "TABL", out int firstTable);
        if (records.Length % 12 != 0)
            throw new InvalidDataException("The GXT table directory contains an incomplete record.");
        var tables = new List<GxtTable>(records.Length / 12);
        for (int row = 0; row < records.Length; row += 12)
        {
            string name = ReadTableName(records.Slice(row, 8));
            uint offset = UInt32(records, row + 8);
            if (offset < firstTable || offset > bytes.Length - 8)
                throw new InvalidDataException($"GXT table {name} points outside the file's table data.");

            int at = (int)offset;
            if (!name.Equals("MAIN", StringComparison.OrdinalIgnoreCase))
            {
                string embeddedName = ReadTableName(bytes.Slice(at, 8));
                if (!name.Equals(embeddedName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"GXT table {name} has a different name at its listed offset.");
                at += 8;
            }
            tables.Add(ReadTable(bytes, at, name, width, decodeRussian));
        }
        return new GxtFile(version, width, decodeRussian, false, tables);
    }

    static GxtTable ReadTable(ReadOnlySpan<byte> bytes, int at, string name, ushort width, bool decodeRussian)
    {
        var keys = ReadBlock(bytes, at, Tkey, "TKEY", out int textAt);
        var text = ReadBlock(bytes, textAt, Tdat, "TDAT", out _);
        if (keys.Length % 8 != 0 || text.Length % (width / 8) != 0)
            throw new InvalidDataException($"GXT table {name} contains an incomplete key or character.");
        var entries = new List<GxtEntry>(keys.Length / 8);
        var strings = new Dictionary<uint, string>();
        for (int row = 0; row < keys.Length; row += 8)
        {
            uint offset = UInt32(keys, row);
            uint hash = UInt32(keys, row + 4);
            if (offset >= text.Length || offset % (width / 8) != 0)
                throw new InvalidDataException($"GXT string 0x{hash:X8} in {name} points outside its text data or between characters.");
            if (!strings.TryGetValue(offset, out string? value))
            {
                value = ReadString(text[(int)offset..], width, decodeRussian);
                strings.Add(offset, value);
            }
            entries.Add(new GxtEntry(hash, value));
        }
        return new GxtTable(name, entries);
    }

    static ReadOnlySpan<byte> ReadBlock(ReadOnlySpan<byte> bytes, int at, uint expected, string label, out int end)
    {
        if (at > bytes.Length - 8 || UInt32(bytes, at) != expected)
            throw new InvalidDataException($"The GXT {label} block is missing or truncated.");
        uint length = UInt32(bytes, at + 4);
        if (length > bytes.Length - at - 8)
            throw new InvalidDataException($"The GXT {label} block extends beyond the end of the file.");
        end = at + 8 + (int)length;
        return bytes[(at + 8)..end];
    }

    static string ReadTableName(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        var name = end < 0 ? field : field[..end];
        foreach (byte b in name)
            if (b < 0x20 || b > 0x7E)
                throw new InvalidDataException("A GXT table name contains an invalid character.");
        if (name.IsEmpty)
            throw new InvalidDataException("A GXT table name is empty.");
        return Encoding.ASCII.GetString(name);
    }

    static string ReadString(ReadOnlySpan<byte> text, ushort width, bool decodeRussian)
    {
        if (width == 8)
        {
            int end = text.IndexOf((byte)0);
            if (end < 0)
                throw new InvalidDataException("A GXT string has no terminator within its text block.");
            if (!decodeRussian)
                return westernAnsi.GetString(text[..end]);
            byte[] converted = text[..end].ToArray();
            for (int i = 0; i < converted.Length; i++)
            {
                char c = (char)converted[i];
                converted[i] = (byte)(c is >= '\u008E' and <= '\u00CD' ? c + 0x32 : RussianPunctuation(c));
            }
            return russianAnsi.GetString(converted);
        }

        int length = 0;
        while (length < text.Length && BinaryPrimitives.ReadUInt16LittleEndian(text[length..]) != 0)
            length += 2;
        if (length == text.Length)
            throw new InvalidDataException("A GXT string has no terminator within its text block.");
        string decoded = Encoding.Unicode.GetString(text[..length]);
        if (!decodeRussian)
            return decoded;
        return string.Create(decoded.Length, decoded, (output, input) =>
        {
            for (int i = 0; i < input.Length; i++)
                output[i] = DecodeRussianWide(input[i]);
        });
    }

    static char DecodeRussianWide(char c) => c switch
    {
        >= '\u008E' and <= '\u00CD' => (char)(c + 0x382),
        '\u00CE' => '-',
        >= '\u8010' and <= '\u80BF' => (char)(c - 0x8000),
        _ => RussianPunctuation(c),
    };

    // The Russian GXT font layout uses these byte positions for punctuation and symbols.
    static char RussianPunctuation(char c) => c switch
    {
        '\u0081' => '\u00A9', '\u0082' => '\u00AB', '\u0083' => '\u00AC', '\u0084' => '\u00AE',
        '\u0085' => '\u00BB', '\u00CF' => '\u0092', '\u00D0' => '\u0093', '\u00D1' => '\u0094',
        '\u00D2' => '\u0085', '\u00D3' => '\u00B9', '\u00D4' => '\u0099', '\u00F9' => '\u00B4',
        '\u00FA' => '\u00A3', '\u00FE' => '\u00BF',
        _ => c,
    };

    public static string Label(uint hash, IReadOnlyDictionary<uint, string>? names) =>
        names?.GetValueOrDefault(hash) ?? $"0x{hash:X8}";

    /// <summary>Writes the text export format understood by OpenIV's GXT viewer.</summary>
    public void WriteText(TextWriter output, IReadOnlyDictionary<uint, string>? names = null)
    {
        output.WriteLine(FormattableString.Invariant($"Version {Version}"));
        output.WriteLine(FormattableString.Invariant($"CharSize {CharacterBits}"));
        output.WriteLine($"NeedDecode {DecodeRussian}");
        output.WriteLine($"SingleFileTable {IsSingleTable}");
        foreach (var table in OrderedTables())
        {
            output.WriteLine(table.Name);
            output.WriteLine("{");
            foreach (var entry in table.Entries.OrderBy(entry => entry.Hash))
                output.WriteLine($"\t{Label(entry.Hash, names)} = {entry.Text}");
            output.WriteLine("}");
        }
    }

    IEnumerable<GxtTable> OrderedTables() => Tables.OrderBy(table => !IsMainTable(table.Name))
        .ThenBy(table => table.Name, StringComparer.OrdinalIgnoreCase);

    static bool IsMainTable(string name) => name.Equals("MAIN", StringComparison.OrdinalIgnoreCase);

    static uint UInt32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
