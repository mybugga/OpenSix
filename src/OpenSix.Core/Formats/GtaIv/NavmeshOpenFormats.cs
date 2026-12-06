using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Converts PC GTA IV and EFLC navigation meshes to OpenIV ONV descriptors.</summary>
public static partial class NavmeshOpenFormats
{
    const string VersionLine = "Version 1 1";
    const uint SystemBase = 0x50000000;
    const int VertexSize = 6;
    const int EdgeSize = 8;
    const int PolygonSize = 0x28;
    const int PortalSize = 0x16;
    const int BoundsSize = 0x0C;
    const int SectorSize = 0x40;
    const int SectorDataSize = 0x10;
    const int RootSize = 0xA0;
    const int MaxSectorDepth = 64;

    public static string ToText(byte[] resource)
    {
        var (system, graphics) = Rsc5Resource.ReadSegments(resource);
        if (Word(resource, 4) != 1)
            throw new InvalidDataException("ONV export requires a version 1 WNV resource.");
        return new Exporter(system, graphics).Export();
    }

    sealed class Exporter(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        readonly Document document = new(VersionLine);
        readonly HashSet<uint> sectors = [];

        public string Export()
        {
            var root = Read(SystemBase, 1, RootSize);
            document.Line("Sizes " + FormatVector(root[0x40..]));
            document.Line(FormattableString.Invariant($"Flags {Word(root, 0x50)}"));
            WriteRows("Vertices", Word(root, 0x58), Length(root, 0x78), VertexSize, WriteVertex);
            WriteIndices("Indices", Word(root, 0x60), Length(root, 0x68));
            WriteRows("Edges", Word(root, 0x64), Length(root, 0x68), EdgeSize, WriteEdge);
            WriteRows("Polys", Word(root, 0x6C), Length(root, 0x7C), PolygonSize, WritePolygon);
            WriteSector("SectorTree", Word(root, 0x70), 0);
            WriteRows("Portals", Word(root, 0x74), Length(root, 0x8C), PortalSize, WritePortal);
            document.Line(FormattableString.Invariant($"SectorID {Word(root, 0x80)}"));
            return document.Finish();
        }

        void WriteSector(string label, uint pointer, int depth)
        {
            if (pointer is 0 or uint.MaxValue)
            {
                if (depth == 0)
                    throw new InvalidDataException("The WNV has no sector tree for ONV export.");
                document.Line(label + " null");
                return;
            }
            if (depth > MaxSectorDepth || !sectors.Add(pointer))
                throw new InvalidDataException("The WNV sector tree is too deep or repeats a node.");

            var sector = Read(pointer, 1, SectorSize);
            document.Open(label);
            document.Line("AABBMin " + FormatVector(sector));
            document.Line("AABBMax " + FormatVector(sector[0x10..]));
            uint leaf = Word(sector, 0x2C);
            if (leaf is 0 or uint.MaxValue)
                document.Line("SectorData null");
            else
            {
                var data = Read(leaf, 1, SectorDataSize);
                document.Open("SectorData");
                WriteIndices("PolyIndices", Word(data, 4), Half(data, 0x0C));
                WriteRows("Bounds", Word(data, 8), Half(data, 0x0E), BoundsSize, WriteBound);
                document.Close();
            }
            for (int child = 0; child < 4; child++)
                WriteSector(FormattableString.Invariant($"SubTree{child}"), Word(sector, 0x30 + child * 4), depth + 1);
            document.Close();
        }

        void WriteIndices(string label, uint pointer, int count)
        {
            string header = FormattableString.Invariant($"{label} {count}");
            if (count == 0)
            {
                document.Line(header);
                return;
            }
            var rows = Read(pointer, count, 2);
            document.Open(header);
            var values = new string[15];
            for (int index = 0; index < count; index += values.Length)
            {
                int length = Math.Min(values.Length, count - index);
                for (int item = 0; item < length; item++)
                    values[item] = Half(rows, (index + item) * 2).ToString(CultureInfo.InvariantCulture);
                document.Line(string.Join(" ", values, 0, length));
            }
            document.Close();
        }

        void WriteRows(string label, uint pointer, int count, int width, Func<ReadOnlySpan<byte>, string> format)
        {
            string header = FormattableString.Invariant($"{label} {count}");
            if (count == 0)
            {
                document.Line(header);
                return;
            }
            var rows = Read(pointer, count, width);
            document.Open(header);
            for (int row = 0; row < rows.Length; row += width)
                document.Line(format(rows.Slice(row, width)));
            document.Close();
        }

        ReadOnlySpan<byte> Read(uint pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var segment = (pointer >> 28) switch
            {
                5 => system.Span,
                6 => graphics.Span,
                _ => throw new InvalidDataException($"WNV pointer 0x{pointer:X8} has an unknown segment."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || count > (segment.Length - offset) / stride)
                throw new InvalidDataException($"WNV pointer 0x{pointer:X8} exceeds its resource segment.");
            return segment.Slice(offset, count * stride);
        }
    }

    static string WriteVertex(ReadOnlySpan<byte> row) =>
        FormattableString.Invariant($"{Half(row, 0)} {Half(row, 2)} {Half(row, 4)}");
    static string WriteBound(ReadOnlySpan<byte> row) => WriteVertex(row) + " " + Half(row, 6).ToString(CultureInfo.InvariantCulture);

    static string WriteEdge(ReadOnlySpan<byte> row)
    {
        uint first = Word(row, 0), second = Word(row, 4);
        return FormattableString.Invariant(
            $"{EdgeIndex(first & 0xFFF, 0xFFF)} {first >> 12 & 0xF} {EdgeIndex(first >> 16, 0xFFFF)} {EdgeIndex(second & 0xFFF, 0xFFF)} {EdgeIndex(second >> 12 & 0xFFFF, 0xFFFF)} {second >> 28 & 1}");
    }

    static int EdgeIndex(uint value, uint maximum) => value == maximum ? -1 : (int)value;

    static string WritePolygon(ReadOnlySpan<byte> row) => FormattableString.Invariant(
        $"{Half(row, 4)} {Word(row, 0) >> 21 & 0xF} {Half(row, 0)} {Word(row, 4) >> 29} {Half(row, 0x1C)}");

    static string WritePortal(ReadOnlySpan<byte> row)
    {
        var fields = new string[12];
        for (int index = 0; index < 10; index++)
            fields[index] = Half(row, index * 2).ToString(CultureInfo.InvariantCulture);
        fields[10] = row[20].ToString(CultureInfo.InvariantCulture);
        fields[11] = row[21].ToString(CultureInfo.InvariantCulture);
        return string.Join(' ', fields);
    }

    static string FormatVector(ReadOnlySpan<byte> data)
    {
        string xyz = string.Join(' ', Coordinate(Float(data, 0)), Coordinate(Float(data, 4)), Coordinate(Float(data, 8)));
        float w = Float(data, 12);
        return float.IsNaN(w) ? xyz : xyz + " " + Coordinate(w);
    }

    static string Coordinate(float value) => float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) :
        throw new InvalidDataException("A WNV coordinate is not finite.");

    static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    static int Length(ReadOnlySpan<byte> data, int offset) =>
        Word(data, offset) is <= int.MaxValue and var count ? (int)count : throw new InvalidDataException("A WNV table count is too large.");
}
