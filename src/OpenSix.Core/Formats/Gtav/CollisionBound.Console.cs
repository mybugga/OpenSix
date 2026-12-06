using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    internal sealed partial class ConsoleBoundsReader(Rsc7Resource resource, List<string> issues)
    {
        readonly Dictionary<uint, CollisionBound> decoded = [];
        readonly HashSet<uint> visiting = [];

        public CollisionBound Read(uint pointer, int depth = 0)
        {
            if (depth >= 128)
                throw new InvalidDataException("The console collision hierarchy exceeds the supported depth.");
            if (decoded.TryGetValue(pointer, out var previous))
                return previous;
            if (!visiting.Add(pointer))
                throw new InvalidDataException("The console collision hierarchy contains a cycle.");
            try
            {
                var header = resource.Resolve(pointer, 0x60);
                var type = (CollisionBoundType)header[8];
                if (type is not (CollisionBoundType.Sphere or CollisionBoundType.Capsule or CollisionBoundType.Box or
                    CollisionBoundType.Geometry or CollisionBoundType.Bvh or CollisionBoundType.Composite or
                    CollisionBoundType.Disc or CollisionBoundType.Cylinder))
                    throw new InvalidDataException($"Unsupported console collision bound type {header[8]}.");
                var min = Vector(header[0x20..]);
                var max = Vector(header[0x10..]);
                float sphereRadius = Single(header[0x0C..]);
                float margin = Single(header[0x1C..]);
                if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
                    throw new InvalidDataException("The console collision bound has unordered extents.");
                var (vertices, polygons) = type is CollisionBoundType.Geometry or CollisionBoundType.Bvh
                    ? ReadMesh(pointer) : (Array.Empty<Vector3>(), Array.Empty<CollisionPolygon>());
                var bound = new CollisionBound
                {
                    Type = type,
                    BoundsMin = min,
                    BoundsMax = max,
                    Center = Vector(header[0x30..]),
                    SphereRadius = Math.Max(0, sphereRadius),
                    Margin = Math.Max(0, margin),
                    MaterialId = (byte)Word(header[0x3C..]),
                    AxialShape = ReadAxialShape(pointer, type, max - min, sphereRadius, margin),
                    Vertices = vertices,
                    Polygons = polygons,
                    Children = type == CollisionBoundType.Composite ? ReadChildren(pointer, depth) : [],
                };
                decoded.Add(pointer, bound);
                return bound;
            }
            finally
            {
                visiting.Remove(pointer);
            }
        }

        CollisionAxialShape? ReadAxialShape(uint pointer, CollisionBoundType type, Vector3 extents, float sphereRadius, float margin)
        {
            CollisionAxialShape shape;
            switch (type)
            {
                case CollisionBoundType.Capsule:
                    shape = new(Vector3.UnitY, 2 * (sphereRadius - margin), margin);
                    break;
                case CollisionBoundType.Disc:
                    shape = new(Vector3.UnitX, 2 * margin, sphereRadius);
                    break;
                case CollisionBoundType.Cylinder:
                    // The renderer uses the unequal extent as the height, then draws along local Y.
                    bool repeatedX = extents.X == extents.Y || extents.X == extents.Z;
                    bool repeatedY = extents.Y == extents.X || extents.Y == extents.Z;
                    float height = !repeatedX ? extents.X : !repeatedY ? extents.Y : extents.Z;
                    float width = repeatedX ? extents.X : extents.Y;
                    shape = new(Vector3.UnitY, height, 0.5f * width);
                    break;
                default:
                    return null;
            }

            if (shape.Radius > 0 && shape.Height >= 0 && float.IsFinite(shape.Height + 2 * shape.Radius))
                return shape;
            issues.Add($"Collision {type} at 0x{pointer:X8} has invalid shape dimensions.");
            return null;
        }

        List<CollisionBoundChild> ReadChildren(uint pointer, int depth)
        {
            var header = resource.Resolve(pointer, 0x7A);
            int count = BinaryPrimitives.ReadUInt16BigEndian(header[0x78..]);
            if (count == 0)
                return [];
            var children = resource.Resolve(Word(header[0x60..]), count * 4);
            var matrices = resource.Resolve(Word(header[0x64..]), count * 64);
            var result = new List<CollisionBoundChild>(count);
            for (int i = 0; i < count; i++)
            {
                uint child = Word(children[(i * 4)..]);
                if (child is 0 or uint.MaxValue)
                    continue;
                var matrix = matrices[(i * 64)..];
                var x = Vector(matrix);
                var y = Vector(matrix[16..]);
                var z = Vector(matrix[32..]);
                var p = Vector(matrix[48..]);
                var transform = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, p.X, p.Y, p.Z, 1);
                result.Add(new(Read(child, depth + 1), transform, i));
            }
            return result;
        }

        static float Dimension(ReadOnlySpan<byte> data) => Math.Max(0, Single(data));
        static float Single(ReadOnlySpan<byte> data)
        {
            float value = BinaryPrimitives.ReadSingleBigEndian(data);
            return float.IsFinite(value) ? value : throw new InvalidDataException("The console collision bound contains a non-finite value.");
        }

        static uint Word(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
        static Vector3 Vector(ReadOnlySpan<byte> data) => new(Single(data), Single(data[4..]), Single(data[8..]));
    }
}
