using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

public static partial class AwcOpenFormats
{
    static readonly string[] Metadata2BFields = ["_f0", "_f4", "_f8", "_fC", "_f10", "_f14", "_f18", "_f1C", "_f20"];

    static void WriteMetadata2B(StringBuilder output, ReadOnlyMemory<byte>? metadata)
    {
        output.Append("\t\t\t").Append(Metadata2BProperty);
        if (metadata is not { } data)
        {
            output.Append(" null\r\n");
            return;
        }
        const int rowLength = 36;
        if (data.Length % rowLength != 0)
            throw new InvalidDataException("An AWC 0x2B descriptor contains a partial item.");

        output.Append("\r\n\t\t\t{\r\n");
        for (int row = 0; row < data.Length; row += rowLength)
        {
            output.Append("\t\t\t\tItem\r\n\t\t\t\t{\r\n");
            for (int field = 0; field < Metadata2BFields.Length; field++)
            {
                uint word = Word(data.Span, row + field * 4);
                string value = field is < 2 or 8 ? word.ToString(CultureInfo.InvariantCulture) : MetadataFloat(word);
                output.Append("\t\t\t\t\t").Append(Metadata2BFields[field]).Append(' ').Append(value).Append("\r\n");
            }
            output.Append("\t\t\t\t}\r\n");
        }
        output.Append("\t\t\t}\r\n");
    }

    static ReadOnlyMemory<byte>? ReadMetadata2B(IReadOnlyDictionary<string, OacNode> properties)
    {
        if (!properties.TryGetValue(Metadata2BProperty, out var node) || IsNullMetadata(node))
            return null;
        if (node.Fields.Length != 1)
            throw new InvalidDataException($"OAC '{Metadata2BProperty}' requires Item blocks or null.");

        const int rowLength = 36;
        var rows = node.Children ?? [];
        var data = new byte[checked(rows.Length * rowLength)];
        for (int row = 0; row < rows.Length; row++)
        {
            var fields = ReadMetadataItem(rows[row], Metadata2BProperty, Metadata2BFields);
            for (int field = 0; field < Metadata2BFields.Length; field++)
            {
                string name = Metadata2BFields[field];
                uint word = field is < 2 or 8 ? ReadEventValue(fields, name) : ReadMetadataFloat(Value(fields, name), name);
                PutWord(data, row * rowLength + field * 4, word);
            }
        }
        return data;
    }

    static ReadOnlyMemory<byte>? ReadClip(IReadOnlyDictionary<string, OacNode> fields, string folder, bool maxPayne3)
    {
        string property = maxPayne3 ? "Anim" : "AnimClip";
        if (!fields.ContainsKey(property))
            return null;
        string reference = Value(fields, property);
        if (reference.Equals("null", StringComparison.OrdinalIgnoreCase))
            return null;
        return File.ReadAllBytes(OtdFile.ResolveSibling(folder, reference, maxPayne3 ? ".wan" : ".yclip"));
    }

    static bool ReadMaxPayneMarker(IReadOnlyDictionary<string, OacNode> fields)
    {
        if (!fields.ContainsKey("UnknownData_3E"))
            return false;
        return Value(fields, "UnknownData_3E").ToLowerInvariant() switch
        {
            "true" => true,
            "null" or "false" => false,
            _ => throw new InvalidDataException("OAC 'UnknownData_3E' requires true or null."),
        };
    }

    static void WriteEvents(StringBuilder output, ReadOnlyMemory<byte>? events)
    {
        if (events is not { } data)
        {
            output.Append("\t\t\tEvents null\r\n");
            return;
        }
        if (data.Length % 16 != 0)
            throw new InvalidDataException("An AWC event descriptor contains a partial event.");
        output.Append("\t\t\tEvents\r\n\t\t\t{\r\n");
        var rows = data.Span;
        for (int offset = 0; offset < rows.Length; offset += 16)
        {
            output.Append("\t\t\t\tEvent\r\n\t\t\t\t{\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\tEventTypeHash 0x{Word(rows, offset):X8}\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\tParameterHash 0x{Word(rows, offset + 4):X8}\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\tTimestamp {Word(rows, offset + 8)}\r\n");
            output.Append(CultureInfo.InvariantCulture, $"\t\t\t\t\tFlags 0x{Word(rows, offset + 12):X8}\r\n\t\t\t\t}}\r\n");
        }
        output.Append("\t\t\t}\r\n");
    }

    static ReadOnlyMemory<byte>? ReadEvents(IReadOnlyDictionary<string, OacNode> properties)
    {
        if (!properties.TryGetValue("Events", out var events))
            return null;
        if (events.Children == null && events.Fields.Length == 2 && events.Fields[1].Equals("null", StringComparison.OrdinalIgnoreCase))
            return null;
        if (events.Fields.Length != 1 || events.Children is not { } rows)
            throw new InvalidDataException("OAC 'Events' requires an Event block or null.");

        var data = new byte[rows.Length * 16];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Fields.Length != 1 || !row.Fields[0].Equals("Event", StringComparison.OrdinalIgnoreCase) || row.Children == null)
                throw new InvalidDataException("OAC event descriptors contain Event blocks.");
            var fields = Properties(row.Children, "EventTypeHash", "ParameterHash", "Timestamp", "Flags");
            int offset = i * 16;
            PutWord(data, offset, ReadEventValue(fields, "EventTypeHash"));
            PutWord(data, offset + 4, ReadEventValue(fields, "ParameterHash"));
            PutWord(data, offset + 8, ReadEventValue(fields, "Timestamp"));
            PutWord(data, offset + 12, ReadEventValue(fields, "Flags"));
        }
        return data;
    }

    static uint ReadEventValue(IReadOnlyDictionary<string, OacNode> fields, string name)
    {
        string text = Value(fields, name);
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex ? text.AsSpan(2) : text.AsSpan(), hex ? NumberStyles.HexNumber : NumberStyles.None,
            CultureInfo.InvariantCulture, out uint value) ? value : throw new InvalidDataException($"Invalid OAC event value for '{name}'.");
    }
}
