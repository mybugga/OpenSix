using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class CollisionBound
{
    public const uint GtaIvResourceVersion = 32;

    /// <summary>Reads a GTA IV or Episodes from Liberty City PC WBN resource.</summary>
    public static CollisionBound LoadGtaIv(byte[] file) => OpenGtaIv(file).ReadStatic();

    /// <summary>Reads hashed bounds from a GTA IV or Episodes from Liberty City PC WBD resource.</summary>
    public static IReadOnlyList<CollisionDictionaryEntry> LoadGtaIvDictionary(byte[] file) => OpenGtaIv(file).ReadDictionary();

    internal static CollisionBound ReadGtaIvBound(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics, uint address) =>
        new GtaIvBoundsReader(system, graphics).ReadEmbedded(address);

    static GtaIvBoundsReader OpenGtaIv(byte[] file)
    {
        if (file.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(file) == Rsc5Resource.Magic &&
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)) != GtaIvResourceVersion)
            throw new InvalidDataException("GTA IV PC WBN and WBD use RSC5 resource type 32.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new GtaIvBoundsReader(system, graphics);
    }

    sealed class GtaIvBoundsReader(ReadOnlyMemory<byte> system, ReadOnlyMemory<byte> graphics)
    {
        const uint SystemBase = 0x50000000;
        const uint GraphicsBase = 0x60000000;
        readonly Dictionary<uint, CollisionBound> decoded = [];
        readonly HashSet<uint> visiting = [];

        internal CollisionBound ReadEmbedded(uint address) => ReadBound(address, 0);

        public CollisionBound ReadStatic()
        {
            // The root is pgBaseWrapper<datOwner<phBound>>. The bound's own type follows its vtable.
            var wrapper = ReadRows(SystemBase, 1, 0x0C);
            return ReadBound(Word(wrapper, 8), 0);
        }

        public IReadOnlyList<CollisionDictionaryEntry> ReadDictionary()
        {
            var header = ReadRows(SystemBase, 1, 0x20);
            int count = Half(header, 0x1C);
            if (Half(header, 0x14) != count || Half(header, 0x16) < count || Half(header, 0x1E) < count)
                throw new InvalidDataException("The WBD dictionary has inconsistent hash and bound counts.");
            var hashes = ReadRows(Word(header, 0x10), count, 4);
            var bounds = ReadRows(Word(header, 0x18), count, 4);
            var entries = new List<CollisionDictionaryEntry>(count);
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(bounds, i * 4);
                if (pointer != 0)
                    entries.Add(new CollisionDictionaryEntry(Word(hashes, i * 4), ReadBound(pointer, 0)));
            }
            return entries;
        }

        CollisionBound ReadBound(uint address, int depth)
        {
            if (depth >= 128)
                throw new InvalidDataException("The GTA IV collision hierarchy exceeds the supported depth.");
            if (decoded.TryGetValue(address, out var existing))
                return existing;
            if (!visiting.Add(address))
                throw new InvalidDataException("The GTA IV collision hierarchy contains a cycle.");

            var header = ReadRows(address, 1, 0x80);
            byte shape = header[4];
            var type = shape switch
            {
                0 => CollisionBoundType.Sphere,
                1 => CollisionBoundType.Capsule,
                2 => throw new NotSupportedException("GTA IV collision shape 2 is unsupported."),
                3 => CollisionBoundType.Box,
                4 => CollisionBoundType.Geometry,
                5 => CollisionBoundType.CurvedGeometry,
                8 => CollisionBoundType.Grid,
                9 => CollisionBoundType.Ribbon,
                10 => CollisionBoundType.Bvh,
                11 => CollisionBoundType.Surface,
                12 => CollisionBoundType.Composite,
                _ => CollisionBoundType.Unknown,
            };
            List<CollisionBoundChild> children = type switch
            {
                CollisionBoundType.Composite => ReadChildren(address, depth),
                CollisionBoundType.Grid => ReadGridChildren(address, depth),
                _ => [],
            };
            var min = IvVector(header[0x20..]);
            var max = IvVector(header[0x10..]);
            var center = header[5] == 0 ? min * 0.5f + max * 0.5f : IvVector(header[0x30..]);
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            {
                // Empty GTA IV composites can retain the untouched minimum/maximum sentinels.
                if (type != CollisionBoundType.Composite || children.Count != 0)
                    throw new InvalidDataException("A GTA IV collision bound has unordered extents.");
                min = max = center;
            }

            byte material = type switch
            {
                CollisionBoundType.Sphere => ReadRows(address, 1, 0x94)[0x90],
                CollisionBoundType.Capsule => ReadRows(address, 1, 0xD4)[0xD0],
                CollisionBoundType.Box => ReadRows(address, 1, 0x224)[0x220],
                _ => 0,
            };
            Vector3[] vertices = [];
            IReadOnlyList<CollisionPolygon> polygons = [];
            if (type is CollisionBoundType.Geometry or CollisionBoundType.CurvedGeometry or CollisionBoundType.Bvh)
                (vertices, polygons) = ReadGeometry(address);
            else if (type == CollisionBoundType.Box)
                (vertices, polygons) = ReadGeometry(address, material);
            else if (type == CollisionBoundType.Capsule)
            {
                var capsule = ReadRows(address, 1, 0xD4);
                // The PC mesh generator takes the segment length and radius and lays the capsule along local Y.
                float halfLength = IvDimension(capsule[0x90..]) * 0.5f;
                vertices = [new Vector3(0, -halfLength, 0), new Vector3(0, halfLength, 0)];
                polygons = [new(CollisionPolygonType.Capsule, 0, 1, -1, -1, IvDimension(capsule[0x80..]), material)];
            }

            var bound = new CollisionBound
            {
                Type = type,
                BoundsMin = min,
                BoundsMax = max,
                Center = center,
                SphereRadius = IvDimension(header[8..]),
                Margin = IvDimension(header[0x70..]),
                MaterialId = material,
                Vertices = vertices,
                Polygons = polygons,
                CurvedEdges = type == CollisionBoundType.CurvedGeometry ? ReadCurvedEdges(address, vertices.Length) : [],
                Children = children,
            };
            visiting.Remove(address);
            decoded.Add(address, bound);
            return bound;
        }

        List<CollisionBoundChild> ReadChildren(uint address, int depth)
        {
            var header = ReadRows(address, 1, 0x94);
            int count = Half(header, 0x90);
            if (count > Half(header, 0x92))
                throw new InvalidDataException("A GTA IV collision composite child count exceeds its transform count.");
            var bounds = ReadRows(Word(header, 0x80), count, 4);
            var transforms = ReadRows(Word(header, 0x84), count, 64);
            var children = new List<CollisionBoundChild>(count);
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(bounds, i * 4);
                if (pointer == 0)
                    continue;
                var row = transforms[(i * 64)..];
                var x = IvVector(row);
                var y = IvVector(row[16..]);
                var z = IvVector(row[32..]);
                var p = IvVector(row[48..]);
                var transform = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, p.X, p.Y, p.Z, 1);
                children.Add(new CollisionBoundChild(ReadBound(pointer, depth + 1), transform, i));
            }
            return children;
        }

        List<CollisionBoundChild> ReadGridChildren(uint address, int depth)
        {
            // phBoundGrid's child bound collection starts at disk +0xA0.
            var header = ReadRows(address, 1, 0xA8);
            int count = Half(header, 0xA4);
            if (count > Half(header, 0xA6))
                throw new InvalidDataException("A GTA IV collision grid child count exceeds its collection capacity.");
            var pointers = ReadRows(Word(header, 0xA0), count, 4);
            var children = new List<CollisionBoundChild>(count);
            for (int i = 0; i < count; i++)
            {
                uint pointer = Word(pointers, i * 4);
                if (pointer != 0)
                    children.Add(new CollisionBoundChild(ReadBound(pointer, depth + 1), Matrix4x4.Identity, i));
            }
            return children;
        }

        CollisionCurvedEdge[] ReadCurvedEdges(uint address, int vertexCount)
        {
            const int stride = 0x30;
            var header = ReadRows(address, 1, 0xF0);
            int count = IvCount(Word(header, 0xEC));
            var rows = ReadRows(Word(header, 0xE4), count, stride);
            var edges = new CollisionCurvedEdge[count];
            for (int i = 0; i < count; i++)
            {
                var row = rows.Slice(i * stride, stride);
                edges[i] = new CollisionCurvedEdge(
                    new Vector4(IvVector(row), BinaryPrimitives.ReadSingleLittleEndian(row[0x0C..])),
                    new Vector4(IvVector(row[0x10..]), BinaryPrimitives.ReadSingleLittleEndian(row[0x1C..])),
                    BinaryPrimitives.ReadSingleLittleEndian(row[0x20..]),
                    IvIndex(unchecked((int)Word(row, 0x24)), vertexCount), IvIndex(unchecked((int)Word(row, 0x28)), vertexCount));
            }
            return edges;
        }

        (Vector3[] Vertices, List<CollisionPolygon> Polygons) ReadGeometry(uint address, byte? fixedMaterial = null)
        {
            var header = ReadRows(address, 1, 0xD9);
            var quantum = IvVector(header[0x90..]);
            var origin = IvVector(header[0xA0..]);
            int vertexCount = IvCount(Word(header, 0xC8));
            int polygonCount = IvCount(Word(header, 0xCC));
            // The original vertices are at +0xB0. The optional shrunken collision hull is at +0x84.
            var vertexRows = ReadRows(Word(header, 0xB0), vertexCount, 6);
            var polygonRows = ReadRows(Word(header, 0x8C), polygonCount, 32);
            int materialCount = fixedMaterial == null ? header[0xD8] : 0;
            var materials = ReadRows(Word(header, 0xD0), materialCount, 4);
            var vertices = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                var row = vertexRows[(i * 6)..];
                vertices[i] = CheckIvVector(origin + new Vector3(SignedHalf(row), SignedHalf(row[2..]), SignedHalf(row[4..])) * quantum);
            }

            var polygons = new List<CollisionPolygon>(polygonCount);
            for (int i = 0; i < polygonCount; i++)
            {
                var row = polygonRows[(i * 32)..];
                byte? material = fixedMaterial ?? (row[0x0C] == 0xFF ? null : materials[4 * IvIndex(row[0x0C], materialCount)]);
                int a = IvIndex(SignedHalf(row[0x10..]), vertexCount);
                int b = IvIndex(SignedHalf(row[0x12..]), vertexCount);
                int c = IvIndex(SignedHalf(row[0x14..]), vertexCount);
                polygons.Add(new CollisionPolygon(CollisionPolygonType.Triangle, a, b, c, -1, 0, material));
                int d = SignedHalf(row[0x16..]);
                if (d != 0)
                    polygons.Add(new CollisionPolygon(CollisionPolygonType.Triangle, c, IvIndex(d, vertexCount), a, -1, 0, material));
            }
            return (vertices, polygons);
        }

        ReadOnlySpan<byte> ReadRows(uint pointer, int count, int stride)
        {
            if (count == 0)
                return [];
            var segment = (pointer & 0xF0000000) switch
            {
                SystemBase => system.Span,
                GraphicsBase => graphics.Span,
                _ => throw new InvalidDataException("A GTA IV collision record points outside its resource segments."),
            };
            int offset = (int)(pointer & 0x0FFFFFFF);
            if (offset > segment.Length || count > (segment.Length - offset) / stride)
                throw new InvalidDataException("A GTA IV collision table extends beyond its resource segment.");
            return segment.Slice(offset, count * stride);
        }

        static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        static short SignedHalf(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt16LittleEndian(data);

        static int IvCount(uint value) => value <= int.MaxValue ? (int)value :
            throw new InvalidDataException("A GTA IV collision table count is too large.");

        static int IvIndex(int value, int count) => (uint)value < (uint)count ? value :
            throw new InvalidDataException("A GTA IV collision index points past its table.");

        static Vector3 IvVector(ReadOnlySpan<byte> row) => CheckIvVector(new Vector3(BinaryPrimitives.ReadSingleLittleEndian(row),
            BinaryPrimitives.ReadSingleLittleEndian(row[4..]), BinaryPrimitives.ReadSingleLittleEndian(row[8..])));

        static Vector3 CheckIvVector(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
            ? value : throw new InvalidDataException("A GTA IV collision vector contains a non-finite coordinate.");

        static float IvDimension(ReadOnlySpan<byte> row)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(row);
            return float.IsFinite(value) && value >= 0 ? value :
                throw new InvalidDataException("A GTA IV collision radius, margin or length is invalid.");
        }
    }
}
