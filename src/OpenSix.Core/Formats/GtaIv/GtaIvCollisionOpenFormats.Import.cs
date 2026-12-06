using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Formats.GtaIv;

public static partial class GtaIvCollisionOpenFormats
{
    static readonly float PaddedCoordinate = BitConverter.UInt32BitsToSingle(0xFFC00000);
    static readonly string[] BaseProperties = ["Type", "CentroidPresent", "CGPresent", "Radius", "WorldRadius", "AABBMin", "AABBMax",
        "Centroid", "CenterOfMass"];

    public static byte[] Import(string descriptorPath)
    {
        bool dictionary = IsDictionaryDescriptor(descriptorPath);
        var nodes = ReadNodes(descriptorPath, VersionLine, allowEmpty: dictionary, maxDepth: MaxDepth * 2 + 4);
        if (!dictionary && nodes.Count != 1)
            throw new InvalidDataException("A GTA IV OBN requires exactly one phBound block.");
        if (nodes.Count > ushort.MaxValue)
            throw new InvalidDataException("The GTA IV OBD has too many members.");

        var entries = new List<BoundEntry>(nodes.Count);
        var hashes = new HashSet<uint>();
        foreach (var node in nodes)
        {
            var tokens = node.Tokens;
            if (!IsField(node, "phBound") || tokens.Length != (dictionary ? 2 : 1))
                throw new InvalidDataException("Expected a phBound block with the name required by its GTA IV descriptor type.");
            uint hash = dictionary ? ReadMemberHash(tokens[1]) : 0;
            if (!hashes.Add(hash))
                throw new InvalidDataException(FormattableString.Invariant($"Duplicate GTA IV collision hash 0x{hash:X8}."));
            entries.Add(new BoundEntry(hash, ReadBound(node, depth: 0)));
        }
        return new ResourceWriter().Write(entries, dictionary);
    }

    static BoundData ReadBound(Node node, int depth)
    {
        if (depth >= MaxDepth)
            throw new InvalidDataException("The GTA IV collision hierarchy exceeds the supported depth.");
        var typeNodes = node.Block.Where(field => IsField(field, "Type")).ToArray();
        if (typeNodes.Length != 1)
            throw new InvalidDataException("A GTA IV collision requires exactly one Type field.");
        string typeName = ReadValues(typeNodes[0], 1)[1];
        byte type = typeName.ToLowerInvariant() switch
        {
            "boundsphere" => Sphere,
            "boundcapsule" => Capsule,
            "boundbox" => Box,
            "boundgeometry" => Geometry,
            "boundcurvedgeometry" => CurvedGeometry,
            "boundbvh" => Bvh,
            "boundcomposite" => Composite,
            _ => throw new NotSupportedException($"GTA IV collision import does not support '{typeName}'."),
        };
        string[] shapeProperties = type switch
        {
            Sphere => ["Material"],
            Capsule => ["Material", "CapsuleRadius", "CapsuleHeight"],
            Box => ["Margin", "VertexScale", "VertexOffset", "Material"],
            Geometry => ["Margin", "VertexScale", "VertexOffset", "Polygons", "Vertices", "Shrunk", "Materials"],
            CurvedGeometry => ["Margin", "VertexScale", "VertexOffset", "Polygons", "Vertices", "Materials", "CurvedEdges"],
            Bvh => ["Margin", "VertexScale", "VertexOffset", "Polygons", "Vertices", "Materials"],
            Composite => ["Margin", "Children", "ChildTransforms"],
            _ => [],
        };
        var fields = Properties(node.Block, [..BaseProperties, ..shapeProperties]);
        byte centroidPresent = (byte)Unsigned(ReadValues(Require(fields, "CentroidPresent"), 1)[1], byte.MaxValue);
        byte cgPresent = (byte)Unsigned(ReadValues(Require(fields, "CGPresent"), 1)[1], byte.MaxValue);
        Vector4 centroid = ReadOptionalVector(fields, "Centroid", centroidPresent != 0);
        Vector4 centerOfMass = ReadOptionalVector(fields, "CenterOfMass", cgPresent != 0);
        float radius = ReadDimension(Require(fields, "Radius"));
        float worldRadius = ReadDimension(Require(fields, "WorldRadius"));
        var min = ReadVector(Require(fields, "AABBMin"));
        var max = ReadVector(Require(fields, "AABBMax"));
        var margin = type is Sphere or Capsule ? new Vector4(0.04f, 0.04f, 0.04f, PaddedCoordinate) : ReadVector(Require(fields, "Margin"));
        if (margin.X < 0 || margin.Y < 0 || margin.Z < 0)
            throw new InvalidDataException("GTA IV collision margins must be nonnegative.");
        var material = type is Sphere or Capsule or Box ? ReadMaterial(Require(fields, "Material"), named: true) : default;
        if (type == Sphere && radius == 0)
            throw new InvalidDataException("A GTA IV sphere requires a positive radius.");
        float capsuleRadius = type == Capsule ? ReadDimension(Require(fields, "CapsuleRadius")) : 0;
        float capsuleHeight = type == Capsule ? ReadDimension(Require(fields, "CapsuleHeight")) : 0;
        if (type == Capsule && capsuleRadius == 0)
            throw new InvalidDataException("A GTA IV capsule requires a positive radius.");

        MeshData? mesh = type is Box or Geometry or CurvedGeometry or Bvh ? ReadMesh(fields, type) : null;
        BoundData?[] children = [];
        Matrix4x4[] transforms = [];
        if (type == Composite)
        {
            var childNode = Require(fields, "Children");
            var transformsNode = Require(fields, "ChildTransforms");
            int count = SectionCount(childNode, ushort.MaxValue);
            if (SectionCount(transformsNode, ushort.MaxValue) != count)
                throw new InvalidDataException("The GTA IV collision transform count must equal the child count.");
            children = new BoundData?[count];
            foreach (var child in childNode.Body ?? [])
            {
                int index = Index(child, "phBound", count);
                if (children[index] != null)
                    throw new InvalidDataException("The GTA IV collision child index is repeated.");
                children[index] = ReadBound(child, depth + 1);
            }
            transforms = new Matrix4x4[count];
            int matrixIndex = 0;
            foreach (var matrix in transformsNode.Body ?? [])
            {
                if (Index(matrix, "Matrix", count) != matrixIndex)
                    throw new InvalidDataException("GTA IV collision matrices must be indexed from zero in order.");
                transforms[matrixIndex++] = ReadMatrix(matrix);
            }
            if (matrixIndex != count)
                throw new InvalidDataException("The GTA IV collision matrix count does not match its rows.");
        }
        if ((min.X > max.X || min.Y > max.Y || min.Z > max.Z) && (type != Composite || children.Any(child => child != null)))
            throw new InvalidDataException("A GTA IV collision bound has unordered extents.");

        return new BoundData(type, centroidPresent, cgPresent, radius, worldRadius, min, max, centroid, centerOfMass,
            margin, material, capsuleRadius, capsuleHeight, mesh, children, transforms)
        {
            CurvedEdges = type == CurvedGeometry ? ReadCurvedEdges(Require(fields, "CurvedEdges"), mesh!.Vertices.Length) : [],
        };
    }

    internal static MeshData ReadEmbeddedGeometry(Dictionary<string, Node> fields, bool bvh) => ReadMesh(fields, bvh ? Bvh : Geometry);

    internal static BoundData ReadEmbeddedBound(List<Node> fields) => ReadBound(new Node("bound", fields), depth: 0);

    static MeshData ReadMesh(Dictionary<string, Node> fields, byte type)
    {
        var scale = ReadVector(Require(fields, "VertexScale"));
        var offset = ReadVector(Require(fields, "VertexOffset"));
        if (type == Box)
            return new MeshData(scale, offset, [], [], [], []);

        var vertices = ReadVertices(Require(fields, "Vertices"));
        VertexData[] shrunk = [];
        if (type == Geometry)
        {
            var shrunkNode = Require(fields, "Shrunk");
            bool empty = shrunkNode.Body == null && shrunkNode.Tokens is [_, "empty"];
            if (!empty)
            {
                shrunk = ReadVertices(shrunkNode);
                if (shrunk.Length != vertices.Length)
                    throw new InvalidDataException("The GTA IV collision original and shrunken hulls have different vertex counts.");
            }
        }
        var materialsNode = Require(fields, "Materials");
        var materials = (materialsNode.Body ?? []).Select(node => ReadMaterial(node, named: false)).ToArray();
        if (materials.Length != SectionCount(materialsNode, byte.MaxValue))
            throw new InvalidDataException("The GTA IV collision material count does not match its rows.");

        var polygonsNode = Require(fields, "Polygons");
        int count = SectionCount(polygonsNode, short.MaxValue + 1);
        var nodes = polygonsNode.Body ?? [];
        if (nodes.Count != count)
            throw new InvalidDataException("The GTA IV collision polygon count does not match its rows.");
        var polygons = new PolygonData[count];
        for (int i = 0; i < count; i++)
        {
            if (Index(nodes[i], "Polygon", count) != i)
                throw new InvalidDataException("GTA IV collision polygons must be indexed from zero in order.");
            var row = Properties(nodes[i].Block, "Material", "Vertices", "Siblings");
            byte material = (byte)Unsigned(ReadValues(Require(row, "Material"), 1)[1], byte.MaxValue);
            if (material != 255 && material >= materials.Length)
                throw new InvalidDataException("A GTA IV collision polygon refers to a missing material.");
            var indices = ReadValues(Require(row, "Vertices"), 4).Skip(1).Select(Signed).ToArray();
            if (indices.Any(index => index < 0 || index >= vertices.Length))
                throw new InvalidDataException("A GTA IV collision polygon refers to a missing vertex.");
            var siblings = ReadValues(Require(row, "Siblings"), 4).Skip(1).Select(Signed).ToArray();
            if (siblings.Any(index => index < -1 || index >= count))
                throw new InvalidDataException("A GTA IV collision polygon refers to a missing sibling.");
            polygons[i] = new PolygonData(material, indices, siblings);
        }
        return new MeshData(scale, offset, vertices, shrunk, polygons, materials);
    }

    static VertexData[] ReadVertices(Node node)
    {
        int count = SectionCount(node, short.MaxValue + 1);
        var rows = node.Body ?? [];
        if (rows.Count != count)
            throw new InvalidDataException("The GTA IV collision vertex count does not match its rows.");
        return rows.Select(row =>
        {
            var values = ReadValues(row, 2);
            return new VertexData(Signed(values[0]), Signed(values[1]), Signed(values[2]));
        }).ToArray();
    }

    static CollisionCurvedEdge[] ReadCurvedEdges(Node node, int vertexCount)
    {
        int count = SectionCount(node, int.MaxValue);
        var rows = node.Body ?? [];
        if (rows.Count != count)
            throw new InvalidDataException("The GTA IV curved edge count does not match its rows.");
        return rows.Select(row =>
        {
            if (!IsField(row, "edge") || row.Tokens.Length != 1)
                throw new InvalidDataException("A GTA IV CurvedEdges section requires edge blocks.");
            var fields = Properties(row.Block, "unk_V", "unk_V2", "unk_F", "Vertices");
            var vertices = ReadValues(Require(fields, "Vertices"), 2);
            uint a = Unsigned(vertices[1], int.MaxValue), b = Unsigned(vertices[2], int.MaxValue);
            if (a >= vertexCount || b >= vertexCount)
                throw new InvalidDataException("A GTA IV curved edge refers to a missing vertex.");
            var first = ReadVector(Require(fields, "unk_V")) with { W = PaddedCoordinate };
            var second = ReadVector(Require(fields, "unk_V2")) with { W = PaddedCoordinate };
            return new CollisionCurvedEdge(first, second, ParseFloat(ReadValues(Require(fields, "unk_F"), 1)[1]), (int)a, (int)b);
        }).ToArray();
    }

    static MaterialData ReadMaterial(Node node, bool named)
    {
        var values = ReadValues(node, named ? 3 : 2);
        int offset = named ? 1 : 0;
        return new MaterialData((byte)Unsigned(values[offset], byte.MaxValue), (byte)Unsigned(values[offset + 1], byte.MaxValue),
            (ushort)Unsigned(values[offset + 2], ushort.MaxValue));
    }

    static Matrix4x4 ReadMatrix(Node node)
    {
        if (node.Block.Count != 4)
            throw new InvalidDataException("A GTA IV collision matrix requires four rows of three coordinates.");
        var rows = node.Block.Select(row => ReadValues(row, 2).Select(ParseFloat).ToArray()).ToArray();
        return new Matrix4x4(rows[0][0], rows[0][1], rows[0][2], 0, rows[1][0], rows[1][1], rows[1][2], 0,
            rows[2][0], rows[2][1], rows[2][2], 0, rows[3][0], rows[3][1], rows[3][2], 1);
    }

    static Vector4 ReadOptionalVector(Dictionary<string, Node> fields, string name, bool present)
    {
        if (fields.TryGetValue(name, out var node) != present)
            throw new InvalidDataException($"The GTA IV collision field '{name}' does not match its presence flag.");
        return node == null ? new Vector4(0, 0, 0, PaddedCoordinate) : ReadVector(node);
    }

    static Vector4 ReadVector(Node node)
    {
        var values = node.Tokens;
        if (node.Body != null || values.Length is < 4 or > 5)
            throw new InvalidDataException($"The GTA IV collision field '{node.Name}' requires three or four coordinates.");
        return new Vector4(ParseFloat(values[1]), ParseFloat(values[2]), ParseFloat(values[3]),
            values.Length == 5 ? ParseFloat(values[4]) : PaddedCoordinate);
    }

    static float ReadDimension(Node node)
    {
        float value = ParseFloat(ReadValues(node, 1)[1]);
        return value >= 0 ? value : throw new InvalidDataException($"The GTA IV collision field '{node.Name}' must be nonnegative.");
    }

    static string[] ReadValues(Node node, int count)
    {
        var values = node.Tokens;
        if (node.Body != null || values.Length != count + 1)
            throw new InvalidDataException($"Invalid GTA IV collision values in '{node.Text}'.");
        return values;
    }

    static int SectionCount(Node node, int max)
    {
        var tokens = node.Tokens;
        if (tokens.Length != 2)
            throw new InvalidDataException($"The GTA IV collision field '{node.Name}' requires one count.");
        return (int)Unsigned(tokens[1], (uint)max);
    }

    static int Index(Node node, string name, int count)
    {
        if (!IsField(node, name) || count == 0)
            throw new InvalidDataException($"The GTA IV collision index in '{node.Text}' is invalid.");
        return SectionCount(node, count - 1);
    }

    static uint Unsigned(string text, uint max) => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number <= max ? number :
        throw new InvalidDataException($"Invalid GTA IV collision unsigned integer '{text}'.");

    static short Signed(string text) => short.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out short number) ? number :
        throw new InvalidDataException($"Invalid GTA IV collision signed integer '{text}'.");

    static uint ReadMemberHash(string name)
    {
        if (!IsMemberName(name))
            throw new InvalidDataException($"Invalid GTA IV collision member name '{name}'.");
        if (!name.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return GtaHash.JoaatUtf16(name);
        return uint.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hash) ? hash :
            throw new InvalidDataException($"Invalid GTA IV collision hash '{name}'.");
    }

    static bool IsField(Node node, string name) => node.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    sealed record BoundEntry(uint Hash, BoundData Bound);
    internal sealed record BoundData(byte Type, byte CentroidPresent, byte CgPresent, float Radius, float WorldRadius,
        Vector4 Min, Vector4 Max, Vector4 Centroid, Vector4 CenterOfMass, Vector4 Margin, MaterialData Material,
        float CapsuleRadius, float CapsuleHeight, MeshData? Mesh, BoundData?[] Children, Matrix4x4[] Transforms)
    {
        public CollisionCurvedEdge[] CurvedEdges { get; init; } = [];
    }
    internal sealed record MeshData(Vector4 Scale, Vector4 Offset, VertexData[] Vertices, VertexData[] Shrunk, PolygonData[] Polygons, MaterialData[] Materials);
    internal sealed record PolygonData(byte Material, short[] Vertices, short[] Siblings);
    internal readonly record struct MaterialData(byte Id, byte Flags, ushort UserData);
    internal readonly record struct VertexData(short X, short Y, short Z);
}
