namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// The tags and properties of GTA VI clips and motions (RAGE's crTags/crProperties), kept in a pool at the end of the
/// resource (clip dictionary or parameterized motion root <c>+A0</c>). A container lists items of one kind: properties
/// (named values: blend durations, flags, GUIDs...) or tags (the same with a start and end phase: foot steps, events).
/// Each item holds two attribute arrays: simple 12-byte values and larger ones (vectors, GUIDs, nested property sets).
/// </summary>
public sealed record Gta6ClipTagList(IReadOnlyList<Gta6ClipTag> Items)
{
    public const ushort PropertyKind = 1, TagKind = 2;

    // Container (0x28): +00 16 bytes of 0, +10 owner* (the clip or motion; null for shared properties), +18 relative array of
    // items (u32 count, u32 capacity, u32 offset from +20 to the first item); items follow one another, 0x48 bytes for
    // properties, 0x50 for tags.
    internal static Gta6ClipTagList Read(Gta6Resource resource, long offset)
    {
        var items = new List<Gta6ClipTag>();
        long first = RelativeArray(resource, offset + 0x18, out int count);
        for (long item = first; items.Count < count;)
        {
            if (resource.PointerAt(item + 0x30) != offset)
                throw new InvalidDataException("A GTA VI tag does not point back at its container.");
            var tag = Gta6ClipTag.Read(resource, item);
            items.Add(tag);
            item += tag.Kind == TagKind ? 0x50 : 0x48;
        }
        return new Gta6ClipTagList(items);
    }

    /// <summary>
    /// A relative array (16 bytes): <c>u32 count, u32 capacity, i64 offset of the first element from +8</c>; an empty array
    /// stores offset 1. The offset is negative when items share an earlier item's attributes (bit 31 of the capacity then
    /// says the array is not the item's own). Returns the first element's offset, -1 when empty.
    /// </summary>
    internal static long RelativeArray(Gta6Resource resource, long offset, out int count)
    {
        uint items = resource.U32(offset), capacity = resource.U32(offset + 4) & 0x7FFFFFFF;
        if (items > capacity || items > 0x10000)
            throw new InvalidDataException("A GTA VI relative array's count exceeds its capacity.");
        count = (int)items;
        if (items == 0)
            return -1;
        long target = offset + 8 + (int)resource.U32(offset + 8);
        resource.Slice(target, 4);
        return target;
    }

    internal void Write(Gta6ResourceXml xml, string name)
    {
        if (Items.Count == 0)
        {
            xml.Empty(name);
            return;
        }
        xml.Open(name);
        foreach (var item in Items)
            item.Write(xml);
        xml.Close();
    }
}

/// <param name="Kind"><see cref="Gta6ClipTagList.PropertyKind"/> or <see cref="Gta6ClipTagList.TagKind"/>.</param>
/// <param name="Signature">A hash of the item's values: items with the same attributes share it.</param>
/// <param name="Name">The property's name hash; its main attribute usually has the same name.</param>
/// <param name="Start">A tag's start phase (0..1); NaN for properties.</param>
public sealed record Gta6ClipTag(ushort Kind, uint Signature, uint Name, float Start, float End, IReadOnlyList<Gta6ClipAttribute> Attributes)
{
    // Item: +00 16 bytes of 0, +10 relative array of simple attributes (12 bytes each), +20 relative array of large
    // attributes, +30 container*, +38 u16 kind, +3A u16 the tag's index (0xFFFF for properties), +3C u32 signature, +40 u32 name, +44 u32 0; tags: +48 f32 start,
    // +4C f32 end.
    internal static Gta6ClipTag Read(Gta6Resource resource, long offset)
    {
        ushort kind = resource.U16(offset + 0x38);
        if (kind is not (Gta6ClipTagList.PropertyKind or Gta6ClipTagList.TagKind))
            throw new InvalidDataException($"GTA VI tag kind {kind} is not known.");
        var attributes = Gta6ClipAttribute.ReadArrays(resource, offset + 0x10, 0);
        bool tag = kind == Gta6ClipTagList.TagKind;
        return new Gta6ClipTag(kind, resource.U32(offset + 0x3C), resource.U32(offset + 0x40),
            tag ? resource.F32(offset + 0x48) : float.NaN, tag ? resource.F32(offset + 0x4C) : float.NaN, attributes);
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Item", Gta6ResourceXml.Attr("type", Kind == Gta6ClipTagList.TagKind ? "Tag" : "Property"));
        xml.Hash("Name", Name);
        xml.HexValue("Signature", Signature);
        if (Kind == Gta6ClipTagList.TagKind)
        {
            xml.Value("Start", Start);
            xml.Value("End", End);
        }
        Gta6ClipAttribute.Write(xml, "Attributes", Attributes);
        xml.Close();
    }
}

/// <summary>A named, typed value of a tag or property (RAGE's crPropertyAttribute).</summary>
/// <param name="Values">The numbers (float, int, bool, hash: one; vectors: 4); for a GUID, its 16 bytes as 4 words.</param>
/// <param name="Children">The attributes of a nested property set (type 13), whose <paramref name="Values"/> are the set's
/// eight header words (+18..+24, +50..+5C).</param>
public sealed record Gta6ClipAttribute(uint Name, int Type, IReadOnlyList<uint> Values, IReadOnlyList<Gta6ClipAttribute> Children)
{
    public const int FloatType = 1, IntType = 2, BoolType = 3, Vector3Type = 6, Vector4Type = 7, HashType = 12, PropertySetType = 13, GuidType = 14;

    const int MaxDepth = 8;

    public string TypeName => Type switch
    {
        FloatType => "Float",
        IntType => "Int",
        BoolType => "Bool",
        Vector3Type => "Vector3",
        Vector4Type => "Vector4",
        HashType => "HashString",
        PropertySetType => "PropertySet",
        GuidType => "Guid",
        _ => $"Type{Type}",
    };

    // Two relative arrays: simple attributes {u32 name; u16 type; u16 0xFFFF; u32 value} (types 1, 2, 3, 12), then large
    // attributes one after another: {u32 name; u16 type; u16 0xFFFF; 8 bytes of 0; 16 bytes of value} (0x20: types 6, 7,
    // 14) or a nested set (0x60, type 13).
    internal static List<Gta6ClipAttribute> ReadArrays(Gta6Resource resource, long offset, int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException("GTA VI property attributes nest too deeply.");
        var result = new List<Gta6ClipAttribute>();
        long simple = Gta6ClipTagList.RelativeArray(resource, offset, out int simpleCount);
        for (int i = 0; i < simpleCount; i++)
        {
            long item = simple + i * 12L;
            int type = ReadType(resource, item);
            if (type is not (FloatType or IntType or BoolType or HashType))
                throw new InvalidDataException($"GTA VI attribute type {type} is not a simple value.");
            result.Add(new Gta6ClipAttribute(resource.U32(item), type, [resource.U32(item + 8)], []));
        }
        long large = Gta6ClipTagList.RelativeArray(resource, offset + 0x10, out int largeCount);
        for (int i = 0; i < largeCount; i++)
        {
            int type = ReadType(resource, large);
            if (resource.U64(large + 8) != 0)
                throw new InvalidDataException("A GTA VI attribute has unknown data at +8.");
            switch (type)
            {
                case Vector3Type or Vector4Type or GuidType:
                    result.Add(new Gta6ClipAttribute(resource.U32(large), type,
                        [resource.U32(large + 0x10), resource.U32(large + 0x14), resource.U32(large + 0x18), resource.U32(large + 0x1C)], []));
                    large += 0x20;
                    break;
                case PropertySetType:
                    // Nested set (0x60): +18 u32 8, +20 f32 3.6185, +24 u32 1, +30 relative arrays (simple, large), +50 u32,
                    // +58 u32 3, +5C u32 hash; the game's files store the same values everywhere but at +50 and +5C.
                    if (resource.U64(large + 0x10) != 0 || resource.U64(large + 0x28) != 0)
                        throw new InvalidDataException("A GTA VI property set attribute has unknown data.");
                    var header = new uint[8];
                    for (int j = 0; j < 4; j++)
                        header[j] = resource.U32(large + 0x18 + j * 4);
                    for (int j = 0; j < 4; j++)
                        header[4 + j] = resource.U32(large + 0x50 + j * 4);
                    result.Add(new Gta6ClipAttribute(resource.U32(large), type, header, ReadArrays(resource, large + 0x30, depth + 1)));
                    large += 0x60;
                    break;
                default:
                    throw new InvalidDataException($"GTA VI attribute type {type} is not known.");
            }
        }
        return result;
    }

    static int ReadType(Gta6Resource resource, long item)
    {
        if (resource.U16(item + 6) != 0xFFFF)
            throw new InvalidDataException("A GTA VI attribute is malformed.");
        return resource.U16(item + 4);
    }

    internal static void Write(Gta6ResourceXml xml, string name, IReadOnlyList<Gta6ClipAttribute> attributes)
    {
        if (attributes.Count == 0)
        {
            xml.Empty(name);
            return;
        }
        xml.Open(name);
        foreach (var attribute in attributes)
            attribute.Write(xml);
        xml.Close();
    }

    void Write(Gta6ResourceXml xml)
    {
        xml.Open("Item", Gta6ResourceXml.Attr("type", TypeName));
        xml.Hash("Name", Name);
        switch (Type)
        {
            case FloatType:
                xml.Value("Value", BitConverter.UInt32BitsToSingle(Values[0]));
                break;
            case IntType:
                xml.Value("Value", (int)Values[0]);
                break;
            case BoolType:
                xml.Value("Value", Values[0] != 0);
                break;
            case HashType:
                xml.Hash("Value", Values[0]);
                break;
            case Vector3Type:
                xml.Vector("Value", F(0), F(1), F(2));
                break;
            case Vector4Type:
                xml.Vector("Value", F(0), F(1), F(2), F(3));
                break;
            case GuidType:
                var bytes = new byte[16];
                for (int i = 0; i < 4; i++)
                    BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), Values[i]);
                xml.Empty("Value", Gta6ResourceXml.Attr("value", new Guid(bytes).ToString("D").ToUpperInvariant()));
                break;
            case PropertySetType:
                xml.HexIntegers("Header", Values);
                Write(xml, "Attributes", Children);
                break;
        }
        xml.Close();
    }

    float F(int index) => BitConverter.UInt32BitsToSingle(Values[index]);
}
