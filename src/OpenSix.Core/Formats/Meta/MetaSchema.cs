namespace OpenSix.Core.Formats.Meta;

/// <summary>Member data types (one code for every value layout), shared by PSO and resource meta files.</summary>
public enum MetaDataType : byte
{
    Invalid = 0, Bool = 1, BoolV = 2, VecBoolV = 3, StructId = 4, Struct = 5, Pointer32 = 6, Pointer64 = 7, UInt64Id = 8,
    S8 = 16, U8 = 17, S16 = 18, U16 = 19, S32 = 20, U32 = 21, S64 = 22, U64 = 23,
    Float16 = 32, Float = 33, ScalarV = 34, Double = 35,
    Vec2 = 48, Vec2V = 49, Vec3 = 50, Vec3V = 51, Vec4V = 52, Mat33V = 53, Mat34V = 54, Mat43 = 55, Mat44V = 56,
    StringMember = 64, StringPointer32 = 65, StringPointer64 = 66, AtString32 = 67, AtString64 = 68,
    WideStringMember = 69, WideStringPointer32 = 70, WideStringPointer64 = 71, AtWideString32 = 72, AtWideString64 = 73,
    StringHash = 74, PartialStringHash = 75, LiteralStringHash = 76, NsStringHash = 77,
    ArrayMember = 80, AtArray32 = 81, AtArray64 = 82, AtFixedArray = 83, AtArray32_32BitIdx = 84, AtArray64_32BitIdx = 85,
    ArrayPointer32 = 86, ArrayPointer64 = 87, ArrayPointer32WithCount = 88, ArrayPointer64WithCount = 89,
    Enum8 = 96, Enum16 = 97, Enum32 = 98, Bitset8 = 99, Bitset16 = 100, Bitset32 = 101, AtBitset32 = 102, AtBitset64 = 103, InlineBitset = 104,
    AtBinaryMap32 = 112, AtBinaryMap64 = 113,
}

/// <summary>Parser types stored in PSO schemas.</summary>
public enum PsoParserType : byte
{
    Bool = 0, Char = 1, UChar = 2, Short = 3, UShort = 4, Int = 5, UInt = 6, Float = 7, Vector2 = 8, Vector3 = 9,
    Vector4 = 10, String = 11, Struct = 12, Array = 13, Enum = 14, Bitset = 15, Map = 16, Matrix34 = 17, Matrix44 = 18,
    Vec2V = 19, Vec3V = 20, Vec4V = 21, Mat33V = 22, Mat34V = 23, Mat44V = 24, ScalarV = 25, BoolV = 26, VecBoolV = 27,
    PtrDiffT = 28, SizeT = 29, Float16 = 30, Int64 = 31, UInt64 = 32, Double = 33,
}

/// <summary>One entry of a structure's member list. Pseudo-entries (name hash 0x100) describe array elements, bitset enums and map keys/values.</summary>
public sealed class MetaMemberInfo
{
    public const uint PseudoNameHash = 0x100;

    public uint NameHash { get; init; }
    public MetaDataType DataType { get; init; }
    public byte ParserType { get; init; }
    public byte Subtype { get; init; }
    public int Offset { get; init; }

    /// <summary>Referenced structure or enum hash (structs, enums, pointers; the enum of a bitset).</summary>
    public uint ReferenceHash { get; init; }

    /// <summary>Fixed element count, inline string capacity or bitset bit count.</summary>
    public int Count { get; init; }

    /// <summary>Index (in the owner's entry list) of the element / bitset enum / map key pseudo-entry, or -1.</summary>
    public int ElementIndex { get; init; } = -1;

    /// <summary>Index of the map value pseudo-entry, or -1.</summary>
    public int ValueIndex { get; init; } = -1;

    /// <summary>For counted pointer arrays: index of the sibling member holding the count, or -1.</summary>
    public int CounterIndex { get; init; } = -1;

    /// <summary>The raw 4 type-specific bytes of a PSO entry (kept to rewrite schemas exactly).</summary>
    public uint Extra { get; init; }

    /// <summary>The raw 7 type-specific bytes of a resource field descriptor.</summary>
    public byte[]? ResourceExtra { get; init; }

    public bool IsPseudo => NameHash == PseudoNameHash;

    public MetaMemberInfo? Element { get; internal set; }
    public MetaMemberInfo? MapValue { get; internal set; }

    /// <summary>True for the subtype that marks a u32 as a colour (printed as hex).</summary>
    public bool IsColor => DataType == MetaDataType.U32 && Subtype == 1;

    public override string ToString() => $"0x{NameHash:X8} {DataType} @{Offset}";
}

public sealed class MetaStructInfo
{
    public uint Hash { get; init; }
    public int Size { get; init; }
    public uint Signature { get; set; }
    public byte Flags { get; init; }
    public byte Alignment { get; init; }

    /// <summary>All entries in file order, pseudo-entries included.</summary>
    public List<MetaMemberInfo> Entries { get; } = [];

    /// <summary>Real members in ascending offset order (the XML element order).</summary>
    public IReadOnlyList<MetaMemberInfo> Members { get; internal set; } = [];

    internal void Resolve()
    {
        foreach (var entry in Entries)
        {
            if (entry.ElementIndex >= 0 && entry.ElementIndex < Entries.Count)
                entry.Element = Entries[entry.ElementIndex];
            if (entry.ValueIndex >= 0 && entry.ValueIndex < Entries.Count)
                entry.MapValue = Entries[entry.ValueIndex];
        }
        Members = Entries.Where(e => !e.IsPseudo).OrderBy(e => e.Offset).ToList();
    }
}

public sealed class MetaEnumInfo
{
    public uint Hash { get; init; }
    public uint Signature { get; set; }
    public List<(uint NameHash, int Value)> Values { get; } = [];

    public uint? NameOf(int value)
    {
        foreach (var (name, v) in Values)
            if (v == value)
                return name;
        return null;
    }

    public int? ValueOf(uint nameHash)
    {
        foreach (var (name, v) in Values)
            if (name == nameHash)
                return v;
        return null;
    }
}

/// <summary>The structures and enums a meta file describes itself with.</summary>
public sealed class MetaSchema
{
    public Dictionary<uint, MetaStructInfo> Structs { get; } = [];
    public Dictionary<uint, MetaEnumInfo> Enums { get; } = [];

    /// <summary>Type hashes in the order the file lists them (structures and enums).</summary>
    public List<uint> Order { get; } = [];

    public MetaStructInfo? Struct(uint hash) => Structs.GetValueOrDefault(hash);
    public MetaEnumInfo? Enum(uint hash) => Enums.GetValueOrDefault(hash);

    internal static MetaDataType FromRdr2Parser(PsoParserType parser, byte subtype) => ((byte)parser, subtype) switch
    {
        (11, 13) => MetaDataType.NsStringHash,
        (14, 1) => MetaDataType.Enum32,
        (14, 2) => MetaDataType.Enum16,
        (14, 3) => MetaDataType.Enum8,
        (15, 4) => MetaDataType.InlineBitset,
        (19, _) => MetaDataType.Vec4V,
        (20, _) => MetaDataType.Vec3V,
        (21, _) => MetaDataType.Vec4V,
        (34, _) => MetaDataType.UInt64Id,
        (35, _) => MetaDataType.Vec2,
        (36, _) => MetaDataType.Vec4V,
        _ => FromParser(parser, subtype),
    };

    /// <summary>PSO parser type and subtype -> member data type (64-bit platform).</summary>
    public static MetaDataType FromParser(PsoParserType type, byte subtype) => type switch
    {
        PsoParserType.Bool => MetaDataType.Bool,
        PsoParserType.Char => MetaDataType.S8,
        PsoParserType.UChar => MetaDataType.U8,
        PsoParserType.Short => MetaDataType.S16,
        PsoParserType.UShort => MetaDataType.U16,
        PsoParserType.Int => MetaDataType.S32,
        PsoParserType.UInt => MetaDataType.U32,
        PsoParserType.Float => MetaDataType.Float,
        PsoParserType.Vector2 => MetaDataType.Vec2,
        PsoParserType.Vector3 => MetaDataType.Vec3V,
        PsoParserType.Vector4 => MetaDataType.Vec4V,
        PsoParserType.String => subtype switch
        {
            0 => MetaDataType.StringMember,
            1 or 2 => MetaDataType.StringPointer64,
            3 => MetaDataType.AtString64,
            4 => MetaDataType.WideStringMember,
            5 => MetaDataType.WideStringPointer64,
            6 => MetaDataType.AtWideString64,
            7 or 8 or 9 => MetaDataType.StringHash,
            10 => MetaDataType.PartialStringHash,
            11 or 12 => MetaDataType.NsStringHash,
            _ => MetaDataType.Invalid,
        },
        PsoParserType.Struct => subtype == 0 ? MetaDataType.Struct : MetaDataType.Pointer64,
        PsoParserType.Array => subtype switch
        {
            0 => MetaDataType.AtArray64,
            1 => MetaDataType.AtFixedArray,
            2 or 4 => MetaDataType.ArrayMember,
            3 => MetaDataType.ArrayPointer64,
            5 => MetaDataType.AtArray64_32BitIdx,
            6 or 7 or 8 => MetaDataType.ArrayPointer64WithCount,
            _ => MetaDataType.Invalid,
        },
        PsoParserType.Enum => subtype switch { 1 => MetaDataType.Enum16, 2 => MetaDataType.Enum8, _ => MetaDataType.Enum32 },
        PsoParserType.Bitset => subtype switch { 1 => MetaDataType.Bitset16, 2 => MetaDataType.Bitset8, 3 => MetaDataType.AtBitset64, _ => MetaDataType.Bitset32 },
        PsoParserType.Map => subtype == 1 ? MetaDataType.AtBinaryMap64 : MetaDataType.Invalid,
        PsoParserType.Matrix34 => MetaDataType.Mat34V,
        PsoParserType.Matrix44 => MetaDataType.Mat44V,
        PsoParserType.Vec2V => MetaDataType.Vec2V,
        PsoParserType.Vec3V => MetaDataType.Vec3V,
        PsoParserType.Vec4V => MetaDataType.Vec4V,
        PsoParserType.Mat33V => MetaDataType.Mat33V,
        PsoParserType.Mat34V => MetaDataType.Mat34V,
        PsoParserType.Mat44V => MetaDataType.Mat44V,
        PsoParserType.ScalarV => MetaDataType.ScalarV,
        PsoParserType.BoolV => MetaDataType.BoolV,
        PsoParserType.VecBoolV => MetaDataType.VecBoolV,
        PsoParserType.PtrDiffT => MetaDataType.S64,
        PsoParserType.SizeT => MetaDataType.U64,
        PsoParserType.Float16 => MetaDataType.Float16,
        PsoParserType.Int64 => MetaDataType.S64,
        PsoParserType.UInt64 => MetaDataType.U64,
        PsoParserType.Double => MetaDataType.Double,
        _ => MetaDataType.Invalid,
    };

    /// <summary>Size in bytes of a value stored inline in a structure, or -1 when it depends on the member.</summary>
    public static int SizeOf(MetaDataType type) => type switch
    {
        MetaDataType.Bool or MetaDataType.S8 or MetaDataType.U8 or MetaDataType.Enum8 or MetaDataType.Bitset8 => 1,
        MetaDataType.S16 or MetaDataType.U16 or MetaDataType.Enum16 or MetaDataType.Bitset16 or MetaDataType.Float16 => 2,
        MetaDataType.S32 or MetaDataType.U32 or MetaDataType.Float or MetaDataType.StringHash or MetaDataType.PartialStringHash
            or MetaDataType.NsStringHash or MetaDataType.LiteralStringHash or MetaDataType.Enum32 or MetaDataType.Bitset32 => 4,
        MetaDataType.S64 or MetaDataType.U64 or MetaDataType.UInt64Id or MetaDataType.Double or MetaDataType.Vec2 or MetaDataType.Pointer64
            or MetaDataType.StringPointer64 or MetaDataType.ArrayPointer64 or MetaDataType.ArrayPointer64WithCount => 8,
        MetaDataType.Vec3 => 12,
        MetaDataType.Vec2V or MetaDataType.Vec3V or MetaDataType.Vec4V or MetaDataType.ScalarV or MetaDataType.BoolV
            or MetaDataType.VecBoolV or MetaDataType.AtString64 or MetaDataType.AtArray64 or MetaDataType.AtArray64_32BitIdx
            or MetaDataType.AtBinaryMap64 or MetaDataType.AtBitset64 => 16,
        MetaDataType.Mat33V => 48,
        MetaDataType.Mat34V => 64,
        MetaDataType.Mat44V => 64,
        _ => -1,
    };
}
