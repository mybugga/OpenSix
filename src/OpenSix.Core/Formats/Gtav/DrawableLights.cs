using System.Buffers.Binary;
using System.Globalization;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// The light attributes of a Legacy gtaDrawable (pgArray64&lt;CLightAttr&gt; at +0xB0), kept as 0xA8-byte records
/// with the unused header and padding lanes cleared. The .light sidecar (Version 165 30) is written by
/// lightAttrCollectionExportWorker.Export (0x192A9F0) and read by lightAttrCollectionImportWorker.Import (0x192AB50).
/// </summary>
internal sealed record DrawableLights(byte[] Data)
{
    internal const string Version = "Version 165 30";
    internal const int RecordSize = 0xA8;

    enum Value { Vector3, Vector4, Color, Float, Byte, Word, Dword }

    // The FormatsProperty fields of Rage2.Graphics5.LightAttr.x64.CLightAttr (RTTI 0x1197EB4) in offset order, which is
    // the order ExportRecordFields writes them. +0x00 carries an unused FormatsProperty whose import default is the
    // OpenIV marker 0x56496E65704F; stock files hold zero there, as do +0x14, +0x45 to +0x4B and +0xA4.
    static readonly (string Name, int Offset, Value Type)[] Fields =
    [
        ("Position", 0x08, Value.Vector3), ("Color", 0x18, Value.Color), ("Flashiness", 0x1B, Value.Byte),
        ("Intensity", 0x1C, Value.Float), ("Flags", 0x20, Value.Dword), ("BoneTag", 0x24, Value.Word),
        ("LightType", 0x26, Value.Byte), ("GroupId", 0x27, Value.Byte), ("TimeFlags", 0x28, Value.Dword),
        ("Falloff", 0x2C, Value.Float), ("FalloffExponent", 0x30, Value.Float), ("CullingPlane", 0x34, Value.Vector4),
        ("ShadowBlur", 0x44, Value.Byte), ("VolumeIntensity", 0x4C, Value.Float), ("VolumeSizeScale", 0x50, Value.Float),
        ("VolumeOuterColor", 0x54, Value.Color), ("LightHash", 0x57, Value.Byte), ("VolumeOuterIntensity", 0x58, Value.Float),
        ("CoronaSize", 0x5C, Value.Float), ("VolumeOuterExponent", 0x60, Value.Float), ("LightFadeDistance", 0x64, Value.Byte),
        ("ShadowFadeDistance", 0x65, Value.Byte), ("SpecularFadeDistance", 0x66, Value.Byte),
        ("VolumetricFadeDistance", 0x67, Value.Byte), ("ShadowNearClip", 0x68, Value.Float), ("CoronaIntensity", 0x6C, Value.Float),
        ("CoronaZBias", 0x70, Value.Float), ("Direction", 0x74, Value.Vector3), ("Tangent", 0x80, Value.Vector3),
        ("ConeInnerAngle", 0x8C, Value.Float), ("ConeOuterAngle", 0x90, Value.Float), ("Extents", 0x94, Value.Vector3),
        ("ProjectedTextureHash", 0xA0, Value.Dword),
    ];
    static readonly string[] FieldNames = Fields.Select(field => field.Name).ToArray();
    static readonly (int Offset, int Length)[] UnusedLanes = [(0x00, 8), (0x14, 4), (0x45, 7), (0xA4, 4)];

    public int Count => Data.Length / RecordSize;

    public static DrawableLights Read(Rsc7Resource resource, ulong pointer, int count)
    {
        var data = new byte[count * RecordSize];
        if (count > 0)
        {
            var source = resource.ResolveToEnd(pointer);
            if (source.Length < data.Length)
                throw new InvalidDataException("The drawable light array extends past its segment.");
            source[..data.Length].CopyTo(data);
        }
        for (int at = 0; at < data.Length; at += RecordSize)
        {
            var record = data.AsSpan(at, RecordSize);
            foreach (var (offset, length) in UnusedLanes)
                if (record.Slice(offset, length).ContainsAnyExcept((byte)0))
                    throw new InvalidDataException("A drawable light has data in a field the .light sidecar does not carry.");
            foreach (var (_, offset, type) in Fields)
            {
                int floats = type switch { Value.Vector3 => 3, Value.Vector4 => 4, Value.Float => 1, _ => 0 };
                for (int lane = 0; lane < floats; lane++)
                {
                    float value = BinaryPrimitives.ReadSingleLittleEndian(record[(offset + lane * 4)..]);
                    // A RageVector4 whose W is NaN is written with three components and imports with the default NaN.
                    if (!float.IsFinite(value) && !(type == Value.Vector4 && lane == 3 &&
                        BinaryPrimitives.ReadUInt32LittleEndian(record[(offset + 12)..]) == DefaultW))
                        throw new InvalidDataException("A drawable light contains a non-finite value.");
                }
            }
        }
        return new DrawableLights(data);
    }

    const uint DefaultW = 0xFFC00000;

    /// <summary>Adds the light array to a drawable header (pointer +0xB0, count and capacity +0xB8).</summary>
    public void Write(Rsc7Builder builder, Rsc7Builder.Block drawable)
    {
        if (Data.Length % RecordSize != 0 || Count > ushort.MaxValue)
            throw new InvalidDataException("The drawable has an invalid light array.");
        BinaryPrimitives.WriteUInt16LittleEndian(drawable.Data.AsSpan(0xB8), (ushort)Count);
        BinaryPrimitives.WriteUInt16LittleEndian(drawable.Data.AsSpan(0xBA), (ushort)Count);
        if (Count > 0)
            builder.Pointer(drawable, 0xB0, builder.Add(Data.ToArray()));
    }

    /// <summary>
    /// The .light sidecar: one Attribute block per light. Color and VolumeOuterColor are rewritten as their three stored
    /// bytes after the generic field export.
    /// </summary>
    public string Describe()
    {
        var document = new Document(Version);
        for (int at = 0; at < Data.Length; at += RecordSize)
        {
            var record = Data.AsSpan(at, RecordSize);
            document.Open("Attribute");
            foreach (var (name, offset, type) in Fields)
                document.Line($"{name} {FormatValue(record[offset..], type)}");
            document.Close();
        }
        return document.Finish();
    }

    static string FormatValue(ReadOnlySpan<byte> data, Value type) => type switch
    {
        Value.Vector3 => $"{Single(data, 0)} {Single(data, 4)} {Single(data, 8)}",
        // The RageVector4 converter leaves out a NaN W.
        Value.Vector4 => float.IsNaN(BinaryPrimitives.ReadSingleLittleEndian(data[12..]))
            ? $"{Single(data, 0)} {Single(data, 4)} {Single(data, 8)}"
            : $"{Single(data, 0)} {Single(data, 4)} {Single(data, 8)} {Single(data, 12)}",
        Value.Color => FormattableString.Invariant($"{data[0]} {data[1]} {data[2]}"),
        Value.Float => Single(data, 0),
        Value.Byte => data[0].ToString(CultureInfo.InvariantCulture),
        Value.Word => BinaryPrimitives.ReadUInt16LittleEndian(data).ToString(CultureInfo.InvariantCulture),
        _ => BinaryPrimitives.ReadUInt32LittleEndian(data).ToString(CultureInfo.InvariantCulture),
    };

    static string Single(ReadOnlySpan<byte> data, int offset) => Format(BinaryPrimitives.ReadSingleLittleEndian(data[offset..]));

    /// <summary>Reads a .light sidecar. Every block must be an Attribute and every field is required.</summary>
    public static DrawableLights ReadText(string path)
    {
        var attributes = ReadNodes(path, Version, allowEmpty: true);
        if (attributes.Count > ushort.MaxValue)
            throw new InvalidDataException("The light file has too many attributes.");
        var data = new byte[attributes.Count * RecordSize];
        for (int index = 0; index < attributes.Count; index++)
        {
            var attribute = attributes[index];
            if (!attribute.Text.Equals("Attribute", StringComparison.OrdinalIgnoreCase) || attribute.Body == null)
                throw new InvalidDataException($"Unexpected property '{attribute.Text}', expected 'Attribute'.");
            var values = Properties(attribute.Body, FieldNames);
            var record = data.AsSpan(index * RecordSize, RecordSize);
            foreach (var (name, offset, type) in Fields)
                ReadValue(Require(values, name), record[offset..], type);
        }
        return new DrawableLights(data);
    }

    static void ReadValue(Node node, Span<byte> data, Value type)
    {
        var tokens = node.Tokens;
        int expected = type switch { Value.Vector3 or Value.Color => 3, Value.Vector4 => 3, _ => 1 };
        if (node.Body != null || (tokens.Length != expected + 1 && !(type == Value.Vector4 && tokens.Length == 5)))
            throw new InvalidDataException($"'{node.Name}' has the wrong number of values.");
        switch (type)
        {
            case Value.Vector3 or Value.Vector4:
                for (int lane = 0; lane < tokens.Length - 1; lane++)
                    BinaryPrimitives.WriteSingleLittleEndian(data[(lane * 4)..], ParseFloat(tokens[lane + 1]));
                if (type == Value.Vector4 && tokens.Length == 4)
                    BinaryPrimitives.WriteUInt32LittleEndian(data[12..], DefaultW);
                break;
            case Value.Color:
                for (int lane = 0; lane < 3; lane++)
                    data[lane] = (byte)ReadInteger(node, tokens[lane + 1], byte.MaxValue);
                break;
            case Value.Float:
                BinaryPrimitives.WriteSingleLittleEndian(data, ParseFloat(tokens[1]));
                break;
            case Value.Byte:
                data[0] = (byte)ReadInteger(node, tokens[1], byte.MaxValue);
                break;
            case Value.Word:
                BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)ReadInteger(node, tokens[1], ushort.MaxValue));
                break;
            default:
                BinaryPrimitives.WriteUInt32LittleEndian(data, ReadInteger(node, tokens[1], uint.MaxValue));
                break;
        }
    }

    // CFormatsValueNode.GetDWORDValue accepts decimal and Delphi hexadecimal; a 32-bit field also takes a signed value.
    static uint ReadInteger(Node node, string text, uint maximum)
    {
        int prefix = text.StartsWith('$') ? 1 : text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        var style = prefix == 0 ? NumberStyles.None : NumberStyles.AllowHexSpecifier;
        if (uint.TryParse(text.AsSpan(prefix), style, CultureInfo.InvariantCulture, out uint value) && value <= maximum)
            return value;
        if (maximum == uint.MaxValue && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int signed))
            return unchecked((uint)signed);
        throw new InvalidDataException($"Invalid light value '{text}' for '{node.Name}'.");
    }

    public bool ContentEquals(DrawableLights other) => Data.AsSpan().SequenceEqual(other.Data);
}
