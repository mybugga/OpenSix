using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class DrawableLightsAndBoundsTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-drawable-lights-");

    public void Dispose() => folder.Delete(recursive: true);

    const string Bound = """
        Version 43 31
        {
        	Type BoundComposite
        	Radius 4
        	AABBMax 3 2 2
        	AABBMin -3 -2 -2
        	Centroid 0 0 0
        	CG 0.25 0 0
        	Margin 0
        	Children 4
        	{
        		phBound
        		{
        			Type BoundBox
        			Radius 3.7416575
        			AABBMax 1 2 3
        			AABBMin -1 -2 -3
        			Centroid 0 0 0
        			CG 0 0 0
        			Margin 0.04
        			Material
        			{
        				MaterialIndex 64
        				ProcId 0
        				RoomId 0
        				PedDensity 0
        				PolyFlags FLAG_NOT_CLIMBABLE
        				MaterialColorIndex 0
        			}
        		}
        		phBound
        		{
        			Type BoundSphere
        			Radius 1
        			AABBMax 1 1 1
        			AABBMin -1 -1 -1
        			Centroid 0 0 0
        			CG 0 0 0
        			Margin 1
        			Material
        			{
        				MaterialIndex 64
        				ProcId 0
        				RoomId 0
        				PedDensity 0
        				PolyFlags FORMATS_EMPTY_FLAGS
        				MaterialColorIndex 0
        			}
        		}
        		phBound
        		{
        			Type BoundCapsule
        			Radius 1.5
        			AABBMax 0.5 1.5 0.5
        			AABBMin -0.5 -1.5 -0.5
        			Centroid 0 0 0
        			CG 0 0 0
        			Margin 0.5
        			Material
        			{
        				MaterialIndex 64
        				ProcId 0
        				RoomId 0
        				PedDensity 0
        				PolyFlags FORMATS_EMPTY_FLAGS
        				MaterialColorIndex 0
        			}
        		}
        		phBound
        		{
        			Type BoundCylinder
        			Radius 0.5
        			AABBMax 0.25 0.1 0.25
        			AABBMin -0.25 -0.1 -0.25
        			Centroid 0 0 0
        			CG 0 0 0
        			Margin 0.01
        			Material
        			{
        				MaterialIndex 64
        				ProcId 0
        				RoomId 0
        				PedDensity 0
        				PolyFlags FORMATS_EMPTY_FLAGS
        				MaterialColorIndex 0
        			}
        		}
        	}
        	ChildTransforms 4
        	{
        		Matrix 0
        		{
        			1 0 0
        			0 1 0
        			0 0 1
        			1 0 0
        		}
        		Matrix 1
        		{
        			1 0 0
        			0 1 0
        			0 0 1
        			-1 0 0
        		}
        		Matrix 2
        		{
        			1 0 0
        			0 1 0
        			0 0 1
        			0 0 0
        		}
        		Matrix 3
        		{
        			1 0 0
        			0 1 0
        			0 0 1
        			0 0 1
        		}
        	}
        	ChildFlags 4
        	{
        		Item
        		{
        			Flags1 MAP_WEAPON
        			Flags2 FORMATS_EMPTY_FLAGS
        		}
        		Item
        		{
        			Flags1 MAP_WEAPON
        			Flags2 FORMATS_EMPTY_FLAGS
        		}
        		Item
        		{
        			Flags1 MAP_WEAPON
        			Flags2 FORMATS_EMPTY_FLAGS
        		}
        		Item
        		{
        			Flags1 MAP_WEAPON
        			Flags2 FORMATS_EMPTY_FLAGS
        		}
        	}
        }

        """;

    [Fact]
    public void LightsAndBoundRoundTripThroughBinaryAndOpenFormats()
    {
        var source = Drawable("lit") with { Lights = Lights(), Bound = Normalize(Bound) };
        byte[] binary = LegacyDrawableWriter.Write(source, protectMesh: false);
        var read = LegacyDrawableReader.Read(binary, "lit");
        Assert.True(read.Lights!.ContentEquals(source.Lights!));
        Assert.Equal(Normalize(Bound), read.Bound);

        string descriptor = Path.Combine(folder.FullName, "lit.odr");
        DrawableOpenFormats.Export(binary, "lit.ydr", descriptor);
        string odr = File.ReadAllText(descriptor);
        Assert.EndsWith("\tJoints null\r\n\tLight lit_meshes\\lit.light\r\n\tBound lit_meshes\\lit.bound\r\n}\r\n", odr);
        Assert.Equal(Normalize(Bound), File.ReadAllText(Path.Combine(folder.FullName, "lit_meshes", "lit.bound")));

        string light = File.ReadAllText(Path.Combine(folder.FullName, "lit_meshes", "lit.light"));
        Assert.StartsWith("Version 165 30\r\n{\r\n\tAttribute\r\n\t{\r\n\t\tPosition 1 2 3\r\n\t\tColor 255 128 0\r\n\t\tFlashiness 7\r\n" +
            "\t\tIntensity 2.5\r\n\t\tFlags 4294967295\r\n\t\tBoneTag 61163\r\n\t\tLightType 4\r\n\t\tGroupId 3\r\n\t\tTimeFlags 16777215\r\n", light);
        Assert.Contains("\t\tCullingPlane 0 0 1 -0.5\r\n\t\tShadowBlur 9\r\n\t\tVolumeIntensity 0.75\r\n", light);
        Assert.Contains("\t\tVolumeOuterColor 10 20 30\r\n\t\tLightHash 200\r\n", light);
        Assert.Contains("\t\tProjectedTextureHash 3735928559\r\n\t}\r\n\tAttribute\r\n", light);
        // The second light has a NaN culling plane W, which the RageVector4 converter leaves out.
        Assert.Contains("\t\tCullingPlane 0 1 0\r\n", light);
        Assert.Equal(2, light.Split("Attribute").Length - 1);

        Assert.Equal(binary, DrawableOpenFormats.Import(descriptor));
    }

    [Fact]
    public void LightRecordsUseTheNativeLayout()
    {
        byte[] binary = LegacyDrawableWriter.Write(Drawable("lit") with { Lights = Lights() }, protectMesh: false);
        var resource = Rsc7Resource.Load(binary);
        var drawable = resource.Resolve(0x50000000, 0xD0);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(drawable[0xB8..]));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(drawable[0xBA..]));
        Assert.Equal(0ul, BinaryPrimitives.ReadUInt64LittleEndian(drawable[0xC8..]));
        var light = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(drawable[0xB0..]), 2 * 0xA8);
        Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(light[0x0C..]));
        Assert.Equal(new byte[] { 255, 128, 0, 7 }, light.Slice(0x18, 4).ToArray());
        Assert.Equal(0xEEEBu, BinaryPrimitives.ReadUInt16LittleEndian(light[0x24..]));
        Assert.Equal(0xDEADBEEFu, BinaryPrimitives.ReadUInt32LittleEndian(light[0xA0..]));
        Assert.Equal(0xFFC00000u, BinaryPrimitives.ReadUInt32LittleEndian(light[(0xA8 + 0x40)..]));
        Assert.Equal(0ul, BinaryPrimitives.ReadUInt64LittleEndian(light));
    }

    [Fact]
    public void EmbeddedBoundGetsTheVolumeAndInertiaOpenIvComputes()
    {
        byte[] binary = LegacyDrawableWriter.Write(Drawable("lit") with { Bound = Normalize(Bound) }, protectMesh: false);
        var resource = Rsc7Resource.Load(binary);
        ulong root = BinaryPrimitives.ReadUInt64LittleEndian(resource.Resolve(0x50000000, 0xD0)[0xC8..]);
        var composite = resource.Resolve(root, 0xB0);
        ulong children = BinaryPrimitives.ReadUInt64LittleEndian(composite[0x70..]);
        var box = Child(0);
        var sphere = Child(1);
        var capsule = Child(2);
        var cylinder = Child(3);

        // Box 2 x 4 x 6 (0x1115DC8)
        Assert.Equal(48f, Volume(box));
        Assert.Equal(new Vector3(52f / 12, 40f / 12, 20f / 12), Inertia(box));
        // Sphere of radius 1 (0x1115D28) uses the native 3.1415927 and 1.3333334 constants.
        Assert.Equal((float)(3.1415927 * 1.3333334), Volume(sphere));
        Assert.Equal(new Vector3(0.4f), Inertia(sphere));
        // Capsule of radius 0.5 (the margin) and height 2 (0x1115F48)
        Assert.Equal((float)((2 + 2.0 / 3) * 0.25 * Math.PI), Volume(capsule));
        var capsuleInertia = Inertia(capsule);
        Assert.Equal(capsuleInertia.X, capsuleInertia.Z);
        Assert.Equal((float)((0.5 * 1.0666667 + 2) * 0.25 * (float)(1 / (2 + 2.0 / 3)) * 0.5), capsuleInertia.Y);
        // Cylinder of radius 0.25 and height 0.2 with OpenIV's box inertia
        Assert.Equal((float)(0.25f * Math.PI * 0.25f * 0.2f), Volume(cylinder));
        Assert.Equal(BoxFactor(0.2f, 0.5f), Inertia(cylinder).X);
        Assert.Equal(BoxFactor(0.5f, 0.5f), Inertia(cylinder).Y);

        // The composite sums the child volumes and moves each factor to its centre of gravity (0x11151A0).
        float total = Volume(box) + Volume(sphere) + Volume(capsule) + Volume(cylinder);
        Assert.Equal(total, Volume(composite));
        // Parallel axes about the composite CG (0.25, 0, 0), weighted by volume
        float[] volumes = [Volume(box), Volume(sphere), Volume(capsule), Volume(cylinder)];
        Vector3[] factors = [Inertia(box), Inertia(sphere), Inertia(capsule), Inertia(cylinder)];
        Vector3[] offsets = [new(0.75f, 0, 0), new(-1.25f, 0, 0), new(-0.25f, 0, 0), new(-0.25f, 0, 1)];
        var expected = Vector3.Zero;
        for (int index = 0; index < 4; index++)
        {
            var squared = offsets[index] * offsets[index];
            expected += volumes[index] / total * (factors[index] + new Vector3(squared.Y + squared.Z, squared.X + squared.Z, squared.X + squared.Y));
        }
        Assert.Equal(expected.X, Inertia(composite).X, 1e-6f);
        Assert.Equal(expected.Y, Inertia(composite).Y, 1e-6f);
        Assert.Equal(expected.Z, Inertia(composite).Z, 1e-6f);

        ReadOnlySpan<byte> Child(int index) =>
            resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(resource.Resolve(children + (ulong)(index * 8), 8)), 0x70);
        static float Volume(ReadOnlySpan<byte> bound) => BinaryPrimitives.ReadSingleLittleEndian(bound[0x6C..]);
        static Vector3 Inertia(ReadOnlySpan<byte> bound) => new(BinaryPrimitives.ReadSingleLittleEndian(bound[0x60..]),
            BinaryPrimitives.ReadSingleLittleEndian(bound[0x64..]), BinaryPrimitives.ReadSingleLittleEndian(bound[0x68..]));
        static float BoxFactor(float a, float b) => (float)(((double)a * a + (double)b * b) * (1f / 12f));
    }

    [Fact]
    public void DictionaryMembersWriteTheirOwnLightAndBoundSidecars()
    {
        var lit = Drawable("0x00000001") with { Lights = Lights() };
        var bounded = Drawable("0x00000002") with { Bound = Normalize(Bound) };
        byte[] binary = LegacyDrawableWriter.WriteDictionary([new(1, lit), new(2, bounded)], false);
        string descriptor = Path.Combine(folder.FullName, "props.odd");
        DrawableOpenFormats.Export(binary, "props.ydd", descriptor);
        string models = Path.Combine(folder.FullName, "props_models");
        Assert.Contains("\tLight 0x00000001.light\r\n\tBound null\r\n", File.ReadAllText(Path.Combine(models, "0x00000001.odr")));
        Assert.Contains("\tLight null\r\n\tBound 0x00000002.bound\r\n", File.ReadAllText(Path.Combine(models, "0x00000002.odr")));
        Assert.Equal(binary, DrawableOpenFormats.Import(descriptor));
    }

    [Theory]
    [InlineData("\t\tGroupId 3\r\n", "", "missing 'GroupId'")]
    [InlineData("\t\tLightType 4\r\n", "\t\tLightType 256\r\n", "Invalid light value '256'")]
    [InlineData("\t\tColor 255 128 0\r\n", "\t\tColor 255 128\r\n", "'Color' has the wrong number")]
    [InlineData("\tAttribute\r\n", "\tLight\r\n", "expected 'Attribute'")]
    public void LightSidecarErrorsNameTheFile(string original, string replacement, string message)
    {
        byte[] binary = LegacyDrawableWriter.Write(Drawable("lit") with { Lights = Lights() }, protectMesh: false);
        string descriptor = Path.Combine(folder.FullName, "lit.odr");
        DrawableOpenFormats.Export(binary, "lit.ydr", descriptor);
        string path = Path.Combine(folder.FullName, "lit_meshes", "lit.light");
        string text = File.ReadAllText(path);
        int at = text.IndexOf(original, StringComparison.Ordinal);
        File.WriteAllText(path, text[..at] + replacement + text[(at + original.Length)..]);
        var error = Assert.Throws<InvalidDataException>(() => DrawableOpenFormats.Import(descriptor));
        Assert.Contains("Unable to import light file: lit_meshes\\lit.light.", error.Message);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void BoundSidecarErrorsNameTheFileAndAcceptTheOlderHeader()
    {
        byte[] binary = LegacyDrawableWriter.Write(Drawable("lit") with { Bound = Normalize(Bound) }, protectMesh: false);
        string descriptor = Path.Combine(folder.FullName, "lit.odr");
        DrawableOpenFormats.Export(binary, "lit.ydr", descriptor);
        string path = Path.Combine(folder.FullName, "lit_meshes", "lit.bound");
        string text = File.ReadAllText(path);

        // Earlier OpenSix builds wrote Version 43 32.
        File.WriteAllText(path, text.Replace("Version 43 31", "Version 43 32"));
        Assert.Equal(binary, DrawableOpenFormats.Import(descriptor));

        File.WriteAllText(path, text.Replace("Type BoundBox", "Type BoundTriangle"));
        var error = Assert.Throws<InvalidDataException>(() => DrawableOpenFormats.Import(descriptor));
        Assert.Contains("Unable to import Collision bound file: lit_meshes\\lit.bound.", error.Message);
    }

    /// <summary>Round-trips a stock weapon with an embedded composite bound when the Legacy game and its keys are installed.</summary>
    [Fact]
    public void StockWeaponBoundsRoundTripWhenTheGameIsInstalled()
    {
        string game = Environment.GetEnvironmentVariable("OPENSIX_GTAV_LEGACY") ?? "";
        if (!File.Exists(Path.Combine(game, "x64e.rpf")) || !Directory.Exists(GtaVKeys.DefaultDirectory))
            return;
        var keys = GtaVKeys.LoadFromDirectory(GtaVKeys.DefaultDirectory);
        using var archive = Rpf7Archive.Open(Path.Combine(game, "x64e.rpf"), keys);
        using var weapons = archive.OpenNested((Rpf7BinaryFile)archive.Find(@"models\cdimages\weapons.rpf")!);
        foreach (string name in new[] { "w_am_baseball.ydr", "w_lr_grenadelauncher.ydr", "w_am_flare.ydr" })
        {
            byte[] bytes = weapons.Extract((Rpf7ResourceFile)weapons.Find(name)!);
            string root = Directory.CreateTempSubdirectory("opensix-stock-bound-").FullName;
            try
            {
                string descriptor = Path.Combine(root, Path.ChangeExtension(name, ".odr"));
                DrawableOpenFormats.Export(bytes, name, descriptor);
                Assert.StartsWith("Version 43 31\r\n{\r\n\tType BoundComposite\r\n",
                    File.ReadAllText(Path.Combine(root, Path.GetFileNameWithoutExtension(name) + "_meshes", Path.ChangeExtension(name, ".bound"))));
                byte[] rebuilt = DrawableOpenFormats.Import(descriptor);
                var before = LegacyDrawableReader.Read(bytes, name);
                var after = LegacyDrawableReader.Read(rebuilt, name);
                Assert.Equal(before.Bound, after.Bound);
                Assert.True(before.Skeleton!.ContentEquals(after.Skeleton!));
                CompareBounds(Rsc7Resource.Load(bytes), Rsc7Resource.Load(rebuilt));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        // Everything but the recomputed volume and inertia factor (+0x60 to +0x6F) matches the stock bound objects.
        static void CompareBounds(Rsc7Resource stock, Rsc7Resource rebuilt)
        {
            ulong a = BinaryPrimitives.ReadUInt64LittleEndian(stock.Resolve(0x50000000, 0xD0)[0xC8..]);
            ulong b = BinaryPrimitives.ReadUInt64LittleEndian(rebuilt.Resolve(0x50000000, 0xD0)[0xC8..]);
            Compare(a, b, 0xB0);
            var compositeA = stock.Resolve(a, 0xB0);
            var compositeB = rebuilt.Resolve(b, 0xB0);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(compositeA[0xA0..]);
            foreach (int table in new[] { 0x78, 0x88, 0x90 })
            {
                int stride = table == 0x78 ? 64 : table == 0x88 ? 32 : 8;
                Assert.Equal(stock.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(compositeA[table..]), count * stride).ToArray(),
                    rebuilt.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(compositeB[table..]), count * stride).ToArray());
            }
            for (int index = 0; index < count; index++)
            {
                ulong childA = BinaryPrimitives.ReadUInt64LittleEndian(stock.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(compositeA[0x70..]) + (ulong)(index * 8), 8));
                ulong childB = BinaryPrimitives.ReadUInt64LittleEndian(rebuilt.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(compositeB[0x70..]) + (ulong)(index * 8), 8));
                Compare(childA, childB, 0x70);
            }

            void Compare(ulong left, ulong right, int size)
            {
                var x = stock.Resolve(left, size);
                var y = rebuilt.Resolve(right, size);
                Assert.Equal(x[0x10..0x60].ToArray(), y[0x10..0x60].ToArray());
                for (int lane = 0x60; lane < 0x70; lane += 4)
                {
                    float expected = BinaryPrimitives.ReadSingleLittleEndian(x[lane..]), actual = BinaryPrimitives.ReadSingleLittleEndian(y[lane..]);
                    // OpenIV's box formula for cylinders differs from the stock factors.
                    if (x[0x10] != 13 && x[0x10] != 10)
                        Assert.True(Math.Abs(expected - actual) <= 1e-5 * Math.Abs(expected), $"type {x[0x10]} +0x{lane:X}: {expected} vs {actual}");
                }
            }
        }
    }

    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    static DrawableLights Lights()
    {
        var data = new byte[2 * DrawableLights.RecordSize];
        var first = data.AsSpan(0, DrawableLights.RecordSize);
        WriteVector(first[0x08..], 1, 2, 3);
        first[0x18] = 255;
        first[0x19] = 128;
        first[0x1B] = 7;
        BinaryPrimitives.WriteSingleLittleEndian(first[0x1C..], 2.5f);
        BinaryPrimitives.WriteUInt32LittleEndian(first[0x20..], uint.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(first[0x24..], 0xEEEB);
        first[0x26] = 4;
        first[0x27] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(first[0x28..], 0xFFFFFF);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x2C..], 8);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x30..], 32);
        WriteVector(first[0x34..], 0, 0, 1);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x40..], -0.5f);
        first[0x44] = 9;
        BinaryPrimitives.WriteSingleLittleEndian(first[0x4C..], 0.75f);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x50..], 1.25f);
        first[0x54] = 10;
        first[0x55] = 20;
        first[0x56] = 30;
        first[0x57] = 200;
        BinaryPrimitives.WriteSingleLittleEndian(first[0x58..], 0.1f);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x5C..], 0.3f);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x60..], 2);
        first[0x64] = 1;
        first[0x65] = 2;
        first[0x66] = 3;
        first[0x67] = 4;
        BinaryPrimitives.WriteSingleLittleEndian(first[0x68..], 0.01f);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x6C..], 1.5f);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x70..], -0.25f);
        WriteVector(first[0x74..], 0, 0, -1);
        WriteVector(first[0x80..], 1, 0, 0);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x8C..], 15);
        BinaryPrimitives.WriteSingleLittleEndian(first[0x90..], 45);
        WriteVector(first[0x94..], 0.5f, 0.25f, 0.125f);
        BinaryPrimitives.WriteUInt32LittleEndian(first[0xA0..], 0xDEADBEEF);

        var second = data.AsSpan(DrawableLights.RecordSize);
        WriteVector(second[0x08..], -1, 0.5f, 100);
        second[0x26] = 1;
        WriteVector(second[0x34..], 0, 1, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(second[0x40..], 0xFFC00000);
        return new DrawableLights(data);

        static void WriteVector(Span<byte> span, float x, float y, float z)
        {
            BinaryPrimitives.WriteSingleLittleEndian(span, x);
            BinaryPrimitives.WriteSingleLittleEndian(span[4..], y);
            BinaryPrimitives.WriteSingleLittleEndian(span[8..], z);
        }
    }

    static StaticDrawable Drawable(string name)
    {
        var definition = StaticDrawableFormats.CpvOnly;
        var vertices = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
            .Select(position => new StaticDrawableVertex(position, Vector3.UnitZ, uint.MaxValue)).ToArray();
        var geometry = new StaticDrawableGeometry(0, vertices, [0, 1, 2]) { Layout = definition.Layout };
        var bounds = new StaticDrawableBounds(Vector3.Zero, new Vector3(1, 1, 0));
        return new StaticDrawable(name, new Vector3(0.5f, 0.5f, 0), 1, new Vector4(bounds.Min, float.NaN), new Vector4(bounds.Max, float.NaN),
            [new StaticDrawableShader(0)], [new(100, [new StaticDrawableModel(0, 0xFF, [bounds], [geometry])]), new(100, []), new(100, []), new(100, [])]);
    }
}
