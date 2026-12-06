using System.Globalization;
using System.Xml;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// Reads meta XML back into a value tree, following the schema of the file being edited
///. Missing members keep zero values, unknown elements are ignored, and every hash text
/// that isn't a 0x number is collected in <see cref="Strings"/> (they name the hashes in the saved file).
/// </summary>
public sealed class MetaXmlReader(MetaSchema schema)
{
    /// <summary>Hash texts seen while reading: (text, true for "final" hash strings).</summary>
    public List<(string Text, bool Final)> Strings { get; } = [];

    public MetaStruct Read(XmlDocument document)
    {
        var root = document.DocumentElement ?? throw new InvalidDataException("The XML has no root element.");
        uint hash = NameHash(root.Name, "UNK_TYPE_0x");
        var info = schema.Struct(hash) ?? throw new InvalidDataException($"<{root.Name}> is not a type of this file.");
        return ReadStruct(info, root);
    }

    /// <summary>The hash an element or type name stands for: UNK_…_0x12345678 forms are taken literally.</summary>
    static uint NameHash(string name, string unknownPrefix)
    {
        foreach (var prefix in new[] { unknownPrefix, "UNK_TYPE_0x", "UNK_MEMBER_0x" })
            if (name.StartsWith(prefix, StringComparison.Ordinal) && name.Length == prefix.Length + 8
                && uint.TryParse(name.AsSpan(prefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash))
                return hash;
        return GtaHash.JoaatCaseSensitive(name);
    }

    MetaStruct ReadStruct(MetaStructInfo info, XmlElement element)
    {
        var result = new MetaStruct(info);
        var children = element.ChildNodes.OfType<XmlElement>().ToList();
        foreach (var member in info.Members)
        {
            var child = children.FirstOrDefault(c => NameHash(c.Name, "UNK_MEMBER_0x") == member.NameHash);
            result[member] = child == null ? DefaultValue(member) : ReadValue(member, child);
        }
        return result;
    }

    static InvalidDataException Invalid(XmlElement element, string what) => new($"<{element.Name}>: {what}");

    static string RequiredAttribute(XmlElement element, string name) =>
        element.GetAttributeNode(name)?.Value ?? throw Invalid(element, $"the {name} attribute is missing.");

    object? DefaultValue(MetaMemberInfo member) => member.DataType switch
    {
        MetaDataType.Bool => false,
        MetaDataType.S8 or MetaDataType.U8 or MetaDataType.S16 or MetaDataType.U16 or MetaDataType.S32 or MetaDataType.U32 or MetaDataType.S64 => 0L,
        MetaDataType.U64 => 0UL,
        MetaDataType.Float or MetaDataType.Float16 or MetaDataType.ScalarV => 0f,
        MetaDataType.Double => 0d,
        MetaDataType.Vec2 or MetaDataType.Vec2V => new float[2],
        MetaDataType.Vec3 or MetaDataType.Vec3V => new float[3],
        MetaDataType.Vec4V => new float[4],
        MetaDataType.Mat33V => new float[12],
        MetaDataType.Mat34V or MetaDataType.Mat44V => new float[16],
        MetaDataType.StringMember or MetaDataType.StringPointer64 or MetaDataType.AtString64 => "",
        MetaDataType.StringHash or MetaDataType.PartialStringHash or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash => new MetaHash(0),
        MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32 => DefaultEnum(member),
        MetaDataType.Bitset8 or MetaDataType.Bitset16 or MetaDataType.Bitset32 => new MetaFlags(0, BitsetEnum(member), member.Count),
        MetaDataType.Struct => DefaultStruct(member.ReferenceHash),
        MetaDataType.AtArray64 or MetaDataType.AtArray64_32BitIdx => new List<object?>(),
        MetaDataType.AtFixedArray or MetaDataType.ArrayMember => Enumerable.Range(0, member.Count).Select(_ => DefaultValue(member.Element!)).ToList(),
        _ => null,
    };

    MetaStruct DefaultStruct(uint hash)
    {
        var info = schema.Struct(hash) ?? throw new InvalidDataException($"Unknown structure 0x{hash:X8}.");
        var result = new MetaStruct(info);
        foreach (var member in info.Members)
            result[member] = DefaultValue(member);
        return result;
    }

    MetaEnumValue DefaultEnum(MetaMemberInfo member)
    {
        var info = schema.Enum(member.ReferenceHash);
        return info is { Values.Count: > 0 } ? new MetaEnumValue(info.Values[0].NameHash, info.Values[0].Value) : new MetaEnumValue(null, 0);
    }

    static uint BitsetEnum(MetaMemberInfo member) => member.ReferenceHash != 0 ? member.ReferenceHash : member.Element?.ReferenceHash ?? 0;

    object? ReadValue(MetaMemberInfo member, XmlElement element)
    {
        switch (member.DataType)
        {
            case MetaDataType.Bool:
                return ParseBool(element, RequiredAttribute(element, "value"));
            case MetaDataType.S8 or MetaDataType.U8 or MetaDataType.S16 or MetaDataType.U16 or MetaDataType.S32 or MetaDataType.U32 or MetaDataType.S64:
                return ParseInteger(element, member.DataType, RequiredAttribute(element, "value"));
            case MetaDataType.U64:
                return unchecked((ulong)ParseInteger(element, MetaDataType.S64, RequiredAttribute(element, "value")));
            case MetaDataType.Float or MetaDataType.Float16 or MetaDataType.ScalarV:
                return ParseFloat(element, RequiredAttribute(element, "value"));
            case MetaDataType.Double:
                return (double)ParseFloat(element, RequiredAttribute(element, "value"));
            case MetaDataType.Vec2 or MetaDataType.Vec2V:
                return Vector(element, "x", "y");
            case MetaDataType.Vec3 or MetaDataType.Vec3V:
                return Vector(element, "x", "y", "z");
            case MetaDataType.Vec4V:
                return Vector(element, "x", "y", "z", "w");
            case MetaDataType.Mat33V or MetaDataType.Mat34V or MetaDataType.Mat44V:
            {
                int count = member.DataType == MetaDataType.Mat33V ? 12 : 16;
                var values = Lines(element).SelectMany(l => l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)).Select(t => ParseFloat(element, t)).ToArray();
                return values.Length == count ? values : throw Invalid(element, $"a matrix needs {count} numbers.");
            }
            case MetaDataType.StringMember or MetaDataType.StringPointer64 or MetaDataType.AtString64:
                return element.InnerText;
            case MetaDataType.StringHash or MetaDataType.PartialStringHash or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash:
                return new MetaHash(HashFromText(element.InnerText, final: member.ParserType == (byte)PsoParserType.String && member.Subtype == 8));
            case MetaDataType.Enum8 or MetaDataType.Enum16 or MetaDataType.Enum32:
                return EnumFromText(member, element.InnerText.Trim());
            case MetaDataType.Bitset8 or MetaDataType.Bitset16 or MetaDataType.Bitset32:
                return FlagsFromText(member, element);
            case MetaDataType.Struct:
                return ReadStruct(schema.Struct(member.ReferenceHash) ?? throw Invalid(element, "unknown structure type."), element);
            case MetaDataType.Pointer64:
            {
                var type = RequiredAttribute(element, "type");
                if (type == "NULL")
                    return null;
                var info = schema.Struct(NameHash(type, "UNK_TYPE_0x")) ?? throw Invalid(element, $"type \"{type}\" is not a type of this file.");
                return ReadStruct(info, element);
            }
            case MetaDataType.AtArray64 or MetaDataType.AtArray64_32BitIdx or MetaDataType.AtFixedArray or MetaDataType.ArrayMember:
                return ReadArray(member, element);
            case MetaDataType.ArrayPointer64WithCount:
            {
                var tokens = Lines(element).SelectMany(l => l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
                return tokens.Select(t => (byte)ParseInteger(element, MetaDataType.U8, t)).ToArray();
            }
            default:
                return null;
        }
    }

    static IEnumerable<string> Lines(XmlElement element) =>
        element.InnerText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0);

    float[] Vector(XmlElement element, params string[] attributes) =>
        attributes.Select(a => ParseFloat(element, RequiredAttribute(element, a))).ToArray();

    List<object?> ReadArray(MetaMemberInfo member, XmlElement element)
    {
        var elementInfo = member.Element ?? throw Invalid(element, "the array has no element description.");
        bool fixedSize = member.DataType is MetaDataType.AtFixedArray or MetaDataType.ArrayMember;
        var items = new List<object?>();
        bool content = elementInfo.DataType is MetaDataType.S8 or MetaDataType.U8 or MetaDataType.S16 or MetaDataType.U16 or MetaDataType.S32
            or MetaDataType.U32 or MetaDataType.S64 or MetaDataType.U64 or MetaDataType.Float16 or MetaDataType.Float or MetaDataType.Double
            or MetaDataType.Vec2 or MetaDataType.Vec2V or MetaDataType.Vec3 or MetaDataType.Vec3V or MetaDataType.Vec4V;
        if (content)
        {
            if (element.HasChildNodes && element.GetAttributeNode("content") == null && Lines(element).Any())
                throw Invalid(element, "the content attribute is missing.");
            foreach (var line in Lines(element))
            {
                var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                object value = elementInfo.DataType switch
                {
                    MetaDataType.Float or MetaDataType.Float16 => ParseFloat(element, parts[0]),
                    MetaDataType.Double => (double)ParseFloat(element, parts[0]),
                    MetaDataType.Vec2 or MetaDataType.Vec2V => Floats(element, parts, 2),
                    MetaDataType.Vec3 or MetaDataType.Vec3V => Floats(element, parts, 3),
                    MetaDataType.Vec4V => Floats(element, parts, 4),
                    MetaDataType.U64 => unchecked((ulong)ParseInteger(element, MetaDataType.S64, parts[0])),
                    _ => ParseInteger(element, elementInfo.DataType, parts[0]),
                };
                items.Add(value);
            }
        }
        else
        {
            foreach (var item in element.ChildNodes.OfType<XmlElement>().Where(e => e.Name == "Item"))
                items.Add(ReadValue(elementInfo, item));
        }
        if (fixedSize)
        {
            if (items.Count > member.Count)
                items.RemoveRange(member.Count, items.Count - member.Count);
            while (items.Count < member.Count)
                items.Add(DefaultValue(elementInfo));
        }
        return items;
    }

    float[] Floats(XmlElement element, string[] parts, int count) =>
        parts.Length == count ? parts.Select(p => ParseFloat(element, p)).ToArray() : throw Invalid(element, $"each line needs {count} numbers.");

    uint HashFromText(string text, bool final)
    {
        if (text.Length == 0)
            return 0;
        if (text.Length == 10 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash))
            return hash;
        Strings.Add((text, final));
        return GtaHash.Joaat(text);
    }

    MetaEnumValue EnumFromText(MetaMemberInfo member, string text)
    {
        var info = schema.Enum(member.ReferenceHash);
        if (text.Length == 10 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint nameHash))
            return new MetaEnumValue(nameHash, info?.ValueOf(nameHash) ?? 0);
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
            return new MetaEnumValue(info?.NameOf(raw), raw);
        uint hash = GtaHash.JoaatCaseSensitive(text);
        if (info?.ValueOf(hash) is { } value)
            return new MetaEnumValue(hash, value);
        // An unknown identifier is ignored, as in OpenIV: the member keeps its default.
        return DefaultEnum(member);
    }

    MetaFlags FlagsFromText(MetaMemberInfo member, XmlElement element)
    {
        uint enumHash = BitsetEnum(member);
        var info = schema.Enum(enumHash);
        ulong bits = 0;
        foreach (var token in element.InnerText.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int bit;
            if (token.StartsWith("BIT", StringComparison.Ordinal) && int.TryParse(token.AsSpan(3), out int b))
                bit = b;
            else
            {
                uint nameHash = token.Length == 10 && token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                                && uint.TryParse(token.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h)
                    ? h
                    : GtaHash.JoaatCaseSensitive(token);
                bit = info?.ValueOf(nameHash) ?? throw Invalid(element, $"unknown flag \"{token}\".");
            }
            if (bit is < 0 or > 63)
                throw Invalid(element, $"flag \"{token}\" is out of range.");
            bits |= 1UL << bit;
        }
        return new MetaFlags(bits, enumHash, member.Count);
    }

    static bool ParseBool(XmlElement element, string text)
    {
        text = text.Trim();
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
            return false;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number))
            return number != 0;
        throw Invalid(element, $"\"{text}\" is not a boolean.");
    }

    /// <summary>Delphi integer syntax: optional sign, decimal, $hex or 0x hex; must fit the member's range.</summary>
    static long ParseInteger(XmlElement element, MetaDataType type, string text)
    {
        text = text.Trim();
        bool negative = text.StartsWith('-');
        var digits = negative || text.StartsWith('+') ? text[1..] : text;
        long value;
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || digits.StartsWith('$'))
        {
            var hex = digits.StartsWith('$') ? digits[1..] : digits[2..];
            if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong u))
                throw Invalid(element, $"\"{text}\" is not a number.");
            value = unchecked((long)u);
        }
        else if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            throw Invalid(element, $"\"{text}\" is not a number.");
        }
        if (negative)
            value = -value;
        var (min, max) = type switch
        {
            MetaDataType.S8 => (sbyte.MinValue, sbyte.MaxValue),
            MetaDataType.U8 => (0L, byte.MaxValue),
            MetaDataType.S16 => (short.MinValue, short.MaxValue),
            MetaDataType.U16 => (0L, ushort.MaxValue),
            MetaDataType.S32 => (int.MinValue, int.MaxValue),
            MetaDataType.U32 => (int.MinValue, uint.MaxValue),
            _ => (long.MinValue, long.MaxValue),
        };
        if (value < min || value > max)
            throw Invalid(element, $"{text} is out of range.");
        return type == MetaDataType.U32 ? (long)unchecked((uint)value) : value;
    }

    static float ParseFloat(XmlElement element, string text)
    {
        text = text.Trim();
        switch (text.ToUpperInvariant())
        {
            case "NAN":
                return float.NaN;
            case "INFINITY" or "INF":
                return float.PositiveInfinity;
            case "-INFINITY" or "-INF":
                return float.NegativeInfinity;
            case "3.40282356122255E38":
                return float.MaxValue;
            case "-3.40282356122255E38":
                return -float.MaxValue;
        }
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
            return value;
        throw Invalid(element, $"\"{text}\" is not a number.");
    }
}
