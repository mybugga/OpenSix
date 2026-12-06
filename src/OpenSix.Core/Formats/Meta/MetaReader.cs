using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Meta;

/// <summary>A structure instance: its type and the value of every member of the file schema.</summary>
public sealed class MetaStruct(MetaStructInfo info)
{
    public MetaStructInfo Info { get; } = info;
    public uint TypeHash => Info.Hash;

    /// <summary>Values by member, for the schema's members (see <see cref="MetaReader"/> for the value kinds).</summary>
    public Dictionary<MetaMemberInfo, object?> Values { get; } = new(ReferenceEqualityComparer.Instance);

    public object? this[MetaMemberInfo member]
    {
        get => Values.GetValueOrDefault(member);
        set => Values[member] = value;
    }
}

/// <summary>A hash value (string hash member).</summary>
public readonly record struct MetaHash(uint Value);

/// <summary>An enum value: the identifier's name hash when the file's enum lists the number, and the number.</summary>
public sealed record MetaEnumValue(uint? NameHash, int Value);

/// <summary>A bitset: the raw bits (translated to names through the enum when written).</summary>
public sealed record MetaFlags(ulong Bits, uint EnumHash, int BitCount)
{
    public uint[]? ExtendedWords { get; init; }
}

/// <summary>A key/value pair of a binary map.</summary>
public sealed record MetaMapEntry(object? Key, object? Value)
{
    internal MetaMemberInfo? KeyMember { get; init; }
    internal MetaMemberInfo? ValueMember { get; init; }
}

public sealed record MetaUnreadableValue(string Message);

/// <summary>
/// Reads the value tree of a meta file using the file's own schema. Value kinds:
/// bool, long (signed and unsigned integers up to 32 bits, s64), ulong (u64), float, float[] (vectors and matrices),
/// string, <see cref="MetaHash"/>, <see cref="MetaEnumValue"/>, <see cref="MetaFlags"/>, <see cref="MetaStruct"/>
/// (inline, or pointed to; null for a null pointer), List&lt;object?&gt; (arrays), byte[] (raw buffers) and
/// List&lt;MetaMapEntry&gt; (maps).
/// </summary>
public sealed partial class MetaReader
{
    readonly MetaFile file;
    readonly bool big;

    public MetaReader(MetaFile file) => (this.file, big) = (file, file.BigEndian);

    public MetaStruct ReadRoot()
    {
        issues.Clear();
        var block = file.Blocks[file.RootIndex - 1];
        var info = file.Schema.Struct(block.TypeHash) ?? throw new InvalidDataException($"The root type 0x{block.TypeHash:X8} is not in the file's schema.");
        return ReadStruct(info, block.Data, 0);
    }

    ushort U16(ReadOnlySpan<byte> d) => big ? BinaryPrimitives.ReadUInt16BigEndian(d) : BinaryPrimitives.ReadUInt16LittleEndian(d);
    uint U32(ReadOnlySpan<byte> d) => big ? BinaryPrimitives.ReadUInt32BigEndian(d) : BinaryPrimitives.ReadUInt32LittleEndian(d);
    ulong U64(ReadOnlySpan<byte> d) => big ? BinaryPrimitives.ReadUInt64BigEndian(d) : BinaryPrimitives.ReadUInt64LittleEndian(d);
    float F32(ReadOnlySpan<byte> d) => BitConverter.Int32BitsToSingle((int)U32(d));

    MetaStruct ReadStruct(MetaStructInfo info, byte[] data, int offset)
    {
        if (offset < 0 || info.Size < 0 || offset > data.Length - info.Size)
            throw new InvalidDataException($"Structure 0x{info.Hash:X8} at {offset} lies outside its block.");
        if (file.IsRdr2)
            return ReadRdr2Struct(info, data, offset);
        var result = new MetaStruct(info);
        foreach (var member in info.Members)
            result[member] = ReadValue(info, member, data, offset + member.Offset);
        return result;
    }

    /// <summary>The block and offset a 32-bit block pointer refers to, or null.</summary>
    (MetaBlock Block, int Offset)? Resolve(ReadOnlySpan<byte> data)
    {
        if (file.IsRdr2)
            return ResolveRdr2(data);
        uint pointer = U32(data);
        if (pointer == 0)
            return null;
        int index = (int)(pointer & 0xFFF), offset = (int)(pointer >> 12);
        if (index < 1 || index > file.Blocks.Count)
            throw new InvalidDataException($"Pointer 0x{pointer:X8} refers to a missing block.");
        return (file.Blocks[index - 1], offset);
    }

    public static int ElementSize(MetaSchema schema, MetaMemberInfo element) => element.DataType switch
    {
        MetaDataType.Struct => schema.Struct(element.ReferenceHash)?.Size ?? throw new InvalidDataException($"Unknown structure 0x{element.ReferenceHash:X8}."),
        MetaDataType.StringMember => element.Count,
        _ => MetaSchema.SizeOf(element.DataType) is > 0 and var size ? size : throw new InvalidDataException($"Unsupported element type {element.DataType}."),
    };

    object? ReadValue(MetaStructInfo owner, MetaMemberInfo member, byte[] data, int at)
    {
        var d = data.AsSpan(at);
        switch (member.DataType)
        {
            case MetaDataType.Bool:
                return d[0] != 0;
            case MetaDataType.S8:
                return (long)(sbyte)d[0];
            case MetaDataType.U8:
                return (long)d[0];
            case MetaDataType.S16:
                return (long)(short)U16(d);
            case MetaDataType.U16:
                return (long)U16(d);
            case MetaDataType.S32:
                return (long)(int)U32(d);
            case MetaDataType.U32:
                return (long)U32(d);
            case MetaDataType.S64:
                return (long)U64(d);
            case MetaDataType.U64:
            case MetaDataType.UInt64Id:
                return U64(d);
            case MetaDataType.Float:
                return F32(d);
            case MetaDataType.Float16:
                return (float)BitConverter.UInt16BitsToHalf(U16(d));
            case MetaDataType.Double:
                return BitConverter.Int64BitsToDouble((long)U64(d));
            case MetaDataType.ScalarV:
                return F32(d);
            case MetaDataType.Vec2:
            case MetaDataType.Vec2V:
                return new[] { F32(d), F32(d[4..]) };
            case MetaDataType.Vec3:
                return new[] { F32(d), F32(d[4..]), F32(d[8..]) };
            case MetaDataType.Vec3V:
                return new[] { F32(d), F32(d[4..]), F32(d[8..]) };
            case MetaDataType.Vec4V:
                return new[] { F32(d), F32(d[4..]), F32(d[8..]), F32(d[12..]) };
            case MetaDataType.Mat33V:
            case MetaDataType.Mat34V:
            case MetaDataType.Mat44V:
            {
                int floats = member.DataType == MetaDataType.Mat33V ? 12 : 16;
                var m = new float[floats];
                for (int i = 0; i < floats; i++)
                    m[i] = F32(d[(i * 4)..]);
                return m;
            }
            case MetaDataType.StringMember:
            {
                var bytes = d[..Math.Min(member.Count, d.Length)];
                if (file.IsRdr2)
                    return Rdr2Text(bytes);
                int end = bytes.IndexOf((byte)0);
                return Packages.OivPackage.AnsiEncoding.GetString(end < 0 ? bytes : bytes[..end]).Trim();
            }
            case MetaDataType.StringPointer64:
                return ReadCString(d);
            case MetaDataType.AtString64:
            {
                int length = U16(d[8..]);
                if (file.IsRdr2 && length == 0)
                    return "";
                var target = Resolve(d);
                if (file.IsRdr2)
                    return target is not { } r ? "" : Rdr2Text(r.Block.Data.AsSpan(r.Offset, Math.Min(length, r.Block.Data.Length - r.Offset)));
                return target is not { } t ? "" : Packages.OivPackage.AnsiEncoding.GetString(t.Block.Data, t.Offset, Math.Min(length, t.Block.Data.Length - t.Offset));
            }
            case MetaDataType.StringHash:
            case MetaDataType.PartialStringHash:
            case MetaDataType.NsStringHash:
            case MetaDataType.LiteralStringHash:
                return new MetaHash(U32(d));
            case MetaDataType.Enum8:
            case MetaDataType.Enum16:
            case MetaDataType.Enum32:
            {
                int value = member.DataType switch
                {
                    MetaDataType.Enum8 => file.IsRdr2 ? d[0] : (sbyte)d[0],
                    MetaDataType.Enum16 => (short)U16(d),
                    _ => (int)U32(d),
                };
                return new MetaEnumValue(file.Schema.Enum(member.ReferenceHash)?.NameOf(value), value);
            }
            case MetaDataType.Bitset8:
            case MetaDataType.Bitset16:
            case MetaDataType.Bitset32:
            {
                ulong bits = member.DataType switch
                {
                    MetaDataType.Bitset8 => d[0],
                    MetaDataType.Bitset16 => U16(d),
                    _ => U32(d),
                };
                return new MetaFlags(bits, BitsetEnum(member), member.Count);
            }
            case MetaDataType.Struct:
            {
                var info = file.Schema.Struct(member.ReferenceHash) ?? throw new InvalidDataException($"Unknown structure 0x{member.ReferenceHash:X8}.");
                return ReadStruct(info, data, at);
            }
            case MetaDataType.Pointer64:
                return ReadPointer(d);
            case MetaDataType.AtBinaryMap64 when file.IsRdr2:
                return ReadRdr2Map(owner, member, d);
            case MetaDataType.InlineBitset when file.IsRdr2:
                return ReadRdr2Flags(member, d);
            case MetaDataType.AtArray64:
            case MetaDataType.AtArray64_32BitIdx:
            {
                var element = member.Element ?? throw new InvalidDataException("An array member has no element description.");
                int count = file.IsRdr2 || member.DataType == MetaDataType.AtArray64 ? U16(d[8..]) : (int)U32(d[8..]);
                var target = count == 0 && file.IsRdr2 ? null : Resolve(d);
                if (file.IsRdr2 && count != 0)
                    return ReadRdr2Array(owner, element, target, count);
                return target is not { } t || count == 0 ? new List<object?>() : ReadElements(owner, element, t.Block.Data, t.Offset, count);
            }
            case MetaDataType.AtFixedArray:
            case MetaDataType.ArrayMember:
            {
                var element = member.Element ?? throw new InvalidDataException("An array member has no element description.");
                return ReadElements(owner, element, data, at, member.Count);
            }
            case MetaDataType.ArrayPointer64WithCount:
            {
                var target = Resolve(d);
                if (file.IsRdr2 && !big)
                    return target is { } r ? r.Block.Data[r.Offset..] : [];
                int count = CounterValue(owner, member, data, at);
                if (target is not { } t || count <= 0)
                    return null;
                return t.Block.Data.AsSpan(t.Offset, Math.Min(count, t.Block.Data.Length - t.Offset)).ToArray();
            }
            default:
                if (file.IsRdr2)
                    throw new InvalidDataException($"Unsupported RDR2 data type 0x{(byte)member.DataType:X2} (parser {member.ParserType}, subtype {member.Subtype}).");
                return null; // not representable (maps, 32-bit variants, ...): left out of the XML
        }
    }

    uint BitsetEnum(MetaMemberInfo member) => member.ReferenceHash != 0 ? member.ReferenceHash : member.Element?.ReferenceHash ?? 0;

    /// <summary>The counter of a counted pointer array: the sibling member at <see cref="MetaMemberInfo.CounterIndex"/>.</summary>
    int CounterValue(MetaStructInfo owner, MetaMemberInfo member, byte[] data, int memberAt)
    {
        if (member.CounterIndex < 0 || member.CounterIndex >= owner.Entries.Count)
            return 0;
        var counter = owner.Entries[member.CounterIndex];
        int structStart = memberAt - member.Offset;
        var d = data.AsSpan(structStart + counter.Offset);
        return counter.DataType switch
        {
            MetaDataType.U8 or MetaDataType.S8 => d[0],
            MetaDataType.U16 or MetaDataType.S16 => U16(d),
            _ => (int)U32(d),
        };
    }

    string ReadCString(ReadOnlySpan<byte> pointer)
    {
        if (Resolve(pointer) is not { } t)
            return "";
        var bytes = t.Block.Data.AsSpan(t.Offset);
        if (file.IsRdr2)
            return Rdr2Text(bytes);
        int end = bytes.IndexOf((byte)0);
        return Packages.OivPackage.AnsiEncoding.GetString(end < 0 ? bytes : bytes[..end]);
    }

    MetaStruct? ReadPointer(ReadOnlySpan<byte> pointer)
    {
        if (Resolve(pointer) is not { } t)
            return null;
        var info = file.Schema.Struct(t.Block.TypeHash) ?? throw new InvalidDataException($"A pointer refers to unknown type 0x{t.Block.TypeHash:X8}.");
        return ReadStruct(info, t.Block.Data, t.Offset);
    }

    List<object?> ReadElements(MetaStructInfo owner, MetaMemberInfo element, byte[] data, int offset, int count)
    {
        int size = ElementSize(file.Schema, element);
        var items = new List<object?>(count);
        for (int i = 0; i < count; i++)
        {
            int at = offset + i * size;
            if (at + size > data.Length)
                throw new InvalidDataException("An array runs past the end of its block.");
            items.Add(ReadValue(owner, element, data, at));
        }
        return items;
    }
}
