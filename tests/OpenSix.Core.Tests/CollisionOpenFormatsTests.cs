using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class CollisionOpenFormatsTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-collision-openformats-");

    const string Fixture = """
        Version 43 31
        {
            Type BoundComposite
            Radius 4
            AABBMax 2 2 2
            AABBMin -2 -2 -2
            Centroid 0 0 0
            CG 0 0 0
            Margin 0
            Children 2
            {
                phBound
                {
                    Type BoundBVH
                    Radius 2
                    AABBMax 1 1 1
                    AABBMin -1 -1 -1
                    Centroid 0 0 0
                    CG 0 0 0
                    Margin 0.005
                    GeometryCenter 0 0 0 0.0025
                    Polygons 2
                    {
                        Tri
                        {
                            Vertices 0 32769 2
                            Siblings -1 -1 -1
                            MaterialIndex 0
                        }
                        Sphere
                        {
                            Center 0
                            Radius 0.4
                            MaterialIndex 0
                        }
                    }
                    Vertices 3
                    {
                        -1 0 0
                        1 0 0
                        0 1 0
                    }
                    VertexColors null
                    Shrunk null
                    Materials 1
                    {
                        Material 0
                        {
                            MaterialIndex 23
                            ProcId 41
                            RoomId 12
                            PedDensity 3
                            PolyFlags FLAG_NOT_CLIMBABLE FLAG_VEHICLE_WHEEL
                            MaterialColorIndex 0
                        }
                    }
                    MaterialColors null
                }
                phBound null
            }
            ChildTransforms 2
            {
                Matrix 0
                {
                    0 1 0
                    -1 0 0
                    0 0 1
                    5 6 7
                }
                Matrix 1
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    0 0 0
                }
            }
            ChildFlags 2
            {
                Item
                {
                    Flags1 MAP_WEAPON PED
                    Flags2 MAP_DEEP_SURFACE
                }
                Item
                {
                    Flags1 FORMATS_EMPTY_FLAGS
                    Flags2 FORMATS_EMPTY_FLAGS
                }
            }
        }
        """;

    [Fact]
    public void RoundTripsCompositeGeometryTransformsAndNativeFlags()
    {
        byte[] bytes = CollisionOpenFormats.Import(Save("authored.obn", Fixture));
        var child = Assert.Single(CollisionBound.Load(bytes).Children);
        Assert.Equal(CollisionBoundType.Bvh, child.Bound.Type);
        Assert.Equal(new Vector3(5, 6, 7), child.Transform.Translation);
        Assert.Equal(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, child.Transform));
        Assert.Equal(new Vector3(1, 0, 0), child.Bound.Vertices[1]);
        Assert.Equal((byte?)23, child.Bound.Polygons[0].MaterialId);
        Assert.Equal(0.4f, child.Bound.Polygons[1].Radius);

        var resource = Rsc7Resource.Load(bytes);
        var root = resource.Resolve(0x50000000, 0xB0);
        var flags = resource.Resolve(U64(root[0x90..]), 16);
        Assert.Equal(0x8000000000000202UL, U64(flags));
        Assert.Equal(0UL, U64(flags[8..]));
        var bound = resource.Resolve(U64(resource.Resolve(U64(root[0x70..]), 8)), 0x150);
        var polygons = resource.Resolve(U64(bound[0x88..]), 32);
        Assert.Equal(0x8001, BinaryPrimitives.ReadUInt16LittleEndian(polygons[6..]));
        var bvh = resource.Resolve(U64(bound[0x130..]), 0x80);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bvh[8..]));
        Assert.Equal(2, resource.Resolve(U64(bvh), 16)[14]);

        string exported = Path.Combine(folder.FullName, "exported.obn");
        CollisionOpenFormats.Export(bytes, "fixture.ybn", exported);
        string text = File.ReadAllText(exported);
        Assert.Contains("Flags1 MAP_WEAPON PED", text);
        Assert.Contains("Flags2 MAP_DEEP_SURFACE", text);
        Assert.Contains("PolyFlags FLAG_NOT_CLIMBABLE FLAG_VEHICLE_WHEEL", text);
        Assert.Contains("phBound null", text);
        Assert.Equal(bytes, CollisionOpenFormats.Import(exported));
    }

    [Fact]
    public void RoundTripsDictionaryHashesAndRejectsSidecarTraversal()
    {
        Save("0xAABBCCDD.obn", Fixture);
        string path = Save("fixture.obd", "Version 43 31\n{\n0xAABBCCDD.obn\n}\n");
        byte[] bytes = CollisionOpenFormats.Import(path);
        var entry = Assert.Single(CollisionBound.LoadDictionary(bytes));
        Assert.Equal(0xAABBCCDDu, entry.Hash);
        Assert.Equal(CollisionBoundType.Composite, entry.Bound.Type);
        var resource = Rsc7Resource.Load(bytes);
        var header = resource.Resolve(0x50000000, 0x40);
        Assert.Equal(0xAABBCCDDu, BinaryPrimitives.ReadUInt32LittleEndian(resource.Resolve(U64(header[0x20..]), 4)));

        string exported = Path.Combine(folder.FullName, "exported.obd");
        CollisionOpenFormats.Export(bytes, "fixture.ybd", exported);
        Assert.True(File.Exists(Path.Combine(folder.FullName, "exported", "0xAABBCCDD.obn")));
        Assert.Equal(bytes, CollisionOpenFormats.Import(exported));
        string unsafePath = Save("unsafe.obd", "Version 43 31\n{\n../0xAABBCCDD.obn\n}\n");
        Assert.Throws<InvalidDataException>(() => CollisionOpenFormats.Import(unsafePath));
    }

    [Fact]
    public void UpgradesVersion42CompositeDictionaryThroughOpenFormats()
    {
        Save("0xAABBCCDD.obn", Fixture);
        string originalBundle = Save("original.obd", "Version 43 31\n{\n0xAABBCCDD.obn\n}\n");
        byte[] expected = CollisionOpenFormats.Import(originalBundle);
        var modern = Rsc7Resource.Load(expected);
        ulong compositeTable = U64(modern.Virtual.AsSpan(0x30));
        ulong composite = U64(modern.Resolve(compositeTable, 8));
        ulong childTable = U64(modern.Resolve(composite + 0x70, 8));
        ulong bvh = U64(modern.Resolve(childTable, 8));
        var system = modern.Virtual.ToArray();
        var geometry = system.AsSpan(checked((int)(bvh - 0x50000000)), 0x150);
        geometry.Slice(0xD0, 8).CopyTo(geometry[0xC8..]);
        geometry.Slice(0xD0, 8).Clear();
        geometry.Slice(0xF0, 0x58).CopyTo(geometry[0xE0..]);
        geometry[0x138..].Clear();
        var builder = new Rsc7Builder();
        builder.Add(system);
        byte[] source = builder.Build(42, builder.Arrange());

        string converted = Path.Combine(folder.FullName, "upgraded.obd");
        CollisionOpenFormats.Export(source, "old.ybd", converted);
        Assert.Equal(expected, CollisionOpenFormats.Import(converted));
        Assert.Throws<InvalidDataException>(() => CollisionOpenFormats.Export(source, "old.ybn", Path.ChangeExtension(converted, ".obn")));
    }

    [Theory]
    [InlineData(CollisionBoundType.Geometry)]
    [InlineData(CollisionBoundType.Bvh)]
    public void ExportsVersion40DictionaryWithItsDistinctGeometryLayout(CollisionBoundType type)
    {
        byte[] source = Version40Dictionary(type);
        string path = Path.Combine(folder.FullName, "converted.obd");
        CollisionOpenFormats.Export(source, "old.ybd", path);

        string sidecar = File.ReadAllText(Path.Combine(folder.FullName, "converted", "0x98765432.obn"));
        Assert.StartsWith("Version 43 31", File.ReadAllText(path));
        Assert.Contains("GeometryCenter 3 4 5 0", sidecar);
        Assert.Contains("Margin 0.04", sidecar);
        Assert.Contains("Vertices 32768 1 2", sidecar);
        Assert.Contains("Siblings 1 -1 -1", sidecar);
        Assert.Contains("PolyFlags FLAG_NOT_CLIMBABLE FLAG_VEHICLE_WHEEL", sidecar);
        Assert.Contains(type == CollisionBoundType.Geometry ? "Shrunk 3" : "Shrunk null", sidecar);

        byte[] imported = CollisionOpenFormats.Import(path);
        var actual = Assert.Single(CollisionBound.LoadDictionary(imported));
        var expected = Assert.Single(CollisionBound.LoadDictionary(source));
        Assert.Equal(43, Rsc7Resource.Load(imported).Version);
        Assert.Equal(expected.Hash, actual.Hash);
        Assert.Equal(type, actual.Bound.Type);
        Assert.Equal(expected.Bound.Margin, actual.Bound.Margin);
        Assert.Equal(expected.Bound.Polygons, actual.Bound.Polygons);
        Assert.Equal(expected.Bound.Vertices.Count, actual.Bound.Vertices.Count);
        // Import quantizes to OpenIV's step, the larger center-to-AABB distance over 32766 (about 1.2e-4 here).
        foreach (var (before, after) in expected.Bound.Vertices.Zip(actual.Bound.Vertices))
            Assert.InRange(Vector3.Distance(before, after), 0, 0.0001f);
    }

    [Fact]
    public void RejectsUnverifiedVersion40ColoredGeometryBeforeWritingTheBundle()
    {
        string path = Path.Combine(folder.FullName, "converted.obd");
        var error = Assert.Throws<NotSupportedException>(() =>
            CollisionOpenFormats.Export(Version40Dictionary(CollisionBoundType.Geometry, materialColors: true), "old.ybd", path));
        Assert.Contains("color tables", error.Message);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.ChangeExtension(path, null)));
    }

    static byte[] Version40Dictionary(CollisionBoundType type, bool materialColors = false)
    {
        var builder = new Rsc7Builder();
        var dictionary = builder.Add(new byte[0x40]);
        var geometry = builder.Add(new byte[0x150]);
        var hashes = builder.Add(new byte[4]);
        var pointers = builder.Add(new byte[8]);
        var polygons = builder.Add(new byte[32]);
        var vertices = builder.Add(new byte[18]);
        var materials = builder.Add(new byte[16]);

        builder.Pointer(dictionary, 0x20, hashes);
        builder.Pointer(dictionary, 0x30, pointers);
        builder.Pointer(pointers, 0, geometry);
        dictionary.Data[0x28] = dictionary.Data[0x2A] = dictionary.Data[0x38] = dictionary.Data[0x3A] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(hashes.Data, 0x98765432);

        geometry.Data[0x10] = (byte)type;
        geometry.Data[0xD8] = 3;
        geometry.Data[0xDC] = 2;
        geometry.Data[0x120] = 2;
        BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0x14), 2);
        BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0x2C), float.NaN);
        BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0x70), 0.04f);
        BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0xBC), float.NaN);
        for (int axis = 0; axis < 3; axis++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0x20 + axis * 4), 7);
            BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0xA0 + axis * 4), 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(geometry.Data.AsSpan(0xB0 + axis * 4), 3 + axis);
        }
        builder.Pointer(geometry, 0x98, polygons);
        builder.Pointer(geometry, 0xC0, vertices);
        builder.Pointer(geometry, 0xF0, materials);
        builder.Pointer(geometry, 0x118, builder.Add([1, 0]));
        if (materialColors)
        {
            geometry.Data[0x121] = 1;
            builder.Pointer(geometry, 0xF8, builder.Add([99, 42, 10, 255]));
        }
        if (type == CollisionBoundType.Geometry)
            builder.Pointer(geometry, 0x88, builder.Add(new byte[18]));
        BinaryPrimitives.WriteInt16LittleEndian(vertices.Data.AsSpan(6), 2);
        BinaryPrimitives.WriteInt16LittleEndian(vertices.Data.AsSpan(14), -2);
        BinaryPrimitives.WriteInt16LittleEndian(vertices.Data.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(materials.Data.AsSpan(8),
            23UL | 41UL << 8 | 12UL << 16 | 3UL << 21 | ((1UL << 1) | (1UL << 11)) << 24);
        for (int i = 0; i < 2; i++)
        {
            var row = polygons.Data.AsSpan(i * 16);
            BinaryPrimitives.WriteUInt16LittleEndian(row[4..], 0x8000);
            row[6] = 1;
            row[8] = 2;
            row[10] = (byte)(1 - i);
            BinaryPrimitives.WriteUInt32LittleEndian(row[12..], uint.MaxValue);
        }
        return builder.Build(40, builder.Arrange());
    }

    [Fact]
    public void BuildsOctantVertexTablesForPlainGeometry()
    {
        string plain = Fixture.Replace("BoundBVH", "BoundGeometry", StringComparison.Ordinal)
            .Replace("Shrunk null", "Shrunk 3\n{\n-1 0 0\n1 0 0\n0 1 0\n}", StringComparison.Ordinal);
        byte[] bytes = CollisionOpenFormats.Import(Save("geometry.obn", plain));
        var child = Assert.Single(CollisionBound.Load(bytes).Children);
        Assert.Equal(CollisionBoundType.Geometry, child.Bound.Type);
        var resource = Rsc7Resource.Load(bytes);
        var root = resource.Resolve(0x50000000, 0xB0);
        var geometry = resource.Resolve(U64(resource.Resolve(U64(root[0x70..]), 8)), 0x130);
        var counts = resource.Resolve(U64(geometry[0xC0..]), 32);
        var pointers = resource.Resolve(U64(geometry[0xC8..]), 64);
        for (int i = 0; i < 8; i++)
        {
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(counts[(4 * i)..]);
            Assert.InRange(count, 1, 3);
            var indices = resource.Resolve(U64(pointers[(8 * i)..]), count * 4);
            for (int j = 0; j < count; j++)
                Assert.InRange(BinaryPrimitives.ReadUInt32LittleEndian(indices[(4 * j)..]), 0u, 2u);
        }
    }

    [Theory]
    [InlineData("Sphere", CollisionBoundType.Sphere)]
    [InlineData("Capsule", CollisionBoundType.Capsule)]
    [InlineData("Box", CollisionBoundType.Box)]
    [InlineData("Disc", CollisionBoundType.Disc)]
    [InlineData("Cylinder", CollisionBoundType.Cylinder)]
    [InlineData("Plane", CollisionBoundType.Plane)]
    public void RoundTripsStandalonePrimitives(string name, CollisionBoundType type)
    {
        var file = Save("primitive.obn", $$"""
            Version 43 31
            {
                Type Bound{{name}}
                Radius 2
                AABBMax 2 2 2
                AABBMin -2 -2 -2
                Centroid 0 0 0
                CG 0 0 0
                Margin 0.025
                Material
                {
                    MaterialIndex 22
                    ProcId 0
                    RoomId 0
                    PedDensity 0
                    PolyFlags FORMATS_EMPTY_FLAGS
                    MaterialColorIndex 0
                }
            }
            """);
        byte[] bytes = CollisionOpenFormats.Import(file);
        var bound = CollisionBound.Load(bytes);
        Assert.Equal(type, bound.Type);
        Assert.Equal((byte)22, bound.MaterialId);
        string exported = Path.Combine(folder.FullName, "exported.obn");
        CollisionOpenFormats.Export(bytes, "primitive.ybn", exported);
        Assert.Equal(bytes, CollisionOpenFormats.Import(exported));
    }

    [Fact]
    public void ImportsPlanesWrittenInOpenIvsGrammar()
    {
        // OpenIV's FloatValue numbers, ASCII text and Version 43 31, with a plane under a composite as phBoundPlaneExportWorker writes it.
        string path = Save("plane.obn", """
            Version 43 31
            {
            	Type BoundComposite
            	Radius 14.14213562
            	AABBMax 10.00000000 0.00000000 10.00000000
            	AABBMin -10.00000000 0.00000000 -10.00000000
            	Centroid 0.00000000 0.00000000 0.00000000
            	CG 0.00000000 0.00000000 0.00000000
            	Margin 0.00000000
            	Children 1
            	{
            		phBound
            		{
            			Type BoundPlane
            			Radius 14.14213562
            			AABBMax 10.00000000 0.00000000 10.00000000
            			AABBMin -10.00000000 0.00000000 -10.00000000
            			Centroid 0.00000000 0.00000000 0.00000000
            			CG 0.00000000 1.00000000 0.00000000
            			Margin 0.04000000
            			Material
            			{
            				MaterialIndex 1
            				ProcId 2
            				RoomId 3
            				PedDensity 4
            				PolyFlags FLAG_SEE_THROUGH FLAG_NO_DECAL
            				MaterialColorIndex 5
            			}
            		}
            	}
            	ChildTransforms 1
            	{
            		Matrix 0
            		{
            			1.00000000 0.00000000 0.00000000
            			0.00000000 1.00000000 0.00000000
            			0.00000000 0.00000000 1.00000000
            			0.00000000 -1.00000000 0.00000000
            		}
            	}
            	ChildFlags 1
            	{
            		Item
            		{
            			Flags1 MAP_WEAPON
            			Flags2 FORMATS_EMPTY_FLAGS
            		}
            	}
            }
            """);
        byte[] bytes = CollisionOpenFormats.Import(path);
        var child = Assert.Single(CollisionBound.Load(bytes).Children);
        Assert.Equal(CollisionBoundType.Plane, child.Bound.Type);
        Assert.Equal((byte)1, child.Bound.MaterialId);
        Assert.Equal(new Vector3(0, -1, 0), child.Transform.Translation);

        var resource = Rsc7Resource.Load(bytes);
        var root = resource.Resolve(0x50000000, 0xB0);
        var plane = resource.Resolve(U64(resource.Resolve(U64(root[0x70..]), 8)), 0x70);
        Assert.Equal(0x22300AD9UL, U64(plane));
        Assert.Equal(15, plane[0x10]);
        Assert.Equal(0.04f, BinaryPrimitives.ReadSingleLittleEndian(plane[0x2C..]));
        Assert.Equal(new Vector3(0, 1, 0), new Vector3(F32(plane[0x50..]), F32(plane[0x54..]), F32(plane[0x58..])));
        ulong material = BinaryPrimitives.ReadUInt32LittleEndian(plane[0x4C..]) | (ulong)BinaryPrimitives.ReadUInt32LittleEndian(plane[0x5C..]) << 32;
        Assert.Equal(1UL | 2UL << 8 | 3UL << 16 | 4UL << 21 | (1UL << 2 | 1UL << 8) << 24 | 5UL << 40, material);
        // phBoundPlane.CalculateVolumeAndLocalInertiaFactor leaves a unit inertia factor and volume.
        Assert.Equal([1f, 1f, 1f, 1f], [F32(plane[0x60..]), F32(plane[0x64..]), F32(plane[0x68..]), F32(plane[0x6C..])]);

        string exported = Path.Combine(folder.FullName, "exported.obn");
        CollisionOpenFormats.Export(bytes, "plane.ybn", exported);
        string text = File.ReadAllText(exported);
        Assert.StartsWith("Version 43 31\r\n", text);
        Assert.Contains("Type BoundPlane", text);
        Assert.Contains("PolyFlags FLAG_SEE_THROUGH FLAG_NO_DECAL", text);
        Assert.Equal(bytes, CollisionOpenFormats.Import(exported));
    }

    [Fact]
    public void AcceptsEmptyTablesWithoutBracesAndTheEarlierVersionLine()
    {
        string empty = """
            Version 43 31
            {
            	Type BoundComposite
            	Radius 0.00000000
            	AABBMax 0.00000000 0.00000000 0.00000000
            	AABBMin 0.00000000 0.00000000 0.00000000
            	Centroid 0.00000000 0.00000000 0.00000000
            	CG 0.00000000 0.00000000 0.00000000
            	Margin 0.00000000
            	Children 0
            	ChildTransforms 0
            	ChildFlags 0
            }
            """;
        Assert.Empty(CollisionBound.Load(CollisionOpenFormats.Import(Save("empty.obn", empty))).Children);

        byte[] earlier = CollisionOpenFormats.Import(Save("earlier.obn", Fixture.Replace("Version 43 31", "Version 43 32")));
        Assert.Equal(CollisionOpenFormats.Import(Save("current.obn", Fixture)), earlier);
        Assert.Throws<InvalidDataException>(() => CollisionOpenFormats.Import(Save("newer.obn", Fixture.Replace("Version 43 31", "Version 43 33"))));
        Assert.Throws<InvalidDataException>(() => CollisionOpenFormats.Import(Save("count.obn", empty.Replace("Children 0", "Children 1"))));
    }

    string Save(string name, string contents)
    {
        string path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, contents);
        return path;
    }

    static ulong U64(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt64LittleEndian(data);
    static float F32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadSingleLittleEndian(data);

    public void Dispose() => folder.Delete(recursive: true);
}
