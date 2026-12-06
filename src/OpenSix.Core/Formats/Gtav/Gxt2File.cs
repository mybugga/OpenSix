using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// GTA V PC text table (.gxt2) and its openFormats representation (.oxt).
/// </summary>
public sealed class Gxt2File
{
    const uint Magic = 0x47585432; // "2TXG"
    const string OxtVersion = "Version 2 30";

    public List<(uint Hash, string Text)> Entries { get; } = [];

    public static bool IsGxt2(ReadOnlySpan<byte> data) => data.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Magic;

    public static Gxt2File Load(byte[] data)
    {
        if (!IsGxt2(data))
            throw new InvalidDataException("Not a GXT2 text table.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (count < 0 || 8L + count * 8L > data.Length)
            throw new InvalidDataException("GXT2 entry table is truncated.");
        var file = new Gxt2File();
        for (int i = 0; i < count; i++)
        {
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + i * 8));
            int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12 + i * 8));
            if (offset < 0 || offset >= data.Length)
                throw new InvalidDataException($"GXT2 entry {i} points outside the file.");
            int end = Array.IndexOf(data, (byte)0, offset);
            file.Entries.Add((hash, Encoding.UTF8.GetString(data, offset, (end < 0 ? data.Length : end) - offset)));
        }
        return file;
    }

    /// <summary>Writes the PC GXT2 layout with its index sorted by unsigned label hash.</summary>
    public byte[] Save()
    {
        var entries = SortedEntries();
        int dataHeader = checked(8 + entries.Length * 8);
        int stringsOffset = checked(dataHeader + 8);
        int size = stringsOffset;
        foreach (var (hash, text) in entries)
        {
            if (text.Contains('\0'))
                throw new InvalidDataException($"GXT2 label 0x{hash:X8} contains a NUL character.");
            size = checked(size + Encoding.UTF8.GetByteCount(text) + 1);
        }

        var data = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), entries.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(dataHeader), Magic);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(dataHeader + 4), size);
        int offset = stringsOffset;
        for (int i = 0; i < entries.Length; i++)
        {
            var (hash, text) = entries[i];
            int entryOffset = 8 + i * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(entryOffset), hash);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(entryOffset + 4), offset);
            offset += Encoding.UTF8.GetBytes(text, data.AsSpan(offset)) + 1;
        }
        return data;
    }

    /// <summary>Exports the table as an openFormats OXT document with numeric labels.</summary>
    public string ToOxt()
    {
        var document = new StringBuilder(OxtVersion).Append("\r\n{\r\n");
        foreach (var (hash, text) in SortedEntries())
        {
            if (text.AsSpan().ContainsAny('\r', '\n', '\0'))
                throw new InvalidDataException($"Label 0x{hash:X8} has a line break or NUL that OXT cannot represent.");
            document.Append("\t0x").Append(hash.ToString("X8", CultureInfo.InvariantCulture))
                .Append(" = ").Append(text).Append("\r\n");
        }
        return document.Append("}\r\n").ToString();
    }

    /// <summary>Imports a Version 2 30 OXT with named or numerical labels.</summary>
    public static Gxt2File FromOxt(string document)
    {
        using var reader = new StringReader(document);
        int lineNumber = 0;
        var version = ReadLine()?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (version is not [var keyword, "2", "30"] || !keyword.Equals("Version", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected the OXT header '{OxtVersion}'.");
        if (ReadLine()?.Trim() != "{")
            throw new InvalidDataException($"Missing opening brace on OXT line {lineNumber}.");

        var file = new Gxt2File();
        var hashes = new HashSet<uint>();
        while (ReadLine() is { } line)
        {
            if (line.Trim() == "}")
            {
                if (ReadLine() != null)
                    throw new InvalidDataException($"Unexpected content after the OXT block on line {lineNumber}.");
                return file;
            }

            int separator = line.IndexOf('=');
            if (separator < 0 || line.Contains('\0'))
                throw new InvalidDataException($"Invalid key-value entry on OXT line {lineNumber}.");
            var label = line.AsSpan(0, separator).Trim();
            uint hash = ParseOxtLabel(label, lineNumber);
            if (!hashes.Add(hash))
                throw new InvalidDataException($"Duplicate OXT label 0x{hash:X8} on line {lineNumber}.");

            var value = line.AsSpan(separator + 1);
            // The first space separates the value from '='. Further whitespace belongs to the text.
            if (!value.IsEmpty && value[0] is ' ' or '\t')
                value = value[1..];
            file.Entries.Add((hash, value.ToString()));
        }
        throw new InvalidDataException("The OXT block is missing its closing brace.");

        string? ReadLine()
        {
            while (reader.ReadLine() is { } line)
            {
                if (++lineNumber == 1)
                    line = line.TrimStart('\uFEFF');
                if (!string.IsNullOrWhiteSpace(line))
                    return line;
            }
            return null;
        }
    }

    (uint Hash, string Text)[] SortedEntries()
    {
        var entries = Entries.OrderBy(entry => entry.Hash).ToArray();
        for (int i = 1; i < entries.Length; i++)
        {
            if (entries[i].Hash == entries[i - 1].Hash)
                throw new InvalidDataException($"Duplicate GXT2 label 0x{entries[i].Hash:X8}.");
        }
        return entries;
    }

    static uint ParseOxtLabel(ReadOnlySpan<char> label, int lineNumber)
    {
        if (label.IsEmpty)
            throw new InvalidDataException($"Missing label on OXT line {lineNumber}.");
        if (label.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (uint.TryParse(label[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint numericHash))
                return numericHash;
            throw new InvalidDataException($"Invalid hexadecimal label on OXT line {lineNumber}.");
        }

        // openFormats label hashing works over UTF-16 code units with ASCII-only case folding.
        uint hash = 0;
        foreach (char codeUnit in label)
        {
            hash += codeUnit is >= 'A' and <= 'Z' ? (uint)(codeUnit + 'a' - 'A') : codeUnit;
            hash += hash << 10;
            hash ^= hash >> 6;
        }
        hash += hash << 3;
        hash ^= hash >> 11;
        return hash + (hash << 15);
    }

    /// <summary>One "0xHASH = text" line per entry, the way text tables are usually shown.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        foreach (var (hash, text) in Entries)
            sb.Append("0x").Append(hash.ToString("X8")).Append(" = ").Append(text.Replace("\n", "\\n")).AppendLine();
        return sb.ToString();
    }

    /// <summary>Exports a raw text listing with a blank line after each label and value.</summary>
    /// <param name="sortByLabel">
    /// Order by the shown label, ordinal, as OpenIV's text viewer does: unnamed "0x…" labels come first, then names.
    /// </param>
    public string ToRawText(Func<uint, string?>? resolveLabel = null, bool sortByLabel = false)
    {
        var labelled = Entries.Select(entry => (Label: resolveLabel?.Invoke(entry.Hash) ?? FormattableString.Invariant($"0x{entry.Hash:X8}"),
            entry.Text));
        if (sortByLabel)
            labelled = labelled.OrderBy(entry => entry.Label, StringComparer.Ordinal);
        var output = new StringBuilder();
        foreach (var (label, text) in labelled)
            output.Append(label).Append(" = ").Append(text).Append("\r\n\r\n");
        return output.ToString();
    }

    /// <summary>
    /// Reads the raw text listing back: one "label = text" per line, labels as 0x hashes or names, blank lines ignored.
    /// </summary>
    public static Gxt2File FromRawText(string document)
    {
        var file = new Gxt2File();
        var hashes = new HashSet<uint>();
        int lineNumber = 0;
        using var reader = new StringReader(document);
        while (reader.ReadLine() is { } raw)
        {
            string line = ++lineNumber == 1 ? raw.TrimStart('\uFEFF') : raw;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            int separator = line.IndexOf('=');
            if (separator < 0 || line.Contains('\0'))
                throw new InvalidDataException($"Expected 'label = text' on line {lineNumber}.");
            uint hash = ParseOxtLabel(line.AsSpan(0, separator).Trim(), lineNumber);
            if (!hashes.Add(hash))
                throw new InvalidDataException($"Duplicate label 0x{hash:X8} on line {lineNumber}.");
            var value = line.AsSpan(separator + 1);
            if (!value.IsEmpty && value[0] is ' ' or '\t')
                value = value[1..];
            file.Entries.Add((hash, value.ToString()));
        }
        return file;
    }
}
