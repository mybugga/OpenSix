using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>PC binary placement files used by GTA IV, EFLC and Max Payne 3.</summary>
public static partial class PlacementFile
{
    enum Section { Instances, Garages, Cars, Timecycles, MultiplayerObjects, LodModels, SlowZones, Lights, Blocks }

    readonly record struct SectionLayout(Section Section, int CountOffset, int RecordSize);

    // The binary record order differs from the order of sections in OPL text.
    static readonly SectionLayout[] Version3Layout =
    [
        new(Section.Instances, 0x04, 48), new(Section.Garages, 0x0C, 48), new(Section.Cars, 0x10, 56),
        new(Section.Timecycles, 0x14, 44), new(Section.Blocks, 0x40, 132), new(Section.MultiplayerObjects, 0x24, 64),
        new(Section.LodModels, 0x28, 388), new(Section.SlowZones, 0x30, 24),
    ];

    static readonly SectionLayout[] Version5Layout =
    [
        new(Section.Instances, 0x04, 56), new(Section.Timecycles, 0x14, 44),
        new(Section.Blocks, 0x40, 132), new(Section.Lights, 0x30, 116),
    ];

    static readonly string[] SectionNames = ["inst", "grge", "cars", "tcyc", "mlop", "lodm", "slow", "2dfx", "blok"];
    static readonly Encoding TextEncoding = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1;

    public static string ToText(ReadOnlySpan<byte> file, Func<uint, string?>? resolveName = null)
    {
        Span<(int Start, int Count, int Size)> sections = stackalloc (int, int, int)[SectionNames.Length];
        int version = ReadSections(file, sections);
        var text = new StringBuilder();
        text.AppendLine(version == 3 ? "# GTA IV Binary Placement File" : "# Max Payne 3 Binary Placement File");
        text.Append("version ").Append(version).AppendLine();
        for (int section = 0; section < sections.Length; section++)
        {
            if (version == 3 && section == (int)Section.Lights)
                continue;
            text.AppendLine(SectionNames[section]);
            var (start, count, size) = sections[section];
            for (int index = 0; index < count; index++)
            {
                var row = new TextRow(file.Slice(start + index * size, size), text, resolveName);
                WriteRow((Section)section, row);
                text.AppendLine();
            }
            text.AppendLine("end");
        }
        return text.ToString();
    }

    static int ReadSections(ReadOnlySpan<byte> file, Span<(int Start, int Count, int Size)> sections)
    {
        int version = file.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(file) : 0;
        int headerSize = version switch
        {
            3 => 0x44,
            5 => 0x4C,
            _ => throw new InvalidDataException("Not a supported PC binary placement file."),
        };
        if (file.Length < headerSize)
            throw new InvalidDataException("The binary placement header is truncated.");

        sections.Clear();
        int offset = headerSize;
        foreach (var layout in version == 3 ? Version3Layout : Version5Layout)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(file[layout.CountOffset..]);
            if (count > (file.Length - offset) / layout.RecordSize)
                throw new InvalidDataException($"The {SectionNames[(int)layout.Section]} placement section is truncated.");
            sections[(int)layout.Section] = (offset, (int)count, layout.RecordSize);
            offset += (int)count * layout.RecordSize;
        }
        if (file[offset..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The binary placement file contains additional record data.");

        return version;
    }

    static void WriteRow(Section section, TextRow row)
    {
        switch (section)
        {
            case Section.Instances:
                row.Floats(0, 7);
                row.Hash(0x1C);
                row.Unsigned(0x20);
                row.Signed(0x24);
                row.Signed(0x28);
                row.Floats(0x2C, 1);
                if (row.Length == 56)
                {
                    row.Signed(0x30);
                    row.Signed(0x34);
                }
                break;
            case Section.Garages:
                row.Floats(0, 8);
                row.Unsigned(0x20);
                row.Unsigned(0x24);
                row.AppendName(row.ReadName(0x28, 8));
                break;
            case Section.Cars:
                row.Floats(0, 6);
                row.Hash(0x18);
                for (int offset = 0x1C; offset <= 0x28; offset += 4)
                    row.Signed(offset);
                for (int offset = 0x2C; offset <= 0x34; offset += 4)
                    row.Unsigned(offset);
                break;
            case Section.Timecycles:
                row.Floats(0, 8);
                row.Unsigned(0x20);
                row.Unsigned(0x24);
                row.Unsigned(0x28);
                break;
            case Section.MultiplayerObjects:
                row.AppendName(row.ReadName(0, 24));
                row.Unsigned(0x18);
                row.Unsigned(0x1C);
                row.Unsigned(0x20);
                row.Floats(0x24, 7);
                break;
            case Section.LodModels:
                row.Floats(0, 6);
                int modelCount = row.Word(0x18) & 0xFFF;
                if (modelCount > 10)
                    throw new InvalidDataException("The LOD model placement has more than ten entries.");
                row.Append(modelCount.ToString(CultureInfo.InvariantCulture));
                row.Byte(0x1B);
                for (int index = 0; index < modelCount; index++)
                    row.AppendName(row.ReadName(0x44 + index * 32, 32));
                break;
            case Section.SlowZones:
                row.Floats(0, 6);
                break;
            case Section.Lights:
                row.Unsigned(0);
                row.Floats(0x04, 3, "G8");
                row.Floats(0x10, 6);
                for (int offset = 0x2B; offset >= 0x28; offset--)
                    row.Byte(offset);
                row.Floats(0x2C, 8);
                row.Unsigned(0x4C);
                row.Unsigned(0x50);
                row.Floats(0x54, 1);
                for (int offset = 0x58; offset <= 0x5B; offset++)
                    row.Byte(offset);
                row.Floats(0x5C, 3);
                row.Signed(0x68);
                row.Floats(0x6C, 2);
                break;
            case Section.Blocks:
                row.Unsigned(0);
                row.AppendName(row.ReadName(4, 0x5C).Replace(',', ';'), alwaysQuote: true);
                row.Unsigned(0x60);
                row.Floats(0x64, 8);
                break;
        }
    }

    ref struct TextRow
    {
        readonly ReadOnlySpan<byte> bytes;
        readonly StringBuilder text;
        readonly Func<uint, string?>? resolveName;
        bool first;

        public TextRow(ReadOnlySpan<byte> bytes, StringBuilder text, Func<uint, string?>? resolveName)
        {
            this.bytes = bytes;
            this.text = text;
            this.resolveName = resolveName;
            first = true;
        }

        public int Length => bytes.Length;

        public void Append(string field)
        {
            if (!first)
                text.Append(", ");
            text.Append(field);
            first = false;
        }

        public void Floats(int offset, int count, string format = "G7")
        {
            for (int end = offset + count * 4; offset < end; offset += 4)
            {
                float value = BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
                string field = value.ToString(format, CultureInfo.InvariantCulture);
                if (float.IsFinite(value) && float.Parse(field, CultureInfo.InvariantCulture) != value)
                    field = value.ToString("R", CultureInfo.InvariantCulture);
                Append(field);
            }
        }

        public void Signed(int offset) =>
            Append(BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]).ToString(CultureInfo.InvariantCulture));

        public void Unsigned(int offset) =>
            Append(BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]).ToString(CultureInfo.InvariantCulture));

        public void Byte(int offset) => Append(bytes[offset].ToString(CultureInfo.InvariantCulture));

        public ushort Word(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

        public void Hash(int offset)
        {
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
            AppendName(resolveName?.Invoke(hash) ?? "hash:" + hash.ToString(CultureInfo.InvariantCulture));
        }

        public void AppendName(string name, bool alwaysQuote = false) =>
            Append(alwaysQuote || name.Any(character => character is ',' or '"' || char.IsWhiteSpace(character))
                ? '"' + name.Replace("\"", "\"\"") + '"' : name);

        public string ReadName(int offset, int length)
        {
            var name = bytes.Slice(offset, length);
            int terminator = name.IndexOf((byte)0);
            return TextEncoding.GetString(terminator < 0 ? name : name[..terminator]);
        }
    }
}
