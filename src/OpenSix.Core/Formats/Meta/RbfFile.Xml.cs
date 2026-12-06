using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OpenSix.Core.Formats.Meta;

public static partial class RbfFile
{
    const int MaximumDepth = 256;
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    sealed class SourceElement
    {
        public Dictionary<string, SourceValue> Attributes { get; } = new(StringComparer.Ordinal);
        public List<SourceElement> Children { get; } = [];
        public List<SourceValue> DataBlocks { get; } = [];
    }

    readonly record struct SourceValue(int Type, int Offset, int Length);
    readonly record struct Patch(SourceValue Value, byte[] Data);

    /// <summary>Updates existing attributes and data blocks without retyping unchanged source values.</summary>
    public static byte[] EditXml(byte[] original, string xml)
    {
        var source = new SourceElement();
        var baseline = ParseXml(ReadXml(original, source));
        var edited = ParseXml(xml);
        var patches = new List<Patch>();
        CollectPatches(source, baseline, edited, original, patches);
        if (patches.Count == 0)
            return original.ToArray();

        using var output = new MemoryStream();
        int offset = 0;
        // Apply replacements to the original layout so name IDs and untouched binary values stay intact.
        foreach (var patch in patches.OrderBy(patch => patch.Value.Offset))
        {
            output.Write(original.AsSpan(offset, patch.Value.Offset - offset));
            output.Write(patch.Data);
            offset = patch.Value.Offset + patch.Value.Length;
        }
        output.Write(original.AsSpan(offset));
        return output.ToArray();
    }

    /// <summary>Builds a Max Payne 3 RBF0 file from an OpenIV-style CUT XML document.</summary>
    public static byte[] FromXml(string xml)
    {
        var root = ParseXml(xml);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("RBF0"u8);
        WriteElement(writer, root, new Dictionary<string, int>(StringComparer.Ordinal), depth: 0);
        return output.ToArray();
    }

    static XElement ParseXml(string xml)
    {
        try
        {
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new InvalidDataException("The RBF XML has no root element.");
        }
        catch (XmlException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    static void CollectPatches(SourceElement source, XElement baseline, XElement edited, byte[] original, List<Patch> patches)
    {
        if (baseline.Name != edited.Name || edited.Attributes().Count() != source.Attributes.Count)
            throw StructureError(baseline);
        var children = edited.Elements().ToArray();
        if (children.Length != source.Children.Count)
            throw StructureError(baseline);

        string? content = (string?)baseline.Attribute("content");
        if (source.DataBlocks.Count != 0 && content != (string?)edited.Attribute("content"))
            throw new InvalidDataException($"Cannot change the data type of {baseline.Name} in an existing RBF.");

        foreach (var (name, field) in source.Attributes)
        {
            string oldValue = baseline.Attribute(name)!.Value;
            string value = edited.Attribute(name)?.Value ?? throw StructureError(baseline);
            if (value == oldValue)
                continue;
            byte[] replacement = field.Type is 2 or 3
                ? WriteBooleanId(original.AsSpan(field.Offset, field.Length), ParseBoolean(value))
                : Encode(writer => WriteValue(writer, field.Type, value));
            patches.Add(new Patch(field, replacement));
        }

        string text = DataText(edited);
        if (text != DataText(baseline))
        {
            if (source.DataBlocks.Count != 1)
                throw new InvalidDataException($"{baseline.Name} needs exactly one original data block to edit its text.");
            var block = source.DataBlocks[0];
            byte[] replacement;
            if (content is "float_array" or "matrix34")
            {
                string[] previousValues = SplitValues(DataText(baseline));
                string[] newValues = SplitValues(text);
                int sourceSize = block.Length - sizeof(int);
                if (sourceSize != previousValues.Length * sizeof(float) || newValues.Length != previousValues.Length)
                    throw new InvalidDataException($"Keep the original number of float values when editing {baseline.Name}.");
                replacement = original.AsSpan(block.Offset + sizeof(int), sourceSize).ToArray();
                for (int i = 0; i < newValues.Length; i++)
                    if (newValues[i] != previousValues[i])
                        BinaryPrimitives.WriteSingleLittleEndian(replacement.AsSpan(i * sizeof(float)), ParseFloat(newValues[i]));
            }
            else
            {
                int stride = content switch { "short_array" => sizeof(short), "int_array" => sizeof(int), _ => 1 };
                if ((block.Length - sizeof(int)) % stride != 0)
                    throw new InvalidDataException($"The original data block in {baseline.Name} is not aligned to its element type.");
                replacement = WriteData(content, text);
                if (content == "ascii")
                {
                    int trailing = block.Offset + block.Length;
                    while (trailing > block.Offset + sizeof(int) && original[trailing - 1] == 0)
                        trailing--;
                    Array.Resize(ref replacement, replacement.Length + block.Offset + block.Length - trailing);
                }
            }
            patches.Add(new Patch(block, Encode(writer => { writer.Write(replacement.Length); writer.Write(replacement); })));
        }

        int index = 0;
        foreach (var child in baseline.Elements())
        {
            CollectPatches(source.Children[index], child, children[index], original, patches);
            index++;
        }
    }

    static InvalidDataException StructureError(XElement element) => new(
        $"The structure of {element.Name} changed. Edit existing values, or import the changed document as CUT XML.");

    static byte[] WriteBooleanId(ReadOnlySpan<byte> original, bool value)
    {
        byte[] result = original.ToArray();
        uint type = value ? 2u : 3u;
        if (result.Length == 6)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), (BinaryPrimitives.ReadUInt32LittleEndian(original[2..]) & 0x0FFFFFFF) | (type << 28));
        else
            BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)((BinaryPrimitives.ReadUInt16LittleEndian(original) & 0x0FFFu) | (type << 12)));
        return result;
    }

    static void WriteElement(BinaryWriter writer, XElement element, Dictionary<string, int> names, int depth)
    {
        if (depth >= MaximumDepth)
            throw new InvalidDataException("The RBF element nesting is too deep.");
        if (element.Name.Namespace != XNamespace.None || element.Attributes().Any(attribute => attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None))
            throw new InvalidDataException("RBF XML names cannot use namespaces.");

        var attributes = element.Attributes().Select(attribute =>
            (Name: attribute.Name.LocalName, Value: attribute.Value, Type: InferType(attribute.Name.LocalName, attribute.Value))).ToArray();
        string text = DataText(element);
        var children = element.Elements().ToArray();
        int kind = 0;
        if (children.Length == 0 && text.Length == 0)
        {
            if (attributes is [{ Name: "value", Type: 1 or 4 }] || (depth != 0 && attributes is [{ Name: "value", Type: 2 or 3 }]))
                kind = attributes[0].Type;
            else if (depth != 0 && attributes is [{ Name: "x", Type: 4 }, { Name: "y", Type: 4 }, { Name: "z", Type: 4 }])
                kind = 5;
        }

        WriteId(writer, names, kind, element.Name.LocalName);
        if (kind != 0)
        {
            foreach (var attribute in attributes)
                WriteValue(writer, attribute.Type, attribute.Value);
            return;
        }

        writer.Write(0u);
        writer.Write(checked((ushort)attributes.Length));
        foreach (var attribute in attributes)
        {
            WriteId(writer, names, attribute.Type, attribute.Name);
            WriteValue(writer, attribute.Type, attribute.Value);
        }
        if (text.Length != 0)
        {
            byte[] data = WriteData((string?)element.Attribute("content"), text);
            writer.Write((ushort)0xFFFD);
            writer.Write(data.Length);
            writer.Write(data);
        }
        foreach (var child in children)
            WriteElement(writer, child, names, depth + 1);
        writer.Write((ushort)0xFFFF);
    }

    static void WriteId(BinaryWriter writer, Dictionary<string, int> names, int type, string name)
    {
        bool first = !names.TryGetValue(name, out int index);
        if (first)
        {
            index = names.Count;
            if (index > ushort.MaxValue)
                throw new InvalidDataException("The RBF file has too many different names.");
            names.Add(name, index);
        }
        if (index <= 0xFFF)
            writer.Write((ushort)((type << 12) | index));
        else
        {
            writer.Write((ushort)0xFFFE);
            writer.Write(((uint)type << 28) | (uint)index);
        }
        if (first)
            WriteAnsiString(writer, name);
    }

    static int InferType(string name, string value)
    {
        if (name.ToLowerInvariant() is not ("value" or "x" or "y" or "z" or "w"))
            return 6;
        if (bool.TryParse(value, out bool boolean))
            return boolean ? 2 : 3;
        if (value.StartsWith("HEX_FLOAT:", StringComparison.OrdinalIgnoreCase) ||
            (value.IndexOfAny(['.', 'E', 'e']) >= 0 && float.TryParse(value, NumberStyles.Float, Invariant, out _)))
            return 4;
        string integer = value.Trim().TrimStart('+', '-');
        return integer.Length > 0 && integer.All(char.IsAsciiDigit) ? 1 : 6;
    }

    static void WriteValue(BinaryWriter writer, int type, string value)
    {
        switch (type)
        {
            case 1: writer.Write(ParseInt(value)); break;
            case 4: writer.Write(ParseFloat(value)); break;
            case 6: WriteAnsiString(writer, value); break;
        }
    }

    static string DataText(XElement element)
    {
        bool hasChild = false;
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            if (node is XElement)
                hasChild = true;
            else if (node is XText value && (!hasChild || string.IsNullOrWhiteSpace(value.Value)))
                text.Append(value.Value);
            else
                throw new InvalidDataException($"Cannot represent mixed XML content in {element.Name}.");
        }
        return text.ToString().Trim();
    }

    static byte[] WriteData(string? kind, string text)
    {
        if (kind == "ascii")
            return EncodeAnsi(text);
        var values = SplitValues(text);
        return kind switch
        {
            "char_array" => Encode(writer => { foreach (string value in values) writer.Write(checked((byte)ParseInt(value))); }),
            "short_array" => Encode(writer => { foreach (string value in values) writer.Write(checked((short)ParseInt(value))); }),
            "int_array" => Encode(writer => { foreach (string value in values) writer.Write(ParseInt(value)); }),
            "float_array" => Encode(writer => { foreach (string value in values) writer.Write(ParseFloat(value)); }),
            _ => throw new InvalidDataException($"RBF data content '{kind ?? "(unspecified)"}' cannot be written."),
        };
    }

    static string[] SplitValues(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static int ParseInt(string value) => int.TryParse(value, NumberStyles.Integer, Invariant, out int result)
        ? result : throw new InvalidDataException($"'{value}' is not a 32-bit RBF integer.");

    static bool ParseBoolean(string value) => bool.TryParse(value, out bool result)
        ? result : throw new InvalidDataException($"'{value}' is not an RBF boolean.");

    static float ParseFloat(string value)
    {
        if (value.StartsWith("HEX_FLOAT:0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(value.AsSpan(12), NumberStyles.AllowHexSpecifier, Invariant, out uint bits))
            return BitConverter.Int32BitsToSingle((int)bits);
        if (float.TryParse(value, NumberStyles.Float, Invariant, out float result) && float.IsFinite(result))
            return result;
        throw new InvalidDataException($"'{value}' is not a supported RBF float.");
    }

    static void WriteAnsiString(BinaryWriter writer, string value)
    {
        byte[] bytes = EncodeAnsi(value);
        writer.Write(checked((ushort)bytes.Length));
        writer.Write(bytes);
    }

    static byte[] EncodeAnsi(string value)
    {
        var encoding = Encoding.GetEncoding(Packages.OivPackage.AnsiEncoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try
        {
            return encoding.GetBytes(value);
        }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException("The RBF text contains characters outside its Windows code page.", error);
        }
    }

    static byte[] Encode(Action<BinaryWriter> write)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        write(writer);
        return output.ToArray();
    }
}
