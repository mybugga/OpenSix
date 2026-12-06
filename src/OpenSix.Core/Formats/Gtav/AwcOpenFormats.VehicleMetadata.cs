using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

public static partial class AwcOpenFormats
{
    const int Metadata5ARowSize = 12;
    const int MetadataD9RowHeader = 12;

    static void WriteMetadata5A(StringBuilder output, ReadOnlyMemory<byte>? metadata)
    {
        output.Append("\t\t\t").Append(Metadata5AProperty);
        if (metadata is not { } data)
        {
            output.Append(" null\r\n");
            return;
        }
        if (data.Length < 4 || (data.Length - 4) % Metadata5ARowSize != 0)
            throw new InvalidDataException("An AWC 0x5A descriptor contains a partial item or trailer.");

        var bytes = data.Span;
        output.Append(' ').Append(MetadataFloat(Word(bytes, bytes.Length - 4))).Append("\r\n\t\t\t{\r\n");
        for (int row = 0; row < bytes.Length - 4; row += Metadata5ARowSize)
        {
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\tItem\r\n\t\t\t\t{{\r\n\t\t\t\t\t_f0 {Word(bytes, row)}\r\n");
            output.Append("\t\t\t\t\t_f4 ").Append(MetadataFloat(Word(bytes, row + 4))).Append("\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\t_f6 {Half(bytes, row + 8)}\r\n\t\t\t\t\t_f8 {Half(bytes, row + 10)}\r\n\t\t\t\t}}\r\n");
        }
        output.Append("\t\t\t}\r\n");
    }

    static ReadOnlyMemory<byte>? ReadMetadata5A(IReadOnlyDictionary<string, OacNode> properties)
    {
        if (!properties.TryGetValue(Metadata5AProperty, out var node) || IsNullMetadata(node))
            return null;
        if (node.Fields.Length != 2)
            throw new InvalidDataException($"OAC '{Metadata5AProperty}' requires a numeric attribute.");

        var rows = node.Children ?? [];
        var data = new byte[checked(rows.Length * Metadata5ARowSize + 4)];
        for (int row = 0; row < rows.Length; row++)
        {
            var fields = ReadMetadataItem(rows[row], Metadata5AProperty, "_f0", "_f4", "_f6", "_f8");
            int offset = row * Metadata5ARowSize;
            PutWord(data, offset, ReadEventValue(fields, "_f0"));
            PutWord(data, offset + 4, ReadMetadataFloat(Value(fields, "_f4"), "_f4"));
            PutHalf(data, offset + 8, (ushort)Integer(fields, "_f6", 0, ushort.MaxValue));
            PutHalf(data, offset + 10, (ushort)Integer(fields, "_f8", 0, ushort.MaxValue));
        }
        PutWord(data, data.Length - 4, ReadMetadataFloat(node.Fields[1], Metadata5AProperty));
        return data;
    }

    static void WriteMetadataD9(StringBuilder output, ReadOnlyMemory<byte>? metadata)
    {
        output.Append("\t\t\t").Append(MetadataD9Property);
        if (metadata is not { } data)
        {
            output.Append(" null\r\n");
            return;
        }
        var bytes = data.Span;
        if (bytes.Length < 4 || Word(bytes, 0) > (bytes.Length - 4) / MetadataD9RowHeader)
            throw new InvalidDataException("An AWC 0xD9 descriptor has an invalid item count.");

        output.Append("\r\n\t\t\t{\r\n");
        int offset = 4;
        uint count = Word(bytes, 0);
        for (int row = 0; row < count; row++)
        {
            if (bytes.Length - offset < MetadataD9RowHeader || Word(bytes, offset + 4) > (bytes.Length - offset - MetadataD9RowHeader) / 4)
                throw new InvalidDataException("An AWC 0xD9 descriptor contains a partial item.");
            uint itemCount = Word(bytes, offset + 4);
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\tItem\r\n\t\t\t\t{{\r\n\t\t\t\t\tType {Word(bytes, offset)}\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\tHash 0x{Word(bytes, offset + 8):X8}\r\n\t\t\t\t\tItems\r\n\t\t\t\t\t{{\r\n");
            offset += MetadataD9RowHeader;
            for (int item = 0; item < itemCount; item++, offset += 4)
                output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\t\t{unchecked((int)Word(bytes, offset))}\r\n");
            output.Append("\t\t\t\t\t}\r\n\t\t\t\t}\r\n");
        }
        if (offset != bytes.Length)
            throw new InvalidDataException("An AWC 0xD9 descriptor has unrecognized trailing bytes.");
        output.Append("\t\t\t}\r\n");
    }

    static ReadOnlyMemory<byte>? ReadMetadataD9(IReadOnlyDictionary<string, OacNode> properties)
    {
        if (!properties.TryGetValue(MetadataD9Property, out var node) || IsNullMetadata(node))
            return null;
        if (node.Fields.Length != 1)
            throw new InvalidDataException($"OAC '{MetadataD9Property}' requires Item blocks or null.");

        var rows = node.Children ?? [];
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(rows.Length);
        foreach (var row in rows)
        {
            var fields = ReadMetadataItem(row, MetadataD9Property, "Type", "Hash", "Items");
            if (!fields.TryGetValue("Items", out var section) || section.Fields.Length != 1)
                throw new InvalidDataException($"OAC '{MetadataD9Property}' requires an Items block in every item.");
            var items = section.Children ?? [];
            writer.Write(ReadEventValue(fields, "Type"));
            writer.Write(items.Length);
            writer.Write(ReadEventValue(fields, "Hash"));
            foreach (var item in items)
            {
                if (item.Fields.Length != 1 || item.Children != null ||
                    !int.TryParse(item.Fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                    throw new InvalidDataException("OAC 0xD9 Items must contain signed 32-bit integers.");
                writer.Write(value);
            }
        }
        return data.ToArray();
    }

    static bool IsNullMetadata(OacNode node) =>
        node.Children == null && node.Fields.Length == 2 && node.Fields[1].Equals("null", StringComparison.OrdinalIgnoreCase);

    static Dictionary<string, OacNode> ReadMetadataItem(OacNode item, string property, params string[] fieldNames)
    {
        if (item.Fields.Length != 1 || !item.Fields[0].Equals("Item", StringComparison.OrdinalIgnoreCase) || item.Children == null)
            throw new InvalidDataException($"OAC '{property}' requires Item blocks.");
        return Properties(item.Children, fieldNames);
    }

    static string MetadataFloat(uint bits)
    {
        float value = BitConverter.UInt32BitsToSingle(bits);
        if (!float.IsFinite(value))
            throw new NotSupportedException("OAC metadata requires finite decimal values.");
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    static uint ReadMetadataFloat(string text, string field) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? BitConverter.SingleToUInt32Bits(value)
            : throw new InvalidDataException($"Invalid OAC floating-point metadata value for '{field}'.");
}
