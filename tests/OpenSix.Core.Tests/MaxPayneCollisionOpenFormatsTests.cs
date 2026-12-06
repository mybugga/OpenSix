using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class MaxPayneCollisionOpenFormatsTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-mp3-collision-openformats-");

    const int Composite = 0x000, DictionaryComposite = 0x100, Bvh = 0x200, Capsule = 0x2C0, Geometry = 0x340, Curved = 0x400,
        Sphere = 0x4C0, Children = 0x540, Transforms = 0x560, VertexRows = 0x6E0, ShrinkRows = 0x700, Polygons = 0x720,
        Materials = 0x740, Hashes = 0x50, Pointers = 0x60;

    [Fact]
    public void ExportsTheStandaloneBoundInOpenIvsGrammar()
    {
        string path = Path.Combine(folder.FullName, "bound.obn");
        MaxPayneCollisionOpenFormats.Export(path, Fixture(dictionary: false));

        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.All(value => value is >= 9 and < 0x80), "OpenIV writes ASCII without a byte order mark.");
        string text = Encoding.ASCII.GetString(bytes);
        Assert.StartsWith("Version 40 20\r\n{\r\n\tType BoundComposite\r\n\tRadius 9.50000000\r\n", text);

        var root = Read(path);
        Assert.Equal(["Type", "Radius", "AABBMax", "AABBMin", "Centroid", "CenterOfGravity", "Margin", "Children", "ChildTransforms"],
            root.Select(node => node.Name));
        Assert.Equal("1.00000000 2.00000000 3.00000000", Field(root, "Centroid"));
        Assert.Equal("4.00000000 5.00000000 6.00000000", Field(root, "CenterOfGravity"));
        Assert.Equal("0.04000000 0.04000000 0.04000000", Field(root, "Margin"));

        // The null slot keeps its index in the count but writes no phBound.
        var children = Node(root, "Children");
        Assert.Equal("6", children.Value);
        Assert.Equal(["phBound 0", "phBound 2", "phBound 3", "phBound 4", "phBound 5"], children.Children!.Select(child => child.Text));
        var transforms = Node(root, "ChildTransforms");
        Assert.Equal(6, transforms.Children!.Count);
        var matrix = transforms.Children[3];
        Assert.Equal("Matrix 3", matrix.Text);
        Assert.Equal(["1.00000000 0.00000000 0.00000000", "0.00000000 1.00000000 0.00000000", "0.00000000 0.00000000 1.00000000",
            "3.00000000 6.00000000 9.00000000"], matrix.Children!.Select(row => row.Text));

        Assert.Contains("""
            		phBound 2
            		{
            			Type BoundCapsule
            			Radius 2.00000000
            			AABBMax 1.00000000 2.00000000 1.00000000
            			AABBMin -1.00000000 -2.00000000 -1.00000000
            			CenterOfGravity 0.00000000 0.50000000 0.00000000
            			Margin 0.04000000 0.04000000 0.04000000
            			CapsuleRadius 0.75000000
            			CapsuleHeight 2.50000000
            			CapsuleRadius 0.75000000
            			CapsuleHeight 2.50000000
            		}
            """.ReplaceLineEndings("\r\n"), text);
        var sphere = children.Children[4].Children!;
        Assert.Equal(["Type", "Radius", "AABBMax", "AABBMin", "Margin"], sphere.Select(node => node.Name));
        Assert.Equal("BoundSphere", Field(sphere, "Type"));
    }

    [Fact]
    public void ExportsMeshBoundsWithPolyhedronFieldsInOffsetOrder()
    {
        string path = Path.Combine(folder.FullName, "bound.obn");
        MaxPayneCollisionOpenFormats.Export(path, Fixture(dictionary: false));
        var children = Node(Read(path), "Children").Children!;

        var bvh = children[0].Children!;
        Assert.Equal("BoundBVH", Field(bvh, "Type"));
        Assert.Equal(["Type", "Radius", "AABBMax", "AABBMin", "Margin", "Polygons", "Quantum", "GeometryCenter", "Vertices", "Materials"],
            bvh.Select(node => node.Name));
        Assert.Equal("0.50000000 0.25000000 2.00000000", Field(bvh, "Quantum"));
        Assert.Equal("1.00000000 2.00000000 3.00000000", Field(bvh, "GeometryCenter"));
        var polygons = Node(bvh, "Polygons");
        Assert.Equal("2", polygons.Value);
        Assert.Equal(["Poly 0", "Poly 1"], polygons.Children!.Select(polygon => polygon.Text));
        // Vertex flags are masked and siblings stay signed. The sphere row is still written as a triangle.
        Assert.Equal(["Vertices 0 1 2", "Siblings -1 1 -1"], polygons.Children[0].Children!.Select(line => line.Text));
        Assert.Equal(["Vertices 2 1 0", "Siblings 0 -1 -1"], polygons.Children[1].Children!.Select(line => line.Text));
        Assert.Equal(["0 0 0", "2 0 0", "-3 4 5"], Node(bvh, "Vertices").Children!.Select(row => row.Text));
        Assert.Equal(["26 0 0", "47 0 0"], Node(bvh, "Materials").Children!.Select(row => row.Text));

        var geometry = children[2].Children!;
        Assert.Equal("BoundGeometry", Field(geometry, "Type"));
        Assert.Equal("Shrink", geometry[5].Name);
        Assert.Equal(["1 1 1", "-1 -2 -3", "7 8 9"], Node(geometry, "Shrink").Children!.Select(row => row.Text));
        Assert.Equal("Polygons", geometry[6].Name);

        var curved = children[3].Children!;
        Assert.Equal("BoundCurvedGeometry", Field(curved, "Type"));
        Assert.DoesNotContain(curved, node => node.Name == "Shrink");
        Assert.Equal(bvh.Skip(5).Select(node => node.Text), curved.Skip(5).Select(node => node.Text));

        string empty = Path.Combine(folder.FullName, "empty.obn");
        MaxPayneCollisionOpenFormats.Export(empty, Fixture(dictionary: false, geometryShrink: false));
        Assert.Equal("Shrink empty", Node(Node(Read(empty), "Children").Children![2].Children!, "Shrink").Text);
    }

    [Fact]
    public void ExportsTheDictionaryAsAnIndexWithMemberSidecars()
    {
        uint named = GtaHash.JoaatUtf16("canal_wall");
        string path = Path.Combine(folder.FullName, "store.obd");
        MaxPayneCollisionOpenFormats.Export(path, Fixture(dictionary: true),
            hash => hash == named ? "canal_wall" : hash == 0x1248ABC7 ? "not_the_name" : null);

        // The unassigned third member is skipped, and an unverified name falls back to the hash.
        Assert.Equal("Version 40 20\r\n{\r\n\tstore\\canal_wall.obn\r\n\tstore\\0x1248ABC7.obn\r\n}\r\n", File.ReadAllText(path));
        var composite = Read(Path.Combine(folder.FullName, "store", "canal_wall.obn"));
        Assert.Equal("BoundComposite", Field(composite, "Type"));
        Assert.Equal("6", Node(composite, "Children").Value);
        var sphere = Read(Path.Combine(folder.FullName, "store", "0x1248ABC7.obn"));
        Assert.Equal("BoundSphere", Field(sphere, "Type"));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder.FullName, "store")).Length);
    }

    [Fact]
    public void RejectsOtherResourcesUnsupportedTypesAndCycles()
    {
        string path = Path.Combine(folder.FullName, "bound.obn");
        var wrongType = Fixture(dictionary: false);
        BinaryPrimitives.WriteUInt32LittleEndian(wrongType.AsSpan(4), CollisionBound.GtaIvResourceVersion);
        Assert.Throws<InvalidDataException>(() => MaxPayneCollisionOpenFormats.Export(path, wrongType));
        Assert.Throws<ArgumentException>(() => MaxPayneCollisionOpenFormats.Export(Path.ChangeExtension(path, ".ybn"), Fixture(false)));
        Assert.Throws<NotSupportedException>(() => MaxPayneCollisionOpenFormats.Export(path, Fixture(false, sphereType: 2)));
        Assert.Throws<InvalidDataException>(() => MaxPayneCollisionOpenFormats.Export(path, Fixture(false, cycle: true)));
        Assert.False(File.Exists(path));
        Assert.Equal(".obd", MaxPayneCollisionOpenFormats.DescriptorExtension("PHYSICS.WBD"));
        Assert.Null(MaxPayneCollisionOpenFormats.DescriptorExtension("bound.ybn"));
    }

    static byte[] Fixture(bool dictionary, bool geometryShrink = true, byte sphereType = 0, bool cycle = false)
    {
        var system = new byte[0x800];
        int composite = dictionary ? DictionaryComposite : Composite;

        Bound(composite, 10, new Vector3(-5), new Vector3(5), 9.5f, flags: 3);
        Vector(composite + 0x30, new Vector3(1, 2, 3));
        Vector(composite + 0x40, new Vector3(4, 5, 6));
        Word(composite + 0x70, Pointer(Children));
        Word(composite + 0x74, Pointer(Transforms));
        Half(composite + 0x88, 6);
        Half(composite + 0x8A, 6);
        int[] children = [Bvh, -1, Capsule, Geometry, Curved, Sphere];
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] >= 0)
                Word(Children + i * 4, Pointer(children[i]));
            int matrix = Transforms + i * 64;
            Vector(matrix, Vector3.UnitX);
            Vector(matrix + 0x10, Vector3.UnitY);
            Vector(matrix + 0x20, Vector3.UnitZ);
            Vector(matrix + 0x30, new Vector3(i, 2 * i, 3 * i));
            Float(matrix + 0x3C, 1);
        }
        if (cycle)
            Word(Children + 4, Pointer(composite));

        Mesh(Bvh, 8);
        Word(Bvh + 0x74, Pointer(ShrinkRows));
        Mesh(Geometry, 4);
        if (geometryShrink)
            Word(Geometry + 0x74, Pointer(ShrinkRows));
        Mesh(Curved, 5);
        Word(Curved + 0x74, Pointer(ShrinkRows));
        Rows(VertexRows, [0, 0, 0, 2, 0, 0, -3, 4, 5]);
        Rows(ShrinkRows, [1, 1, 1, -1, -2, -3, 7, 8, 9]);
        Rows(Polygons + 4, [unchecked((short)0x8000), 1, 2, -1, 1, -1]);
        system[Polygons + 16] = 1;
        Rows(Polygons + 20, [2, 1, 0, 0, -1, -1]);
        system[Materials] = 26;
        system[Materials + 1] = 0x7F;
        system[Materials + 8] = 47;
        system[Materials + 12] = 0xFF;

        Bound(Capsule, 1, new Vector3(-1, -2, -1), new Vector3(1, 2, 1), 2, flags: 2);
        Vector(Capsule + 0x40, new Vector3(0, 0.5f, 0));
        Float(Capsule + 0x70, 0.75f);
        Float(Capsule + 0x74, 2.5f);
        Bound(Sphere, sphereType, new Vector3(-0.5f), new Vector3(0.5f), 0.5f, flags: 0);

        if (dictionary)
        {
            Word(0x10, Pointer(Hashes));
            Half(0x14, 3);
            Half(0x16, 3);
            Word(0x18, Pointer(Pointers));
            Half(0x1C, 3);
            Half(0x1E, 3);
            Word(Hashes, GtaHash.JoaatUtf16("canal_wall"));
            Word(Hashes + 4, 0x1248ABC7);
            Word(Hashes + 8, 0xDEADBEEF);
            Word(Pointers, Pointer(composite));
            Word(Pointers + 4, Pointer(Sphere));
        }

        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], MaxPayneCollisionFile.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000u | (uint)system.Length / 256);
        file.Write(header);
        using (var payload = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true))
            payload.Write(system);
        return file.ToArray();

        static uint Pointer(int offset) => 0x50000000u + (uint)offset;
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(offset), value);
        void Half(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(offset), value);
        void Float(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(offset), value);
        void Rows(int offset, short[] values)
        {
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteInt16LittleEndian(system.AsSpan(offset + i * 2), values[i]);
        }
        void Vector(int offset, Vector3 value)
        {
            Float(offset, value.X);
            Float(offset + 4, value.Y);
            Float(offset + 8, value.Z);
        }
        void Bound(int offset, byte type, Vector3 min, Vector3 max, float radius, byte flags)
        {
            system[offset + 8] = type;
            system[offset + 9] = flags;
            Float(offset + 0x0C, radius);
            Vector(offset + 0x10, max);
            Vector(offset + 0x20, min);
            Vector(offset + 0x30, new Vector3(99));
            Vector(offset + 0x40, new Vector3(-99));
            Vector(offset + 0x60, new Vector3(0.04f));
        }
        void Mesh(int offset, byte type)
        {
            Bound(offset, type, new Vector3(-3, 0, 0), new Vector3(2, 4, 5), 4, flags: 0);
            Word(offset + 0x7C, Pointer(Polygons));
            Vector(offset + 0x80, new Vector3(0.5f, 0.25f, 2));
            Vector(offset + 0x90, new Vector3(1, 2, 3));
            Word(offset + 0xA0, Pointer(VertexRows));
            Word(offset + 0xA4, 3);
            Word(offset + 0xA8, 2);
            Word(offset + 0xB0, Pointer(Materials));
            system[offset + 0xBC] = 2;
        }
    }

    static List<CollisionOpenFormats.FormatNode> Read(string path) =>
        CollisionOpenFormats.ReadDocument(path, words => words is ["Version", "40", "20"], "Expected Version 40 20.");

    static CollisionOpenFormats.FormatNode Node(List<CollisionOpenFormats.FormatNode> nodes, string name) =>
        Assert.Single(nodes, node => node.Name == name);

    static string Field(List<CollisionOpenFormats.FormatNode> nodes, string name) => string.Join(' ', Node(nodes, name).Arguments);

    public void Dispose() => folder.Delete(recursive: true);
}
