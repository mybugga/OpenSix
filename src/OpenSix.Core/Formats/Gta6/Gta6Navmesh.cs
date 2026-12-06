using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI navmesh tile (<c>.znv</c>, resource type 79, in <c>navmeshes.rpf/levels/americas/navmeshes/navmeshes*.rpf</c>):
/// GTA V's <c>CNavMesh</c> with 128 m tiles and wider polygon, edge and link records. The tiles form a 512 × 512 grid
/// from (-32768, -32768); <c>navmesh[x][y]</c> covers x·128 − 32768 … +128 and its area ID is x + y·512.
/// </summary>
public sealed class Gta6Navmesh
{
    public const uint ResourceKind = 79;
    public const int TileSize = 128;
    public const int GridSize = 512;
    public const float GridOrigin = -32768;

    const int PolygonSize = 0x2C;
    const int EdgeSize = 0x0C;
    const int LinkSize = 0x20;
    const int KeyedRecordSize = 0x60;
    const int SectorNodeSize = 0x54;
    const int SectorLeafSize = 0x1C;

    /// <summary>The surface in OpenSix's navmesh model (coordinates relative to <see cref="Navmesh.Origin"/>).</summary>
    public Navmesh Mesh { get; }
    public uint AreaId { get; }
    public int GridX => (int)(AreaId % GridSize);
    public int GridY => (int)(AreaId / GridSize);
    public uint Version { get; }
    public IReadOnlyList<Gta6NavmeshPolygon> Polygons { get; }
    public IReadOnlyList<Gta6NavmeshEdge> Edges { get; }
    public IReadOnlyList<Gta6NavmeshLink> Links { get; }
    /// <summary>The link list the polygons' link ranges index; each value is a <see cref="Links"/> index.</summary>
    public IReadOnlyList<ushort> LinkIndices { get; }
    /// <summary>
    /// The 96-byte records at +0xB8 ({u64 key; vec3 position; packed 16-bit offsets ...}), sorted by key for the game's
    /// binary search; their meaning is not known yet.
    /// </summary>
    public int KeyedRecordCount { get; }

    Gta6Navmesh(Navmesh mesh, uint areaId, uint version, Gta6NavmeshPolygon[] polygons, Gta6NavmeshEdge[] edges,
        Gta6NavmeshLink[] links, ushort[] linkIndices, int keyedRecordCount)
    {
        Mesh = mesh;
        AreaId = areaId;
        Version = version;
        Polygons = polygons;
        Edges = edges;
        Links = links;
        LinkIndices = linkIndices;
        KeyedRecordCount = keyedRecordCount;
    }

    /// <summary>The tile's lower corner on the ground plane.</summary>
    public static Vector2 TileCorner(int x, int y) => new(GridOrigin + x * TileSize, GridOrigin + y * TileSize);

    /// <summary>The grid cell in a navmesh file name (<c>navmesh[173][287].znv</c>), or null.</summary>
    public static (int X, int Y)? ParseCell(string name)
    {
        int open = name.IndexOf('['), middle = name.IndexOf("][", StringComparison.Ordinal), close = name.IndexOf(']', middle + 2);
        if (open < 0 || middle < open || close < 0 ||
            !int.TryParse(name.AsSpan(open + 1, middle - open - 1), out int x) || !int.TryParse(name.AsSpan(middle + 2, close - middle - 2), out int y))
            return null;
        return x is >= 0 and < GridSize && y is >= 0 and < GridSize ? (x, y) : null;
    }

    public static Gta6Navmesh Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        var header = resource.Slice(0, 0xF0);
        uint version = Gta6Resource.U32(header[0x14..]);
        if (version != 0x00010015)
            throw new InvalidDataException($"Unsupported GTA VI navmesh version 0x{version:X}.");
        var size = Gta6Resource.ReadVector3(header[0x60..]);
        if (!IsFinite(size) || size.X < 0 || size.Y < 0 || size.Z < 0)
            throw new InvalidDataException("The navmesh extent is invalid.");

        int vertexCount = Count(header[0xC0..]), polygonCount = Count(header[0xC4..]), indexCount = Count(header[0x90..]);
        uint areaId = Gta6Resource.U32(header[0xC8..]);
        var vertexRows = ReadSplitArray(resource, header[0x70..], vertexCount, 6);
        var indexRows = ReadSplitArray(resource, header[0x80..], indexCount, 2);
        var edgeRows = ReadSplitArray(resource, header[0x88..], indexCount, EdgeSize);
        var polygonRows = ReadSplitArray(resource, header[0x98..], polygonCount, PolygonSize);

        var scale = size / 65536f;
        var vertices = new Vector3[vertexCount];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = ReadQuantized(vertexRows.AsSpan(i * 6), scale);
        var indices = new ushort[indexCount];
        for (int i = 0; i < indices.Length; i++)
        {
            ushort index = Gta6Resource.U16(indexRows.AsSpan(i * 2));
            if (index >= vertexCount)
                throw new InvalidDataException("A navmesh index points past the vertex table.");
            indices[i] = index;
        }

        // Each polygon's word at +4 is (first index << 4) | edge count; its edges are the index run's edges in order.
        var polygons = new Gta6NavmeshPolygon[polygonCount];
        var shapes = new NavmeshPolygon[polygonCount];
        int linkIndexCount = Count(header[0xD8..]);
        for (int i = 0; i < polygons.Length; i++)
        {
            var row = polygonRows.AsSpan(i * PolygonSize, PolygonSize);
            uint indexWord = Gta6Resource.U32(row[4..]);
            int start = (int)(indexWord >> 4), count = (int)(indexWord & 0xF);
            if (count == 0 || start > indexCount - count)
                throw new InvalidDataException("A navmesh polygon has an invalid index range.");
            uint linkWord = Gta6Resource.U32(row[0x20..]);
            int linkStart = (int)((linkWord & 0x3FFFFF) >> 6), linkCount = (int)(linkWord & 0x3F);
            if (linkStart > linkIndexCount - linkCount)
                throw new InvalidDataException("A navmesh polygon's links lie outside the link list.");
            shapes[i] = new NavmeshPolygon(start, count);
            polygons[i] = new Gta6NavmeshPolygon(Gta6Resource.U32(row), start, count,
                new Vector3(Gta6Resource.I16(row[0x0C..]), Gta6Resource.I16(row[0x10..]), Gta6Resource.I16(row[0x14..])),
                new Vector3(Gta6Resource.I16(row[0x0E..]), Gta6Resource.I16(row[0x12..]), Gta6Resource.I16(row[0x16..])),
                Gta6Resource.U32(row[0x08..]), Gta6Resource.U32(row[0x18..]), Gta6Resource.U32(row[0x1C..]), linkStart, linkCount,
                linkWord >> 22, Gta6Resource.U32(row[0x24..]), Gta6Resource.U32(row[0x28..]));
        }

        var edges = new Gta6NavmeshEdge[indexCount];
        for (int i = 0; i < edges.Length; i++)
        {
            var row = edgeRows.AsSpan(i * EdgeSize, EdgeSize);
            uint area = Gta6Resource.U32(row), word = Gta6Resource.U32(row[4..]);
            ushort polygon = (ushort)word;
            if (area == areaId && polygon >= polygonCount)
                throw new InvalidDataException("A navmesh edge points past the polygon table.");
            edges[i] = new Gta6NavmeshEdge(area, polygon, (ushort)(word >> 16), Gta6Resource.U32(row[8..]));
        }

        var links = ReadLinks(resource, header[0xA8..], Count(header[0xD4..]));
        var linkIndices = new ushort[linkIndexCount];
        if (linkIndexCount > 0)
        {
            var rows = resource.Slice(resource.Pointer(header[0xB0..]), linkIndexCount * 2L);
            for (int i = 0; i < linkIndices.Length; i++)
            {
                linkIndices[i] = Gta6Resource.U16(rows[(i * 2)..]);
                if (linkIndices[i] >= links.Length)
                    throw new InvalidDataException("A navmesh link index points past the link table.");
            }
        }
        int keyedRecordCount = Count(header[0xDC..]);
        if (keyedRecordCount > 0)
            resource.Slice(resource.Pointer(header[0xB8..]), (long)keyedRecordCount * KeyedRecordSize);

        long tree = resource.Pointer(header[0xA0..], optional: true);
        var origin = tree < 0 ? Vector3.Zero : Gta6Resource.ReadVector3(resource.Slice(tree, 12));
        var sectors = tree < 0 ? [] : ReadSectors(resource, tree, polygonCount, origin.Z);
        // Links whose ends both lie in this tile are drawn as portals; the far end of a link to a neighbouring tile is
        // quantized in that tile's frame, whose height range this file doesn't hold.
        var linkScale = size / 65535f;
        var portals = links.Where(link => link.FromArea == areaId && link.ToArea == areaId)
            .Select(link => new NavmeshPortal(link.From * linkScale, link.To * linkScale)).ToArray();
        var mesh = new Navmesh
        {
            Origin = origin,
            Size = size,
            Flags = Gta6Resource.U32(header[0x10..]),
            SectorId = areaId,
            PortalCount = (uint)links.Length,
            Vertices = vertices,
            Indices = indices,
            Polygons = shapes,
            Portals = portals,
            Sectors = sectors,
        };
        return new Gta6Navmesh(mesh, areaId, version, polygons, edges, links, linkIndices, keyedRecordCount);
    }

    /// <summary>
    /// Special links (the game's link check reads them through each polygon's link run): {u16 from x, y, z; u16 to x, y,
    /// z; u16 from polygon; u16 to polygon; u32 from area; u32 to area; u32 flags; u32}. Positions are quantized to
    /// 1/65535 of the tile's extent from its sector tree's minimum.
    /// </summary>
    static Gta6NavmeshLink[] ReadLinks(Gta6Resource resource, ReadOnlySpan<byte> pointer, int count)
    {
        if (count == 0)
            return [];
        var rows = resource.Slice(resource.Pointer(pointer), (long)count * LinkSize);
        var links = new Gta6NavmeshLink[count];
        for (int i = 0; i < links.Length; i++)
        {
            var row = rows.Slice(i * LinkSize, LinkSize);
            links[i] = new Gta6NavmeshLink(
                new Vector3(Gta6Resource.U16(row), Gta6Resource.U16(row[2..]), Gta6Resource.U16(row[4..])),
                new Vector3(Gta6Resource.U16(row[6..]), Gta6Resource.U16(row[8..]), Gta6Resource.U16(row[0x0A..])),
                Gta6Resource.U16(row[0x0C..]), Gta6Resource.U16(row[0x0E..]), Gta6Resource.U32(row[0x10..]),
                Gta6Resource.U32(row[0x14..]), Gta6Resource.U32(row[0x18..]), Gta6Resource.U32(row[0x1C..]));
        }
        return links;
    }

    /// <summary>
    /// The sector quadtree, as in GTA V: nodes of {min, max (vec4), i16 cell bounds ×6, leaf*, child* ×4}; a leaf holds
    /// {u32, polygon index list*, point list*, u16 polygon count, u16 point count}.
    /// </summary>
    static NavmeshSector[] ReadSectors(Gta6Resource resource, long root, int polygonCount, float baseHeight)
    {
        var sectors = new List<NavmeshSector>();
        var pending = new Stack<(long Offset, string Path, int Depth)>();
        var visited = new HashSet<long>();
        pending.Push((root, "Root", 0));
        while (pending.TryPop(out var entry))
        {
            if (entry.Depth >= 32 || !visited.Add(entry.Offset))
                throw new InvalidDataException("The navmesh sector tree is cyclic or too deep.");
            var node = resource.Slice(entry.Offset, SectorNodeSize);
            var min = Gta6Resource.ReadVector3(node);
            var max = Gta6Resource.ReadVector3(node[0x10..]);
            // A sector without polygons keeps its height range at (FLT_MAX, -FLT_MAX); show it flat at the tile's base.
            if (min.Z == float.MaxValue && max.Z == -float.MaxValue)
                min.Z = max.Z = baseHeight;
            if (!IsFinite(min) || !IsFinite(max) || min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                throw new InvalidDataException($"Navmesh sector {entry.Path} has invalid bounds.");

            int childCount = 0;
            for (int child = 3; child >= 0; child--)
            {
                long pointer = resource.Pointer(node[(0x34 + child * 8)..], optional: true);
                if (pointer < 0)
                    continue;
                pending.Push((pointer, $"{entry.Path}/{child}", entry.Depth + 1));
                childCount++;
            }

            ushort[] polygons = [];
            long leaf = resource.Pointer(node[0x2C..], optional: true);
            int firstPoint = 0, pointCount = 0;
            if (leaf >= 0)
            {
                var data = resource.Slice(leaf, SectorLeafSize);
                firstPoint = (int)Gta6Resource.U32(data);
                pointCount = Gta6Resource.U16(data[0x1A..]);
                polygons = new ushort[Gta6Resource.U16(data[0x18..])];
                if (polygons.Length > 0)
                {
                    var list = resource.Slice(resource.Pointer(data[0x08..]), polygons.Length * 2L);
                    for (int i = 0; i < polygons.Length; i++)
                    {
                        polygons[i] = Gta6Resource.U16(list[(i * 2)..]);
                        if (polygons[i] >= polygonCount)
                            throw new InvalidDataException($"Navmesh sector {entry.Path} references a missing polygon.");
                    }
                }
            }
            sectors.Add(new NavmeshSector(entry.Path, min, max, childCount, polygons, firstPoint, pointCount));
        }
        return sectors.ToArray();
    }

    /// <summary>
    /// An <c>aiSplitArray</c>: {vtable; u32 count; parts*; part starts*; u32 part count}, each part {T* items; u32 count},
    /// concatenated. Parts hold up to 16 KB of elements.
    /// </summary>
    static byte[] ReadSplitArray(Gta6Resource resource, ReadOnlySpan<byte> pointer, int count, int stride)
    {
        long at = resource.Pointer(pointer, optional: true);
        if (at < 0)
            return count == 0 ? [] : throw new InvalidDataException("A navmesh table is missing.");
        var descriptor = resource.Slice(at, 0x28);
        if (Count(descriptor[8..]) != count)
            throw new InvalidDataException("A navmesh table's count does not match the header.");
        int partCount = Count(descriptor[0x20..]);
        if (count == 0)
            return [];
        var parts = resource.Slice(resource.Pointer(descriptor[0x10..]), partCount * 16L);
        var starts = resource.Slice(resource.Pointer(descriptor[0x18..]), partCount * 4L);
        var result = new byte[checked(count * stride)];
        int copied = 0;
        for (int i = 0; i < partCount; i++)
        {
            var part = parts.Slice(i * 16, 16);
            int length = Count(part[8..]);
            if (Count(starts[(i * 4)..]) != copied || length > count - copied)
                throw new InvalidDataException("A navmesh table part has an invalid range.");
            if (length > 0)
                resource.Slice(resource.Pointer(part), (long)length * stride).CopyTo(result.AsSpan(copied * stride));
            copied += length;
        }
        if (copied != count)
            throw new InvalidDataException("A navmesh table's parts do not cover it.");
        return result;
    }

    static Vector3 ReadQuantized(ReadOnlySpan<byte> row, Vector3 scale) =>
        new Vector3(Gta6Resource.U16(row), Gta6Resource.U16(row[2..]), Gta6Resource.U16(row[4..])) * scale;

    static int Count(ReadOnlySpan<byte> field)
    {
        uint count = Gta6Resource.U32(field);
        return count <= int.MaxValue ? (int)count : throw new InvalidDataException("A navmesh count is too large.");
    }

    static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>
/// A navmesh polygon: its index run, its whole-metre bounds, the run of <see cref="Gta6Navmesh.LinkIndices"/> its links
/// use and the flag words still unnamed.
/// </summary>
public readonly record struct Gta6NavmeshPolygon(uint AreaId, int FirstIndex, int IndexCount, Vector3 Minimum, Vector3 Maximum,
    uint Flags08, uint Flags18, uint Word1C, int FirstLink, int LinkCount, uint LinkFlags, uint Word24, uint Flags28);

/// <summary>
/// The neighbour across a polygon edge: an area (tile) ID and polygon there, or <see cref="uint.MaxValue"/> / 0xFFFF for
/// an open edge.
/// </summary>
public readonly record struct Gta6NavmeshEdge(uint AreaId, ushort Polygon, ushort Flags, uint Data)
{
    public bool IsOpen => AreaId == uint.MaxValue;
}

/// <summary>
/// A special link between two polygons, possibly in neighbouring tiles. <see cref="From"/> and <see cref="To"/> are the
/// raw 16-bit quantized positions (0..65535 across the extent of the tile each end lies in).
/// </summary>
public readonly record struct Gta6NavmeshLink(Vector3 From, Vector3 To, ushort FromPolygon, ushort ToPolygon, uint FromArea,
    uint ToArea, uint Flags, uint Data);
