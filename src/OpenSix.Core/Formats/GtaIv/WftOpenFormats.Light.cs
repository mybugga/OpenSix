using System.Buffers.Binary;
using System.Globalization;
using OpenSix.Core.Formats.Gtav;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class WftOpenFormats
{
    internal const int LightRecordSize = 0x6C;
    const uint LightRecordDefault = 0x0069514C;
    const string LightVersion = "Version 1 10";
    static readonly (string Name, int Offset)[] LightVectors = [("Position", 0x04), ("Direction", 0x10), ("Origin", 0x1C)];
    static readonly (string Name, int Offset)[] LightScalars = [("_f28", 0x2C), ("_f2C", 0x30), ("_f30", 0x34),
        ("Distance", 0x38), ("Range", 0x3C), ("CoronaSize", 0x40), ("HotSpot", 0x44), ("Falloff", 0x48)];
    static readonly (string Name, int Offset)[] LightWords = [("Flags", 0x4C), ("CoronaHash", 0x50), ("LuminescenceHash", 0x54)];
    static readonly (string Name, int Offset)[] LightTypeScalars = [("_f58", 0x5C), ("_f5C", 0x60), ("_f60", 0x64)];
    static readonly string[] LightPropertyNames = [..LightVectors.Select(field => field.Name), "Color",
        ..LightScalars.Select(field => field.Name), ..LightWords.Select(field => field.Name), "TypeFlags", "Type",
        ..LightTypeScalars.Select(field => field.Name), "BoneID", "_f66"];
    static readonly string[] LightFlags = ["f0", "f1", "f2", "f3"];

    internal static string DescribeLights(ReadOnlySpan<byte> data)
    {
        var output = new Document(LightVersion);
        for (int i = 0; i < data.Length / LightRecordSize; i++)
        {
            var light = data.Slice(i * LightRecordSize, LightRecordSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(light) != LightRecordDefault ||
                BinaryPrimitives.ReadUInt16LittleEndian(light[0x59..]) != 0 || (light[0x58] & 0xF0) != 0)
                throw new NotSupportedException("A GTA IV light contains reserved values the openFormats light descriptor cannot represent.");

            output.Open(FormattableString.Invariant($"Attribute {i}"));
            foreach (var (name, offset) in LightVectors)
                output.Line($"{name} {Format(LightFloat(light, offset))} {Format(LightFloat(light, offset + 4))} {Format(LightFloat(light, offset + 8))}");
            output.Line(FormattableString.Invariant($"Color {light[0x28]} {light[0x29]} {light[0x2A]} {light[0x2B]}"));
            foreach (var (name, offset) in LightScalars)
                output.Number(name, LightFloat(light, offset));
            foreach (var (name, offset) in LightWords)
                output.Line(FormattableString.Invariant($"{name} ${BinaryPrimitives.ReadUInt32LittleEndian(light[offset..]):X8}"));
            byte flags = light[0x58];
            output.Line(string.Join(' ', LightFlags.Where((_, bit) => (flags & (1 << bit)) != 0).Prepend("TypeFlags")));
            string type = light[0x5B] switch
            {
                1 => "Omni",
                2 => "Spot",
                byte value => value.ToString(CultureInfo.InvariantCulture),
            };
            output.Line("Type " + type);
            foreach (var (name, offset) in LightTypeScalars)
                output.Number(name, LightFloat(light, offset));
            output.Line(FormattableString.Invariant($"BoneID {BinaryPrimitives.ReadUInt16LittleEndian(light[0x68..])}"));
            output.Line(FormattableString.Invariant($"_f66 {BinaryPrimitives.ReadUInt16LittleEndian(light[0x6A..])}"));
            output.Close();
        }
        return output.Finish();
    }

    static byte[] ReadLights(Node section, string directory)
    {
        var reference = Require(Properties(ReadOftBlock(section), "light"), "light");
        return ReadLightSidecar(reference, directory);
    }

    internal static byte[] ReadLightSidecar(Node reference, string directory)
    {
        string filename = ReadOftValues(reference, 1)[1];
        if (filename.Equals("empty", StringComparison.OrdinalIgnoreCase))
            return [];
        string path = OtdFile.ResolveSibling(directory, filename, ".light");
        var attributes = ReadNodes(path, LightVersion, allowEmpty: true);
        if (attributes.Count > ushort.MaxValue)
            throw new InvalidDataException("The GTA IV light sidecar has too many lights.");

        var data = new byte[attributes.Count * LightRecordSize];
        for (int i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            if (!IsOftField(attribute, "Attribute") || Count(attribute, 0, ushort.MaxValue) != i)
                throw new InvalidDataException("Light attributes must be listed by consecutive indices starting at zero.");
            var fields = Properties(attribute.Block, LightPropertyNames);
            var light = data.AsSpan(i * LightRecordSize, LightRecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(light, LightRecordDefault);
            foreach (var (name, offset) in LightVectors)
            {
                var values = ReadOftValues(Require(fields, name), 3);
                for (int component = 0; component < 3; component++)
                    BinaryPrimitives.WriteSingleLittleEndian(light[(offset + component * 4)..], ParseFloat(values[component + 1]));
            }
            var color = ReadOftValues(Require(fields, "Color"), 4);
            for (int component = 0; component < 4; component++)
                light[0x28 + component] = (byte)ReadOftUnsigned(color[component + 1], "Color", byte.MaxValue);
            foreach (var (name, offset) in LightScalars)
                BinaryPrimitives.WriteSingleLittleEndian(light[offset..], ReadOftNumber(Require(fields, name)));
            foreach (var (name, offset) in LightWords)
                BinaryPrimitives.WriteUInt32LittleEndian(light[offset..], ReadLightWord(Require(fields, name)));
            light[0x58] = ReadLightFlags(Require(fields, "TypeFlags"));
            string type = ReadOftValues(Require(fields, "Type"), 1)[1];
            light[0x5B] = type.ToUpperInvariant() switch
            {
                "OMNI" => 1,
                "SPOT" => 2,
                _ => (byte)ReadOftUnsigned(type, "Type", byte.MaxValue),
            };
            foreach (var (name, offset) in LightTypeScalars)
                BinaryPrimitives.WriteSingleLittleEndian(light[offset..], ReadOftNumber(Require(fields, name)));
            BinaryPrimitives.WriteUInt16LittleEndian(light[0x68..], (ushort)ReadOftUnsigned(Require(fields, "BoneID"), ushort.MaxValue));
            BinaryPrimitives.WriteUInt16LittleEndian(light[0x6A..], (ushort)ReadOftUnsigned(Require(fields, "_f66"), ushort.MaxValue));
        }
        return data;
    }

    static float LightFloat(ReadOnlySpan<byte> light, int offset) => BinaryPrimitives.ReadSingleLittleEndian(light[offset..]);

    static uint ReadLightWord(Node node)
    {
        string value = ReadOftValues(node, 1)[1];
        int prefix = value.StartsWith('$') ? 1 : value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        if (prefix == 0)
            return ReadOftUnsigned(value, node.Name, uint.MaxValue);
        if (uint.TryParse(value.AsSpan(prefix), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint parsed))
            return parsed;
        throw new InvalidDataException($"The OFT {node.Name} field requires a hexadecimal word.");
    }

    static byte ReadLightFlags(Node node)
    {
        if (node.Body != null)
            throw new InvalidDataException("The OFT TypeFlags field cannot contain a block.");
        byte flags = 0;
        foreach (string value in node.Tokens.Skip(1))
        {
            int bit = Array.FindIndex(LightFlags, name => name.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (bit < 0 || (flags & (1 << bit)) != 0)
                throw new InvalidDataException($"Unknown or repeated OFT light flag '{value}'.");
            flags |= (byte)(1 << bit);
        }
        return flags;
    }
}
