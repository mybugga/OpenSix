using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    internal delegate ReadOnlySpan<byte> MaxPayneBoundResolver(uint address, int? length);

    internal sealed class MaxPayneBoundsReader(MaxPayneBoundResolver resolve)
    {
        readonly Dictionary<uint, CollisionBound> decoded = [];
        readonly HashSet<uint> visiting = [];

        public CollisionBound Read(uint address) => Read(address, 0);

        CollisionBound Read(uint address, int depth)
        {
            if (decoded.TryGetValue(address, out var cached))
                return cached;
            if (depth >= 64 || !visiting.Add(address))
                throw new InvalidDataException("The Max Payne 3 collision hierarchy is cyclic or too deep.");
            try
            {
                // Physics4 phBound starts after the omitted Delphi VMT.
                var header = resolve(address, 0x74);
                var type = header[8] switch
                {
                    0 => CollisionBoundType.Sphere,
                    1 => CollisionBoundType.Capsule,
                    3 => CollisionBoundType.Box,
                    4 or 5 => CollisionBoundType.Geometry,
                    8 => CollisionBoundType.Bvh,
                    10 => CollisionBoundType.Composite,
                    _ => CollisionBoundType.Unknown,
                };
                var min = ReadVector(header[0x20..]);
                var max = ReadVector(header[0x10..]);
                var children = type == CollisionBoundType.Composite ? ReadChildren(address, depth) : [];
                if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                {
                    if (type != CollisionBoundType.Composite || children.Count != 0)
                        throw new InvalidDataException("A Max Payne 3 collision bound has unordered extents.");
                    min = max = Vector3.Zero;
                }
                float radius = ReadFloat(header[0x0C..]);
                if (radius < 0)
                    throw new InvalidDataException("A Max Payne 3 collision bound has a negative radius.");

                Vector3[] vertices = [];
                CollisionPolygon[] polygons = [];
                if (type == CollisionBoundType.Capsule)
                {
                    var capsule = resolve(address, 0x78);
                    float capsuleRadius = ReadFloat(capsule[0x70..]);
                    float height = ReadFloat(capsule[0x74..]);
                    float halfHeight = height * 0.5f;
                    if (capsuleRadius < 0 || height < 0 || !float.IsFinite(capsuleRadius + halfHeight))
                        throw new InvalidDataException("A Max Payne 3 collision capsule has invalid dimensions.");
                    // The straight section is centered on local Y, with a cap of this radius at each end.
                    vertices = [new Vector3(0, -halfHeight, 0), new Vector3(0, halfHeight, 0)];
                    polygons = [new(CollisionPolygonType.Capsule, 0, 1, -1, -1, capsuleRadius, header[0x3C])];
                }
                else if (header[8] is 4 or 8)
                {
                    // PC Geometry and BVH use the same polygon mesh for collision inspection.
                    (vertices, polygons) = ReadTriangleMesh(address);
                }

                var bound = new CollisionBound
                {
                    Type = type, BoundsMin = min, BoundsMax = max,
                    // The PC sphere is generated at its local origin.
                    Center = type == CollisionBoundType.Sphere ? Vector3.Zero : min * 0.5f + max * 0.5f,
                    SphereRadius = radius, Margin = ReadFloat(header[0x60..]), MaterialId = header[0x3C],
                    Children = children, Vertices = vertices, Polygons = polygons,
                };
                decoded.Add(address, bound);
                return bound;
            }
            finally
            {
                visiting.Remove(address);
            }
        }

        (Vector3[] Vertices, CollisionPolygon[] Polygons) ReadTriangleMesh(uint address)
        {
            var data = resolve(address, 0xBD);
            int vertexCount = BinaryPrimitives.ReadInt32LittleEndian(data[0xA4..]);
            int polygonCount = BinaryPrimitives.ReadInt32LittleEndian(data[0xA8..]);
            var vertexRows = ReadRows(data[0xA0..], vertexCount, 6);
            var polygonRows = ReadRows(data[0x7C..], polygonCount, 16);
            var quantum = ReadVector(data[0x80..]);
            var origin = ReadVector(data[0x90..]);
            var vertices = new Vector3[vertexCount];
            for (int i = 0; i < vertices.Length; i++)
            {
                var row = vertexRows[(i * 6)..];
                var packed = new Vector3(BinaryPrimitives.ReadInt16LittleEndian(row),
                    BinaryPrimitives.ReadInt16LittleEndian(row[2..]), BinaryPrimitives.ReadInt16LittleEndian(row[4..]));
                var vertex = origin + packed * quantum;
                if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
                    throw new InvalidDataException("A Max Payne 3 collision vertex is not finite.");
                vertices[i] = vertex;
            }

            int materialCount = data[0xBC];
            var materials = ReadRows(data[0xB0..], materialCount, 8);
            var mapping = materialCount == 0 ? [] : ReadRows(data[0xB8..], polygonCount, 1);
            var polygons = new CollisionPolygon[polygonCount];
            for (int i = 0; i < polygons.Length; i++)
            {
                var row = polygonRows[(i * 16)..];
                int materialIndex = mapping.IsEmpty ? -1 : mapping[i];
                if (materialIndex >= materialCount)
                    throw new InvalidDataException("A Max Payne 3 collision polygon references a missing material.");
                byte? material = materialIndex >= 0 ? materials[materialIndex * 8] : null;
                var kind = (CollisionPolygonType)(row[0] & 3);
                polygons[i] = kind == CollisionPolygonType.Triangle
                    ? new(kind, ReadVertexIndex(row[4..], vertexCount), ReadVertexIndex(row[6..], vertexCount),
                        ReadVertexIndex(row[8..], vertexCount), -1, 0, material)
                    : new(kind, -1, -1, -1, -1, 0, material);
            }
            return (vertices, polygons);
        }

        ReadOnlySpan<byte> ReadRows(ReadOnlySpan<byte> pointer, int count, int stride)
        {
            if (count < 0 || count > int.MaxValue / stride)
                throw new InvalidDataException("A Max Payne 3 collision table has an invalid count.");
            return count == 0 ? [] : resolve(BinaryPrimitives.ReadUInt32LittleEndian(pointer), count * stride);
        }

        static int ReadVertexIndex(ReadOnlySpan<byte> row, int count)
        {
            int index = BinaryPrimitives.ReadUInt16LittleEndian(row) & 0x7FFF;
            return index < count ? index : throw new InvalidDataException("A Max Payne 3 collision triangle references a missing vertex.");
        }

        List<CollisionBoundChild> ReadChildren(uint address, int depth)
        {
            var header = resolve(address, 0x8C);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x88..]);
            if (count > BinaryPrimitives.ReadUInt16LittleEndian(header[0x8A..]))
                throw new InvalidDataException("A Max Payne 3 collision composite has missing child transforms.");
            if (count == 0)
                return [];
            var pointers = resolve(BinaryPrimitives.ReadUInt32LittleEndian(header[0x70..]), count * 4);
            var transforms = resolve(BinaryPrimitives.ReadUInt32LittleEndian(header[0x74..]), count * 64);
            var children = new List<CollisionBoundChild>(count);
            for (int i = 0; i < count; i++)
            {
                uint pointer = BinaryPrimitives.ReadUInt32LittleEndian(pointers[(i * 4)..]);
                if (pointer is 0 or uint.MaxValue)
                    continue;
                var row = transforms.Slice(i * 64, 64);
                var x = ReadVector(row);
                var y = ReadVector(row[0x10..]);
                var z = ReadVector(row[0x20..]);
                var origin = ReadVector(row[0x30..]);
                var matrix = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0,
                    origin.X, origin.Y, origin.Z, 1);
                children.Add(new CollisionBoundChild(Read(pointer, depth + 1), matrix, i));
            }
            return children;
        }

        static Vector3 ReadVector(ReadOnlySpan<byte> data) => new(ReadFloat(data), ReadFloat(data[4..]), ReadFloat(data[8..]));

        static float ReadFloat(ReadOnlySpan<byte> data)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(data);
            return float.IsFinite(value) ? value : throw new InvalidDataException("A Max Payne 3 collision value is not finite.");
        }
    }
}
