using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// Writes a meta value tree as XML in OpenIV's layout: UTF-8 with a byte-order mark,
/// CR LF, two-space indent, members in offset order, OpenIV's value formats and array styles. Names that are not known
/// are written as <c>UNK_TYPE_0x…</c>/<c>UNK_MEMBER_0x…</c> (and <c>0x…</c> for values), which read back losslessly.
/// </summary>
public sealed class MetaXmlWriter(MetaFile file, MetaNames names)
{
    readonly StringBuilder output = new();
    readonly HashSet<string> fileStrings = [.. file.Strings];
    readonly Dictionary<uint, string> fileHashes = file.Strings.GroupBy(Hashing.GtaHash.Joaat).ToDictionary(g => g.Key, g => g.First());

    public static readonly UTF8Encoding Utf8WithBom = new(true);

    /// <summary>The whole document as bytes (UTF-8 with BOM).</summary>
    public byte[] WriteBytes(MetaStruct root) => [.. Utf8WithBom.GetPreamble(), .. Encoding.UTF8.GetBytes(Write(root))];

    public string Write(MetaStruct root)
    {
        output.Clear();
        output.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>\r\n");
        WriteStructElement(TypeName(root.TypeHash), root, 0, typeAttribute: false);
        return output.ToString();
    }

    // ------------------------------------------------------------------ names and text

    public string TypeName(uint hash) => names.Identifier(hash) ?? $"UNK_TYPE_0x{hash:X8}";
    string MemberName(uint hash) => names.Identifier(hash) ?? $"UNK_MEMBER_0x{hash:X8}";

    /// <summary>Hash values: a known name, then the file's own strings, else 0x + 8 hex digits; 0 is empty.</summary>
    string HashText(uint hash)
    {
        if (hash == 0)
            return "";
        return names.HashValue(hash) ?? fileHashes.GetValueOrDefault(hash) ?? $"0x{hash:X8}";
    }

    string EnumText(MetaEnumValue value)
    {
        if (value.NameHash is { } name)
            return names.Identifier(name) ?? $"0x{name:X8}";
        return value.Value.ToString(CultureInfo.InvariantCulture);
    }

    string FlagsText(MetaFlags flags)
    {
        var info = file.Schema.Enum(flags.EnumHash);
        var tokens = new List<(string Name, int Bit)>();
        int limit = flags.ExtendedWords != null ? flags.BitCount : 64;
        for (int bit = 0; bit < limit; bit++)
        {
            ulong word = flags.ExtendedWords is { } words ? words[bit / 32] >> (bit % 32) : flags.Bits >> bit;
            if ((word & 1) == 0)
                continue;
            var nameHash = info?.NameOf(bit);
            tokens.Add((nameHash is { } h ? names.Identifier(h) ?? $"0x{h:X8}" : $"BIT{bit}", bit));
        }
        // OpenIV prints flags in its hash table's order (FlagOrder), which depends only on the number of identifiers.
        if (names.FlagOrder(flags.EnumHash) is { } order)
        {
            var rank = order.Select((n, i) => (n, i)).GroupBy(p => p.n).ToDictionary(g => g.Key, g => g.First().i);
            tokens = tokens.OrderBy(t => rank.GetValueOrDefault(t.Name, int.MaxValue)).ThenBy(t => t.Bit).ToList();
        }
        else if (info is { Values.Count: > 0 })
        {
            var bitOrder = FlagOrder.For(info.Values.Count);
            var rank = bitOrder.Select((bit, i) => (bit, i)).ToDictionary(p => p.bit, p => p.i);
            tokens = tokens.OrderBy(t => rank.GetValueOrDefault(t.Bit, int.MaxValue)).ThenBy(t => t.Bit).ToList();
        }
        return string.Join(" ", tokens.Select(t => t.Name));
    }

    /// <summary>OpenIV's float text: 7 significant digits, printed with exactly 8 decimals.</summary>
    public static string FormatFloat(float value)
    {
        if (float.IsNaN(value))
            return "NaN";
        if (float.IsPositiveInfinity(value))
            return "Infinity";
        if (float.IsNegativeInfinity(value))
            return "-Infinity";
        if (value == float.MaxValue)
            return "3.40282356122255E38";
        if (value == -float.MaxValue)
            return "-3.40282356122255E38";
        double v = value;
        var general = v.ToString("G7", CultureInfo.InvariantCulture);
        if (Math.Abs(v) >= 1e7)
        {
            // Delphi's general form: no '+' and no leading zeros in the exponent.
            int e = general.IndexOf('E');
            if (e < 0)
                return general;
            var exponent = int.Parse(general[(e + 1)..], CultureInfo.InvariantCulture);
            return general[..e] + "E" + exponent.ToString(CultureInfo.InvariantCulture);
        }
        var text = double.Parse(general, CultureInfo.InvariantCulture).ToString("F8", CultureInfo.InvariantCulture);
        return text == "-0.00000000" ? "0.00000000" : text;
    }

    static string Escape(string text)
    {
        if (text.IndexOfAny(['&', '<', '>', '"']) < 0)
            return text;
        return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    void Indent(int depth) => output.Append(' ', depth * 2);

    void Empty(string name, int depth, string attributes = "")
    {
        Indent(depth);
        output.Append('<').Append(name).Append(attributes).Append("/>\r\n");
    }

    void TextElement(string name, string text, int depth)
    {
        if (text.Length == 0)
        {
            Empty(name, depth);
            return;
        }
        Indent(depth);
        output.Append('<').Append(name).Append('>').Append(Escape(text)).Append("</").Append(name).Append(">\r\n");
    }

    static string Attr(string name, string value) => $" {name}=\"{Escape(value)}\"";

    // ------------------------------------------------------------------ structures and values

    void WriteStructElement(string name, MetaStruct value, int depth, bool typeAttribute)
    {
        var attributes = typeAttribute ? Attr("type", TypeName(value.TypeHash)) : "";
        var members = value.Info.Members;
        if (members.Count == 0)
        {
            Empty(name, depth, attributes);
            return;
        }
        Indent(depth);
        output.Append('<').Append(name).Append(attributes).Append(">\r\n");
        foreach (var member in members)
            WriteMember(MemberName(member.NameHash), member, value[member], depth + 1);
        Indent(depth);
        output.Append("</").Append(name).Append(">\r\n");
    }

    void WriteMember(string name, MetaMemberInfo member, object? value, int depth)
    {
        if (value is MetaUnreadableValue unreadable)
        {
            Empty(name, depth, Attr("unreadable", unreadable.Message));
            return;
        }
        switch (member.DataType)
        {
            case MetaDataType.Bool:
                Empty(name, depth, Attr("value", (bool)value! ? "true" : "false"));
                break;
            case MetaDataType.S8 or MetaDataType.U8 or MetaDataType.S16 or MetaDataType.U16 or MetaDataType.S32 or MetaDataType.U32 or MetaDataType.S64:
                Empty(name, depth, Attr("value", IntegerText(member, (long)value!)));
                break;
            case MetaDataType.U64:
            case MetaDataType.UInt64Id:
                Empty(name, depth, Attr("value", file.IsRdr2 ? ((ulong)value!).ToString(CultureInfo.InvariantCulture) :
                    unchecked((long)(ulong)value!).ToString(CultureInfo.InvariantCulture)));
                break;
            case MetaDataType.Float or MetaDataType.Float16 or MetaDataType.ScalarV:
                Empty(name, depth, Attr("value", FormatFloat((float)value!)));
                break;
            case MetaDataType.Double:
                Empty(name, depth, Attr("value", ((double)value!).ToString("F8", CultureInfo.InvariantCulture)));
                break;
            case MetaDataType.Vec2 or MetaDataType.Vec2V:
            {
                var v = (float[])value!;
                Empty(name, depth, Attr("x", FormatFloat(v[0])) + Attr("y", FormatFloat(v[1])));
                break;
            }
            case MetaDataType.Vec3 or MetaDataType.Vec3V:
            {
                var v = (float[])value!;
                Empty(name, depth, Attr("x", FormatFloat(v[0])) + Attr("y", FormatFloat(v[1])) + Attr("z", FormatFloat(v[2])));
                break;
            }
            case MetaDataType.Vec4V:
            {
                var v = (float[])value!;
                Empty(name, depth, Attr("x", FormatFloat(v[0])) + Attr("y", FormatFloat(v[1])) + Attr("z", FormatFloat(v[2])) + Attr("w", FormatFloat(v[3])));
                break;
            }
            case MetaDataType.Mat33V or MetaDataType.Mat34V or MetaDataType.Mat44V:
                WriteLines(name, member.DataType == MetaDataType.Mat33V ? "matrix33" : member.DataType == MetaDataType.Mat34V ? "matrix34" : "matrix44",
                    Chunk((float[])value!, 4).Select(row => string.Join("\t", row.Select(FormatFloat))), depth);
                break;
            case MetaDataType.StringMember or MetaDataType.StringPointer64 or MetaDataType.AtString64:
                TextElement(name, (string?)value ?? "", depth);
                break;
            case MetaDataType.StringHash or MetaDataType.PartialStringHash or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash:
                TextElement(name, HashText(((MetaHash)value!).Value), depth);
                break;
            case MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32:
                TextElement(name, EnumText((MetaEnumValue)value!), depth);
                break;
            case MetaDataType.Bitset8 or MetaDataType.Bitset16 or MetaDataType.Bitset32 or MetaDataType.InlineBitset:
                TextElement(name, FlagsText((MetaFlags)value!), depth);
                break;
            case MetaDataType.Struct:
                WriteStructElement(name, (MetaStruct)value!, depth, typeAttribute: false);
                break;
            case MetaDataType.Pointer64:
                if (value is MetaStruct target)
                    WriteStructElement(name, target, depth, typeAttribute: true);
                else
                    Empty(name, depth, Attr("type", "NULL"));
                break;
            case MetaDataType.AtArray64 or MetaDataType.AtArray64_32BitIdx or MetaDataType.AtFixedArray or MetaDataType.ArrayMember:
                WriteArray(name, member, (List<object?>?)value ?? [], depth, fixedSize: member.DataType is MetaDataType.AtFixedArray or MetaDataType.ArrayMember);
                break;
            case MetaDataType.ArrayPointer64WithCount:
                if (value is byte[] bytes && bytes.Length > 0)
                    WriteLines(name, "TEMP_BINARY_BYTES_32_IN_LINE",
                        bytes.Chunk(32).Select(line => string.Concat(line.Select(b => $"0x{b:X2} "))), depth);
                else
                    Empty(name, depth);
                break;
            case MetaDataType.AtBinaryMap64 when file.IsRdr2:
                WriteMap(name, (List<MetaMapEntry>?)value ?? [], depth);
                break;
            default:
                Empty(name, depth); // not representable in XML (kept as is when saving)
                break;
        }
    }

    void WriteMap(string name, List<MetaMapEntry> items, int depth)
    {
        if (items.Count == 0)
        {
            Empty(name, depth);
            return;
        }
        Indent(depth);
        output.Append('<').Append(name).Append(">\r\n");
        foreach (var item in items)
        {
            Indent(depth + 1);
            output.Append("<Item>\r\n");
            WriteMember("Key", item.KeyMember!, item.Key, depth + 2);
            WriteMember("Value", item.ValueMember!, item.Value, depth + 2);
            Indent(depth + 1);
            output.Append("</Item>\r\n");
        }
        Indent(depth);
        output.Append("</").Append(name).Append(">\r\n");
    }

    static IEnumerable<float[]> Chunk(float[] values, int size) => values.Chunk(size);

    string IntegerText(MetaMemberInfo member, long value) =>
        member.IsColor ? $"0x{(uint)value:X8}" : value.ToString(CultureInfo.InvariantCulture);

    void WriteLines(string name, string content, IEnumerable<string> lines, int depth)
    {
        Indent(depth);
        output.Append('<').Append(name).Append(Attr("content", content)).Append(">\r\n");
        foreach (var line in lines)
        {
            Indent(depth + 1);
            output.Append(line).Append("\r\n");
        }
        Indent(depth);
        output.Append("</").Append(name).Append(">\r\n");
    }

    /// <summary>Which of OpenIV's three array styles an element type uses (§4.5).</summary>
    enum ArrayStyle { TextItems, Content, FullItems }

    static (ArrayStyle Style, string? Content) StyleOf(MetaDataType element) => element switch
    {
        MetaDataType.StringPointer64 or MetaDataType.AtString64 or MetaDataType.StringHash or MetaDataType.PartialStringHash
            or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash or MetaDataType.StringMember
            or MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32 => (ArrayStyle.TextItems, null),
        MetaDataType.S8 or MetaDataType.U8 => (ArrayStyle.Content, "char_array"),
        MetaDataType.S16 or MetaDataType.U16 => (ArrayStyle.Content, "short_array"),
        MetaDataType.S32 or MetaDataType.U32 => (ArrayStyle.Content, "int_array"),
        MetaDataType.S64 or MetaDataType.U64 or MetaDataType.UInt64Id => (ArrayStyle.Content, "int64_array"),
        MetaDataType.Float16 or MetaDataType.Float => (ArrayStyle.Content, "float_array"),
        MetaDataType.Double => (ArrayStyle.Content, "double_array"),
        MetaDataType.Vec2 => (ArrayStyle.Content, "vector2_array"),
        MetaDataType.Vec2V => (ArrayStyle.Content, "vec2v_array"),
        MetaDataType.Vec3 or MetaDataType.Vec3V => (ArrayStyle.Content, "vector3_array"),
        MetaDataType.Vec4V => (ArrayStyle.Content, "vector4_array"),
        _ => (ArrayStyle.FullItems, null),
    };

    void WriteArray(string name, MetaMemberInfo member, List<object?> items, int depth, bool fixedSize)
    {
        var element = member.Element!;
        if (items.Count == 0 && !fixedSize)
        {
            Empty(name, depth);
            return;
        }
        var (style, content) = StyleOf(element.DataType);
        switch (style)
        {
            case ArrayStyle.Content:
                WriteLines(name, content!, items.Select(item => ElementLine(element, item)), depth);
                break;
            case ArrayStyle.TextItems:
                Indent(depth);
                output.Append('<').Append(name).Append(">\r\n");
                foreach (var item in items)
                {
                    var text = element.DataType switch
                    {
                        MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32 => EnumText((MetaEnumValue)item!),
                        MetaDataType.StringPointer64 or MetaDataType.AtString64 or MetaDataType.StringMember => (string?)item ?? "",
                        _ => HashText(((MetaHash)item!).Value),
                    };
                    TextElement("Item", text, depth + 1);
                }
                Indent(depth);
                output.Append("</").Append(name).Append(">\r\n");
                break;
            default:
                Indent(depth);
                output.Append('<').Append(name).Append(">\r\n");
                foreach (var item in items)
                    WriteMember("Item", element, item, depth + 1);
                Indent(depth);
                output.Append("</").Append(name).Append(">\r\n");
                break;
        }
    }

    string ElementLine(MetaMemberInfo element, object? item) => item switch
    {
        float f => FormatFloat(f),
        float[] v => string.Join("\t", v.Select(FormatFloat)),
        long l => IntegerText(element, l),
        ulong u => file.IsRdr2 ? u.ToString(CultureInfo.InvariantCulture) : unchecked((long)u).ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("F8", CultureInfo.InvariantCulture),
        _ => "",
    };
}
