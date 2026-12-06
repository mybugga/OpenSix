using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Rdr2;

/// <summary>A localized Red Dead Redemption 2 text table and its openFormats representation.</summary>
public sealed class YldbFile
{
    /// <summary>The RSC8 object version of fwTextAsset, which OpenIV's loader requires.</summary>
    public const byte ResourceVersion = 5;

    /// <summary>The header of OpenIV's RDR2 text openFormats document: resource version 5, format version 40.</summary>
    public const string OpenFormatsVersion = "Version 5 40";

    static readonly StringComparer LabelOrder = StringComparer.Create(CultureInfo.InvariantCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    // RDR2's own map sizes, from the table in RDR2.exe 1.0.1491.50. A map grows to the next size when its entry
    // count reaches its slot count.
    static readonly int[] BucketCounts =
        [11, 29, 53, 103, 211, 409, 647, 821, 1031, 1291, 1627, 2053, 2591, 3251, 4099, 5167, 6521, 8209, 10331,
         13007, 16411, 20663, 26017, 32771, 41299, 52021, 65537, 82571, 104033, 131101, 165161, 208067, 262147,
         330287, 416147, 524309, 660563, 832291, 1048583, 1321139, 1664543, 2097169];

    const int RootSize = 0x30;
    const int FieldSize = 0x20;
    const int NodeSize = 0x18;

    public IReadOnlyList<(uint Hash, string Text)> Entries { get; }

    YldbFile(IReadOnlyList<(uint Hash, string Text)> entries) => Entries = entries;

    /// <summary>Creates a table from label hashes and text. Labels must be unique and text cannot contain NUL.</summary>
    public YldbFile(IEnumerable<(uint Hash, string Text)> entries) : this(Validate(entries))
    {
    }

    static List<(uint Hash, string Text)> Validate(IEnumerable<(uint Hash, string Text)> entries)
    {
        var list = entries.ToList();
        var seen = new HashSet<uint>();
        foreach (var (hash, text) in list)
        {
            if (!seen.Add(hash))
                throw new InvalidDataException($"Duplicate label 0x{hash:X8}.");
            if (text.Contains('\0'))
                throw new InvalidDataException($"Label 0x{hash:X8} contains a NUL character.");
        }
        return list;
    }

    public static YldbFile Load(Rsc8Resource resource)
    {
        ReadOnlySpan<byte> root = resource.Resolve(Rsc8Resource.VirtualBase, 0x24);
        ulong bucketArray = BinaryPrimitives.ReadUInt64LittleEndian(root[0x10..]);
        uint bucketCount = BinaryPrimitives.ReadUInt32LittleEndian(root[0x18..]);
        uint itemCount = BinaryPrimitives.ReadUInt32LittleEndian(root[0x20..]);
        if (bucketCount * 8L > resource.VirtualSize || itemCount * 24L > resource.VirtualSize)
            throw new InvalidDataException("The YLDB text index does not fit in the resource.");
        ReadOnlySpan<byte> buckets = bucketCount == 0 ? [] : resource.Resolve(bucketArray, (int)bucketCount * 8);
        var result = new List<(uint Hash, string Text)>((int)itemCount);
        var visited = new HashSet<ulong>();
        for (int slot = 0; slot < buckets.Length; slot += 8)
        {
            ulong node = BinaryPrimitives.ReadUInt64LittleEndian(buckets[slot..]);
            while (node != 0)
            {
                if (result.Count == itemCount || !visited.Add(node))
                    throw new InvalidDataException("The YLDB text index contains extra or repeated entries.");
                ReadOnlySpan<byte> row = resource.Resolve(node, 24);
                uint hash = BinaryPrimitives.ReadUInt32LittleEndian(row);
                ulong value = BinaryPrimitives.ReadUInt64LittleEndian(row[8..]);
                ReadOnlySpan<byte> field = resource.Resolve(value, 28);
                ulong stringPointer = BinaryPrimitives.ReadUInt64LittleEndian(field[16..]);
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(field[24..]);
                if (length > int.MaxValue)
                    throw new InvalidDataException("A YLDB string is too large.");
                ReadOnlySpan<byte> text = length == 0 ? [] : resource.Resolve(stringPointer, (int)length);
                if (!text.IsEmpty && text[^1] == 0)
                    text = text[..^1];
                result.Add((hash, Encoding.UTF8.GetString(text)));
                node = BinaryPrimitives.ReadUInt64LittleEndian(row[16..]);
            }
        }
        if (result.Count != itemCount)
            throw new InvalidDataException("The YLDB text index is incomplete.");
        return new YldbFile((IReadOnlyList<(uint Hash, string Text)>)result);
    }

    /// <summary>
    /// Writes the table as an unencrypted RSC8 version 5 resource laid out as stock RDR2 tables are. The labels are
    /// inserted in reverse entry order into a map that starts with 11 slots and grows to the next RDR2 size when it
    /// fills. Each label adds its field, text and map node, and every outgrown slot array stays in the resource.
    /// The payload uses Oodle when the game's library is given and DEFLATE otherwise.
    /// </summary>
    public byte[] Save(string? oodleLibrary = null)
    {
        if (Entries.Count >= BucketCounts[^1])
            throw new InvalidDataException($"A YLDB text table can hold at most {BucketCounts[^1] - 1:N0} labels.");

        var builder = new Rsc8Builder();
        var root = builder.Add(new byte[RootSize]);
        int sizeIndex = 0;
        var slots = new List<(Rsc8Builder.Block Node, uint Hash)>?[BucketCounts[0]];
        var slotArray = builder.Add(new byte[BucketCounts[0] * 8]);
        int count = 0;
        for (int index = Entries.Count - 1; index >= 0; index--)
        {
            var (hash, text) = Entries[index];
            if (text.Contains('\0'))
                throw new InvalidDataException($"Label 0x{hash:X8} contains a NUL character.");
            var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
            Encoding.UTF8.GetBytes(text, bytes);
            var field = builder.Add(new byte[FieldSize]);
            var value = builder.Add(bytes);
            builder.Pointer(field, 0x10, value);
            BinaryPrimitives.WriteInt32LittleEndian(field.Data.AsSpan(0x18), bytes.Length);

            if (++count >= BucketCounts[sizeIndex])
            {
                // Rehash slot by slot, moving each chain from its head onto the front of its new slot.
                int grown = BucketCounts[++sizeIndex];
                var moved = new List<(Rsc8Builder.Block Node, uint Hash)>?[grown];
                foreach (var chain in slots)
                    foreach (var item in chain ?? [])
                        (moved[(int)(item.Hash % (uint)grown)] ??= []).Insert(0, item);
                slots = moved;
                slotArray = builder.Add(new byte[grown * 8]);
            }

            var node = builder.Add(new byte[NodeSize]);
            BinaryPrimitives.WriteUInt32LittleEndian(node.Data, hash);
            builder.Pointer(node, 0x08, field);
            (slots[(int)(hash % (uint)slots.Length)] ??= []).Insert(0, (node, hash));
        }
        for (int slot = 0; slot < slots.Length; slot++)
        {
            if (slots[slot] is not { } chain)
                continue;
            builder.Pointer(slotArray, slot * 8, chain[0].Node);
            for (int link = 1; link < chain.Count; link++)
                builder.Pointer(chain[link - 1].Node, 0x10, chain[link].Node);
        }

        var pageMap = builder.AddPageMap();
        builder.Pointer(root, 0x08, pageMap);
        builder.Pointer(root, 0x10, slotArray);
        BinaryPrimitives.WriteInt32LittleEndian(root.Data.AsSpan(0x18), slots.Length);
        BinaryPrimitives.WriteInt32LittleEndian(root.Data.AsSpan(0x20), count);
        root.Data[0x27] = 1; // The map may grow, as in every stock table.
        return builder.Build(ResourceVersion, oodleLibrary);
    }

    /// <summary>OpenIV's text view: "label = text" followed by a blank line, sorted naturally by label.</summary>
    public string ToText(Func<uint, string?>? resolveName = null)
    {
        var output = new StringBuilder();
        foreach (var (label, text) in Labelled(entry => resolveName?.Invoke(entry.Hash)))
            output.Append(label).Append(" = ").Append(text).AppendLine().AppendLine();
        return output.ToString();
    }

    /// <summary>
    /// Reads the text view back: one "label = text" per line, labels as names or 0x hashes, blank lines ignored.
    /// The space after the equals sign separates the label, and the rest of the line is the text.
    /// </summary>
    public static YldbFile FromText(string document)
    {
        var entries = new List<(uint, string)>();
        var hashes = new HashSet<uint>();
        int lineNumber = 0;
        using var reader = new StringReader(document);
        while (reader.ReadLine() is { } raw)
        {
            string line = ++lineNumber == 1 ? raw.TrimStart('﻿') : raw;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            entries.Add(ParseEntry(line, lineNumber, hashes));
        }
        return new YldbFile(entries);
    }

    /// <summary>
    /// Exports OpenIV's openFormats text document (CRDR3TextFileExportWorker): the version line and a block of
    /// "label = text" lines sorted naturally by label. Names are used when they hash back to their label.
    /// </summary>
    public string ToOpenFormats(Func<uint, string?>? resolveName = null)
    {
        var document = new StringBuilder(OpenFormatsVersion).Append("\r\n{\r\n");
        foreach (var (label, text) in Labelled(entry => SafeName(entry.Hash, resolveName?.Invoke(entry.Hash))))
        {
            if (text.AsSpan().ContainsAny('\r', '\n', '\0'))
                throw new InvalidDataException($"Label {label} has a line break or NUL that openFormats text cannot represent.");
            document.Append('\t').Append(label).Append(" = ").Append(text).Append("\r\n");
        }
        return document.Append("}\r\n").ToString();
    }

    /// <summary>Imports a Version 5 40 openFormats text document (CRDR3TextFileImportWorker) with named or 0x labels.</summary>
    public static YldbFile FromOpenFormats(string document)
    {
        using var reader = new StringReader(document);
        int lineNumber = 0;
        var version = ReadLine()?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (version is not [var keyword, "5", "40"] || !keyword.Equals("Version", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected the RDR2 text header '{OpenFormatsVersion}'.");
        if (ReadLine()?.Trim() != "{")
            throw new InvalidDataException($"Missing opening brace on line {lineNumber}.");

        var entries = new List<(uint, string)>();
        var hashes = new HashSet<uint>();
        while (ReadLine() is { } line)
        {
            if (line.Trim() == "}")
            {
                if (ReadLine() != null)
                    throw new InvalidDataException($"Unexpected content after the text block on line {lineNumber}.");
                return new YldbFile(entries);
            }
            entries.Add(ParseEntry(line, lineNumber, hashes));
        }
        throw new InvalidDataException("The text block is missing its closing brace.");

        string? ReadLine()
        {
            while (reader.ReadLine() is { } line)
            {
                if (++lineNumber == 1)
                    line = line.TrimStart('﻿');
                if (!string.IsNullOrWhiteSpace(line))
                    return line;
            }
            return null;
        }
    }

    /// <summary>The name shown for a label, or null when it would not hash back to the same label.</summary>
    public static string? SafeName(uint hash, string? name) =>
        name is { Length: > 0 } && name.IndexOfAny(['=', '\r', '\n', '\0']) < 0 && name.Trim() == name &&
        !name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && GtaHash.JoaatUtf16(name) == hash ? name : null;

    /// <summary>The label hash OpenIV's importer computes: a 0x hexadecimal hash or the hash of a name.</summary>
    public static uint ParseLabel(ReadOnlySpan<char> label)
    {
        if (label.IsEmpty)
            throw new InvalidDataException("Missing label.");
        if (!label.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return GtaHash.JoaatUtf16(label.ToString());
        if (uint.TryParse(label[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hash))
            return hash;
        throw new InvalidDataException($"Invalid hexadecimal label '{label}'.");
    }

    static (uint Hash, string Text) ParseEntry(string line, int lineNumber, HashSet<uint> hashes)
    {
        int separator = line.IndexOf('=');
        if (separator < 0 || line.Contains('\0'))
            throw new InvalidDataException($"Expected 'label = text' on line {lineNumber}.");
        uint hash;
        try
        {
            hash = ParseLabel(line.AsSpan(0, separator).Trim());
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"{error.Message.TrimEnd('.')} on line {lineNumber}.", error);
        }
        if (!hashes.Add(hash))
            throw new InvalidDataException($"Duplicate label 0x{hash:X8} on line {lineNumber}.");
        var value = line.AsSpan(separator + 1);
        // One space or tab separates the text from '='. Further whitespace belongs to the text.
        if (!value.IsEmpty && value[0] is ' ' or '\t')
            value = value[1..];
        return (hash, value.ToString());
    }

    IEnumerable<(string Label, string Text)> Labelled(Func<(uint Hash, string Text), string?> name) =>
        Entries.Select(entry => (Label: name(entry) ?? FormattableString.Invariant($"0x{entry.Hash:X8}"), entry.Text))
            .OrderBy(entry => entry.Label, LabelOrder);
}
