using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>The contiguous index range forming one closed navmesh polygon, in perimeter order.</summary>
public readonly record struct NavmeshPolygon(int StartIndex, int IndexCount);

/// <summary>A navigation bound in coordinates relative to the sector origin.</summary>
public readonly record struct NavmeshBoundSphere(Vector3 Center, float Radius);

/// <summary>A connection between two points relative to the sector origin.</summary>
public readonly record struct NavmeshPortal(Vector3 Start, Vector3 End);

/// <summary>A node of a WNV sector tree with its authored bounds and leaf references.</summary>
public sealed record NavmeshSector(string Path, Vector3 BoundsMin, Vector3 BoundsMax, int ChildCount,
    IReadOnlyList<ushort> PolygonIndices, int FirstQuantizedBound, int QuantizedBoundCount);

/// <summary>The surface geometry of a PC RAGE navmesh.</summary>
public sealed partial class Navmesh
{
    public Vector3 Origin { get; internal init; }
    public Vector3 Size { get; internal init; }
    public uint Flags { get; internal init; }
    public uint SectorId { get; internal init; }
    public uint PortalCount { get; internal init; }
    /// <summary>Coordinates relative to the sector origin.</summary>
    public IReadOnlyList<Vector3> Vertices { get; internal init; } = [];
    public IReadOnlyList<ushort> Indices { get; internal init; } = [];
    public IReadOnlyList<NavmeshPolygon> Polygons { get; internal init; } = [];
    public IReadOnlyList<NavmeshBoundSphere> Bounds { get; internal init; } = [];
    public IReadOnlyList<NavmeshPortal> Portals { get; internal init; } = [];
    public IReadOnlyList<NavmeshSector> Sectors { get; internal init; } = [];
    public string? SectorIssue { get; internal init; }

    public static Navmesh Load(byte[] file)
    {
        var resource = Rsc7Resource.Load(file);
        if (resource.Version != 2)
            throw new InvalidDataException($"Unsupported YNV resource version {resource.Version}.");

        var header = resource.Resolve(0x50000000, 0x168);
        var size = ReadVector(header[0x60..]);
        if (size.X < 0 || size.Y < 0 || size.Z < 0)
            throw new InvalidDataException("The YNV extent contains a negative component.");

        int vertexCount = ReadCount(header[0x138..]);
        int indexCount = ReadCount(header[0x90..]);
        int polygonCount = ReadCount(header[0x13C..]);
        var vertexRows = ReadSplitTable(resource, Pointer(header[0x70..]), vertexCount, 6);
        var indexRows = ReadSplitTable(resource, Pointer(header[0x80..]), indexCount, 2);
        var polygonRows = ReadSplitTable(resource, Pointer(header[0x118..]), polygonCount, 0x30);

        var vertices = new Vector3[vertexCount];
        Vector3 quantization = size / 65536f;
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = ReadQuantizedPoint(vertexRows.AsSpan(i * 6), quantization);

        var indices = new ushort[indexCount];
        for (int i = 0; i < indices.Length; i++)
        {
            ushort index = BinaryPrimitives.ReadUInt16LittleEndian(indexRows.AsSpan(i * 2));
            if (index >= vertexCount)
                throw new InvalidDataException("A YNV index points past the vertex table.");
            indices[i] = index;
        }

        var polygons = new NavmeshPolygon[polygonCount];
        for (int i = 0; i < polygons.Length; i++)
        {
            var row = polygonRows.AsSpan(i * 0x30, 0x30);
            int count = (int)((BinaryPrimitives.ReadUInt32LittleEndian(row) >> 21) & 0xF);
            int start = (int)(BinaryPrimitives.ReadUInt32LittleEndian(row[4..]) & 0x7FFF);
            if (count < 3 || start + count > indexCount)
                throw new InvalidDataException("A YNV polygon has an invalid index range.");
            polygons[i] = new NavmeshPolygon(start, count);
        }

        ulong sector = Pointer(header[0x120..]);
        return new Navmesh
        {
            Size = size,
            Origin = sector == 0 ? Vector3.Zero : ReadVector(resource.Resolve(sector, 12)),
            Flags = BinaryPrimitives.ReadUInt32LittleEndian(header[0x10..]),
            SectorId = BinaryPrimitives.ReadUInt32LittleEndian(header[0x140..]),
            PortalCount = BinaryPrimitives.ReadUInt32LittleEndian(header[0x14C..]),
            Vertices = vertices,
            Indices = indices,
            Polygons = polygons,
            Bounds = ReadBounds(resource, sector, ReadCount(header[0x148..]), quantization),
        };
    }

    static IReadOnlyList<NavmeshBoundSphere> ReadBounds(Rsc7Resource resource, ulong sector, int count, Vector3 scale)
    {
        if (count == 0)
            return [];
        const int sphereSize = 8;
        if (sector == 0 || (long)count * sphereSize > (long)resource.Virtual.Length + resource.Physical.Length)
            throw new InvalidDataException("The YNV sphere count exceeds its resource data.");

        var spheres = new List<NavmeshBoundSphere>(count);
        var sectors = new Stack<ulong>();
        var visited = new HashSet<ulong>();
        sectors.Push(sector);
        while (sectors.TryPop(out ulong next))
        {
            if (!visited.Add(next))
                throw new InvalidDataException("The YNV sector tree repeats a node.");
            var node = resource.Resolve(next, 0x54);
            for (int offset = 0x4C; offset >= 0x34; offset -= 8)
            {
                ulong child = Pointer(node[offset..]);
                if (child != 0)
                    sectors.Push(child);
            }

            ulong leaf = Pointer(node[0x2C..]);
            if (leaf == 0)
                continue;
            var sectorData = resource.Resolve(leaf, 0x1C);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(sectorData[0x1A..]);
            if (length > count - spheres.Count)
                throw new InvalidDataException("YNV sector bounds exceed the declared sphere count.");
            if (length == 0)
                continue;

            var rows = resource.Resolve(Pointer(sectorData[0x10..]), length * sphereSize);
            for (int offset = 0; offset < rows.Length; offset += sphereSize)
            {
                var row = rows[offset..];
                float radius = BinaryPrimitives.ReadUInt16LittleEndian(row[6..]) / 256f;
                spheres.Add(new NavmeshBoundSphere(ReadQuantizedPoint(row, scale), radius));
            }
        }
        if (spheres.Count != count)
            throw new InvalidDataException("The YNV sector tree contains fewer bounds than its header declares.");
        return spheres.AsReadOnly();
    }

    static Vector3 ReadQuantizedPoint(ReadOnlySpan<byte> row, Vector3 scale) => new Vector3(
        BinaryPrimitives.ReadUInt16LittleEndian(row), BinaryPrimitives.ReadUInt16LittleEndian(row[2..]),
        BinaryPrimitives.ReadUInt16LittleEndian(row[4..])) * scale;

    static byte[] ReadSplitTable(Rsc7Resource resource, ulong pointer, int count, int stride)
    {
        if (pointer == 0 && count == 0)
            return [];

        var descriptor = resource.Resolve(pointer, 0x28);
        if (ReadCount(descriptor[8..]) != count ||
            (long)count * stride > (long)resource.Virtual.Length + resource.Physical.Length)
            throw new InvalidDataException("A YNV split table has an invalid element count.");

        int partCount = ReadCount(descriptor[0x20..]);
        if (partCount == 0)
            return count == 0 ? [] : throw new InvalidDataException("A non-empty YNV split table has no parts.");

        var parts = resource.ResolveToEnd(Pointer(descriptor[0x10..]));
        var starts = resource.ResolveToEnd(Pointer(descriptor[0x18..]));
        if (partCount > parts.Length / 16 || partCount > starts.Length / 4)
            throw new InvalidDataException("A YNV split table extends beyond its resource segment.");

        var result = new byte[checked(count * stride)];
        int copied = 0;
        for (int i = 0; i < partCount; i++)
        {
            var part = parts.Slice(i * 16, 16);
            int start = ReadCount(starts[(i * 4)..]);
            int length = ReadCount(part[8..]);
            if (start != copied || length > count - copied)
                throw new InvalidDataException("A YNV split part has an invalid range.");

            if (length > 0)
            {
                var data = resource.ResolveToEnd(Pointer(part));
                if (length > data.Length / stride)
                    throw new InvalidDataException("A YNV split part extends beyond its resource segment.");
                data[..(length * stride)].CopyTo(result.AsSpan(start * stride));
            }
            copied += length;
        }
        if (copied != count)
            throw new InvalidDataException("The YNV split parts do not cover their table.");
        return result;
    }

    static ulong Pointer(ReadOnlySpan<byte> field) => BinaryPrimitives.ReadUInt64LittleEndian(field);

    static int ReadCount(ReadOnlySpan<byte> field)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(field);
        return count <= int.MaxValue ? (int)count : throw new InvalidDataException("The navigation mesh table count is too large.");
    }

    static Vector3 ReadVector(ReadOnlySpan<byte> field)
    {
        var value = new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(field),
            BinaryPrimitives.ReadSingleLittleEndian(field[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(field[8..]));
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
            ? value : throw new InvalidDataException("A navigation mesh vector contains a non-finite component.");
    }
}
