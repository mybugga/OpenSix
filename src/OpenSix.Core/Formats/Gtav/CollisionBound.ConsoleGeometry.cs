using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    sealed partial class ConsoleBoundsReader
    {
        (Vector3[] Vertices, CollisionPolygon[] Polygons) ReadMesh(uint pointer)
        {
            try
            {
                return ReadGeometry(pointer);
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"Collision geometry at 0x{pointer:X8}: {error.Message}");
                return ([], []);
            }
        }

        (Vector3[] Vertices, CollisionPolygon[] Polygons) ReadGeometry(uint pointer)
        {
            // Both x32 phBoundGeometry and phBoundBVH inherit these fields from phBoundPolyhedron.
            var header = resource.Resolve(pointer, 0xC9);
            int vertexCount = checked((int)Word(header[0x9C..]));
            int polygonCount = checked((int)Word(header[0xA0..]));
            var vertexRows = ReadTable(Word(header[0x90..]), vertexCount, 6);
            var polygonRows = ReadTable(Word(header[0x6C..]), polygonCount, 16);
            var quantum = Vector(header[0x70..]);
            var center = Vector(header[0x80..]);
            var vertices = new Vector3[vertexCount];
            for (int i = 0; i < vertices.Length; i++)
            {
                var row = vertexRows[(i * 6)..];
                var stored = new Vector3(BinaryPrimitives.ReadInt16BigEndian(row),
                    BinaryPrimitives.ReadInt16BigEndian(row[2..]), BinaryPrimitives.ReadInt16BigEndian(row[4..]));
                var vertex = center + stored * quantum;
                if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
                    throw new InvalidDataException("A decoded vertex contains a non-finite component.");
                vertices[i] = vertex;
            }

            ReadOnlySpan<byte> mapping = [], materials = [];
            uint mappingPointer = Word(header[0xC4..]);
            if (mappingPointer is not (0 or uint.MaxValue) && polygonCount > 0)
            {
                try
                {
                    // GetMaterialCount exposes at least four UInt64 material records.
                    materials = ReadTable(Word(header[0xB0..]), Math.Max(4, (int)header[0xC8]), 8);
                    mapping = ReadTable(mappingPointer, polygonCount, 1);
                }
                catch (InvalidDataException error)
                {
                    issues.Add($"Collision materials at 0x{pointer:X8}: {error.Message}");
                }
            }

            var polygons = new CollisionPolygon[polygonCount];
            for (int i = 0; i < polygons.Length; i++)
            {
                var row = polygonRows[(i * 16)..];
                var type = (CollisionPolygonType)(Word(row) & 7);
                byte? material = null;
                if (!mapping.IsEmpty)
                {
                    int index = mapping[i];
                    if (index < materials.Length / 8)
                        material = (byte)BinaryPrimitives.ReadUInt64BigEndian(materials[(index * 8)..]);
                    else
                        issues.Add($"Collision polygon {i + 1} at 0x{pointer:X8}: Material index {index} is out of range.");
                }
                try
                {
                    polygons[i] = ReadGeometryPolygon(row, type, vertexCount, material);
                }
                catch (InvalidDataException error)
                {
                    polygons[i] = new(type, -1, -1, -1, -1, 0, material);
                    issues.Add($"Collision polygon {i + 1} at 0x{pointer:X8}: {error.Message}");
                }
            }
            return (vertices, polygons);
        }

        static CollisionPolygon ReadGeometryPolygon(ReadOnlySpan<byte> row, CollisionPolygonType type, int count, byte? material)
        {
            return type switch
            {
                CollisionPolygonType.Triangle => new(type, VertexIndex(row[4..], count, 0x7FFF),
                    VertexIndex(row[6..], count, 0x7FFF), VertexIndex(row[8..], count, 0x7FFF), -1, 0, material),
                CollisionPolygonType.Sphere => new(type, VertexIndex(row, count), -1, -1, -1, Dimension(row[4..]), material),
                CollisionPolygonType.Capsule or CollisionPolygonType.Cylinder => new(type, VertexIndex(row, count),
                    VertexIndex(row[8..], count), -1, -1, Dimension(row[4..]), material),
                CollisionPolygonType.Box => new(type, VertexIndex(row[4..], count), VertexIndex(row[6..], count),
                    VertexIndex(row[8..], count), VertexIndex(row[10..], count), 0, material),
                _ => new(type, -1, -1, -1, -1, 0, material),
            };
        }

        static int VertexIndex(ReadOnlySpan<byte> field, int count, int mask = 0xFFFF)
        {
            int index = BinaryPrimitives.ReadUInt16BigEndian(field) & mask;
            return index < count ? index : throw new InvalidDataException($"Vertex index {index} is out of range.");
        }

        ReadOnlySpan<byte> ReadTable(uint pointer, int count, int stride) => count == 0
            ? [] : resource.Resolve(pointer, checked(count * stride));
    }
}
