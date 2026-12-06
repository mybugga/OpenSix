using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class PlacementFile
{
    /// <summary>Encodes a PC openFormats placement document as version 3 or version 5 WPL.</summary>
    public static byte[] FromText(string text, int? expectedVersion = null)
    {
        using var reader = new StringReader(text);
        SectionLayout[]? layouts = null;
        var records = new Dictionary<Section, List<byte[]>>();
        Section? section = null;
        int version = 0;
        int lineNumber = 0;
        while (reader.ReadLine() is { } input)
        {
            lineNumber++;
            string line = (lineNumber == 1 ? input.TrimStart('\uFEFF') : input).Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (layouts == null)
            {
                if (!line.StartsWith("version", StringComparison.OrdinalIgnoreCase) || line.Length <= 7 ||
                    (line[7] != ',' && !char.IsWhiteSpace(line[7])) ||
                    !int.TryParse(line.AsSpan(7).Trim().TrimStart(',').Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out version) ||
                    version is not (3 or 5))
                    throw new InvalidDataException($"Line {lineNumber} must declare OPL version 3 or 5.");
                if (expectedVersion is int expected && version != expected)
                    throw new InvalidDataException($"OPL version {version} does not match placement version {expected} for this game.");
                layouts = version == 3 ? Version3Layout : Version5Layout;
                foreach (var layout in layouts)
                    records.Add(layout.Section, []);
                continue;
            }

            if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                if (section == null)
                    throw new InvalidDataException($"Line {lineNumber} closes an OPL section that is not open.");
                section = null;
                continue;
            }

            if (section is not { } current)
            {
                int index = Array.FindIndex(SectionNames, name => name.Equals(line, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    throw new InvalidDataException($"Line {lineNumber} has an unknown OPL section '{line}'.");
                section = (Section)index;
                continue;
            }

            string sectionName = SectionNames[(int)current];
            if (!records.TryGetValue(current, out var rows))
                throw new InvalidDataException($"Line {lineNumber} contains an {sectionName} row that OPL version {version} cannot store.");

            var rowLayout = Array.Find(layouts, layout => layout.Section == current);
            try
            {
                rows.Add(ReadRow(rowLayout, line));
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"Line {lineNumber} in {sectionName}. {error.Message}", error);
            }
        }

        if (layouts == null)
            throw new InvalidDataException("The OPL file has no version declaration.");
        if (section is { } unclosed)
            throw new InvalidDataException($"The {SectionNames[(int)unclosed]} OPL section is missing its end marker.");

        int headerSize = version == 3 ? 0x44 : 0x4C;
        long size = headerSize + layouts.Sum(layout => (long)records[layout.Section].Count * layout.RecordSize);
        if (size > Array.MaxLength)
            throw new InvalidDataException("The WPL file exceeds its supported size.");

        var file = new byte[(int)size];
        BinaryPrimitives.WriteInt32LittleEndian(file, version);
        int offset = headerSize;
        foreach (var layout in layouts)
        {
            var rows = records[layout.Section];
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(layout.CountOffset), rows.Count);
            foreach (byte[] row in rows)
            {
                row.CopyTo(file, offset);
                offset += row.Length;
            }
        }
        return file;
    }

    static byte[] ReadRow(SectionLayout layout, string line)
    {
        var data = new byte[layout.RecordSize];
        var row = new BinaryRow(SplitFields(line), data);
        switch (layout.Section)
        {
            case Section.Instances:
                row.Floats(0, 7);
                row.Hash(0x1C);
                row.Words(0x20, 3);
                row.Floats(0x2C, 1);
                if (data.Length == 56)
                    row.Words(0x30, 2);
                break;
            case Section.Garages:
                row.Floats(0, 8);
                row.Words(0x20, 2);
                row.Name(0x28, 8);
                break;
            case Section.Cars:
                row.Floats(0, 6);
                row.Hash(0x18);
                row.Words(0x1C, 7);
                break;
            case Section.Timecycles:
                row.Floats(0, 8);
                row.Words(0x20, 3);
                break;
            case Section.MultiplayerObjects:
                row.Name(0, 24);
                row.Words(0x18, 3);
                row.Floats(0x24, 7);
                break;
            case Section.LodModels:
                row.Floats(0, 6);
                int modelCount = row.IntegerInRange(10);
                int flags = row.IntegerInRange(byte.MaxValue);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x18), (uint)modelCount | ((uint)flags << 24));
                for (int index = 0; index < modelCount; index++)
                {
                    string name = row.Name(0x44 + index * 32, 32);
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x1C + index * 4), GtaHash.JoaatUtf16(name));
                }
                // The native saver fills inactive slots with the last active model.
                for (int index = modelCount; index is > 0 and < 10; index++)
                {
                    data.AsSpan(0x1C + (modelCount - 1) * 4, 4).CopyTo(data.AsSpan(0x1C + index * 4, 4));
                    data.AsSpan(0x44 + (modelCount - 1) * 32, 32).CopyTo(data.AsSpan(0x44 + index * 32, 32));
                }
                break;
            case Section.SlowZones:
                row.Floats(0, 6);
                break;
            case Section.Lights:
                row.Words(0, 1);
                row.Floats(0x04, 9);
                for (int offset = 0x2B; offset >= 0x28; offset--)
                    row.Byte(offset);
                row.Floats(0x2C, 8);
                row.Words(0x4C, 2);
                row.Floats(0x54, 1);
                for (int offset = 0x58; offset <= 0x5B; offset++)
                    row.Byte(offset);
                row.Floats(0x5C, 3);
                row.Words(0x68, 1);
                row.Floats(0x6C, 2);
                break;
            case Section.Blocks:
                row.Words(0, 1);
                row.Name(4, 0x5C, blockDescription: true);
                row.Words(0x60, 1);
                row.Floats(0x64, 8);
                break;
        }
        row.CheckEnd();
        return data;
    }

    static List<string> SplitFields(string line)
    {
        var fields = new List<string>();
        int offset = 0;
        while (true)
        {
            while (offset < line.Length && char.IsWhiteSpace(line[offset]))
                offset++;
            if (offset < line.Length && line[offset] == '"')
            {
                var field = new StringBuilder();
                offset++;
                while (true)
                {
                    int quote = line.IndexOf('"', offset);
                    if (quote < 0)
                        throw new InvalidDataException("A quoted field is missing its closing quote.");
                    field.Append(line, offset, quote - offset);
                    offset = quote + 1;
                    if (offset == line.Length || line[offset] != '"')
                        break;
                    field.Append('"');
                    offset++;
                }
                while (offset < line.Length && char.IsWhiteSpace(line[offset]))
                    offset++;
                if (offset < line.Length && line[offset] != ',')
                    throw new InvalidDataException("A quoted field must end at a comma or the end of the row.");
                fields.Add(field.ToString());
            }
            else
            {
                int separator = line.IndexOf(',', offset);
                if (separator < 0)
                    separator = line.Length;
                ReadOnlySpan<char> field = line.AsSpan(offset, separator - offset).TrimEnd();
                if (field.Contains('"'))
                    throw new InvalidDataException("Quotes within a field must be enclosed and doubled.");
                fields.Add(field.ToString());
                offset = separator;
            }
            if (offset == line.Length)
                return fields;
            offset++;
        }
    }

    sealed class BinaryRow(List<string> fields, byte[] data)
    {
        int index;

        public void Floats(int offset, int count)
        {
            for (int end = offset + count * 4; offset < end; offset += 4)
            {
                string token = Next();
                if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                    (float.IsInfinity(value) && !token.EndsWith("Infinity", StringComparison.OrdinalIgnoreCase)))
                    throw Error("Expected a single-precision number.");
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
            }
        }

        public void Words(int offset, int count)
        {
            for (int end = offset + count * 4; offset < end; offset += 4)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), ParseWord(Next()));
        }

        public void Byte(int offset) => data[offset] = (byte)IntegerInRange(byte.MaxValue);

        public void Hash(int offset)
        {
            string name = Next();
            uint hash = name.StartsWith("hash:", StringComparison.OrdinalIgnoreCase)
                ? ParseWord(name.AsSpan(5).Trim()) : GtaHash.JoaatUtf16(name);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), hash);
        }

        public string Name(int offset, int length, bool blockDescription = false)
        {
            string name = Next();
            if (blockDescription)
                name = name.Replace(';', ',');
            if (name.Contains('\0'))
                throw Error("Text fields cannot contain a null character.");
            byte[] bytes = TextEncoding.GetBytes(name);
            if (bytes.Length > length || TextEncoding.GetString(bytes) != name)
                throw Error($"Text must fit in the {length}-byte placement field and use its encoding.");
            bytes.CopyTo(data, offset);
            return name;
        }

        public int IntegerInRange(int maximum)
        {
            uint value = ParseWord(Next());
            if (value > maximum)
                throw Error($"Expected an integer between 0 and {maximum}.");
            return (int)value;
        }

        public void CheckEnd()
        {
            if (index != fields.Count)
                throw new InvalidDataException($"Found extra fields after column {index}.");
        }

        string Next()
        {
            if (index == fields.Count)
                throw new InvalidDataException($"Missing field at column {index + 1}.");
            return fields[index++];
        }

        uint ParseWord(ReadOnlySpan<char> token)
        {
            int prefix = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 2 : token.StartsWith('$') ? 1 : 0;
            if (prefix != 0 && uint.TryParse(token[prefix..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hex))
                return hex;
            if (prefix == 0 && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) &&
                number is >= int.MinValue and <= uint.MaxValue)
                return unchecked((uint)number);
            throw Error("Expected a 32-bit integer.");
        }

        InvalidDataException Error(string message) => new($"Column {index}. {message}");
    }
}
