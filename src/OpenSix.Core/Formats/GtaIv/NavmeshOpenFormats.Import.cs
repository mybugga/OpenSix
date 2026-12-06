using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class NavmeshOpenFormats
{
    /// <summary>Builds a version 1 PC WNV from an ONV descriptor.</summary>
    public static byte[] FromText(string text) => new Importer().Import(text);

    delegate void EncodeRow(ReadOnlySpan<int> values, Span<byte> output);

    sealed class Importer
    {
        readonly MemoryStream system = new();
        int nativeDataSize = RootSize;
        int boundCount;
        int polygonCount;

        public byte[] Import(string text)
        {
            using var output = system;
            var root = Fields(ReadDocument(text), "Sizes", "Flags", "Vertices", "Indices", "Edges", "Polys", "SectorTree",
                "Portals", "SectorID");
            var size = Vector(root["Sizes"]);
            if (size.X < 0 || size.Y < 0 || size.Z < 0)
                throw Error(root["Sizes"], "A navigation mesh extent is negative.");
            var sectorId = Value(root["SectorID"]);
            if (sectorId > 0xFFF)
                throw Error(root["SectorID"], "A sector ID exceeds twelve bits.");

            var vertices = Rows(root["Vertices"], VertexSize, 3, EncodeWords);
            var indices = Indices(root["Indices"]);
            var edges = Rows(root["Edges"], EdgeSize, 6, EncodeEdge);
            var polygons = Rows(root["Polys"], PolygonSize, 5, EncodePolygon);
            var portals = Rows(root["Portals"], PortalSize, 12, EncodePortal);
            var sector = root["SectorTree"];
            var sectorFields = SectorFields(sector);
            var origin = Vector(sectorFields["AABBMin"]);
            polygonCount = polygons.Length / PolygonSize;
            if (indices.Length / 2 != edges.Length / EdgeSize)
                throw Error(root["Edges"], "Each navigation index requires one edge.");
            CompletePolygons(polygons, indices, vertices, size, origin, sectorId);

            system.SetLength(RootSize);
            var header = new byte[RootSize];
            header.AsSpan(0x94, 12).Fill(0xCD);
            PutVector(header.AsSpan(0x40), size);
            PutWord(header.AsSpan(0x50), Value(root["Flags"]));
            PutArray(header, 0x58, 0x78, vertices, VertexSize);
            PutArray(header, 0x60, 0x68, indices, 2);
            PutWord(header.AsSpan(0x64), Append(edges));
            PutArray(header, 0x6C, 0x7C, polygons, PolygonSize);
            PutWord(header.AsSpan(0x70), WriteSector(sectorFields, 0));
            PutWord(header.AsSpan(0x74), Append(portals));
            PutWord(header.AsSpan(0x80), sectorId);
            PutWord(header.AsSpan(0x84), (uint)(nativeDataSize - portals.Length));
            PutWord(header.AsSpan(0x88), (uint)boundCount);
            PutWord(header.AsSpan(0x8C), (uint)(portals.Length / PortalSize));
            system.Position = 0;
            system.Write(header);
            return PackResource(system);
        }

        void PutArray(byte[] header, int pointer, int length, byte[] data, int stride)
        {
            PutWord(header.AsSpan(pointer), Append(data));
            PutWord(header.AsSpan(length), (uint)(data.Length / stride));
        }

        static Dictionary<string, Node> SectorFields(Node node) =>
            Fields(Group(node), "AABBMin", "AABBMax", "SectorData", "SubTree0", "SubTree1", "SubTree2", "SubTree3");

        uint WriteSector(Dictionary<string, Node> fields, int depth)
        {
            if (depth > MaxSectorDepth)
                throw new InvalidDataException("The ONV sector tree is too deep.");
            var minimum = Vector(fields["AABBMin"]);
            var maximum = Vector(fields["AABBMax"]);
            if (minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z)
                throw Error(fields["AABBMax"], "A sector maximum is smaller than its minimum.");
            var sector = new byte[SectorSize];
            PutVector(sector, minimum);
            PutVector(sector.AsSpan(0x10), maximum);
            PutAabb(sector.AsSpan(0x20), new Vector3(minimum.X, minimum.Y, minimum.Z), new Vector3(maximum.X, maximum.Y, maximum.Z));
            var leaf = fields["SectorData"];
            bool hasData = !IsNull(leaf);
            if (hasData)
                PutWord(sector.AsSpan(0x2C), WriteLeaf(leaf));
            for (int child = 0; child < 4; child++)
            {
                var node = fields[FormattableString.Invariant($"SubTree{child}")];
                if (!IsNull(node))
                {
                    if (hasData)
                        throw Error(node, "A sector with leaf data cannot also have a child.");
                    PutWord(sector.AsSpan(0x30 + child * 4), WriteSector(SectorFields(node), depth + 1));
                }
            }
            return Append(sector);
        }

        uint WriteLeaf(Node node)
        {
            var fields = Fields(Group(node), "PolyIndices", "Bounds");
            var indices = Indices(fields["PolyIndices"], ushort.MaxValue);
            var bounds = Rows(fields["Bounds"], BoundsSize, 4, EncodeWords, ushort.MaxValue);
            for (int i = 0; i < indices.Length; i += 2)
                if (Half(indices, i) >= polygonCount)
                    throw Error(fields["PolyIndices"], "A sector references a missing polygon.");
            if (boundCount > ushort.MaxValue)
                throw Error(fields["Bounds"], "The sector's first navigation bound exceeds the WNV index range.");
            Span<byte> leaf = stackalloc byte[SectorDataSize];
            leaf.Clear();
            PutHalf(leaf, boundCount);
            PutWord(leaf[4..], Append(indices));
            PutWord(leaf[8..], Append(bounds));
            PutHalf(leaf[0x0C..], indices.Length / 2);
            PutHalf(leaf[0x0E..], bounds.Length / BoundsSize);
            boundCount += bounds.Length / BoundsSize;
            return Append(leaf);
        }

        uint Append(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty)
                return 0;
            long offset = (system.Length + 15) & -16L;
            if (offset + data.Length > 0x10000000)
                throw new InvalidDataException("The rebuilt WNV exceeds the RSC5 pointer range.");
            system.Position = offset;
            system.Write(data);
            nativeDataSize += data.Length;
            return SystemBase + (uint)offset;
        }
    }

    static void CompletePolygons(Span<byte> polygons, ReadOnlySpan<byte> indices, ReadOnlySpan<byte> vertices,
        Vector4 size, Vector4 origin, uint sectorId)
    {
        int indexCount = indices.Length / 2, vertexCount = vertices.Length / VertexSize;
        for (int at = 0; at < indices.Length; at += 2)
            if (Half(indices, at) >= vertexCount)
                throw new InvalidDataException("An ONV index points past the vertex table.");

        var scale = new Vector3(size.X, size.Y, size.Z) / 65536f;
        var pivot = new Vector3(origin.X, origin.Y, origin.Z);
        for (int offset = 0; offset < polygons.Length; offset += PolygonSize)
        {
            var polygon = polygons.Slice(offset, PolygonSize);
            int count = (int)(Word(polygon, 0) >> 21 & 0xF), start = Half(polygon, 4);
            if (count < 3 || start + count > indexCount)
                throw new InvalidDataException("An ONV polygon has an invalid index range.");
            PutWord(polygon[4..], Word(polygon, 4) | sectorId << 17);
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            int centerX = 0, centerY = 0;
            for (int index = 0; index < count; index++)
            {
                int vertex = Half(indices, (start + index) * 2) * VertexSize;
                int x = Half(vertices, vertex), y = Half(vertices, vertex + 2), z = Half(vertices, vertex + 4);
                var pt = new Vector3(x, y, z) * scale + pivot;
                minimum = Vector3.Min(minimum, pt);
                maximum = Vector3.Max(maximum, pt);
                centerX += x;
                centerY += y;
            }
            PutAabb(polygon[0x10..], minimum, maximum);
            PutHalf(polygon[0x1E..], centerX / count);
            PutHalf(polygon[0x20..], centerY / count);
        }
    }

    static void PutAabb(Span<byte> data, Vector3 min, Vector3 max)
    {
        PutHalf(data, Quantize(min.X));
        PutHalf(data[2..], Quantize(max.X));
        PutHalf(data[4..], Quantize(min.Y));
        PutHalf(data[6..], Quantize(max.Y));
        PutHalf(data[8..], Quantize(min.Z));
        PutHalf(data[10..], Quantize(max.Z));
    }

    static int Quantize(float value) =>
        MathF.Truncate(value * 8f) is >= short.MinValue and <= short.MaxValue and var quantized ? (int)quantized :
            throw new InvalidDataException("An ONV bound is outside the WNV quantization range.");

    static void EncodeWords(ReadOnlySpan<int> values, Span<byte> output)
    {
        for (int i = 0; i < values.Length; i++)
            PutHalf(output[(i * 2)..], CheckedRange(values[i], ushort.MaxValue));
    }

    static void EncodeEdge(ReadOnlySpan<int> values, Span<byte> output)
    {
        uint sectorA = EncodeIndex(values[0], 0xFFF), polygonA = EncodeIndex(values[2], 0xFFFF);
        uint sectorB = EncodeIndex(values[3], 0xFFF), polygonB = EncodeIndex(values[4], 0xFFFF);
        PutWord(output, sectorA | (uint)CheckedRange(values[1], 0xF) << 12 | polygonA << 16);
        // OpenIV initializes the three edge bits omitted from the descriptor to 6.
        PutWord(output[4..], sectorB | polygonB << 12 | (uint)CheckedRange(values[5], 1) << 28 | 6u << 29);
    }

    static uint EncodeIndex(int value, int sentinel) => (uint)(value == -1 ? sentinel : CheckedRange(value, sentinel));

    static void EncodePolygon(ReadOnlySpan<int> values, Span<byte> output)
    {
        // OpenIV restores this high polygon flag value while reading the five text fields.
        PutWord(output, 0x66u << 25 | (uint)CheckedRange(values[1], 0xF) << 21 | (uint)CheckedRange(values[2], ushort.MaxValue));
        PutWord(output[4..], (uint)CheckedRange(values[3], 7) << 29 | (uint)CheckedRange(values[0], ushort.MaxValue));
        PutHalf(output[0x1C..], CheckedRange(values[4], ushort.MaxValue));
        output[0x22] = 0xCD;
    }

    static void EncodePortal(ReadOnlySpan<int> values, Span<byte> output)
    {
        EncodeWords(values[..10], output);
        output[20] = (byte)CheckedRange(values[10], byte.MaxValue);
        output[21] = (byte)CheckedRange(values[11], byte.MaxValue);
    }

    static int CheckedRange(int value, int maximum) => value >= 0 && value <= maximum ? value :
        throw new InvalidDataException($"The value {value} exceeds the WNV field range 0 to {maximum}.");

    static void PutHalf(Span<byte> data, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data, unchecked((ushort)value));
    static void PutWord(Span<byte> data, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data, value);

    static void PutVector(Span<byte> data, Vector4 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(data[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(data[8..], value.Z);
        BinaryPrimitives.WriteSingleLittleEndian(data[12..], value.W);
    }

    static byte[] PackResource(MemoryStream system)
    {
        int shift = 0, page = 256;
        while ((system.Length + page - 1) / page > 0x7FF)
        {
            shift++;
            page *= 2;
        }
        int count = (int)((system.Length + page - 1) / page);
        system.SetLength((long)count * page);
        system.Position = 0;
        using var resource = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        PutWord(header, Rsc5Resource.Magic);
        PutWord(header[4..], 1);
        PutWord(header[8..], 0xC0000000 | (uint)(count | shift << 11));
        resource.Write(header);
        using (var zlib = new ZLibStream(resource, CompressionLevel.Optimal, leaveOpen: true))
            system.CopyTo(zlib);
        return resource.ToArray();
    }
}
