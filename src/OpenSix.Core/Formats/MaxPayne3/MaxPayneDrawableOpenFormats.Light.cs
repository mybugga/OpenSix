using System.Buffers.Binary;
using System.Globalization;
using OpenSix.Core.Formats.Gtav;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneDrawableOpenFormats
{
    internal const int LightRecordSize = 0x70;
    const uint LightRecordClass = 0x0080331C;

    enum LightValue { Vector, Float, Word, Half, Byte }

    // Rage2.Graphics4.LightAttr.CLightAttr and the MP3 light collection worker's RTTI fields.
    static readonly (string Name, int Offset, LightValue Type)[] LightFields =
    [
        ("Position", 0x04, LightValue.Vector), ("Direction", 0x10, LightValue.Vector), ("Origin", 0x1C, LightValue.Vector),
        ("Color", 0x28, LightValue.Word),
        ("f28", 0x2C, LightValue.Float), ("f2C", 0x30, LightValue.Float), ("f30", 0x34, LightValue.Float),
        ("Distance", 0x38, LightValue.Float), ("Range", 0x3C, LightValue.Float), ("CoronaSize", 0x40, LightValue.Float),
        ("HotSpot", 0x44, LightValue.Float), ("Falloff", 0x48, LightValue.Float),
        ("Flags", 0x4C, LightValue.Word), ("CoronaHash", 0x50, LightValue.Word), ("LuminescenceHash", 0x54, LightValue.Word),
        ("TypeFlags", 0x58, LightValue.Byte), ("f58_padding", 0x59, LightValue.Half), ("Type", 0x5B, LightValue.Byte),
        ("f5C", 0x5C, LightValue.Float), ("f60", 0x60, LightValue.Float), ("f64", 0x64, LightValue.Float),
        ("BoneID", 0x68, LightValue.Half), ("f6A_unknown", 0x6A, LightValue.Half), ("f6C", 0x6C, LightValue.Float),
    ];
    static readonly string[] LightFieldNames = LightFields.Select(field => field.Name).ToArray();

    static string DescribeLights(ReadOnlySpan<byte> lights)
    {
        var document = new Document(Version);
        for (int offset = 0; offset < lights.Length; offset += LightRecordSize)
        {
            var record = lights.Slice(offset, LightRecordSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != LightRecordClass)
                throw new NotSupportedException("A Max Payne 3 light has a class value the native light sidecar cannot represent.");
            document.Open("Attribute");
            foreach (var (name, field, type) in LightFields)
                document.Line($"{name} {FormatLightValue(record[field..], type)}");
            document.Close();
        }
        return document.Finish();
    }

    static string FormatLightValue(ReadOnlySpan<byte> data, LightValue type) => type switch
    {
        LightValue.Vector => $"{Format(BinaryPrimitives.ReadSingleLittleEndian(data))} " +
            $"{Format(BinaryPrimitives.ReadSingleLittleEndian(data[4..]))} {Format(BinaryPrimitives.ReadSingleLittleEndian(data[8..]))}",
        LightValue.Float => Format(BinaryPrimitives.ReadSingleLittleEndian(data)),
        LightValue.Word => BinaryPrimitives.ReadUInt32LittleEndian(data).ToString(CultureInfo.InvariantCulture),
        LightValue.Half => BinaryPrimitives.ReadUInt16LittleEndian(data).ToString(CultureInfo.InvariantCulture),
        _ => data[0].ToString(CultureInfo.InvariantCulture),
    };

    static byte[]? ReadLights(Node reference, string directory)
    {
        string path = Value(reference);
        if (path.Equals("null", StringComparison.OrdinalIgnoreCase))
            return null;
        var attributes = ReadNodes(OtdFile.ResolveSibling(directory, path, ".light"), Version, allowEmpty: true);
        if (attributes.Count > ushort.MaxValue)
            throw new InvalidDataException("The Max Payne 3 light sidecar has too many attributes.");

        var data = new byte[attributes.Count * LightRecordSize];
        for (int index = 0; index < attributes.Count; index++)
        {
            var attribute = attributes[index];
            if (!attribute.Text.Equals("Attribute", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A Max Payne 3 light must be declared in an Attribute block.");
            var fields = Properties(attribute.Block, LightFieldNames);
            var record = data.AsSpan(index * LightRecordSize, LightRecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(record, LightRecordClass);
            foreach (var (name, offset, type) in LightFields)
                ReadLightValue(Require(fields, name), record[offset..], type);
        }
        return data;
    }

    static void ReadLightValue(Node node, Span<byte> data, LightValue type)
    {
        switch (type)
        {
            case LightValue.Vector:
                var vector = ReadVector3(node);
                BinaryPrimitives.WriteSingleLittleEndian(data, vector.X);
                BinaryPrimitives.WriteSingleLittleEndian(data[4..], vector.Y);
                BinaryPrimitives.WriteSingleLittleEndian(data[8..], vector.Z);
                break;
            case LightValue.Float:
                BinaryPrimitives.WriteSingleLittleEndian(data, ParseFloat(Value(node)));
                break;
            case LightValue.Word:
                BinaryPrimitives.WriteUInt32LittleEndian(data, ReadLightUnsigned(node, uint.MaxValue));
                break;
            case LightValue.Half:
                BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)ReadLightUnsigned(node, ushort.MaxValue));
                break;
            case LightValue.Byte:
                data[0] = (byte)ReadLightUnsigned(node, byte.MaxValue);
                break;
        }
    }

    static uint ReadLightUnsigned(Node node, uint maximum)
    {
        string text = Value(node);
        int prefix = text.StartsWith('$') ? 1 : text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        var style = prefix == 0 ? NumberStyles.None : NumberStyles.AllowHexSpecifier;
        if (uint.TryParse(text.AsSpan(prefix), style, CultureInfo.InvariantCulture, out uint value) && value <= maximum)
            return value;
        if (maximum == uint.MaxValue && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int signed))
            return unchecked((uint)signed);
        throw new InvalidDataException($"Invalid Max Payne 3 light value for '{node.Name}'.");
    }
}
