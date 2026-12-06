using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Describes GTA VI (Xbox Series) face engine and compute graph resources as XML for the text viewer: facial identities
/// (<c>.zfid</c>), facial tangent-space lookup tables (<c>.ztsl</c>), compute graphs (<c>.zcg</c>), their constants
/// (<c>.zcgc</c>) and compute schemes (<c>.zcps</c>). The game registers them as FacialIdentityStore,
/// FacialTangentSpaceLutStore, ComputeGraphStore, ComputeGraphConstantsStore and ComputeSchemeStore; the graphs run on the
/// GPU (the <c>compute_graph_ops</c> shader), so their programs are listed as words rather than interpreted.
/// </summary>
public static class Gta6FaceEngine
{
    public const uint ComputeGraphKind = 95, ComputeSchemeKind = 99, TangentSpaceLutKind = 101, FacialIdentityKind = 103,
        ComputeGraphConstantsKind = 114;

    public static bool IsFaceEngineKind(uint kind) =>
        kind is ComputeGraphKind or ComputeSchemeKind or TangentSpaceLutKind or FacialIdentityKind or ComputeGraphConstantsKind;

    /// <summary>What the text viewer calls the resource.</summary>
    public static string ContentKind(uint kind) => kind switch
    {
        FacialIdentityKind => "Grand Theft Auto VI facial identity",
        TangentSpaceLutKind => "Grand Theft Auto VI facial tangent-space table",
        ComputeGraphKind => "Grand Theft Auto VI compute graph",
        ComputeGraphConstantsKind => "Grand Theft Auto VI compute graph constants",
        ComputeSchemeKind => "Grand Theft Auto VI compute scheme",
        _ => "Grand Theft Auto VI resource",
    };

    /// <param name="kind">The resource type (95, 99, 101, 103 or 114).</param>
    /// <param name="data">The resource's inflated data: its system section, then its graphics section.</param>
    /// <param name="resourceFlags">The resource record's page flags.</param>
    /// <param name="name">The entry's file name; a facial identity's name tells which head mesh it belongs to.</param>
    /// <param name="hashName">Names a 32-bit joaat hash (a face control of a compute scheme), or gives null.</param>
    public static byte[] Describe(uint kind, byte[] data, ulong resourceFlags, string name = "", Func<uint, string?>? hashName = null)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            switch (kind)
            {
                case FacialIdentityKind:
                    WriteFacialIdentity(writer, resource, name);
                    break;
                case TangentSpaceLutKind:
                    WriteTangentSpaceLut(writer, resource);
                    break;
                case ComputeGraphKind:
                    WriteComputeGraph(writer, resource);
                    break;
                case ComputeGraphConstantsKind:
                    WriteComputeGraphConstants(writer, resource);
                    break;
                case ComputeSchemeKind:
                    WriteComputeScheme(writer, resource, hashName);
                    break;
                default:
                    throw new InvalidDataException($"GTA VI resource type {kind} is not a face engine resource.");
            }
        }
        return output.ToArray();
    }

    // A raw GPU buffer (grcBuffer as in drawables: +08 size in 4-byte units, +0C u16 4, +0E u16 kind (9 vertex-like,
    // 8 index/constant-like), +18 data in the graphics section) at the pointer stored at offset.
    static ReadOnlySpan<byte> Buffer(Gta6Resource resource, long pointerOffset, out int kind)
    {
        var buffer = resource.Slice(resource.Pointer(resource.Slice(pointerOffset, 8)), 0x20);
        if (Gta6Resource.U16(buffer[0x0C..]) != 4)
            throw new InvalidDataException("The resource's buffer is not a GTA VI GPU buffer.");
        kind = Gta6Resource.U16(buffer[0x0E..]);
        return resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
    }

    // Facial identity (pgBase; +10 a GPU buffer; +58 u32 hash, not resolved): {u32 1; float3 minimum; float3 scale; u32
    // axis order} and then one 64-bit packed vector per vertex of the head mesh, packed as drawable positions (24, 24 and
    // 16 bits). The full identity belongs to the head's +hi mesh, _lod to its base LOD 0, _lod2 to LOD 1 and _lod3 to its
    // +lo mesh. The vectors are small (centimetres): per-vertex offsets of the character's face.
    static void WriteFacialIdentity(XmlWriter writer, Gta6Resource resource, string name)
    {
        var data = Buffer(resource, 0x10, out _);
        if (data.Length < 0x20 || Gta6Resource.U32(data) != 1 || (data.Length - 0x20) % 8 != 0)
            throw new InvalidDataException("The facial identity's buffer has an unknown layout.");
        var minimum = Gta6Resource.ReadVector3(data[4..]);
        var scale = Gta6Resource.ReadVector3(data[0x10..]);
        uint order = Gta6Resource.U32(data[0x1C..]);
        (int a, int b, int c) = order switch
        {
            0 => (2, 1, 0),
            1 => (2, 0, 1),
            2 => (0, 1, 2),
            _ => throw new InvalidDataException($"The facial identity uses an unknown axis order ({order})."),
        };
        int count = (data.Length - 0x20) / 8;
        var offsets = new Vector3[count];
        Span<float> axes = stackalloc float[3];
        for (int i = 0; i < count; i++)
        {
            var packed = data.Slice(0x20 + i * 8, 8);
            uint low = Gta6Resource.U32(packed), high = Gta6Resource.U32(packed[4..]);
            axes[a] = minimum.X + (low >> 8) * scale.X;
            axes[b] = minimum.Y + ((low & 0xFF) | (high & 0xFFFF) << 8) * scale.Y;
            axes[c] = minimum.Z + (high >> 16) * scale.Z;
            offsets[i] = new Vector3(axes[0], axes[1], axes[2]);
        }

        string stem = Path.GetFileNameWithoutExtension(name);
        string? mesh = !stem.Contains("_full", StringComparison.OrdinalIgnoreCase) ? null
            : stem.EndsWith("_lod", StringComparison.OrdinalIgnoreCase) ? $"{stem[..^4]}.zdd, LOD 0"
            : stem.EndsWith("_lod2", StringComparison.OrdinalIgnoreCase) ? $"{stem[..^5]}.zdd, LOD 1"
            : stem.EndsWith("_lod3", StringComparison.OrdinalIgnoreCase) ? $"{stem[..^5]}+lo.zdd, LOD 0"
            : $"{stem}+hi.zdd, LOD 0";
        writer.WriteStartElement("FacialIdentity");
        writer.WriteAttributeString("version", Invariant(Gta6Resource.U32(data)));
        writer.WriteAttributeString("vertices", Invariant(count));
        if (mesh != null)
            writer.WriteAttributeString("mesh", mesh);
        writer.WriteAttributeString("hash", $"0x{Gta6Resource.U32(resource.Slice(0x58, 4)):X8}");
        WriteVector(writer, "Minimum", minimum, "G9");
        WriteVector(writer, "Scale", scale, "G9");
        writer.WriteElementString("AxisOrder", Invariant(order));
        if (count > 0)
        {
            WriteVector(writer, "OffsetsMin", offsets.Aggregate(new Vector3(float.MaxValue), Vector3.Min));
            WriteVector(writer, "OffsetsMax", offsets.Aggregate(new Vector3(float.MinValue), Vector3.Max));
            writer.WriteElementString("MeanOffsetLength", (offsets.Sum(offset => offset.Length()) / count).ToString("F6", CultureInfo.InvariantCulture));
        }
        writer.WriteStartElement("Offsets");
        for (int i = 0; i < count; i++)
            WriteVector(writer, "Item", offsets[i]);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // Facial tangent-space table (pgBase; +10 a GPU buffer): four u16 vertex indices per vertex of a face mesh, never the
    // vertex itself; the vertices its tangent frame is rebuilt from after the face is deformed (inferred).
    static void WriteTangentSpaceLut(XmlWriter writer, Gta6Resource resource)
    {
        var data = Buffer(resource, 0x10, out _);
        int count = data.Length / 8;
        writer.WriteStartElement("FacialTangentSpaceLut");
        writer.WriteAttributeString("vertices", Invariant(count));
        writer.WriteStartElement("Vertices");
        for (int i = 0; i < count; i++)
        {
            var row = data.Slice(i * 8, 8);
            writer.WriteStartElement("Item");
            writer.WriteAttributeString("index", Invariant(i));
            writer.WriteString($"{Gta6Resource.U16(row)} {Gta6Resource.U16(row[2..])} {Gta6Resource.U16(row[4..])} {Gta6Resource.U16(row[6..])}");
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // Compute graph (system section only): +10 {u32 count; u32 capacity; u8* program}, +30 to +44 six u32 (three
    // size/aligned-size pairs, meaning not established), +48 u64 the hash its constants (.zcgc) carry, +50 two u16. The
    // program is a stream of u32 words; the first is the number of value slots (the compute scheme's slot count for the
    // generic graphs), the last 0x0000FF00.
    static void WriteComputeGraph(XmlWriter writer, Gta6Resource resource)
    {
        var header = resource.Slice(0, 0x58);
        int length = (int)Gta6Resource.U32(header[0x10..]);
        long programAt = resource.Pointer(header[0x18..], optional: true);
        var program = programAt < 0 ? [] : resource.Slice(programAt, length);
        writer.WriteStartElement("ComputeGraph");
        writer.WriteAttributeString("hash", $"0x{BitConverter.ToUInt64(header[0x48..]):X16}");
        writer.WriteStartElement("Fields");
        for (int offset = 0x30; offset < 0x48; offset += 4)
            writer.WriteElementString($"Field{offset:X2}", $"0x{Gta6Resource.U32(header[offset..]):X}");
        writer.WriteElementString("Field50", Invariant(Gta6Resource.U16(header[0x50..])));
        writer.WriteElementString("Field52", Invariant(Gta6Resource.U16(header[0x52..])));
        writer.WriteEndElement();
        writer.WriteStartElement("Program");
        writer.WriteAttributeString("bytes", Invariant(length));
        if (program.Length >= 4)
            writer.WriteAttributeString("slots", Invariant(Gta6Resource.U32(program)));
        for (int offset = 0; offset + 4 <= program.Length; offset += 4)
            WriteWord(writer, program[offset..], offset);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // Compute graph constants: +10 a GPU buffer (kind 8) in the graphics section, or null and +18 the data in the system
    // section (the creature graphs), +20 u64 the hash of its graph (.zcg), +28 u32 the bytes used. The data (for the
    // facial graphs, megabytes per head) is in a layout the compute_graph_ops shader reads; it is shown as words.
    const int ConstantWordsShown = 4096;

    static void WriteComputeGraphConstants(XmlWriter writer, Gta6Resource resource)
    {
        uint used = Gta6Resource.U32(resource.Slice(0x28, 4));
        bool onGpu = BitConverter.ToUInt64(resource.Slice(0x10, 8)) != 0;
        int bufferKind = 0;
        var data = onGpu ? Buffer(resource, 0x10, out bufferKind) : resource.Slice(resource.Pointer(resource.Slice(0x18, 8)), used);
        writer.WriteStartElement("ComputeGraphConstants");
        writer.WriteAttributeString("hash", $"0x{BitConverter.ToUInt64(resource.Slice(0x20, 8)):X16}");
        writer.WriteAttributeString("bytes", Invariant((long)used));
        writer.WriteAttributeString("location", onGpu ? "graphics" : "system");
        writer.WriteAttributeString("bufferBytes", Invariant(data.Length));
        if (onGpu)
            writer.WriteAttributeString("bufferKind", Invariant(bufferKind));
        var shown = data[..Math.Min(data.Length, Math.Min((int)used, ConstantWordsShown * 4))];
        writer.WriteStartElement("Data");
        if (shown.Length < Math.Min(data.Length, (int)used))
            writer.WriteAttributeString("shownBytes", Invariant(shown.Length));
        for (int offset = 0; offset + 4 <= shown.Length; offset += 4)
            WriteWord(writer, shown[offset..], offset);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // Compute scheme (system section only): +10 u32 hash (twice), +18 {u32 count; u32 capacity; u64* parameters} (the
    // low half the joaat of a face control name such as ctrl_analog_c_tongue1, the high half the same for every entry
    // of a scheme), +28 {count; capacity; u16* slot indices}, +38 {count; capacity; u8* slots per parameter}, +48 u32,
    // +4C u32, +50 u32. The slots per parameter add up to the slot index count.
    static void WriteComputeScheme(XmlWriter writer, Gta6Resource resource, Func<uint, string?>? hashName)
    {
        var header = resource.Slice(0, 0x58);
        var parameters = Array32(resource, 0x18, 8);
        var indices = Array32(resource, 0x28, 2);
        var widths = Array32(resource, 0x38, 1);
        if (widths.Length / 1 != parameters.Length / 8)
            throw new InvalidDataException("The compute scheme's parameter and slot counts differ.");
        writer.WriteStartElement("ComputeScheme");
        writer.WriteAttributeString("hash", $"0x{Gta6Resource.U32(header[0x10..]):X8}");
        writer.WriteAttributeString("parameters", Invariant(parameters.Length / 8));
        writer.WriteAttributeString("slots", Invariant(indices.Length / 2));
        writer.WriteStartElement("Fields");
        foreach (int offset in (int[])[0x48, 0x4C, 0x50])
            writer.WriteElementString($"Field{offset:X2}", Invariant(Gta6Resource.U32(header[offset..])));
        writer.WriteEndElement();
        writer.WriteStartElement("Parameters");
        int slot = 0;
        for (int i = 0; i < parameters.Length / 8; i++)
        {
            ulong hash = BitConverter.ToUInt64(parameters[(i * 8)..]);
            int width = widths[i];
            writer.WriteStartElement("Item");
            uint low = (uint)hash;
            writer.WriteAttributeString("name", hashName?.Invoke(low) ?? $"0x{low:X8}");
            writer.WriteAttributeString("group", $"0x{(uint)(hash >> 32):X8}");
            writer.WriteAttributeString("slots", Invariant(width));
            var slotIndices = new List<string>();
            for (int k = slot; k < slot + width && k < indices.Length / 2; k++)
                slotIndices.Add(Invariant(Gta6Resource.U16(indices[(k * 2)..])));
            writer.WriteAttributeString("slotIndices", string.Join(" ", slotIndices));
            writer.WriteEndElement();
            slot += width;
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    // {u32 count; u32 capacity; T* items} in the system section.
    static ReadOnlySpan<byte> Array32(Gta6Resource resource, long offset, int itemSize)
    {
        var array = resource.Slice(offset, 0x10);
        long count = Gta6Resource.U32(array);
        long items = resource.Pointer(array[8..], optional: true);
        return count == 0 || items < 0 ? [] : resource.Slice(items, count * itemSize);
    }

    // A program or data word: its offset and hex value, with the float it reads as when it looks like one.
    static void WriteWord(XmlWriter writer, ReadOnlySpan<byte> bytes, int offset)
    {
        uint value = Gta6Resource.U32(bytes);
        writer.WriteStartElement("Word");
        writer.WriteAttributeString("offset", $"0x{offset:X}");
        writer.WriteAttributeString("value", $"0x{value:X8}");
        float single = BitConverter.UInt32BitsToSingle(value);
        int exponent = (int)((value >> 23) & 0xFF);
        if (exponent is >= 100 and <= 150 && float.IsFinite(single))
            writer.WriteAttributeString("float", single.ToString("G7", CultureInfo.InvariantCulture));
        writer.WriteEndElement();
    }

    static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    static void WriteVector(XmlWriter writer, string name, Vector3 value, string format = "F6")
    {
        writer.WriteStartElement(name);
        writer.WriteAttributeString("x", value.X.ToString(format, CultureInfo.InvariantCulture));
        writer.WriteAttributeString("y", value.Y.ToString(format, CultureInfo.InvariantCulture));
        writer.WriteAttributeString("z", value.Z.ToString(format, CultureInfo.InvariantCulture));
        writer.WriteEndElement();
    }
}
