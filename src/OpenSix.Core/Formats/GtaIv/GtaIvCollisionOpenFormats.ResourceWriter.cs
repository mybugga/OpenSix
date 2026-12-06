using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class GtaIvCollisionOpenFormats
{
    internal static void WriteCapsuleShape(Block block, float radius, float height)
    {
        block.Vector(0x80, new Vector4(radius, radius, radius, PaddedCoordinate));
        block.Vector(0x90, new Vector4(height, height, height, PaddedCoordinate));
        block.Float(0xAC, PaddedCoordinate);
        block.Float(0xBC, PaddedCoordinate);
        block.Vector(0xC0, new Vector4(1, 1, 1, PaddedCoordinate));
    }

    internal static (float Volume, Vector3 Inertia) CapsulePhysics(float radius, float height)
    {
        float radiusSquared = radius * radius;
        float volumeFactor = radius * 4f / 3f + height;
        float radial = ((height * 0.25f + radius) * height * height + (1.6f * radius + 2.25f * height) * radiusSquared) / (volumeFactor * 3f);
        float axial = (1.0666667f * radius + height) * radiusSquared / (2f * volumeFactor);
        return (volumeFactor * radiusSquared * MathF.PI, new Vector3(radial, axial, radial));
    }

    internal static (float Volume, Vector3 Inertia) WriteBoxGeometry(GtaIvDrawableResourceWriter destination, Block block,
        Vector4 min, Vector4 max, Vector4 scale, Vector4 offset) =>
        new ResourceWriter(destination).WriteBoxGeometry(block, min, max, scale, offset);

    internal static (float Volume, Vector3 Inertia) WriteEmbeddedGeometry(GtaIvDrawableResourceWriter destination, Block block, MeshData mesh) =>
        new ResourceWriter(destination).WriteMesh(block, mesh, isBox: false);

    internal static Block WriteEmbeddedBound(GtaIvDrawableResourceWriter destination, BoundData bound, bool pristine)
    {
        var block = new ResourceWriter(destination).WriteBound(bound);
        block.Word(0x7C, pristine ? 2u : 1u);
        return block;
    }

    sealed partial class ResourceWriter(GtaIvDrawableResourceWriter? destination = null)
    {
        const uint InactivePhysics = 0xFF7FFFFF;
        const short BoxMin = -32766, BoxMax = 32767;
        static readonly VertexData[] BoxVertices =
        [
            new(BoxMax, BoxMax, BoxMax), new(BoxMin, BoxMax, BoxMax), new(BoxMin, BoxMin, BoxMax), new(BoxMax, BoxMin, BoxMax),
            new(BoxMax, BoxMax, BoxMin), new(BoxMin, BoxMax, BoxMin), new(BoxMin, BoxMin, BoxMin), new(BoxMax, BoxMin, BoxMin),
        ];
        static readonly PolygonData[] BoxFaces =
        [
            new(0, [4, 0, 3, 7], [2, 4, 3, 5]), new(0, [2, 1, 5, 6], [4, 2, 5, 3]), new(0, [1, 0, 4, 5], [4, 0, 5, 1]),
            new(0, [7, 3, 2, 6], [0, 4, 1, 5]), new(0, [3, 0, 1, 2], [0, 2, 1, 3]), new(0, [5, 4, 7, 6], [2, 0, 3, 1]),
        ];
        readonly GtaIvDrawableResourceWriter arena = destination ?? new();
        Segment System => arena.System;

        public byte[] Write(List<BoundEntry> entries, bool dictionary)
        {
            var root = System.Object(0x20, dictionary ? "pgDictionary<phBound>" : "pgBaseWrapper<datOwner<phBound>>");
            var pages = System.Allocate(0x210);
            pages.Data.AsSpan(4).Fill(0xCD);
            root.Word(4, pages.Address);
            if (dictionary)
            {
                int count = entries.Count;
                if (count != 0)
                {
                    var hashes = System.Allocate(count * 4);
                    var objects = System.Allocate(count * 4);
                    root.Word(0x10, hashes.Address);
                    root.Half(0x14, count);
                    root.Half(0x16, count);
                    root.Word(0x18, objects.Address);
                    root.Half(0x1C, count);
                    root.Half(0x1E, count);
                    int i = 0;
                    foreach (var entry in entries.OrderBy(entry => entry.Hash))
                    {
                        hashes.Word(i * 4, entry.Hash);
                        objects.Word(i++ * 4, WriteBound(entry.Bound).Address);
                    }
                }
            }
            else
                root.Word(8, WriteBound(entries[0].Bound).Address);

            return arena.WriteResource(CollisionBound.GtaIvResourceVersion);
        }

        public Block WriteBound(BoundData bound)
        {
            int size = bound.Type switch
            {
                Sphere => 0xA0,
                Capsule => 0xE0,
                Box => 0x240,
                Geometry => 0xE0,
                CurvedGeometry => 0xF0,
                Bvh => 0xF0,
                Composite => 0xA0,
                _ => throw new InvalidDataException("Unsupported GTA IV collision type."),
            };
            var block = System.Object(size, "ph" + BoundTypeName(bound.Type));
            block.Data[4] = bound.Type;
            block.Data[5] = bound.CentroidPresent;
            block.Data[6] = bound.CgPresent;
            block.Float(8, bound.Radius);
            block.Float(0x0C, bound.WorldRadius);
            block.Vector(0x10, bound.Max);
            block.Vector(0x20, bound.Min);
            block.Vector(0x30, bound.Centroid);
            block.Vector(0x50, bound.CenterOfMass);
            block.Vector(0x70, Xyz(bound.Margin));
            block.Word(0x7C, 1);
            for (int offset = 0x60; offset <= 0x6C; offset += 4)
                block.Word(offset, InactivePhysics);

            switch (bound.Type)
            {
                case Sphere:
                    WriteMaterial(block, 0x90, bound.Material);
                    WritePhysics(block, 4f / 3f * MathF.PI * bound.Radius * bound.Radius * bound.Radius, new Vector3(0.4f * bound.Radius * bound.Radius));
                    break;
                case Capsule:
                    WriteCapsule(block, bound);
                    break;
                case Box:
                    WriteBoxGeometry(block, bound.Min, bound.Max, bound.Mesh!.Scale, bound.Mesh.Offset);
                    WriteMaterial(block, 0x220, bound.Material);
                    break;
                case Geometry:
                    WriteMesh(block, bound.Mesh!, isBox: false);
                    break;
                case CurvedGeometry:
                    WriteMesh(block, bound.Mesh!, isBox: false);
                    WriteCurvedEdges(block, bound);
                    break;
                case Bvh:
                    WriteBvh(block, bound.Mesh!, bound.Min, bound.Max);
                    break;
                case Composite:
                    WriteComposite(block, bound);
                    break;
            }
            return block;
        }

        void WriteCurvedEdges(Block block, BoundData bound)
        {
            var size = Xyz(bound.Max - bound.Min);
            var square = size * size;
            var inertia = new Vector3(square.Y + square.Z, square.X + square.Z, square.X + square.Y) / 12;
            WritePhysics(block, size.X * size.Y * size.Z, inertia);
            int count = bound.CurvedEdges.Length;
            if (count == 0)
                return;
            const int stride = 0x30;
            var rows = System.Allocate(checked(count * stride));
            block.Word(0xE4, rows.Address);
            block.Word(0xEC, (uint)count);
            for (int i = 0; i < count; i++)
            {
                var edge = bound.CurvedEdges[i];
                int offset = i * stride;
                rows.Vector(offset, edge.FirstVector);
                rows.Vector(offset + 0x10, edge.SecondVector);
                rows.Float(offset + 0x20, edge.Value);
                rows.Word(offset + 0x24, (uint)edge.Vertex0);
                rows.Word(offset + 0x28, (uint)edge.Vertex1);
                rows.Word(offset + 0x2C, 0xCDCDCDCD);
            }
        }

        public (float Volume, Vector3 Inertia) WriteBoxGeometry(Block block, Vector4 min, Vector4 max, Vector4 scale, Vector4 offset)
        {
            var physics = WriteMesh(block, new MeshData(scale, offset, BoxVertices, [], BoxFaces, []), isBox: true);
            for (int i = 0; i < BoxVertices.Length; i++)
            {
                var vertex = BoxVertices[i];
                block.Vector(0xE0 + i * 16, new Vector4(vertex.X == BoxMax ? max.X : min.X,
                    vertex.Y == BoxMax ? max.Y : min.Y, vertex.Z == BoxMax ? max.Z : min.Z, PaddedCoordinate));
            }
            return physics;
        }

        static void WriteCapsule(Block block, BoundData bound)
        {
            WriteCapsuleShape(block, bound.CapsuleRadius, bound.CapsuleHeight);
            WriteMaterial(block, 0xD0, bound.Material);
            var (volume, inertia) = CapsulePhysics(bound.CapsuleRadius, bound.CapsuleHeight);
            WritePhysics(block, volume, inertia);
        }

        void WriteComposite(Block block, BoundData bound)
        {
            int count = bound.Children.Length;
            if (count == 0)
                return;
            var children = System.Allocate(count * 4);
            var transforms = System.Allocate(count * 64);
            var previous = System.Allocate(count * 64);
            var bounds = System.Allocate(count * 32);
            block.Word(0x80, children.Address);
            block.Word(0x84, transforms.Address);
            block.Word(0x88, previous.Address);
            block.Word(0x8C, bounds.Address);
            block.Half(0x90, count);
            block.Half(0x92, count);
            for (int i = 0; i < count; i++)
            {
                var child = bound.Children[i];
                if (child != null)
                {
                    children.Word(i * 4, WriteBound(child).Address);
                    bounds.Vector(i * 32, child.Min);
                    bounds.Vector(i * 32 + 16, child.Max);
                }
                else
                {
                    var empty = new Vector4(PaddedCoordinate);
                    bounds.Vector(i * 32, empty);
                    bounds.Vector(i * 32 + 16, empty);
                }
                WriteMatrix(transforms, i * 64, bound.Transforms[i]);
            }
            transforms.Data.CopyTo(previous.Data, 0);
        }

        public (float Volume, Vector3 Inertia) WriteMesh(Block block, MeshData mesh, bool isBox)
        {
            block.Vector(0x90, mesh.Scale);
            block.Vector(0xA0, mesh.Offset);
            block.Word(0xC8, (uint)mesh.Vertices.Length);
            block.Word(0xCC, (uint)mesh.Polygons.Length);
            block.Word(0xB0, WriteVertices(mesh.Vertices));
            block.Word(0x84, WriteVertices(mesh.Shrunk));

            if (mesh.Materials.Length != 0)
            {
                var palette = System.Allocate(mesh.Materials.Length * 4);
                block.Word(0xD0, palette.Address);
                block.Data[0xD8] = (byte)mesh.Materials.Length;
                for (int i = 0; i < mesh.Materials.Length; i++)
                    WriteMaterial(palette, 4 * i, mesh.Materials[i]);
            }
            if (mesh.Polygons.Length == 0)
            {
                var inertia = new Vector3(PaddedCoordinate);
                WritePhysics(block, 0, inertia);
                return (0, inertia);
            }

            var rows = System.Allocate(mesh.Polygons.Length * 32);
            block.Word(0x8C, rows.Address);
            var physics = new PolyhedronPhysics();
            var points = MeshPositions(mesh);
            for (int i = 0; i < mesh.Polygons.Length; i++)
            {
                var polygon = mesh.Polygons[i];
                int offset = i * 32;
                var a = points[polygon.Vertices[0]];
                var b = points[polygon.Vertices[1]];
                var c = points[polygon.Vertices[2]];
                var normal = Vector3.Cross(b - a, c - a);
                physics.Add(a, b, c);
                if (polygon.Vertices[3] != 0)
                {
                    var d = points[polygon.Vertices[3]];
                    normal += Vector3.Cross(d - c, a - c);
                    physics.Add(c, d, a);
                }
                float length = normal.Length();
                if (!float.IsFinite(length))
                    throw new InvalidDataException("A GTA IV collision polygon normal is out of range.");
                rows.Vector(offset, length == 0 ? Vector3.Zero : normal / length);
                rows.Float(offset + 0x0C, length * 0.5f);
                rows.Data[offset + 0x0C] = polygon.Material;
                for (int j = 0; j < 4; j++)
                {
                    rows.Half(offset + 0x10 + j * 2, unchecked((ushort)polygon.Vertices[j]));
                    rows.Half(offset + 0x18 + j * 2, unchecked((ushort)polygon.Siblings[j]));
                }
            }
            if (isBox)
                rows.Data.CopyTo(block.Data, 0x160);
            var result = (physics.Volume, physics.RelativeInertia);
            WritePhysics(block, result.Volume, result.RelativeInertia);
            return result;
        }

        uint WriteVertices(VertexData[] vertices)
        {
            if (vertices.Length == 0)
                return 0;
            var block = System.Allocate(vertices.Length * 6);
            for (int i = 0; i < vertices.Length; i++)
            {
                block.Half(i * 6, unchecked((ushort)vertices[i].X));
                block.Half(i * 6 + 2, unchecked((ushort)vertices[i].Y));
                block.Half(i * 6 + 4, unchecked((ushort)vertices[i].Z));
            }
            return block.Address;
        }

        static void WriteMaterial(Block block, int offset, MaterialData material)
        {
            block.Data[offset] = material.Id;
            block.Data[offset + 1] = material.Flags;
            block.Half(offset + 2, material.UserData);
        }

        static void WriteMatrix(Block block, int offset, Matrix4x4 matrix)
        {
            block.Vector(offset, new Vector4(matrix.M11, matrix.M12, matrix.M13, PaddedCoordinate));
            block.Vector(offset + 16, new Vector4(matrix.M21, matrix.M22, matrix.M23, PaddedCoordinate));
            block.Vector(offset + 32, new Vector4(matrix.M31, matrix.M32, matrix.M33, PaddedCoordinate));
            block.Vector(offset + 48, new Vector4(matrix.M41, matrix.M42, matrix.M43, PaddedCoordinate));
        }

        static void WritePhysics(Block block, float volume, Vector3 inertia)
        {
            if (!float.IsFinite(volume) || float.IsInfinity(inertia.X) || float.IsInfinity(inertia.Y) || float.IsInfinity(inertia.Z))
                throw new InvalidDataException("GTA IV collision volume or inertia exceeds the supported range.");
            block.Vector(0x60, inertia);
            block.Float(0x6C, volume);
        }

        static Vector3 Xyz(Vector4 vector) => new(vector.X, vector.Y, vector.Z);

        static Vector3[] MeshPositions(MeshData mesh) => mesh.Vertices.Select(vertex =>
            Xyz(mesh.Offset) + Xyz(mesh.Scale) * new Vector3(vertex.X, vertex.Y, vertex.Z)).ToArray();

        sealed class PolyhedronPhysics
        {
            double sixVolumes;
            double x, y, z;
            double xx, yy, zz;

            public void Add(Vector3 a, Vector3 b, Vector3 c)
            {
                double sixVolume = Vector3.Dot(a, Vector3.Cross(b, c));
                sixVolumes += sixVolume;
                AddAxis(a.X, b.X, c.X, sixVolume, ref x, ref xx);
                AddAxis(a.Y, b.Y, c.Y, sixVolume, ref y, ref yy);
                AddAxis(a.Z, b.Z, c.Z, sixVolume, ref z, ref zz);
            }

            public float Volume => (float)(sixVolumes / 6);
            public Vector3 RelativeInertia
            {
                get
                {
                    if (sixVolumes == 0)
                        return new Vector3(PaddedCoordinate);
                    double a = AxisInertia(x, xx), b = AxisInertia(y, yy), c = AxisInertia(z, zz);
                    return new Vector3((float)(b + c), (float)(a + c), (float)(a + b));
                }
            }

            double AxisInertia(double sum, double squaredSum)
            {
                double mean = sum / (4 * sixVolumes);
                return squaredSum / (10 * sixVolumes) - mean * mean;
            }

            static void AddAxis(double a, double b, double c, double weight, ref double sum, ref double squaredSum)
            {
                sum += weight * (a + b + c);
                squaredSum += weight * (a * a + b * b + c * c + a * b + b * c + c * a);
            }
        }
    }
}
