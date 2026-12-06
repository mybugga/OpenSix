using System.Globalization;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public sealed partial class GxtFile
{
    static readonly Encoding strictAnsi = CodePagesEncodingProvider.Instance.GetEncoding(1252,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
    static readonly Encoding strictUnicode = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    static readonly Lazy<IReadOnlyDictionary<char, byte>> russianGlyphs = new(BuildRussianGlyphs);

    public void WriteOxt(TextWriter output, IReadOnlyDictionary<uint, string>? names = null)
    {
        foreach (var entry in Tables.SelectMany(table => table.Entries))
            if (entry.Text.AsSpan().ContainsAny('\r', '\n', '\0'))
                throw new InvalidDataException($"Label 0x{entry.Hash:X8} has a line break or NUL that OXT cannot represent.");
        WriteText(output, names);
    }

    public static GxtFile FromOxt(TextReader input)
    {
        int lineNumber = 0;
        if (ReadHeader("Version") != "4")
            throw Error("Expected GXT Version 4.");
        ushort width = ReadHeader("CharSize") switch
        {
            "8" => 8,
            "16" => 16,
            _ => throw Error("CharSize must be 8 or 16."),
        };
        bool decodeRussian = ReadBoolean("NeedDecode");
        bool singleTable = ReadBoolean("SingleFileTable");
        var tables = new List<GxtTable>();
        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (ReadLine() is { } tableLine)
        {
            string name = tableLine.Trim();
            if (name.Length is < 1 or > 8 || name is "{" or "}" || name.Any(c => c is < ' ' or > '~'))
                throw Error("A GXT table name needs one to eight ASCII characters.");
            if (!tableNames.Add(name))
                throw Error($"The table {name} appears more than once.");
            if (ReadLine()?.Trim() != "{")
                throw Error($"Expected an opening brace for table {name}.");

            var entries = new List<GxtEntry>();
            var hashes = new HashSet<uint>();
            while (true)
            {
                string line = ReadLine() ?? throw Error($"Table {name} has no closing brace.");
                if (line.Trim() == "}")
                    break;
                int separator = line.IndexOf('=');
                if (separator < 1 || line.Contains('\0') || line[..separator].Trim() is not { Length: > 0 } label)
                    throw Error("Expected a GXT label followed by '=' and its text.");
                uint hash = ParseHash(label);
                if (!hashes.Add(hash))
                    throw Error($"Duplicate GXT label 0x{hash:X8} in {name}.");
                string value = line[(separator + 1)..];
                entries.Add(new GxtEntry(hash, value.Length > 0 && value[0] is ' ' or '\t' ? value[1..] : value));
            }
            tables.Add(new GxtTable(name, entries.AsReadOnly()));
        }

        if (singleTable && (tables.Count != 1 || !IsMainTable(tables[0].Name)))
            throw Error("SingleFileTable requires one MAIN table.");
        return new GxtFile(4, width, decodeRussian, singleTable, tables.AsReadOnly());

        string? ReadLine()
        {
            while (input.ReadLine() is { } line)
            {
                lineNumber++;
                if (!string.IsNullOrWhiteSpace(line) && !line.AsSpan().TrimStart().StartsWith("//"))
                    return line;
            }
            return null;
        }

        string ReadHeader(string name)
        {
            var line = ReadLine()?.Trim();
            if (line != null && line.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                line.Length > name.Length && char.IsWhiteSpace(line[name.Length]))
                return line[(name.Length + 1)..].Trim();
            throw Error($"Expected the {name} header.");
        }

        bool ReadBoolean(string name) => bool.TryParse(ReadHeader(name), out bool value)
            ? value : throw Error($"{name} must be True or False.");

        uint ParseHash(string label)
        {
            if (!label.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return GtaHash.Joaat(label);
            if (uint.TryParse(label.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hash))
                return hash;
            throw Error("A hexadecimal GXT label needs a 32-bit hash.");
        }

        InvalidDataException Error(string message) => new($"OXT line {Math.Max(1, lineNumber)}. {message}");
    }

    public byte[] Save()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Version);
        writer.Write(CharacterBits);
        if (IsSingleTable)
        {
            writer.Write(WriteTable(Tables.Single()));
            return output.ToArray();
        }

        var tables = OrderedTables().Select(table => (table.Name, Data: WriteTable(table))).ToArray();
        writer.Write(Tabl);
        writer.Write(checked(tables.Length * 12));
        int tableOffset = checked(12 + tables.Length * 12);
        foreach (var table in tables)
        {
            WriteTableName(writer, table.Name);
            writer.Write(tableOffset);
            tableOffset = checked(tableOffset + table.Data.Length);
        }
        foreach (var table in tables)
            writer.Write(table.Data);
        return output.ToArray();
    }

    byte[] WriteTable(GxtTable table)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        using var text = new MemoryStream();
        if (!IsMainTable(table.Name))
            WriteTableName(writer, table.Name);
        writer.Write(Tkey);
        writer.Write(checked(table.Entries.Count * 8));
        foreach (var entry in table.Entries.OrderBy(entry => entry.Hash))
        {
            writer.Write(checked((uint)text.Length));
            writer.Write(entry.Hash);
            try
            {
                text.Write(EncodeText(entry.Text));
            }
            catch (Exception error) when (error is EncoderFallbackException or InvalidDataException)
            {
                throw new InvalidDataException($"GXT table {table.Name}, label 0x{entry.Hash:X8}. {error.Message}", error);
            }
        }
        writer.Write(Tdat);
        writer.Write(checked((uint)text.Length));
        text.WriteTo(output);
        return output.ToArray();
    }

    static void WriteTableName(BinaryWriter writer, string name)
    {
        Span<byte> bytes = stackalloc byte[8];
        bytes.Clear();
        Encoding.ASCII.GetBytes(name, bytes);
        writer.Write(bytes);
    }

    byte[] EncodeText(string value)
    {
        if (value.Contains('\0'))
            throw new InvalidDataException("GXT text cannot contain a NUL character.");
        if (!DecodeRussian)
            return (CharacterBits == 8 ? strictAnsi : strictUnicode).GetBytes(value + '\0');
        if (CharacterBits == 16)
        {
            string encoded = string.Create(value.Length + 1, value, static (buffer, text) =>
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char glyph = EncodeRussianWide(text[i]);
                    if (DecodeRussianWide(glyph) != text[i])
                        throw new InvalidDataException($"The character U+{(int)text[i]:X4} cannot be stored in the Russian 16-bit game font.");
                    buffer[i] = glyph;
                }
                buffer[^1] = '\0';
            });
            return strictUnicode.GetBytes(encoded);
        }
        var bytes = new byte[value.Length + 1];
        var glyphs = russianGlyphs.Value;
        for (int i = 0; i < value.Length; i++)
            if (!glyphs.TryGetValue(value[i], out bytes[i]))
                throw new InvalidDataException($"The character U+{(int)value[i]:X4} cannot be stored in the Russian 8-bit game font.");
        return bytes;
    }

    static char EncodeRussianWide(char c) => c switch
    {
        >= '\u0410' and <= '\u044F' => (char)(c - 0x382),
        '-' => '\u00CE',
        '\u00A9' => '\u0081', '\u00AB' => '\u0082', '\u00AC' => '\u0083', '\u00AE' => '\u0084', '\u00BB' => '\u0085',
        '\u0092' => '\u00CF', '\u0093' => '\u00D0', '\u0094' => '\u00D1', '\u0085' => '\u00D2', '\u00B9' => '\u00D3',
        '\u0099' => '\u00D4', '\u00B4' => '\u00F9', '\u00A3' => '\u00FA', '\u00BF' => '\u00FE',
        >= '\u0010' and <= '\u0084' or >= '\u0086' and <= '\u0091' or >= '\u0095' and <= '\u00A8' or
        '\u00AA' or >= '\u00AF' and <= '\u00B3' or >= '\u00B5' and <= '\u00B8' or '\u00BA' or >= '\u00BC' and <= '\u00BE'
            => (char)(c + 0x8000),
        _ => c,
    };

    static IReadOnlyDictionary<char, byte> BuildRussianGlyphs()
    {
        var glyphs = new Dictionary<char, byte>();
        Span<byte> encoded = stackalloc byte[2];
        encoded[1] = 0;
        for (int value = 1; value <= byte.MaxValue; value++)
        {
            encoded[0] = (byte)value;
            string glyph = ReadString(encoded, 8, decodeRussian: true);
            if (glyph.Length == 1 && glyph[0] != '\uFFFD')
                glyphs.TryAdd(glyph[0], (byte)value);
        }
        return glyphs;
    }
}
