using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Names for the hashes in GTA VI PSO files. Structure, member and enum value names are case-sensitive joaat hashes
/// (looked up in <see cref="MetaNames"/>); hash values are lower-case joaat (32-bit) or MurmurHash3 (64-bit) hashes,
/// which also match the file and folder names of the user's archives.
/// </summary>
public sealed class Gta6PsoNames
{
    readonly MetaNames? names;
    readonly Dictionary<uint, string> values = [];
    readonly Dictionary<ulong, string> values64 = [];

    /// <param name="names">Learned and user names.</param>
    /// <param name="paths">Archive paths (such as <see cref="Rpf9Names.Paths"/>): each folder and file name, with and
    /// without its extension, names the hash values that refer to it.</param>
    public Gta6PsoNames(MetaNames? names = null, IEnumerable<string>? paths = null)
    {
        this.names = names;
        if (paths == null)
            return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                Add(part, seen);
                int dot = part.IndexOf('.');
                if (dot > 0)
                    Add(part[..dot], seen);
            }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Rpf9Names, Gta6PsoNames> shared = [];

    /// <summary>The default names with the paths of <see cref="Rpf9Names.Shared"/>, made once for as long as that list is held.</summary>
    public static Gta6PsoNames Shared() => shared.GetValue(Rpf9Names.Shared(), paths => new Gta6PsoNames(MetaNames.LoadDefault(), paths.Paths));

    void Add(string name, HashSet<string> seen)
    {
        if (!seen.Add(name))
            return;
        values.TryAdd(GtaHash.Joaat(name), name);
        values64.TryAdd(Rpf9Names.Hash(name), name);
    }

    public string? Identifier(uint hash) => names?.Identifier(hash);
    public string? HashValue(uint hash) => names?.HashValue(hash) ?? values.GetValueOrDefault(hash);
    public string? HashValue64(ulong hash) => values64.GetValueOrDefault(hash);
}

/// <summary>A GTA VI PSO file as XML (UTF-8 with a byte-order mark), with the fields that could not be read.</summary>
public sealed record Gta6PsoDocument(byte[] Xml, IReadOnlyList<string> Issues);

/// <summary>
/// Writes a <see cref="Gta6Pso"/> as XML in the layout OpenSix uses for PSO files (members in offset order, OpenIV's
/// value formats and array styles). Maps are written as <c>Item</c>s of <c>Key</c> and <c>Value</c>. Names that are not
/// known are written as the other PSO files' are: <c>UNK_TYPE_0x…</c>, <c>UNK_MEMBER_0x…</c> and <c>0x…</c> for values (16
/// digits for 64-bit hashes). A field that cannot be read is written with an <c>unreadable</c> attribute and listed in <see cref="Gta6PsoDocument.Issues"/>.
/// </summary>
public sealed class Gta6PsoXml
{
    const int MaxDepth = 256;

    readonly Gta6Pso pso;
    readonly Gta6PsoNames names;
    readonly StringBuilder output = new();
    readonly List<string> issues = [];
    int depth;

    Gta6PsoXml(Gta6Pso pso, Gta6PsoNames names) => (this.pso, this.names) = (pso, names);

    public static Gta6PsoDocument Write(Gta6Pso pso, Gta6PsoNames names)
    {
        var writer = new Gta6PsoXml(pso, names);
        string xml = writer.WriteDocument();
        return new Gta6PsoDocument([.. MetaXmlWriter.Utf8WithBom.GetPreamble(), .. Encoding.UTF8.GetBytes(xml)], writer.issues);
    }

    /// <summary>Reads a GTA VI PSO file and writes it as XML.</summary>
    public static Gta6PsoDocument Read(byte[] data, Gta6PsoNames names) => Write(Gta6Pso.Load(data), names);

    string WriteDocument()
    {
        var root = pso.Blocks[pso.RootIndex - 1];
        var info = pso.Struct(root.TypeHash) ?? throw new InvalidDataException($"The root type 0x{root.TypeHash:X8} is not a structure.");
        output.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>\r\n");
        WriteStruct(TypeName(info.Hash), info, pso.RootIndex, 0, 0, typeAttribute: false);
        return output.ToString();
    }

    // ------------------------------------------------------------------ names and text

    string TypeName(uint hash) => names.Identifier(hash) ?? $"UNK_TYPE_0x{hash:X8}";

    string MemberName(uint hash) => names.Identifier(hash) ?? $"UNK_MEMBER_0x{hash:X8}";

    string Identifier(uint hash) => names.Identifier(hash) ?? $"0x{hash:X8}";

    string HashText(uint hash) => hash == 0 ? "" : names.HashValue(hash) ?? $"0x{hash:X8}";

    string Hash64Text(ulong hash) => hash == 0 ? "" : names.HashValue64(hash) ?? $"0x{hash:X16}";

    static string Escape(string text) => text.IndexOfAny(['&', '<', '>', '"']) < 0 ? text :
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    static string Attr(string name, string value) => $" {name}=\"{Escape(value)}\"";

    void Indent(int level) => output.Append(' ', level * 2);

    void Empty(string name, int level, string attributes = "")
    {
        Indent(level);
        output.Append('<').Append(name).Append(attributes).Append("/>\r\n");
    }

    void Text(string name, string text, int level)
    {
        if (text.Length == 0)
        {
            Empty(name, level);
            return;
        }
        Indent(level);
        output.Append('<').Append(name).Append('>').Append(Escape(text)).Append("</").Append(name).Append(">\r\n");
    }

    void Open(string name, int level, string attributes = "")
    {
        Indent(level);
        output.Append('<').Append(name).Append(attributes).Append(">\r\n");
    }

    void Close(string name, int level)
    {
        Indent(level);
        output.Append("</").Append(name).Append(">\r\n");
    }

    static string Float(float value) => MetaXmlWriter.FormatFloat(value);

    string EnumText(uint enumHash, long value) =>
        pso.Enum(enumHash)?.NameOf(value) is { } name ? Identifier(name) : value.ToString(CultureInfo.InvariantCulture);

    string FlagsText(uint enumHash, ReadOnlySpan<byte> bits)
    {
        var info = pso.Enum(enumHash);
        var tokens = new List<string>();
        for (int bit = 0; bit < bits.Length * 8; bit++)
            if ((bits[bit >> 3] >> (bit & 7) & 1) != 0)
                tokens.Add(info?.NameOf(bit) is { } name ? Identifier(name) : $"BIT{bit}");
        return string.Join(" ", tokens);
    }

    static string GuidText(ReadOnlySpan<byte> bytes) => bytes.IndexOfAnyExcept((byte)0) < 0 ? "" :
        new Guid(bytes).ToString("D").ToUpperInvariant();

    // ------------------------------------------------------------------ structures and members

    ReadOnlySpan<byte> Bytes(int block, int at, int length)
    {
        var data = pso.Block(block);
        if (at < 0 || length < 0 || at > data.Length - length)
            throw new InvalidDataException("A field extends beyond its data block.");
        return data.Slice(at, length);
    }

    void WriteStruct(string name, Gta6PsoStruct info, int block, int at, int level, bool typeAttribute)
    {
        Bytes(block, at, info.Size);
        try
        {
            if (++depth > MaxDepth)
                throw new InvalidDataException("The GTA VI PSO structures nest too deeply.");
            string attributes = typeAttribute ? Attr("type", TypeName(info.Hash)) : "";
            if (info.Members.Count == 0)
            {
                Empty(name, level, attributes);
                return;
            }
            Open(name, level, attributes);
            foreach (var member in info.Members)
            {
                int mark = output.Length;
                try
                {
                    WriteMember(MemberName(member.NameHash), member, block, at + member.Offset, level + 1);
                }
                catch (InvalidDataException error)
                {
                    // The innermost structure reports the field; its other members are still written.
                    output.Length = mark;
                    Empty(MemberName(member.NameHash), level + 1, Attr("unreadable", error.Message));
                    issues.Add($"Type {TypeName(info.Hash)}, member {MemberName(member.NameHash)}. {error.Message}");
                }
            }
            Close(name, level);
        }
        finally
        {
            depth--;
        }
    }

    void WriteMember(string name, Gta6PsoMember member, int block, int at, int level)
    {
        var d = Bytes(block, at, member.Type is Gta6PsoType.Struct or Gta6PsoType.ArrayMember or Gta6PsoType.AtFixedArray or
            Gta6PsoType.AtRangeArray ? 0 : pso.SizeOf(member));
        switch (member.Type)
        {
            case Gta6PsoType.Bool:
                Empty(name, level, Attr("value", d[0] != 0 ? "true" : "false"));
                break;
            case Gta6PsoType.S8:
                Empty(name, level, Attr("value", ((sbyte)d[0]).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.U8:
                Empty(name, level, Attr("value", d[0].ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.S16:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadInt16LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.U16:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadUInt16LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.S32:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadInt32LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.U32:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadUInt32LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.S64:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadInt64LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.U64:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadUInt64LittleEndian(d).ToString(CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.UInt64Id:
                Empty(name, level, Attr("value", $"0x{BinaryPrimitives.ReadUInt64LittleEndian(d):X16}"));
                break;
            case Gta6PsoType.HashInUInt64:
            case Gta6PsoType.StringHash:
            case Gta6PsoType.PartialStringHash:
            case Gta6PsoType.NamespacedHash:
                Text(name, HashText(BinaryPrimitives.ReadUInt32LittleEndian(d)), level);
                break;
            case Gta6PsoType.NamespacedHash64:
                Text(name, Hash64Text(BinaryPrimitives.ReadUInt64LittleEndian(d)), level);
                break;
            case Gta6PsoType.Guid:
                Empty(name, level, Attr("value", GuidText(d)));
                break;
            case Gta6PsoType.Float16:
                Empty(name, level, Attr("value", Float((float)BinaryPrimitives.ReadHalfLittleEndian(d))));
                break;
            case Gta6PsoType.Float:
            case Gta6PsoType.ScalarV:
                Empty(name, level, Attr("value", Float(BinaryPrimitives.ReadSingleLittleEndian(d))));
                break;
            case Gta6PsoType.Double:
                Empty(name, level, Attr("value", BinaryPrimitives.ReadDoubleLittleEndian(d).ToString("F8", CultureInfo.InvariantCulture)));
                break;
            case Gta6PsoType.Vec2:
            case Gta6PsoType.Vec2V:
                Empty(name, level, Vector(d, "x", "y"));
                break;
            case Gta6PsoType.Vec3:
            case Gta6PsoType.Vec3V:
                Empty(name, level, Vector(d, "x", "y", "z"));
                break;
            case Gta6PsoType.Vec4V:
                Empty(name, level, Vector(d, "x", "y", "z", "w"));
                break;
            case Gta6PsoType.Mat33V:
            case Gta6PsoType.Mat34V:
                Open(name, level, Attr("content", member.Type == Gta6PsoType.Mat33V ? "matrix33" : "matrix34"));
                for (int row = 0; row < d.Length / 16; row++)
                {
                    Indent(level + 1);
                    output.Append(FloatLine(d.Slice(row * 16, 16), 4)).Append("\r\n");
                }
                Close(name, level);
                break;
            case Gta6PsoType.StringMember:
                Text(name, Gta6Pso.CString(d), level);
                break;
            case Gta6PsoType.StringPointer:
                Text(name, pso.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(d)), level);
                break;
            case Gta6PsoType.AtString:
                Text(name, pso.AtString(d), level);
                break;
            case Gta6PsoType.Enum8:
                Text(name, EnumText(member.Extra, (sbyte)d[0]), level);
                break;
            case Gta6PsoType.Enum16:
                Text(name, EnumText(member.Extra, BinaryPrimitives.ReadInt16LittleEndian(d)), level);
                break;
            case Gta6PsoType.Enum32:
                Text(name, EnumText(member.Extra, BinaryPrimitives.ReadInt32LittleEndian(d)), level);
                break;
            case Gta6PsoType.Bitset8:
            case Gta6PsoType.Bitset16:
            case Gta6PsoType.Bitset32:
            case Gta6PsoType.InlineBitset:
                Text(name, FlagsText(member.Extra, d), level);
                break;
            case Gta6PsoType.AtBitset:
                Text(name, FlagsText(member.Extra, BitsetWords(d)), level);
                break;
            case Gta6PsoType.Struct:
            {
                var info = pso.Struct(member.Extra) ?? throw new InvalidDataException($"Unknown structure 0x{member.Extra:X8}.");
                WriteStruct(name, info, block, at, level, typeAttribute: false);
                break;
            }
            case Gta6PsoType.Pointer:
            case Gta6PsoType.OwnedPointer:
                WritePointer(name, BinaryPrimitives.ReadUInt64LittleEndian(d), level);
                break;
            case Gta6PsoType.AtArray:
                WriteList(name, Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]), level);
                break;
            case Gta6PsoType.AtArrayLarge:
                WriteList(name, Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[8..]), level);
                break;
            case Gta6PsoType.AtArray32:
            case Gta6PsoType.AtArray32Owned:
                WriteList(name, Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d), level);
                break;
            case Gta6PsoType.SmallSet:
                WriteList(name, Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]), level);
                break;
            case Gta6PsoType.PointerWithCounter:
                WriteList(name, Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d), Counter(member, block, at), level);
                break;
            case Gta6PsoType.ArrayMember:
                WriteArray(name, Gta6Pso.Element(member), block, at, (int)member.Extra, level);
                break;
            case Gta6PsoType.AtFixedArray:
            {
                var element = Gta6Pso.Element(member);
                int stride = pso.SizeOf(element);
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(block, checked(at + (int)member.Extra * stride), 4));
                if (count > member.Extra)
                    throw new InvalidDataException($"The fixed array holds {count} of {member.Extra} elements.");
                WriteArray(name, element, block, at, (int)count, level);
                break;
            }
            case Gta6PsoType.AtRangeArray:
            {
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(block, at + 4, 4));
                if (count > member.Extra)
                    throw new InvalidDataException($"The range array holds {count} of {member.Extra} elements.");
                WriteArray(name, Gta6Pso.Element(member), block, at + 8, (int)count, level);
                break;
            }
            case Gta6PsoType.BinaryMap:
                WriteBinaryMap(name, BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt16LittleEndian(d[16..]), level);
                break;
            case Gta6PsoType.OpenHashMap:
                WriteOpenMap(name, BinaryPrimitives.ReadUInt32LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), level);
                break;
            case Gta6PsoType.SwissMap:
            case Gta6PsoType.SwissSet:
                WriteSwissTable(name, member, BinaryPrimitives.ReadUInt32LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), level);
                break;
            default:
                throw new InvalidDataException($"Unsupported GTA VI PSO member type {(byte)member.Type}.");
        }
    }

    static string Vector(ReadOnlySpan<byte> d, params string[] axes)
    {
        var text = new StringBuilder();
        for (int i = 0; i < axes.Length; i++)
            text.Append(Attr(axes[i], Float(BinaryPrimitives.ReadSingleLittleEndian(d[(i * 4)..]))));
        return text.ToString();
    }

    static string FloatLine(ReadOnlySpan<byte> d, int count)
    {
        var parts = new string[count];
        for (int i = 0; i < count; i++)
            parts[i] = Float(BinaryPrimitives.ReadSingleLittleEndian(d[(i * 4)..]));
        return string.Join("\t", parts);
    }

    // {u32* words; u16 word count; u16 bit count}.
    ReadOnlySpan<byte> BitsetWords(ReadOnlySpan<byte> d)
    {
        int words = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]), bits = BinaryPrimitives.ReadUInt16LittleEndian(d[10..]);
        if (bits > words * 32)
            throw new InvalidDataException($"A bit set of {bits} bits has {words} words.");
        if (words == 0)
            return [];
        if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(d)) is not { } target)
            throw new InvalidDataException($"A bit set of {words} words has no data.");
        return Bytes(target.Block, target.Offset, words * 4);
    }

    int Counter(Gta6PsoMember member, int block, int at)
    {
        var entries = member.Owner.Entries;
        if (member.Extra >= entries.Count)
            throw new InvalidDataException("The array's counter member is missing.");
        var counter = entries[(int)member.Extra];
        var d = Bytes(block, at - member.Offset + counter.Offset, pso.SizeOf(counter));
        return counter.Type switch
        {
            Gta6PsoType.S8 => (sbyte)d[0],
            Gta6PsoType.U8 => d[0],
            Gta6PsoType.S16 => BinaryPrimitives.ReadInt16LittleEndian(d),
            Gta6PsoType.U16 => BinaryPrimitives.ReadUInt16LittleEndian(d),
            _ => (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d), int.MaxValue),
        };
    }

    void WritePointer(string name, ulong pointer, int level)
    {
        if (pso.Resolve(pointer) is not { } target)
        {
            Empty(name, level, Attr("type", "NULL"));
            return;
        }
        uint type = pso.Blocks[target.Block - 1].TypeHash;
        var info = pso.Struct(type) ?? throw new InvalidDataException($"A pointer refers to a block of type 0x{type:X} that is not a structure.");
        WriteStruct(name, info, target.Block, target.Offset, level, typeAttribute: true);
    }

    void WriteList(string name, Gta6PsoMember element, ulong pointer, long count, int level)
    {
        if (count == 0)
        {
            Empty(name, level);
            return;
        }
        if (count < 0 || pso.Resolve(pointer) is not { } target)
            throw new InvalidDataException($"An array of {count} elements has no data.");
        WriteArray(name, element, target.Block, target.Offset, checked((int)count), level);
    }

    /// <summary>Which of OpenIV's array styles an element type uses: lines of numbers, text items or full items.</summary>
    static string? ContentKind(Gta6PsoType type) => type switch
    {
        Gta6PsoType.S8 or Gta6PsoType.U8 => "char_array",
        Gta6PsoType.S16 or Gta6PsoType.U16 => "short_array",
        Gta6PsoType.S32 or Gta6PsoType.U32 => "int_array",
        Gta6PsoType.S64 or Gta6PsoType.U64 or Gta6PsoType.UInt64Id => "int64_array",
        Gta6PsoType.Float16 or Gta6PsoType.Float => "float_array",
        Gta6PsoType.Vec2 => "vector2_array",
        Gta6PsoType.Vec2V => "vec2v_array",
        Gta6PsoType.Vec3 or Gta6PsoType.Vec3V => "vector3_array",
        Gta6PsoType.Vec4V => "vector4_array",
        _ => null,
    };

    void WriteArray(string name, Gta6PsoMember element, int block, int at, int count, int level)
    {
        if (count == 0)
        {
            Empty(name, level);
            return;
        }
        int stride = pso.SizeOf(element);
        Bytes(block, at, checked(stride * count));
        if (ContentKind(element.Type) is { } content)
        {
            Open(name, level, Attr("content", content));
            for (int i = 0; i < count; i++)
            {
                Indent(level + 1);
                output.Append(NumberLine(element, Bytes(block, at + i * stride, stride))).Append("\r\n");
            }
            Close(name, level);
            return;
        }
        Open(name, level);
        for (int i = 0; i < count; i++)
            WriteMember("Item", element, block, at + i * stride, level + 1);
        Close(name, level);
    }

    static string NumberLine(Gta6PsoMember element, ReadOnlySpan<byte> d) => element.Type switch
    {
        Gta6PsoType.S8 => ((sbyte)d[0]).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.U8 => d[0].ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.S16 => BinaryPrimitives.ReadInt16LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.U16 => BinaryPrimitives.ReadUInt16LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.S32 => BinaryPrimitives.ReadInt32LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.U32 => BinaryPrimitives.ReadUInt32LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.S64 => BinaryPrimitives.ReadInt64LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.U64 => BinaryPrimitives.ReadUInt64LittleEndian(d).ToString(CultureInfo.InvariantCulture),
        Gta6PsoType.UInt64Id => $"0x{BinaryPrimitives.ReadUInt64LittleEndian(d):X16}",
        Gta6PsoType.Float16 => Float((float)BinaryPrimitives.ReadHalfLittleEndian(d)),
        Gta6PsoType.Float => Float(BinaryPrimitives.ReadSingleLittleEndian(d)),
        Gta6PsoType.Vec2 or Gta6PsoType.Vec2V => FloatLine(d, 2),
        Gta6PsoType.Vec3 or Gta6PsoType.Vec3V => FloatLine(d, 3),
        _ => FloatLine(d, 4),
    };

    // Map storage is an anonymous pair structure: its first member is the key, its second the value.
    void WriteBinaryMap(string name, ulong pointer, int count, int level)
    {
        if (count == 0)
        {
            Empty(name, level);
            return;
        }
        if (pso.Resolve(pointer) is not { } target)
            throw new InvalidDataException($"A map of {count} entries has no data.");
        var pair = PairStruct(pso.Blocks[target.Block - 1].TypeHash);
        Open(name, level);
        for (int i = 0; i < count; i++)
            WritePair(pair, target.Block, target.Offset + i * pair.Size, level + 1);
        Close(name, level);
    }

    void WriteOpenMap(string name, uint slots, uint count, ulong pointer, int level)
    {
        if (count == 0)
        {
            Empty(name, level);
            return;
        }
        if (pso.Resolve(pointer) is not { } target)
            throw new InvalidDataException($"A map of {count} entries has no data.");
        var pair = PairStruct(pso.Blocks[target.Block - 1].TypeHash);
        Bytes(target.Block, target.Offset, checked((int)slots * pair.Size));
        Open(name, level);
        int found = 0;
        for (int i = 0; i < slots; i++)
        {
            int at = target.Offset + i * pair.Size;
            if (Bytes(target.Block, at, pair.Size).IndexOfAnyExcept((byte)0) < 0)
                continue;
            WritePair(pair, target.Block, at, level + 1);
            found++;
        }
        Close(name, level);
        if (found != count)
            throw new InvalidDataException($"The map holds {found} entries, its header says {count}.");
    }

    // A group is 16 control bytes (0x80 set: empty slot) and 16 slots; the group structure describes both.
    void WriteSwissTable(string name, Gta6PsoMember member, uint groups, uint count, ulong pointer, int level)
    {
        if (count == 0)
        {
            Empty(name, level);
            return;
        }
        var (slot, used) = pso.SwissTableSlots(pointer, groups);
        var pair = member.Type == Gta6PsoType.SwissMap ? PairStruct(slot.Extra) : null;
        Open(name, level);
        foreach (var (block, at) in used)
        {
            if (pair != null)
                WritePair(pair, block, at, level + 1);
            else
                WriteMember("Item", slot, block, at, level + 1);
        }
        Close(name, level);
        if (used.Count != count)
            throw new InvalidDataException($"The table holds {used.Count} entries, its header says {count}.");
    }

    Gta6PsoStruct PairStruct(uint hash) => pso.Struct(hash) is { Members.Count: 2 } pair ? pair :
        throw new InvalidDataException($"The map's storage type 0x{hash:X} is not a key/value pair.");

    void WritePair(Gta6PsoStruct pair, int block, int at, int level)
    {
        Open("Item", level);
        WriteMember("Key", pair.Members[0], block, at + pair.Members[0].Offset, level + 1);
        WriteMember("Value", pair.Members[1], block, at + pair.Members[1].Offset, level + 1);
        Close("Item", level);
    }
}
