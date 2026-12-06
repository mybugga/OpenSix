using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public sealed class ConsoleCollisionFileTests
{
    const uint Base = 0x50000000;

    [Theory]
    [InlineData(Rpf7Platform.PlayStation3)]
    [InlineData(Rpf7Platform.Xbox360)]
    public void ReadsAConsoleCompositeUsingItsSerializedChildMatrix(Rpf7Platform platform)
    {
        byte[] system = new byte[2048];
        system[8] = (byte)CollisionBoundType.Composite;
        Word(system.AsSpan(0x60), Base + 0x100);
        Word(system.AsSpan(0x64), Base + 0x140);
        Half(system.AsSpan(0x78), 1);
        Word(system.AsSpan(0x100), Base + 0x300);
        float[] source = [0, 1, 0, 99, -1, 0, 0, 98, 0, 0, 1, 97, 5, 7, 1, 96];
        for (int i = 0; i < source.Length; i++)
            Single(system.AsSpan(0x140 + i * 4), source[i]);
        FillSphere(system.AsSpan(0x300));

        var file = ConsoleCollisionFile.Load(Pack(system, platform), platform, dictionary: false);

        Assert.Empty(file.Issues);
        var root = Assert.Single(file.Entries);
        Assert.Equal(0u, root.Hash);
        Assert.Equal(CollisionBoundType.Composite, root.Bound.Type);
        var child = Assert.Single(root.Bound.Children);
        Assert.Equal(CollisionBoundType.Sphere, child.Bound.Type);
        Assert.Equal(2, child.Bound.SphereRadius);
        Assert.Equal(17, child.Bound.MaterialId);
        Assert.Equal(new Vector3(5, 8, 1), Vector3.Transform(child.Bound.Center, child.Transform));
        Assert.Equal(0, child.Transform.M14);
        Assert.Equal(1, child.Transform.M44);
    }

    [Theory]
    [InlineData(Rpf7Platform.PlayStation3)]
    [InlineData(Rpf7Platform.Xbox360)]
    public void KeepsOtherConsoleDictionaryMembersWhenABoundPointerIsInvalid(Rpf7Platform platform)
    {
        byte[] system = new byte[2048];
        Word(system.AsSpan(0x10), Base + 0x100);
        Half(system.AsSpan(0x14), 3);
        Half(system.AsSpan(0x16), 3);
        Word(system.AsSpan(0x18), Base + 0x120);
        Half(system.AsSpan(0x1C), 3);
        Half(system.AsSpan(0x1E), 3);
        Word(system.AsSpan(0x100), 0xF001CAFE);
        Word(system.AsSpan(0x104), 0xBADC0FFE);
        Word(system.AsSpan(0x108), 0xCABBAC00);
        Word(system.AsSpan(0x120), Base + 0x300);
        Word(system.AsSpan(0x124), Base + 0x800);
        Word(system.AsSpan(0x128), Base + 0x500);
        FillSphere(system.AsSpan(0x300));
        var box = system.AsSpan(0x500);
        box[8] = (byte)CollisionBoundType.Box;
        Vector(box[0x10..], new(3, 4, 5));
        Vector(box[0x20..], -Vector3.One);
        Word(box[0x3C..], 76);

        var file = ConsoleCollisionFile.Load(Pack(system, platform), platform, dictionary: true);

        Assert.Contains("0xBADC0FFE: Invalid resource pointer", Assert.Single(file.Issues));
        Assert.Equal(new uint[] { 0xF001CAFE, 0xCABBAC00 }, file.Entries.Select(entry => entry.Hash));
        Assert.Equal(CollisionBoundType.Sphere, file.Entries[0].Bound.Type);
        Assert.Equal(CollisionBoundType.Box, file.Entries[1].Bound.Type);
        Assert.Equal(new Vector3(3, 4, 5), file.Entries[1].Bound.BoundsMax);
        Assert.Equal(76, file.Entries[1].Bound.MaterialId);
    }

    [Theory]
    [InlineData(Rpf7Platform.PlayStation3)]
    [InlineData(Rpf7Platform.Xbox360)]
    public void ReadsNativeCapsuleCylinderAndDiscDimensionsInAConsoleDictionary(Rpf7Platform platform)
    {
        byte[] system = new byte[2048];
        Word(system.AsSpan(0x10), Base + 0x80);
        Half(system.AsSpan(0x14), 3);
        Half(system.AsSpan(0x16), 3);
        Word(system.AsSpan(0x18), Base + 0xA0);
        Half(system.AsSpan(0x1C), 3);
        Half(system.AsSpan(0x1E), 3);
        FillBound(0, CollisionBoundType.Capsule, new(2, 5, 2), 5, 2);
        FillBound(1, CollisionBoundType.Cylinder, new(4, 1.5f, 1.5f), 17, 0.5f);
        FillBound(2, CollisionBoundType.Disc, new(0.25f, 3, 3), 3, 0.25f);

        var file = ConsoleCollisionFile.Load(Pack(system, platform), platform, dictionary: true);

        Assert.Empty(file.Issues);
        Assert.Equal(new CollisionAxialShape?[]
        {
            new CollisionAxialShape(Vector3.UnitY, 6, 2),
            new CollisionAxialShape(Vector3.UnitY, 8, 1.5f),
            new CollisionAxialShape(Vector3.UnitX, 0.5f, 3),
        }, file.Entries.Select(entry => entry.Bound.AxialShape));
        Assert.All(file.Entries, entry =>
        {
            Assert.Equal(Vector3.One, entry.Bound.Center);
            Assert.Empty(entry.Bound.Polygons);
        });

        void FillBound(int index, CollisionBoundType type, Vector3 halfExtents, float radius, float margin)
        {
            int offset = 0x100 + index * 0x100;
            Word(system.AsSpan(0x80 + index * 4), (uint)(index + 1));
            Word(system.AsSpan(0xA0 + index * 4), Base + (uint)offset);
            var data = system.AsSpan(offset);
            data[8] = (byte)type;
            Single(data[0x0C..], radius);
            Vector(data[0x10..], halfExtents);
            Single(data[0x1C..], margin);
            Vector(data[0x20..], -halfExtents);
            Vector(data[0x30..], Vector3.One);
        }
    }

    [Fact]
    public void KeepsBoundExtentsIfTheConsoleCapsuleHasNegativeStraightHeight()
    {
        byte[] system = new byte[2048];
        system[8] = (byte)CollisionBoundType.Capsule;
        Single(system.AsSpan(0x0C), 1);
        Single(system.AsSpan(0x1C), 2);
        Vector(system.AsSpan(0x10), Vector3.One);
        Vector(system.AsSpan(0x20), -Vector3.One);

        var file = ConsoleCollisionFile.Load(Pack(system, Rpf7Platform.Xbox360), Rpf7Platform.Xbox360, dictionary: false);

        var bound = Assert.Single(file.Entries).Bound;
        Assert.Null(bound.AxialShape);
        Assert.Equal(-Vector3.One, bound.BoundsMin);
        Assert.Equal(Vector3.One, bound.BoundsMax);
        Assert.Equal("Collision Capsule at 0x50000000 has invalid shape dimensions.", Assert.Single(file.Issues));
    }

    [Theory]
    [InlineData(Rpf7Platform.PlayStation3, CollisionBoundType.Geometry)]
    [InlineData(Rpf7Platform.Xbox360, CollisionBoundType.Geometry)]
    [InlineData(Rpf7Platform.PlayStation3, CollisionBoundType.Bvh)]
    [InlineData(Rpf7Platform.Xbox360, CollisionBoundType.Bvh)]
    public void ReadsConsoleGeometryFromSignedQuantizedVerticesAndNativePolygonWords(Rpf7Platform platform, CollisionBoundType kind)
    {
        var file = ConsoleCollisionFile.Load(Pack(Mesh(kind), platform), platform, dictionary: false);

        Assert.Empty(file.Issues);
        var bound = Assert.Single(file.Entries).Bound;
        Assert.Equal(kind, bound.Type);
        Assert.Equal(new Vector3[] { new(2, -7, 2), new(5, -7, 2), new(2, -5, 6), new(5, -5, 6) }, bound.Vertices);
        Assert.Equal(new CollisionPolygon[]
        {
            new(CollisionPolygonType.Triangle, 0, 1, 2, -1, 0, 42),
            new(CollisionPolygonType.Triangle, 1, 3, 2, -1, 0, 63),
            new(CollisionPolygonType.Sphere, 3, -1, -1, -1, 1.5f, 17),
            new(CollisionPolygonType.Capsule, 0, 3, -1, -1, 0.5f, 17),
            new(CollisionPolygonType.Box, 0, 1, 2, 3, 0, 63),
            new(CollisionPolygonType.Cylinder, 1, 2, -1, -1, 0.25f, 17),
        }, bound.Polygons);
    }

    [Theory]
    [InlineData(Rpf7Platform.PlayStation3)]
    [InlineData(Rpf7Platform.Xbox360)]
    public void PreservesOtherFacesAndMaterialIdsWhenAConsoleTriangleIsCorrupt(Rpf7Platform platform)
    {
        byte[] system = Mesh(CollisionBoundType.Geometry);
        Half(system.AsSpan(0x206), 7);
        system[0x381] = 9;

        var file = ConsoleCollisionFile.Load(Pack(system, platform), platform, dictionary: false);

        var bound = Assert.Single(file.Entries).Bound;
        Assert.Equal(4, bound.Vertices.Count);
        Assert.Equal(-1, bound.Polygons[0].Vertex0);
        Assert.Equal(1, bound.Polygons[1].Vertex0);
        Assert.Null(bound.Polygons[1].MaterialId);
        Assert.Equal<byte?>(17, bound.Polygons[2].MaterialId);
        Assert.Collection(file.Issues,
            issue => Assert.Contains("Vertex index 7 is out of range", issue),
            issue => Assert.Contains("Material index 9 is out of range", issue));
    }

    [Fact]
    public void PreservesConsoleBoundExtentsWhenItsGeometryTableIsUnreadable()
    {
        byte[] system = Mesh(CollisionBoundType.Bvh);
        Word(system.AsSpan(0x90), Base + 0x800);

        var file = ConsoleCollisionFile.Load(Pack(system, Rpf7Platform.Xbox360), Rpf7Platform.Xbox360, dictionary: false);

        var bound = Assert.Single(file.Entries).Bound;
        Assert.Equal(new Vector3(0, -9, 0), bound.BoundsMin);
        Assert.Equal(new Vector3(8, -3, 8), bound.BoundsMax);
        Assert.Empty(bound.Vertices);
        Assert.Empty(bound.Polygons);
        Assert.Contains("Collision geometry at 0x50000000: Invalid resource pointer", Assert.Single(file.Issues));
    }

    static byte[] Mesh(CollisionBoundType kind)
    {
        byte[] system = new byte[2048];
        system[8] = (byte)kind;
        Vector(system.AsSpan(0x10), new(8, -3, 8));
        Vector(system.AsSpan(0x20), new(0, -9, 0));
        Word(system.AsSpan(0x6C), Base + 0x200);
        Vector(system.AsSpan(0x70), new(0.25f, 0.125f, 2));
        Vector(system.AsSpan(0x80), new(3, -8, 4));
        Word(system.AsSpan(0x90), Base + 0x180);
        Word(system.AsSpan(0x9C), 4);
        Word(system.AsSpan(0xA0), 6);
        Word(system.AsSpan(0xB0), Base + 0x300);
        Word(system.AsSpan(0xC4), Base + 0x380);
        system[0xC8] = 2;
        short[] encoded = [-4, 8, -1, 8, 8, -1, -4, 24, 1, 8, 24, 1];
        for (int i = 0; i < encoded.Length; i++)
            BinaryPrimitives.WriteInt16BigEndian(system.AsSpan(0x180 + i * 2), encoded[i]);

        Indices(0x200, 0x43200000, 0x8000, 1, 0x8002);
        Indices(0x210, 0x43200000, 1, 3, 2);
        Primitive(0x220, 3, 1, 1.5f);
        Primitive(0x230, 0, 2, 0.5f, 3);
        Indices(0x240, 3, 0, 1, 2, 3);
        Primitive(0x250, 1, 4, 0.25f, 2);
        BinaryPrimitives.WriteUInt64BigEndian(system.AsSpan(0x300), 0x1122334455667711);
        BinaryPrimitives.WriteUInt64BigEndian(system.AsSpan(0x308), 0x223344556677882A);
        BinaryPrimitives.WriteUInt64BigEndian(system.AsSpan(0x318), 0x334455667788993F);
        new byte[] { 1, 3, 0, 0, 3, 0 }.CopyTo(system, 0x380);
        return system;

        void Indices(int offset, uint typeWord, params ushort[] indices)
        {
            Word(system.AsSpan(offset), typeWord);
            for (int i = 0; i < indices.Length; i++)
                Half(system.AsSpan(offset + 4 + i * 2), indices[i]);
        }

        void Primitive(int offset, ushort center, ushort type, float radius, ushort otherCenter = 0)
        {
            Half(system.AsSpan(offset), center);
            Half(system.AsSpan(offset + 2), type);
            Single(system.AsSpan(offset + 4), radius);
            Half(system.AsSpan(offset + 8), otherCenter);
        }
    }

    static void FillSphere(Span<byte> data)
    {
        data[8] = (byte)CollisionBoundType.Sphere;
        Single(data[0x0C..], 2);
        Vector(data[0x10..], new(3, 2, 2));
        Vector(data[0x20..], new(-1, -2, -2));
        Vector(data[0x30..], Vector3.UnitX);
        Word(data[0x3C..], 17);
    }

    static byte[] Pack(byte[] system, Rpf7Platform platform)
    {
        if (platform == Rpf7Platform.Xbox360)
        {
            var framed = XenonDrawableBoundsTests.Pack(system);
            Word(framed.AsSpan(4), ConsoleCollisionFile.ResourceVersion);
            Word(framed.AsSpan(8), 0x22000000);
            Word(framed.AsSpan(12), 0xA0000000);
            return framed;
        }
        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[16];
        "7CSR"u8.CopyTo(header);
        Word(header[4..], ConsoleCollisionFile.ResourceVersion);
        Word(header[8..], 0x22000000);
        Word(header[12..], 0xA0000000);
        file.Write(header);
        using (var stream = new DeflateStream(file, CompressionMode.Compress, leaveOpen: true))
            stream.Write(system);
        return file.ToArray();
    }

    static void Vector(Span<byte> target, Vector3 value)
    {
        Single(target, value.X);
        Single(target[4..], value.Y);
        Single(target[8..], value.Z);
    }

    static void Half(Span<byte> bytes, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
    static void Word(Span<byte> bytes, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    static void Single(Span<byte> bytes, float value) => BinaryPrimitives.WriteSingleBigEndian(bytes, value);
}
