using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Meta;

/// <summary>
/// RBF0 binary XML, converted to XML text in OpenIV's layout. For GTA V, OpenIV shows these
/// files read-only, and so does OpenSix. GTA VI writes a variant: the magic is followed by <c>FB FF</c> and a 16-bit
/// version, and integer and float elements hold 64-bit values (an <c>s64</c>, a <c>double</c>); it is read, not edited.
/// </summary>
public static partial class RbfFile
{
    public static bool IsRbf(ReadOnlySpan<byte> data) => data.Length > 4 && data[..4].SequenceEqual("RBF0"u8);

    // GTA VI's variant marker after the magic.
    const ushort WideHeader = 0xFFFB;

    sealed class Reader
    {
        readonly byte[] data;
        int position = 4;
        readonly List<string> names = [];
        public readonly StringBuilder Output = new();
        /// <summary>Whether this is GTA VI's variant, whose integer and float elements are 64-bit.</summary>
        public readonly bool Wide;

        public Reader(byte[] data)
        {
            this.data = data;
            if (data.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) == WideHeader)
            {
                Wide = true;
                position = 8;
            }
        }

        ushort U16()
        {
            var v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
            position += 2;
            return v;
        }

        uint U32()
        {
            var v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
            position += 4;
            return v;
        }

        float F32() => BitConverter.Int32BitsToSingle((int)U32());

        string Ansi(int length)
        {
            var s = Packages.OivPackage.AnsiEncoding.GetString(data, position, length);
            position += length;
            return s;
        }

        /// <summary>A node id: its type (high bits) and name; a name index equal to the names read so far introduces a new name.</summary>
        public (int Type, int Special, string Name) NodeId()
        {
            ushort id = U16();
            if (id is 0xFFFC or 0xFFFD or 0xFFFF)
                return (15, id, "");
            int type, index;
            if (id == 0xFFFE)
            {
                uint extended = U32();
                type = (int)(extended >> 28);
                index = (int)(extended & 0xFFFF);
            }
            else
            {
                type = id >> 12;
                index = id & 0xFFF;
            }
            if (index == names.Count)
                names.Add(Ansi(U16()));
            else if (index > names.Count)
                throw new InvalidDataException("RBF name index out of order.");
            return (type, 0, names[index]);
        }

        static string Escape(string text) =>
            text.IndexOfAny(['&', '<', '>', '"']) < 0 ? text : text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

        public void Element(int type, string name, int depth, SourceElement? source = null, int idOffset = 4)
        {
            if (depth >= MaximumDepth)
                throw new InvalidDataException("The RBF element nesting is too deep.");
            var indent = new string(' ', depth * 2);
            switch (type)
            {
                case 1 when Wide:
                    Output.Append(indent).Append('<').Append(name).Append(" value=\"")
                        .Append(BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(position)).ToString(CultureInfo.InvariantCulture)).Append("\"/>\r\n");
                    position += sizeof(long);
                    return;
                case 4 when Wide:
                    Output.Append(indent).Append('<').Append(name).Append(" value=\"")
                        .Append(BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(position)).ToString("R", CultureInfo.InvariantCulture)).Append("\"/>\r\n");
                    position += sizeof(double);
                    return;
                case 1:
                    source?.Attributes.Add("value", new SourceValue(type, position, sizeof(int)));
                    Output.Append(indent).Append('<').Append(name).Append(" value=\"").Append(((int)U32()).ToString(CultureInfo.InvariantCulture)).Append("\"/>\r\n");
                    return;
                case 2:
                case 3:
                    source?.Attributes.Add("value", ReadBooleanId(type, idOffset));
                    Output.Append(indent).Append('<').Append(name).Append(" value=\"").Append(type == 2 ? "true" : "false").Append("\"/>\r\n");
                    return;
                case 4:
                    source?.Attributes.Add("value", new SourceValue(type, position, sizeof(float)));
                    Output.Append(indent).Append('<').Append(name).Append(" value=\"").Append(MetaXmlWriter.FormatFloat(F32())).Append("\"/>\r\n");
                    return;
                case 5:
                {
                    source?.Attributes.Add("x", new SourceValue(4, position, sizeof(float)));
                    source?.Attributes.Add("y", new SourceValue(4, position + sizeof(float), sizeof(float)));
                    source?.Attributes.Add("z", new SourceValue(4, position + 2 * sizeof(float), sizeof(float)));
                    float x = F32(), y = F32(), z = F32();
                    Output.Append(indent).Append('<').Append(name)
                        .Append(" x=\"").Append(MetaXmlWriter.FormatFloat(x)).Append('"')
                        .Append(" y=\"").Append(MetaXmlWriter.FormatFloat(y)).Append('"')
                        .Append(" z=\"").Append(MetaXmlWriter.FormatFloat(z)).Append("\"/>\r\n");
                    return;
                }
                case 0:
                    break;
                default:
                    throw new InvalidDataException($"Unknown RBF element type {type}.");
            }

            var attributes = new StringBuilder();
            string? content = null;
            U32(); // 4 bytes before the attribute count (zero in game files)
            int count = U16();
            for (int i = 0; i < count; i++)
            {
                int attributeId = position;
                var (attributeType, _, attributeName) = NodeId();
                int attributeStart = position;
                string value = attributeType switch
                {
                    1 => ((int)U32()).ToString(CultureInfo.InvariantCulture),
                    2 => "true",
                    3 => "false",
                    4 => MetaXmlWriter.FormatFloat(F32()),
                    6 => Ansi(U16()),
                    _ => throw new InvalidDataException($"Unknown RBF attribute type {attributeType}."),
                };
                source?.Attributes.Add(attributeName, attributeType is 2 or 3
                    ? ReadBooleanId(attributeType, attributeId)
                    : new SourceValue(attributeType, attributeStart, position - attributeStart));
                if (attributeName == "content")
                    content = value;
                attributes.Append(' ').Append(attributeName).Append("=\"").Append(Escape(value)).Append('"');
            }

            var saved = Output.Length;
            var blockData = new MemoryStream();
            while (true)
            {
                int childId = position;
                var (childType, special, childName) = NodeId();
                if (special == 0xFFFF)
                    break;
                if (special == 0xFFFD)
                {
                    int blockStart = position;
                    int length = checked((int)U32());
                    blockData.Write(data, position, length);
                    position += length;
                    source?.DataBlocks.Add(new SourceValue(0, blockStart, position - blockStart));
                    continue;
                }
                if (special == 0xFFFC)
                    throw new InvalidDataException("RBF comments are not supported.");
                var child = source != null ? new SourceElement() : null;
                if (child != null)
                    source!.Children.Add(child);
                Element(childType, childName, depth + 1, child, childId);
            }
            var childText = Output.ToString(saved, Output.Length - saved);
            Output.Length = saved;

            var dataLines = blockData.Length > 0 ? DataLines(content, blockData.ToArray()) : null;
            if (childText.Length == 0 && dataLines == null)
            {
                Output.Append(indent).Append('<').Append(name).Append(attributes).Append("/>\r\n");
                return;
            }
            Output.Append(indent).Append('<').Append(name).Append(attributes).Append(">\r\n");
            if (dataLines != null)
                foreach (var line in dataLines)
                    Output.Append(indent).Append("  ").Append(line).Append("\r\n");
            Output.Append(childText);
            Output.Append(indent).Append("</").Append(name).Append(">\r\n");
        }

        SourceValue ReadBooleanId(int type, int offset) => new(type, offset,
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)) == 0xFFFE ? 6 : 2);

        /// <summary>An element's data block, printed by its content attribute.</summary>
        static IEnumerable<string> DataLines(string? content, byte[] block)
        {
            switch (content)
            {
                case "char_array":
                    return block.Select(b => b.ToString(CultureInfo.InvariantCulture));
                case "short_array":
                    return Enumerable.Range(0, block.Length / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(i * 2)).ToString(CultureInfo.InvariantCulture));
                case "int_array":
                    return Enumerable.Range(0, block.Length / 4).Select(i => BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(i * 4)).ToString(CultureInfo.InvariantCulture));
                case "float_array":
                    return Enumerable.Range(0, block.Length / 4).Select(i => MetaXmlWriter.FormatFloat(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(i * 4)))));
                case "matrix34":
                    return Enumerable.Range(0, block.Length / 12).Select(row => string.Join("\t", Enumerable.Range(0, 3).Select(c =>
                        MetaXmlWriter.FormatFloat(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(row * 12 + c * 4)))))));
                case "vector2_array":
                    return Enumerable.Range(0, block.Length / 8).Select(row => string.Join("\t", Enumerable.Range(0, 2).Select(c =>
                        MetaXmlWriter.FormatFloat(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(row * 8 + c * 4)))))));
                default:
                    return [Escape(Packages.OivPackage.AnsiEncoding.GetString(block).TrimEnd('\0'))];
            }
        }
    }

    /// <summary>The file as XML text (with declaration, two-space indent, CR LF).</summary>
    public static string ToXml(byte[] data) => ReadXml(data, null);

    static string ReadXml(byte[] data, SourceElement? source)
    {
        if (!IsRbf(data))
            throw new InvalidDataException("Not an RBF0 file.");
        var reader = new Reader(data);
        if (reader.Wide && source != null)
            throw new InvalidDataException("GTA VI RBF files can't be edited.");
        reader.Output.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>\r\n");
        var (type, special, name) = reader.NodeId();
        if (special != 0 || type is not (0 or 1 or 4))
            throw new InvalidDataException("The RBF root is not an element.");
        reader.Element(type, name, 0, source);
        return reader.Output.ToString();
    }

}
