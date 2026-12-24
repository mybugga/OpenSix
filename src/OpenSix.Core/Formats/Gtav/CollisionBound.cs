using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public enum CollisionBoundType : byte
{
    Sphere = 0,
    Capsule = 1,
    Box = 3,
    Geometry = 4,
    Bvh = 8,
    Composite = 10,
    Disc = 12,
    Cylinder = 13,
    Plane = 15,
    Grid = 0xF0,
    Ribbon = 0xF1,
    Surface = 0xF2,
    CurvedGeometry = 0xF3,
    Unknown = byte.MaxValue,
}

public enum CollisionPolygonType : byte
{
    Triangle = 0,
    Sphere = 1,
    Capsule = 2,
    Box = 3,
    Cylinder = 4,
}

/// <summary>Local vertex references for one geometry polygon. Unused references are -1.</summary>
public readonly record struct CollisionPolygon(
    CollisionPolygonType Type, int Vertex0, int Vertex1, int Vertex2, int Vertex3, float Radius, byte? MaterialId);

/// <summary>An authored GTA IV curved edge and its two local vertex references.</summary>
public readonly record struct CollisionCurvedEdge(Vector4 FirstVector, Vector4 SecondVector, float Value, int Vertex0, int Vertex1);

/// <summary>A local, origin-centered shape. For a capsule, height is the distance between cap centers.</summary>
public readonly record struct CollisionAxialShape(Vector3 Axis, float Height, float Radius);

/// <summary>A child bound with the serialized local-to-parent transform.</summary>
public sealed record CollisionBoundChild(CollisionBound Bound, Matrix4x4 Transform, int SourceIndex);

/// <summary>A hashed bound in a collision dictionary.</summary>
public sealed record CollisionDictionaryEntry(uint Hash, CollisionBound Bound);

/// <summary>Collision bounds and vertices in each object's local space.</summary>
public sealed partial class CollisionBound
{
    public CollisionBoundType Type { get; private init; }
    public Vector3 BoundsMin { get; private init; }
    public Vector3 BoundsMax { get; private init; }
    public Vector3 Center { get; private init; }
    public float SphereRadius { get; private init; }
    public float Margin { get; private init; }
    public byte MaterialId { get; private init; }
    public CollisionAxialShape? AxialShape { get; private init; }
    public IReadOnlyList<Vector3> Vertices { get; private init; } = [];
    public IReadOnlyList<CollisionPolygon> Polygons { get; private init; } = [];
    public IReadOnlyList<CollisionCurvedEdge> CurvedEdges { get; private init; } = [];
    public IReadOnlyList<CollisionBoundChild> Children { get; private init; } = [];

    public static CollisionBound Load(byte[] file)
    {
        Rsc7Resource resource = Rsc7Resource.Load(file);
        if (resource.Version != 43)
            throw new InvalidDataException($"Unsupported YBN resource version {resource.Version}.");
        return new Reader(resource.ResolveToEnd, rdr2: false).ReadBound(0x50000000, 0);
    }

    /// <summary>The collision bound a GTA V model embeds (a <c>.ydr</c>'s, or a <c>.yft</c>'s physics bound), null when it has none.</summary>
    public static CollisionBound? LoadEmbedded(byte[] file, string fileName)
    {
        const int DrawableBound = 0xC8, LevelBound = 0xE8;
        var resource = Rsc7Resource.Load(file);
        ulong place = Path.GetExtension(fileName).Equals(".yft", StringComparison.OrdinalIgnoreCase)
            ? FragmentLevel(resource) is > 0 and var level ? level + LevelBound : 0 : 0x50000000 + DrawableBound;
        ulong bound = place == 0 ? 0 : Pointer(resource.Resolve(place, 8));
        return bound == 0 ? null : new Reader(resource.ResolveToEnd, rdr2: false).ReadBound(bound, 0);
    }

    /// <summary>
    /// The force it takes to move the fragment (<c>.yft</c>) <paramref name="file"/>: 0 for one that stands loose, -1 for one no
    /// force moves; null without physics.
    /// </summary>
    public static float? LoadMoveForce(byte[] file)
    {
        const int MoveForce = 0x1C;
        var resource = Rsc7Resource.Load(file);
        return FragmentLevel(resource) is > 0 and var level ? BinaryPrimitives.ReadSingleLittleEndian(resource.Resolve(level + MoveForce, 4)) : null;
    }

    // Where a fragment's first physics level is; 0 without one.
    static ulong FragmentLevel(Rsc7Resource resource)
    {
        const int FragmentPhysics = 0xF0, FirstLevel = 0x10;
        ulong physics = Pointer(resource.Resolve(0x50000000 + FragmentPhysics, 8));
        return physics == 0 ? 0 : Pointer(resource.Resolve(physics + FirstLevel, 8));
    }

    public static CollisionBound Load(Rsc8Resource resource)
    {
        if (resource.Version != 47)
            throw new InvalidDataException($"Unsupported RDR2 YBN resource version {resource.Version}.");
        return new Reader(resource.ResolveToEnd, rdr2: true).ReadBound(Rsc8Resource.VirtualBase, 0);
    }

    public static IReadOnlyList<CollisionDictionaryEntry> LoadDictionary(byte[] file)
    {
        var resource = Rsc7Resource.Load(file);
        if (resource.Version is not (40 or 42 or 43))
            throw new InvalidDataException($"Unsupported YBD resource version {resource.Version}.");
        var reader = new Reader(resource.ResolveToEnd, rdr2: false, geometryVersion: resource.Version);
        return ReadDictionaryEntries(resource).Select(entry => new CollisionDictionaryEntry(entry.Hash, reader.ReadBound(entry.Address, 0))).ToArray();
    }

    internal static (uint Hash, ulong Address)[] ReadDictionaryEntries(Rsc7Resource resource)
    {
        var header = resource.Resolve(0x50000000, 0x40);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x38..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[0x28..]) != count ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[0x2A..]) < count ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[0x3A..]) < count)
            throw new InvalidDataException("The collision dictionary has inconsistent hash and bound counts.");
        if (count == 0)
            return [];

        var hashes = resource.Resolve(Pointer(header[0x20..]), count * 4);
        var addresses = resource.Resolve(Pointer(header[0x30..]), count * 8);
        var entries = new (uint Hash, ulong Address)[count];
        for (int i = 0; i < count; i++)
            entries[i] = (BinaryPrimitives.ReadUInt32LittleEndian(hashes[(i * 4)..]), Pointer(addresses[(i * 8)..]));
        return entries;
    }

    internal readonly record struct GeometryLayout(int Size, int Counts, int Polygons, int Positions, int Quantum, int Origin, int Materials)
    {
        public int Shrunk => Polygons - 0x10;
        public int VertexColors => Positions + 8;
        public int MaterialColors => Materials + 8;
        public int PolygonMaterials => Materials + 0x28;
        public int MaterialCount => Materials + 0x30;
    }

    internal static GeometryLayout GetGeometryLayout(int version) => version switch
    {
        40 => new(0x130, 0xD8, 0x98, 0xC0, 0xA0, 0xB0, 0xF0),
        42 => new(0x118, 0xC8, 0x88, 0xB0, 0x90, 0xA0, 0xE0),
        _ => new(0x130, 0xD0, 0x88, 0xB0, 0x90, 0xA0, 0xF0),
    };

    delegate ReadOnlySpan<byte> ResolveSegment(ulong pointer);

    sealed class Reader(ResolveSegment resolve, bool rdr2, int geometryVersion = 43, bool gta6 = false)
    {
        readonly Dictionary<ulong, CollisionBound> decoded = [];
        readonly HashSet<ulong> visiting = [];

        public CollisionBound ReadBound(ulong address, int depth)
        {
            if (depth >= 128)
                throw new InvalidDataException("The YBN hierarchy exceeds the supported depth.");
            if (decoded.TryGetValue(address, out var existing))
                return existing;
            if (!visiting.Add(address))
                throw new InvalidDataException("The YBN hierarchy contains a cycle.");

            bool earlyYbd = geometryVersion == 40;
            var header = ReadTable(address, 1, earlyYbd ? 0x80 : 0x70);
            var type = gta6 ? ReadGta6Type(header[0x10]) : rdr2 ? ReadRdr2Type(header[0x10]) : (CollisionBoundType)header[0x10];
            var boundsMin = Vector(header[0x30..]);
            var boundsMax = Vector(header[0x20..]);
            if (boundsMin.X > boundsMax.X || boundsMin.Y > boundsMax.Y || boundsMin.Z > boundsMax.Z)
                throw new InvalidDataException("A YBN bound has unordered extents.");

            Vector3[] vertices = [];
            CollisionPolygon[] polygons = [];
            if (type is CollisionBoundType.Geometry or CollisionBoundType.Bvh)
                (vertices, polygons) = ReadGeometry(address);

            var bound = new CollisionBound
            {
                Type = type,
                BoundsMin = boundsMin,
                BoundsMax = boundsMax,
                Center = Vector(header[0x40..]),
                SphereRadius = NonnegativeFloat(header[0x14..]),
                Margin = NonnegativeFloat(header[(earlyYbd ? 0x70 : 0x2C)..]),
                MaterialId = header[0x4C],
                AxialShape = gta6 ? Gta6AxialShape(header[0x10], boundsMax - boundsMin, NonnegativeFloat(header[0x14..]),
                    NonnegativeFloat(header[0x2C..])) : null,
                Vertices = vertices,
                Polygons = polygons,
                Children = type == CollisionBoundType.Composite ? ReadChildren(address, depth) : [],
            };
            visiting.Remove(address);
            decoded.Add(address, bound);
            return bound;
        }

        List<CollisionBoundChild> ReadChildren(ulong address, int depth)
        {
            if (geometryVersion == 40)
                throw new NotSupportedException("Version 40 collision composite bounds are not supported.");

            var header = ReadTable(address, 1, rdr2 ? 0xA0 : 0xB0);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(header[(rdr2 ? 0x98 : 0xA2)..]);
            int capacity = BinaryPrimitives.ReadUInt16LittleEndian(header[(rdr2 ? 0x9A : 0xA0)..]);
            if (count > capacity)
                throw new InvalidDataException("The YBN child count exceeds its capacity.");

            var children = ReadTable(Pointer(header[0x70..]), count, 8);
            var transforms = ReadTable(Pointer(header[0x78..]), count, 64);
            var result = new List<CollisionBoundChild>(count);
            for (int i = 0; i < count; i++)
            {
                ulong child = Pointer(children[(i * 8)..]);
                if (child == 0)
                    continue;

                var transform = transforms.Slice(i * 64, 64);
                var row0 = Vector(transform);
                var row1 = Vector(transform[16..]);
                var row2 = Vector(transform[32..]);
                var translation = Vector(transform[48..]);
                var matrix = new Matrix4x4(
                    row0.X, row0.Y, row0.Z, 0,
                    row1.X, row1.Y, row1.Z, 0,
                    row2.X, row2.Y, row2.Z, 0,
                    translation.X, translation.Y, translation.Z, 1);
                result.Add(new CollisionBoundChild(ReadBound(child, depth + 1), matrix, i));
            }
            return result;
        }

        (Vector3[] Vertices, CollisionPolygon[] Polygons) ReadGeometry(ulong address)
        {
            var layout = GetGeometryLayout(geometryVersion);
            var header = ReadTable(address, 1, layout.Size);
            var counts = header[layout.Counts..];
            int vertexCount = ReadCount(counts);
            int polygonCount = ReadCount(counts[4..]);
            var positionRows = ReadTable(Pointer(header[layout.Positions..]), vertexCount, 6);
            var polygonRows = ReadTable(Pointer(header[layout.Polygons..]), polygonCount, 16);
            int materialCount = header[layout.MaterialCount];
            var materials = ReadTable(Pointer(header[layout.Materials..]), materialCount, 8);
            ulong materialPointer = Pointer(header[layout.PolygonMaterials..]);
            var polygonMaterials = materialPointer == 0 ? [] : ReadTable(materialPointer, polygonCount, 1);
            var quantum = Vector(header[layout.Quantum..]);
            var center = Vector(header[layout.Origin..]);
            var vertices = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                var row = positionRows.Slice(i * 6, 6);
                var vertex = new Vector3(
                    BinaryPrimitives.ReadInt16LittleEndian(row),
                    BinaryPrimitives.ReadInt16LittleEndian(row[2..]),
                    BinaryPrimitives.ReadInt16LittleEndian(row[4..]));
                vertices[i] = FiniteVector(center + vertex * quantum);
            }

            var polygons = new CollisionPolygon[polygonCount];
            for (int i = 0; i < polygonCount; i++)
            {
                var row = polygonRows.Slice(i * 16, 16);
                byte? materialId = polygonMaterials.IsEmpty
                    ? null : materials[CheckedIndex(polygonMaterials[i], materialCount) * 8];
                polygons[i] = ReadPolygon(row, vertexCount, materialId, rdr2);
            }
            return (vertices, polygons);
        }

        ReadOnlySpan<byte> ReadTable(ulong pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var available = resolve(pointer);
            if (count > available.Length / stride)
                throw new InvalidDataException("A YBN table extends beyond its resource segment.");
            return available[..(count * stride)];
        }
    }

    static CollisionBoundType ReadRdr2Type(byte type) => type switch
    {
        0 => CollisionBoundType.Sphere,
        1 => CollisionBoundType.Capsule,
        3 => CollisionBoundType.Box,
        4 => CollisionBoundType.Geometry,
        5 => CollisionBoundType.Bvh,
        6 => CollisionBoundType.Composite,
        8 => CollisionBoundType.Disc,
        9 => CollisionBoundType.Cylinder,
        10 => CollisionBoundType.Plane,
        _ => CollisionBoundType.Unknown,
    };

    static CollisionPolygon ReadPolygon(ReadOnlySpan<byte> row, int vertexCount, byte? materialId, bool rdr2)
    {
        var type = (CollisionPolygonType)(row[rdr2 ? 3 : 0] & 7);
        var primitiveIndex = row[(rdr2 ? 0 : 2)..];
        return type switch
        {
            CollisionPolygonType.Triangle => new(type, PolygonIndex(row[4..], vertexCount, 0x7FFF),
                PolygonIndex(row[6..], vertexCount, 0x7FFF), PolygonIndex(row[8..], vertexCount, 0x7FFF), -1, 0, materialId),
            CollisionPolygonType.Sphere => new(type, PolygonIndex(primitiveIndex, vertexCount), -1, -1, -1, NonnegativeFloat(row[4..]), materialId),
            CollisionPolygonType.Capsule or CollisionPolygonType.Cylinder => new(type, PolygonIndex(primitiveIndex, vertexCount),
                PolygonIndex(row[8..], vertexCount), -1, -1, NonnegativeFloat(row[4..]), materialId),
            CollisionPolygonType.Box => new(type, PolygonIndex(row[4..], vertexCount), PolygonIndex(row[6..], vertexCount),
                PolygonIndex(row[8..], vertexCount), PolygonIndex(row[10..], vertexCount), 0, materialId),
            _ => new(type, -1, -1, -1, -1, 0, materialId),
        };
    }

    static ulong Pointer(ReadOnlySpan<byte> field) => BinaryPrimitives.ReadUInt64LittleEndian(field);

    static int ReadCount(ReadOnlySpan<byte> field)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(field);
        return count <= int.MaxValue ? (int)count : throw new InvalidDataException("The YBN table count is too large.");
    }

    static Vector3 Vector(ReadOnlySpan<byte> field) => FiniteVector(new Vector3(
        BinaryPrimitives.ReadSingleLittleEndian(field),
        BinaryPrimitives.ReadSingleLittleEndian(field[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(field[8..])));

    static Vector3 FiniteVector(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
        ? value : throw new InvalidDataException("A YBN vector contains a non-finite component.");

    static float NonnegativeFloat(ReadOnlySpan<byte> field)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(field);
        return float.IsFinite(value) && value >= 0 ? value : throw new InvalidDataException("A YBN radius or margin is invalid.");
    }

    static int PolygonIndex(ReadOnlySpan<byte> field, int count, int mask = 0xFFFF) =>
        CheckedIndex(BinaryPrimitives.ReadUInt16LittleEndian(field) & mask, count);

    static int CheckedIndex(int value, int count) => value < count
        ? value : throw new InvalidDataException("A YBN index points past its table.");
}
