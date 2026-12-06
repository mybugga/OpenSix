using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class MaxPayneCollisionTests
{
    [Fact]
    public void ReadsTheStandalonePhysics4BoundAndTransformsItsChildren()
    {
        var file = MaxPayneCollisionFile.Load(Fixture(dictionary: false), dictionary: false);
        var bound = Assert.Single(file.Entries).Bound;
        Assert.Empty(file.Issues);
        Assert.Equal(CollisionBoundType.Composite, bound.Type);
        Assert.Equal([CollisionBoundType.Bvh, CollisionBoundType.Capsule], bound.Children.Select(child => child.Bound.Type));
        Assert.Equal(new Vector3(2, 3, 4), bound.Children[0].Transform.Translation);
        Assert.Equal([Vector3.Zero, new Vector3(2, 0, 0), new Vector3(0, 3, 0)], bound.Children[0].Bound.Vertices);
        Assert.Equal((byte)26, Assert.Single(bound.Children[0].Bound.Polygons).MaterialId);
        Assert.Equal(0.75f, Assert.Single(bound.Children[1].Bound.Polygons).Radius);
    }

    [Fact]
    public void PreservesDictionaryHashesAndReportsOnlyTheBrokenMember()
    {
        var file = MaxPayneCollisionFile.Load(Fixture(dictionary: true), dictionary: true);
        Assert.Equal([LegacyArchiveNames.GetEntryHash("canal_wall"), 0x1248ABC7u], file.Entries.Select(entry => entry.Hash));
        Assert.Equal([CollisionBoundType.Composite, CollisionBoundType.Capsule], file.Entries.Select(entry => entry.Bound.Type));
        Assert.Same(file.Entries[0].Bound.Children[1].Bound, file.Entries[1].Bound);
        Assert.Contains("0xDEADBEEF", Assert.Single(file.Issues));
    }

    [Fact]
    public void RejectsOtherResourceTypesAndMismatchedDictionaryCounts()
    {
        var wrongType = Fixture(dictionary: true);
        BinaryPrimitives.WriteUInt32LittleEndian(wrongType.AsSpan(4), CollisionBound.GtaIvResourceVersion);
        Assert.Throws<InvalidDataException>(() => MaxPayneCollisionFile.Load(wrongType, dictionary: true));
        Assert.Throws<InvalidDataException>(() => MaxPayneCollisionFile.Load(Fixture(dictionary: true, badCounts: true), dictionary: true));
    }

    [Fact]
    public void MaterialsUseDataRowOrderAndRetainUnusableSlots()
    {
        using var input = new MemoryStream("""
            name friction restitution
            # first comment
             default       1.0 0.3

            unusable_row
            wet_asphalt	0.7 0.2
            # another comment
            cloth 0.0 0.1
            """u8.ToArray());
        var materials = MaxPayneCollisionMaterials.Read(input);
        Assert.Equal("DEFAULT", materials.FindName(0));
        Assert.Null(materials.FindName(1));
        Assert.Equal("WET_ASPHALT", materials.FindName(2));
        Assert.Equal("CLOTH", materials.FindName(3));
        Assert.Null(materials.FindName(byte.MaxValue));
        Assert.True(input.CanRead);
    }

    internal static byte[] Fixture(bool dictionary, bool badCounts = false)
    {
        var system = new byte[0x500];
        const int mesh = 0x200, capsule = 0x2C0, children = 0x340, transforms = 0x350, materials = 0x3D0, materialMap = 0x3D8;
        const int vertexRows = 0x400, polygons = 0x420;
        int composite = dictionary ? 0x100 : 0;

        Bound(composite, 10, new Vector3(-2, -2, -2), new Vector3(5, 7, 6));
        Word(composite + 0x70, Pointer(children));
        Word(composite + 0x74, Pointer(transforms));
        Half(composite + 0x88, 2);
        Half(composite + 0x8A, 2);
        Word(children, Pointer(mesh));
        Word(children + 4, Pointer(capsule));
        Matrix(transforms, new Vector3(2, 3, 4));
        Matrix(transforms + 0x40, Vector3.Zero);

        Bound(mesh, 8, Vector3.Zero, new Vector3(2, 3, 0));
        Word(mesh + 0x7C, Pointer(polygons));
        Vector(mesh + 0x80, Vector3.One);
        Word(mesh + 0xA0, Pointer(vertexRows));
        Word(mesh + 0xA4, 3);
        Word(mesh + 0xA8, 1);
        Word(mesh + 0xB0, Pointer(materials));
        Word(mesh + 0xB8, Pointer(materialMap));
        system[mesh + 0xBC] = 1;
        system[materials] = 26;
        Half(vertexRows + 6, 2);
        Half(vertexRows + 14, 3);
        Half(polygons + 6, 1);
        Half(polygons + 8, 2);

        Bound(capsule, 1, new Vector3(-1, -2, -1), new Vector3(1, 2, 1));
        system[capsule + 0x3C] = 47;
        Float(capsule + 0x70, 0.75f);
        Float(capsule + 0x74, 2.5f);

        if (dictionary)
        {
            const int hashes = 0x50, pointers = 0x60;
            Word(0x10, Pointer(hashes));
            Half(0x14, badCounts ? (ushort)2 : (ushort)3);
            Half(0x16, 3);
            Word(0x18, Pointer(pointers));
            Half(0x1C, 3);
            Half(0x1E, 3);
            Word(hashes, LegacyArchiveNames.GetEntryHash("canal_wall"));
            Word(hashes + 4, 0xDEADBEEF);
            Word(hashes + 8, 0x1248ABC7);
            Word(pointers, Pointer(composite));
            Word(pointers + 4, 0x5000FF00);
            Word(pointers + 8, Pointer(capsule));
        }

        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 0x28);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], 0xC0000000u | (uint)system.Length / 256);
        file.Write(header);
        using (var payload = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true))
            payload.Write(system);
        return file.ToArray();

        static uint Pointer(int offset) => 0x50000000u + (uint)offset;
        void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(offset), value);
        void Half(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(offset), value);
        void Float(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(offset), value);
        void Vector(int offset, Vector3 value)
        {
            Float(offset, value.X);
            Float(offset + 4, value.Y);
            Float(offset + 8, value.Z);
        }
        void Bound(int offset, byte type, Vector3 min, Vector3 max)
        {
            system[offset + 8] = type;
            Vector(offset + 0x10, max);
            Vector(offset + 0x20, min);
        }
        void Matrix(int offset, Vector3 position)
        {
            Vector(offset, Vector3.UnitX);
            Vector(offset + 0x10, Vector3.UnitY);
            Vector(offset + 0x20, Vector3.UnitZ);
            Vector(offset + 0x30, position);
            Float(offset + 0x3C, 1);
        }
    }
}
