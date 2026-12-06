using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class CollisionGeometryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsCompositeTransformAndAllFiveGeometryPolygonTypes(bool rdr2)
    {
        var root = ReadYbn(rdr2);
        Assert.Equal(CollisionBoundType.Composite, root.Type);
        var child = Assert.Single(root.Children);
        Assert.Equal(1, child.SourceIndex);
        Assert.Equal(new Vector3(9, 22, 33), Vector3.Transform(new Vector3(1, 1, 3), child.Transform));

        var geometry = child.Bound;
        Assert.Equal(CollisionBoundType.Bvh, geometry.Type);
        Assert.Equal(new[] { new Vector3(1, 1, 3), new Vector3(3, 1, 3), new Vector3(1, 5, 3), new Vector3(1, 1, 6) },
            geometry.Vertices);
        Assert.Equal(new[]
        {
            new CollisionPolygon(CollisionPolygonType.Triangle, 0, 1, 2, -1, 0, 0x30),
            new CollisionPolygon(CollisionPolygonType.Sphere, 1, -1, -1, -1, 0.5f, 0x20),
            new CollisionPolygon(CollisionPolygonType.Capsule, 0, 3, -1, -1, 1.25f, 0x30),
            new CollisionPolygon(CollisionPolygonType.Box, 0, 1, 2, 3, 0, 0x20),
            new CollisionPolygon(CollisionPolygonType.Cylinder, 1, 2, -1, -1, 0.25f, 0x30),
        }, geometry.Polygons);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsCollisionVertexIndexOutsideItsTable(bool rdr2)
    {
        Assert.Throws<InvalidDataException>(() => ReadYbn(rdr2, invalidVertex: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsCyclesInCollisionComposite(bool rdr2)
    {
        Assert.Throws<InvalidDataException>(() => ReadYbn(rdr2, cyclic: true));
    }

    [Fact]
    public void RetainsUnknownBoundTypeAndExtents()
    {
        var builder = new Rsc7Builder();
        var root = builder.Add(new byte[0x70]);
        root.Data[0x10] = 0x23;
        WriteVector(root.Data, 0x20, new Vector3(1, 2, 3));
        WriteVector(root.Data, 0x30, new Vector3(-1, -2, -3));
        var bound = CollisionBound.Load(builder.Build(43, builder.Arrange()));

        Assert.Equal((CollisionBoundType)0x23, bound.Type);
        Assert.Equal(new Vector3(-1, -2, -3), bound.BoundsMin);
        Assert.Equal(new Vector3(1, 2, 3), bound.BoundsMax);
        Assert.Empty(bound.Polygons);
    }

    [Theory]
    [InlineData(40, false)]
    [InlineData(40, true)]
    [InlineData(42, false)]
    public void ReadsLegacyDictionaryGeometryAndMaterialTables(int version, bool payloadPrefix)
    {
        var builder = new Rsc7Builder();
        var dictionary = builder.Add(new byte[0x40]);
        var bound = builder.Add(new byte[0x140]);
        var hashes = builder.Add(new byte[4]);
        var entries = builder.Add(new byte[8]);
        builder.Pointer(dictionary, 0x20, hashes);
        builder.Pointer(dictionary, 0x30, entries);
        builder.Pointer(entries, 0, bound);
        WriteU32(dictionary.Data, 0x28, 0x00010001);
        WriteU32(dictionary.Data, 0x38, 0x00010001);
        WriteU32(hashes.Data, 0, 0x12345678);
        bound.Data[0x10] = (byte)CollisionBoundType.Bvh;
        bool early = version == 40;
        int vertexFields = early ? 0x10 : 0;
        int countField = early ? 0xD8 : 0xC8;
        int materialsField = early ? 0xF0 : 0xE0;
        var origin = new Vector3(3, 4, 5);
        WriteVector(bound.Data, 0x90 + vertexFields, Vector3.One);
        WriteVector(bound.Data, 0xA0 + vertexFields, origin);
        WriteU32(bound.Data, countField, 3);
        WriteU32(bound.Data, countField + 4, 1);
        bound.Data[materialsField + 0x30] = 1;
        if (early)
        {
            // In version 40 the fourth bound coordinate is padding and the margin is a later vector.
            WriteU32(bound.Data, 0x2C, 0x7FC00001);
            WriteVector(bound.Data, 0x70, new Vector3(0.04f));
        }
        byte[] triangle = new byte[16];
        Words(0, 1, 2).CopyTo(triangle, 4);
        builder.Pointer(bound, 0x88 + vertexFields, builder.Add(triangle));
        builder.Pointer(bound, 0xB0 + vertexFields, builder.Add(Words(0, 0, 0, 1, 0, 0, 0, 1, 0)));
        builder.Pointer(bound, materialsField, builder.Add([0x45, 0, 0, 0, 0, 0, 0, 0]));
        builder.Pointer(bound, materialsField + 0x28, builder.Add([0]));

        byte[] resource = builder.Build(version, builder.Arrange());
        if (payloadPrefix)
            resource = [..resource[..16], 7, 0, 0, 0, 0, 0, 0, 0, ..resource[16..]];
        var entry = Assert.Single(CollisionBound.LoadDictionary(resource));
        Assert.Equal(0x12345678u, entry.Hash);
        Assert.Equal(new[] { origin, origin + Vector3.UnitX, origin + Vector3.UnitY }, entry.Bound.Vertices);
        Assert.Equal(new CollisionPolygon(CollisionPolygonType.Triangle, 0, 1, 2, -1, 0, 0x45), Assert.Single(entry.Bound.Polygons));
        Assert.Equal(early ? 0.04f : 0, entry.Bound.Margin);
    }

    [Fact]
    public void ReadsSplitNavmeshGeometryInIndexOrder()
    {
        var mesh = Navmesh.Load(BuildYnv());

        Assert.Equal(new Vector3(100, -200, 300), mesh.Origin);
        Assert.Equal(new Vector3(10, 20, 30), mesh.Size);
        Assert.Equal(9u, mesh.Flags);
        Assert.Equal(123u, mesh.SectorId);
        Assert.Equal(3u, mesh.PortalCount);
        Assert.Equal(new[] { Vector3.Zero, new Vector3(5, 0, 0), new Vector3(5, 10, 0), new Vector3(0, 10, 15) },
            mesh.Vertices);
        Assert.Equal(new ushort[] { 0, 1, 2, 3 }, mesh.Indices);
        Assert.Equal(new NavmeshPolygon(0, 4), Assert.Single(mesh.Polygons));
        Assert.Equal(new NavmeshBoundSphere(new Vector3(2.5f, 10, 22.5f), 1.25f), Assert.Single(mesh.Bounds));
    }

    [Fact]
    public void RejectsRepeatedNodesInTheNavmeshBoundsTree()
    {
        Assert.Throws<InvalidDataException>(() => Navmesh.Load(BuildYnv(cyclicSector: true)));
    }

    [Fact]
    public void RejectsGapsInNavmeshSplitTables()
    {
        Assert.Throws<InvalidDataException>(() => Navmesh.Load(BuildYnv(gap: true)));
    }

    [Fact]
    public void RejectsNavmeshPolygonRangeBeyondItsIndices()
    {
        Assert.Throws<InvalidDataException>(() => Navmesh.Load(BuildYnv(invalidPolygon: true)));
    }

    static CollisionBound ReadYbn(bool rdr2, bool invalidVertex = false, bool cyclic = false)
    {
        var builder = new Rsc7Builder();
        var root = builder.Add(new byte[0xB0]);
        var geometry = builder.Add(new byte[0x150]);
        var children = builder.Add(new byte[16]);
        var transforms = builder.Add(new byte[128]);
        var positions = builder.Add(Words(0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 3));
        var polygons = builder.Add(new byte[5 * 16]);
        var materials = builder.Add(new byte[16]);
        var materialIds = builder.Add([1, 0, 1, 0, 1]);

        root.Data[0x10] = rdr2 ? (byte)6 : (byte)CollisionBoundType.Composite;
        WriteU16(root.Data, rdr2 ? 0x98 : 0xA0, 2);
        WriteU16(root.Data, rdr2 ? 0x9A : 0xA2, 2);
        builder.Pointer(root, 0x70, children);
        builder.Pointer(root, 0x78, transforms);
        builder.Pointer(children, 8, cyclic ? root : geometry);
        WriteVector(transforms.Data, 64, Vector3.UnitY);
        WriteVector(transforms.Data, 80, -Vector3.UnitX);
        WriteVector(transforms.Data, 96, Vector3.UnitZ);
        WriteVector(transforms.Data, 112, new Vector3(10, 21, 30));
        WriteFloat(transforms.Data, 76, float.NaN);

        geometry.Data[0x10] = rdr2 ? (byte)5 : (byte)CollisionBoundType.Bvh;
        builder.Pointer(geometry, 0x88, polygons);
        builder.Pointer(geometry, 0xB0, positions);
        builder.Pointer(geometry, 0xF0, materials);
        builder.Pointer(geometry, 0x118, materialIds);
        WriteVector(geometry.Data, 0x90, new Vector3(2, 2, 1));
        WriteVector(geometry.Data, 0xA0, new Vector3(1, 1, 3));
        WriteU32(geometry.Data, 0xD0, 4);
        WriteU32(geometry.Data, 0xD4, 5);
        geometry.Data[0x120] = 2;
        materials.Data[0] = 0x20;
        materials.Data[8] = 0x30;

        WriteFloat(polygons.Data, 0, 4);
        Words(0x8000, 1, invalidVertex ? (ushort)4 : (ushort)2).CopyTo(polygons.Data, 4);
        WritePrimitive(1, CollisionPolygonType.Sphere, 1, 0, 0.5f);
        WritePrimitive(2, CollisionPolygonType.Capsule, 0, 3, 1.25f);
        polygons.Data[rdr2 ? 51 : 48] = (byte)CollisionPolygonType.Box;
        Words(0, 1, 2, 3).CopyTo(polygons.Data, 52);
        WritePrimitive(4, CollisionPolygonType.Cylinder, 1, 2, 0.25f);
        byte[] fixture = builder.Build(43, builder.Arrange());
        if (!rdr2)
            return CollisionBound.Load(fixture);

        // The fixture uses the same virtual addresses in both resource envelopes.
        byte[] data = Rsc7Resource.Load(fixture).Virtual;
        var rsc8 = new byte[16 + data.Length];
        WriteU32(rsc8, 0, Rsc8Resource.Magic);
        WriteU32(rsc8, 4, (31 << 8) | 47);
        WriteU32(rsc8, 8, (uint)data.Length);
        data.CopyTo(rsc8, 16);
        return CollisionBound.Load(Rsc8Resource.Load(rsc8));

        void WritePrimitive(int index, CollisionPolygonType type, ushort start, ushort end, float radius)
        {
            int offset = index * 16;
            polygons.Data[offset + (rdr2 ? 3 : 0)] = (byte)type;
            WriteU16(polygons.Data, offset + (rdr2 ? 0 : 2), start);
            WriteFloat(polygons.Data, offset + 4, radius);
            WriteU16(polygons.Data, offset + 8, end);
        }
    }

    static byte[] BuildYnv(bool gap = false, bool invalidPolygon = false, bool cyclicSector = false)
    {
        var builder = new Rsc7Builder();
        var root = builder.Add(new byte[0x168]);
        var sector = builder.Add(new byte[0x58]);
        var child = builder.Add(new byte[0x58]);
        var sectorData = builder.Add(new byte[0x20]);
        var spheres = builder.Add(Words(16384, 32768, 49152, 320));
        WriteU32(root.Data, 0x10, 9);
        WriteVector(root.Data, 0x60, new Vector3(10, 20, 30));
        WriteU32(root.Data, 0x90, 4);
        WriteU32(root.Data, 0x138, 4);
        WriteU32(root.Data, 0x13C, 1);
        WriteU32(root.Data, 0x140, 123);
        WriteU32(root.Data, 0x148, 1);
        WriteU32(root.Data, 0x14C, 3);
        WriteVector(sector.Data, 0, new Vector3(100, -200, 300));
        builder.Pointer(root, 0x120, sector);
        builder.Pointer(sector, 0x44, child);
        builder.Pointer(child, 0x2C, sectorData);
        builder.Pointer(sectorData, 0x10, spheres);
        WriteU16(sectorData.Data, 0x1A, 1);
        if (cyclicSector)
            builder.Pointer(child, 0x34, sector);
        builder.Pointer(root, 0x70, AddSplitTable(builder, 6,
            [Words(0, 0, 0, 32768, 0, 0), Words(32768, 32768, 0, 0, 32768, 32768)], gap));
        builder.Pointer(root, 0x80, AddSplitTable(builder, 2, [Words(0), Words(1, 2, 3)]));
        var polygon = new byte[0x30];
        WriteU32(polygon, 0, (4u << 21) | 0x80000000);
        WriteU32(polygon, 4, invalidPolygon ? 0x80000001 : 0x80000000);
        builder.Pointer(root, 0x118, AddSplitTable(builder, 0x30, [polygon]));
        return builder.Build(2, builder.Arrange());
    }

    static Rsc7Builder.Block AddSplitTable(Rsc7Builder builder, int stride, byte[][] rows, bool gap = false)
    {
        var descriptor = builder.Add(new byte[0x28]);
        var parts = builder.Add(new byte[rows.Length * 16]);
        var starts = builder.Add(new byte[rows.Length * 4]);
        WriteU32(descriptor.Data, 0x20, (uint)rows.Length);
        builder.Pointer(descriptor, 0x10, parts);
        builder.Pointer(descriptor, 0x18, starts);
        int count = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            int length = rows[i].Length / stride;
            builder.Pointer(parts, i * 16, builder.Add(rows[i]));
            WriteU32(parts.Data, i * 16 + 8, (uint)length);
            WriteU32(starts.Data, i * 4, (uint)(count + (gap && i == 1 ? 1 : 0)));
            count += length;
        }
        WriteU32(descriptor.Data, 8, (uint)count);
        return descriptor;
    }

    static byte[] Words(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
            WriteU16(bytes, i * 2, values[i]);
        return bytes;
    }

    static void WriteVector(byte[] bytes, int offset, Vector3 value)
    {
        WriteFloat(bytes, offset, value.X);
        WriteFloat(bytes, offset + 4, value.Y);
        WriteFloat(bytes, offset + 8, value.Z);
    }

    static void WriteFloat(byte[] bytes, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
    static void WriteU32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    static void WriteU16(byte[] bytes, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
}
