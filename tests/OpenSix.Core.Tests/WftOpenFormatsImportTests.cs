using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class WftOpenFormatsImportTests
{
    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf", true)]
    [InlineData(LegacyArchiveFormat.Img3, "img", false)]
    public void ImportsRootDrawableSkeletonAndPhysicsPropertiesIntoAnArchive(LegacyArchiveFormat format, string extension, bool embeddedTexture)
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-import-");
        try
        {
            string descriptor = Path.Combine(root.FullName, "fixture.oft");
            var source = WftTestFixture.Create(embeddedTexture: embeddedTexture, openFormatsData: true, rootOnly: true);
            WftOpenFormats.Export(descriptor, source);
            string text = File.ReadAllText(descriptor).Replace("flags\r\n", "flags DISAPPEARS_WHEN_DEAD FORCE_LOAD_COMMON_DRAWABLE\r\n")
                .Replace("artAssetID 0", "artAssetID -5").Replace("estimatedCacheSize 0", "estimatedCacheSize 4294967295")
                .Replace("center 0 0 0 0", "center 0 0 0");
            File.WriteAllText(descriptor, text);

            byte[] imported = WftOpenFormats.Import(descriptor);
            string archivePath = Path.Combine(root.FullName, "test." + extension);
            LegacyArchiveEditPath.Create(archivePath, format);
            LegacyArchiveEditPath.Update(archivePath, null, null, edit => edit.AddFile("fixture.wft", imported));
            using var archive = LegacyArchive.Open(archivePath);
            var entry = Assert.Single(archive.Entries, entry => !entry.IsDirectory);
            Assert.True(entry.IsResource);
            byte[] extracted = archive.Extract(entry);
            var actual = WftFragment.Load(extracted, "fixture.wft");
            var expected = WftFragment.Load(source, "fixture.wft");
            var high = Assert.Single(actual.Lods[0]);
            Assert.Equal(Assert.Single(expected.Lods[0]).Positions(), high.Positions());
            Assert.Equal(new ushort[] { 0, 1, 2 }, high.Indices);
            Assert.Single(actual.Lods[2]);
            Assert.Empty(actual.Parts);
            Assert.Empty(actual.DamagedParts);
            Assert.Equal(new[] { "base", "hinge_bone" }, actual.Skeleton!.Bones.Select(bone => bone.Name));
            Assert.Equal(new Vector3(2, 0, 0), actual.Skeleton.Bones[1].Global.Translation);
            if (embeddedTexture)
                Assert.Equal(Assert.Single(expected.EmbeddedTextures!.Textures).Data, Assert.Single(actual.EmbeddedTextures!.Textures).Data);

            var (segment, _) = Rsc5Resource.ReadSegments(extracted);
            var system = segment.Span;
            uint main = Word(system, 0xB4);
            uint skeleton = Word(system, Offset(main) + 0x0C);
            int skeletonData = Offset(Word(system, 0x1DC));
            Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(system[(Offset(skeleton) + 0x28)..]));
            Assert.Equal(skeleton, Word(system, skeletonData + 4));
            Assert.Equal(2u, Word(system, skeletonData + 0x10));
            Assert.Equal(Word(system, 0xEC), Word(system, Offset(Word(system, 0xE4)) + 0x0C));
            Assert.Equal(33, system[0x1F7]);
            Assert.Equal(unchecked((byte)-5), system[0x1FA]);
            Assert.Equal(uint.MaxValue, Word(system, 0x1E8));

            string roundTrip = Path.Combine(root.FullName, "roundtrip.oft");
            WftOpenFormats.Export(roundTrip, extracted);
            string roundTripText = File.ReadAllText(roundTrip);
            Assert.Contains("CenterOfMass 0.5 0 0 0", roundTripText);
            Assert.Contains("gravityFactor 1", roundTripText);
            Assert.Contains("buoyancyFactor 0.25", roundTripText);
            Assert.Contains("flags DISAPPEARS_WHEN_DEAD FORCE_LOAD_COMMON_DRAWABLE", roundTripText);
            Assert.Contains("center 0 0 0\r\n", roundTripText);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(LegacyArchiveFormat.Rpf2, "rpf")]
    [InlineData(LegacyArchiveFormat.Img3, "img")]
    public void ImportsNormalAndDamagedChildrenAndDerivedSpherePhysics(LegacyArchiveFormat format, string extension)
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-import-groups-");
        try
        {
            string descriptor = Path.Combine(root.FullName, "fixture.oft");
            WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
            string text = File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n")
                .Replace("jointStiffness 0", "jointStiffness 0.75").Replace("disappearsWhenDead 0", "disappearsWhenDead 1");
            File.WriteAllText(descriptor, text);

            byte[] imported = WftOpenFormats.Import(descriptor);
            string archivePath = Path.Combine(root.FullName, "physical." + extension);
            LegacyArchiveEditPath.Create(archivePath, format);
            LegacyArchiveEditPath.Update(archivePath, null, null, edit => edit.AddFile("physical.wft", imported));
            using var archive = LegacyArchive.Open(archivePath);
            byte[] extracted = archive.Extract(Assert.Single(archive.Entries));
            var actual = WftFragment.Load(extracted, "physical.wft");
            Assert.Equal("hinge_bone", Assert.Single(actual.FragmentGroups).Name);
            var normal = Assert.Single(actual.Parts);
            var damaged = Assert.Single(actual.DamagedParts);
            Assert.Equal(1, normal.BoneIndex);
            Assert.Equal(0, normal.GroupIndex);
            Assert.Equal(new Vector3(2, 0, 0), normal.Transform.Translation);
            Assert.Equal(1, damaged.BoneIndex);
            Assert.Equal(new ushort[] { 0, 1, 2 }, Assert.Single(damaged.Drawable.Lods[0]).Indices);

            var (segment, _) = Rsc5Resource.ReadSegments(extracted);
            var system = segment.Span;
            Assert.Equal(1, system[0x1F2]);
            Assert.Equal(1, system[0x1F3]);
            int archetype = Offset(Word(system, 0xE4));
            int collision = Offset(Word(system, 0xEC));
            int sphere = Offset(Word(system, Offset(Word(system, collision + 0x80))));
            Assert.Equal(1f, Float(system, archetype + 0x1C));
            Assert.Equal(0.025f, Float(system, sphere + 0x60), precision: 6);
            Assert.Equal(0.025f, Float(system, archetype + 0x30), precision: 6);
            Assert.Equal(2.275f, Float(system, archetype + 0x34), precision: 6);
            Assert.Equal(2.25f, Float(system, collision + 0x10));
            Assert.Equal(1.75f, Float(system, collision + 0x20));
            Assert.Equal(new Vector3(2.25f, 0.25f, 0.25f).Length(), Float(system, collision + 0x0C), precision: 6);

            string roundTrip = Path.Combine(root.FullName, "roundtrip.oft");
            WftOpenFormats.Export(roundTrip, extracted);
            string roundTripText = File.ReadAllText(roundTrip);
            Assert.Contains("jointStiffness 0.75", roundTripText);
            Assert.Contains("disappearsWhenDead 1", roundTripText);
            Assert.Contains("pristineMass 1", roundTripText);
            Assert.Contains("damagedMass 0.5", roundTripText);
            Assert.Contains("f8 [Temporarily|Unknown]", roundTripText);
            var sidecars = Directory.GetFiles(Path.Combine(root.FullName, "roundtrip"), "*.child");
            Assert.Equal(2, sidecars.Length);
            Assert.Contains(sidecars.Select(File.ReadAllText), child => child.Contains("Material 1 2 3", StringComparison.Ordinal));
            Assert.Contains(sidecars.Select(File.ReadAllText), child => child.Contains("empty", StringComparison.Ordinal));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsUnrepresentableOrUnboundChildren()
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-import-invalid-child-");
        try
        {
            string descriptor = Path.Combine(root.FullName, "fixture.oft");
            WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
            Assert.Contains("matching skeleton bone", Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(descriptor)).Message);
            string text = File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n");
            File.WriteAllText(descriptor, text);
            string child = Path.Combine(root.FullName, "fixture", "hinge_0.child");
            File.WriteAllText(child, File.ReadAllText(child).Replace("Type BoundSphere", "Type BoundComposite"));
            Assert.Contains("BoundComposite", Assert.Throws<NotSupportedException>(() => WftOpenFormats.Import(descriptor)).Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RoundTripsIntactAndDamagedCapsuleSidecarsAndRebuildsPhysics()
    {
        var root = Directory.CreateTempSubdirectory("opensix-oft-capsules-");
        try
        {
            string descriptor = Path.Combine(root.FullName, "hinge.oft");
            WftOpenFormats.Export(descriptor, WftFragmentCollisionTests.CreateWithCapsules());
            string normal = Path.Combine(root.FullName, "hinge", "hinge_bone_0.child");
            string damaged = Path.Combine(root.FullName, "hinge", "hinge_bone_Damaged_0.child");
            Assert.Contains("Type BoundCapsule", File.ReadAllText(normal));
            Assert.Contains("Material 13 7 514", File.ReadAllText(normal));
            Assert.Contains("CapsuleHeight 2", File.ReadAllText(normal));
            string changed = File.ReadAllText(damaged).Replace("CapsuleHeight 1", "CapsuleHeight 0.5");
            File.WriteAllText(damaged, changed);

            byte[] imported = WftOpenFormats.Import(descriptor);
            WftFragment.Load(imported, "hinge.wft", out var collisions);
            var intact = Assert.Single(collisions.Intact).Bound;
            Assert.Equal(CollisionBoundType.Capsule, intact.Type);
            Assert.Equal(13, intact.MaterialId);
            Assert.Equal(0.5f, Assert.Single(intact.Polygons).Radius);
            Assert.Equal(2, Vector3.Distance(intact.Vertices[0], intact.Vertices[1]));
            var alternate = Assert.Single(collisions.Damaged).Bound;
            Assert.Equal(CollisionBoundType.Capsule, alternate.Type);
            Assert.Equal(9, alternate.MaterialId);
            Assert.Equal(0.25f, Assert.Single(alternate.Polygons).Radius);
            Assert.Equal(0.5f, Vector3.Distance(alternate.Vertices[0], alternate.Vertices[1]));
            Assert.Equal(CollisionBoundType.Capsule, Assert.Single(collisions.Root!.Children).Bound.Type);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int rootBound = Offset(Word(system, 0xEC));
            int child = Offset(Word(system, Offset(Word(system, rootBound + 0x80))));
            int pristineInertia = Offset(Word(system, 0xF0));
            int damagedInertia = Offset(Word(system, 0xF4));
            int archetype = Offset(Word(system, 0xE4));
            Assert.Equal(MathF.PI * (2f + 4f * 0.5f / 3f) * 0.25f, Float(system, child + 0x6C), precision: 6);
            Assert.Equal(0.665625f, Float(system, pristineInertia), precision: 6);
            Assert.Equal(0.11875f, Float(system, pristineInertia + 4), precision: 6);
            Assert.Equal(0.075625f * 0.5f, Float(system, damagedInertia), precision: 6);
            Assert.Equal(Float(system, pristineInertia + 4) + 2.25f, Float(system, archetype + 0x34), precision: 6);

            WftOpenFormats.Export(Path.Combine(root.FullName, "roundtrip.oft"), imported);
            normal = Path.Combine(root.FullName, "roundtrip", Path.GetFileName(normal));
            damaged = Path.Combine(root.FullName, "roundtrip", Path.GetFileName(damaged));
            Assert.Contains("Material 13 7 514", File.ReadAllText(normal));
            Assert.Contains("Material 9 7 514", File.ReadAllText(damaged));
            Assert.Contains("CapsuleHeight 0.5", File.ReadAllText(damaged));
            File.WriteAllText(damaged, File.ReadAllText(damaged).Replace("CapsuleRadius 0.25", "CapsuleRadius 0"));
            Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(Path.Combine(root.FullName, "roundtrip.oft")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RoundTripsBoxSidecarsWithQuantizedMeshAndAnisotropicInertia()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-boxes-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "export.oft");
            byte[] source = CreateWithBoxChildren(directory.FullName);
            WftOpenFormats.Export(descriptor, source);
            string normalPath = Path.Combine(directory.FullName, "export", "hinge_bone_0.child");
            string damagedPath = Path.Combine(directory.FullName, "export", "hinge_bone_Damaged_0.child");
            string intactText = File.ReadAllText(normalPath);
            Assert.Contains("Type BoundBox", intactText);
            Assert.Contains("Margin 0.02 0.03 0.04\r\n", intactText);
            Assert.Contains("VertexScale", intactText);
            Assert.Contains("VertexOffset 0.25 0.125 0", intactText);
            Assert.Contains("Material 13 7 514", intactText);
            string damagedText = File.ReadAllText(damagedPath).Replace("VertexOffset -0.25 0 0", "VertexOffset 1 0 0");
            Assert.Contains("VertexOffset 1 0 0", damagedText);
            File.WriteAllText(damagedPath, damagedText);
            byte[] imported = WftOpenFormats.Import(descriptor);

            WftFragment.Load(imported, "export.wft", out var collisions);
            var intact = Assert.Single(collisions.Intact).Bound;
            var damaged = Assert.Single(collisions.Damaged).Bound;
            Assert.All(new[] { intact, damaged }, box =>
            {
                Assert.Equal(CollisionBoundType.Box, box.Type);
                Assert.Equal(8, box.Vertices.Count);
                Assert.Equal(12, box.Polygons.Count);
            });
            Assert.All(intact.Polygons, polygon => Assert.Equal((byte)13, polygon.MaterialId));
            Assert.All(damaged.Polygons, polygon => Assert.Equal((byte)9, polygon.MaterialId));
            Assert.InRange(damaged.Vertices.Min(vertex => vertex.X), 0.50001f, 0.50004f);
            Assert.Equal(intact.Vertices, Assert.Single(collisions.Root!.Children).Bound.Vertices);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int rootBound = Offset(Word(system, 0xEC));
            int boxAddress = Offset(Word(system, Offset(Word(system, rootBound + 0x80))));
            int intactInertia = Offset(Word(system, 0xF0));
            int damagedInertia = Offset(Word(system, 0xF4));
            int archetype = Offset(Word(system, 0xE4));
            float x = intact.Vertices.Max(point => point.X) - intact.Vertices.Min(point => point.X);
            float y = intact.Vertices.Max(point => point.Y) - intact.Vertices.Min(point => point.Y);
            float z = intact.Vertices.Max(point => point.Z) - intact.Vertices.Min(point => point.Z);
            Assert.Equal(x * y * z, Float(system, boxAddress + 0x6C), precision: 5);
            Assert.Equal((y * y + z * z) / 12, Float(system, intactInertia), precision: 5);
            Assert.Equal((x * x + z * z) / 12, Float(system, intactInertia + 4), precision: 5);
            Assert.Equal(Float(system, intactInertia + 4) + 2.25f, Float(system, archetype + 0x34), precision: 5);
            Assert.Equal(0.2083f, Float(system, damagedInertia), precision: 4);

            WftOpenFormats.Export(Path.Combine(directory.FullName, "roundtrip.oft"), imported);
            var exportedAgain = Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(damagedPath));
            Assert.Contains("VertexOffset 1 0 0", File.ReadAllText(exportedAgain));
            File.WriteAllText(damagedPath, damagedText.Replace("Margin 0.02", "Margin -0.02"));
            Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(descriptor));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static byte[] CreateWithBoxChildren(string folder)
    {
        var descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n"));
        var children = Path.Combine(folder, "authored");
        ReplaceBound(Path.Combine(children, "hinge_0.child"),
            "1 2 0.5", "-1 -2 -0.5", "0.000030517578125 0.00006103515625 0.0000152587890625", "0.25 0.125 0", "13 7 514");
        ReplaceBound(Path.Combine(children, "hinge_Damaged_0.child"),
            "0.5 1 0.5", "-0.5 -1 -0.5", "0.0000152587890625 0.000030517578125 0.0000152587890625", "-0.25 0 0", "9 4 27");
        return WftOpenFormats.Import(descriptor);

        static void ReplaceBound(string path, string max, string min, string scale, string offset, string material)
        {
            ReplaceChildBound(path, $$"""
                    Type BoundBox
                    CentroidPresent 0
                    CGPresent 0
                    Radius 2.5
                    WorldRadius 2.5
                    AABBMax {{max}}
                    AABBMin {{min}}
                    Margin 0.02 0.03 0.04
                    VertexScale {{scale}}
                    VertexOffset {{offset}}
                    Material {{material}}
                """);
        }
    }

    [Fact]
    public void RoundTripsGeometryChildrenWithMaterialsShrinkHullAndVolume()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-geometry-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "export.oft");
            WftOpenFormats.Export(descriptor, CreateWithGeometryChildren(directory.FullName));
            string normal = Path.Combine(directory.FullName, "export", "hinge_bone_0.child");
            string damaged = Path.Combine(directory.FullName, "export", "hinge_bone_Damaged_0.child");
            string normalText = File.ReadAllText(normal);
            Assert.Contains("Type BoundGeometry", normalText);
            Assert.Contains("Shrunk 4", normalText);
            Assert.Contains("Siblings 2 3 1 -1", normalText);
            Assert.Contains("13 7 514", normalText);
            Assert.Contains("21 4 27", normalText);
            string damagedText = File.ReadAllText(damaged).Replace("VertexOffset 0 0 0", "VertexOffset 1.5 0 0");
            Assert.Contains("VertexOffset 1.5 0 0", damagedText);
            File.WriteAllText(damaged, damagedText);

            byte[] imported = WftOpenFormats.Import(descriptor);
            WftFragment.Load(imported, "export.wft", out var collisions);
            var intact = Assert.Single(collisions.Intact).Bound;
            var changed = Assert.Single(collisions.Damaged).Bound;
            Assert.Equal(CollisionBoundType.Geometry, intact.Type);
            Assert.Equal(CollisionBoundType.Geometry, changed.Type);
            Assert.Equal(new Vector3[] { new(0, 0, 0), new(2, 0, 0), new(0, 3, 0), new(0, 0, 4) }, intact.Vertices);
            Assert.Equal(new Vector3(1.5f, 0, 0), changed.Vertices[0]);
            Assert.Equal(new byte?[] { 13, 21, 13, 21 }, intact.Polygons.Select(polygon => polygon.MaterialId));
            Assert.Equal(intact.Polygons, changed.Polygons);
            Assert.Equal(intact.Vertices, Assert.Single(collisions.Root!.Children).Bound.Vertices);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int rootBound = Offset(Word(system, 0xEC));
            int geometry = Offset(Word(system, Offset(Word(system, rootBound + 0x80))));
            int alternateInertia = Offset(Word(system, 0xF4));
            int archetype = Offset(Word(system, 0xE4));
            Assert.Equal(4, Float(system, geometry + 0x6C), precision: 5);
            Assert.Equal(0.9375f, Float(system, geometry + 0x60), precision: 5);
            Assert.Equal(0.75f, Float(system, geometry + 0x64), precision: 5);
            Assert.Equal(0.9375f / 8, Float(system, alternateInertia), precision: 5);
            Assert.Equal(5.75f, Float(system, archetype + 0x34), precision: 5);

            WftOpenFormats.Export(Path.Combine(directory.FullName, "roundtrip.oft"), imported);
            Assert.Equal(normalText, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(normal))));
            Assert.Equal(damagedText, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(damaged))));
            File.WriteAllText(damaged, damagedText.Replace("Material 1\r\n", "Material 2\r\n"));
            Assert.Contains("missing material", Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(descriptor)).Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static byte[] CreateWithGeometryChildren(string folder)
    {
        var descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n"));
        var children = Path.Combine(folder, "authored");
        WriteGeometry("hinge_0.child", "0.5 0.5 0.5");
        WriteGeometry("hinge_Damaged_0.child", "0.25 0.25 0.25");
        return WftOpenFormats.Import(descriptor);

        void WriteGeometry(string name, string scale)
        {
            ReplaceChildBound(Path.Combine(children, name), $$"""
                Type BoundGeometry
                CentroidPresent 1
                CGPresent 1
                Radius 4
                WorldRadius 4
                AABBMax 2 3 4
                AABBMin 0 0 0
                Centroid 0.5 0.75 1
                CenterOfMass 0.5 0.75 1
                Margin 0.04 0.04 0.04
                VertexScale {{scale}}
                VertexOffset 0 0 0
                Polygons 4
                {
                    Polygon 0
                    {
                        Material 0
                        Vertices 0 2 1 0
                        Siblings 2 3 1 -1
                    }
                    Polygon 1
                    {
                        Material 1
                        Vertices 0 1 3 0
                        Siblings 0 3 2 -1
                    }
                    Polygon 2
                    {
                        Material 0
                        Vertices 0 3 2 0
                        Siblings 1 3 0 -1
                    }
                    Polygon 3
                    {
                        Material 1
                        Vertices 1 2 3 0
                        Siblings 0 2 1 -1
                    }
                }
                Vertices 4
                {
                    0 0 0
                    4 0 0
                    0 6 0
                    0 0 8
                }
                Shrunk 4
                {
                    0 0 0
                    3 0 0
                    0 5 0
                    0 0 7
                }
                Materials 2
                {
                    13 7 514
                    21 4 27
                }
                """);
        }
    }

    [Fact]
    public void RoundTripsBvhChildrenAndRebuildsTreesAndRootExtents()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-bvh-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "edited.oft");
            WftOpenFormats.Export(descriptor, CreateWithBvhChildren(directory.FullName));
            string normal = Path.Combine(directory.FullName, "edited", "hinge_bone_0.child");
            string damaged = Path.Combine(directory.FullName, "edited", "hinge_bone_Damaged_0.child");
            string normalText = File.ReadAllText(normal);
            Assert.Contains("Type BoundBVH", normalText);
            Assert.Contains("AABBMax 8 3 4", normalText);
            Assert.DoesNotContain("Shrunk", normalText);
            var changed = File.ReadAllText(damaged).Replace("VertexOffset 0 0 0", "VertexOffset 5 0 0");
            Assert.Contains("VertexOffset 5 0 0", changed);
            File.WriteAllText(damaged, changed);

            byte[] imported = WftOpenFormats.Import(descriptor);
            WftFragment.Load(imported, "edited.wft", out var collisions);
            var intact = Assert.Single(collisions.Intact).Bound;
            var damagedBound = Assert.Single(collisions.Damaged).Bound;
            Assert.Equal(CollisionBoundType.Bvh, intact.Type);
            Assert.Equal(CollisionBoundType.Bvh, damagedBound.Type);
            Assert.Equal(8, intact.Polygons.Count);
            Assert.Equal(4, damagedBound.Polygons.Count(face => face.MaterialId == 13));
            Assert.Equal(5, damagedBound.Vertices.Min(point => point.X));
            Assert.Equal(9, damagedBound.BoundsMax.X);
            Assert.Equal(new Vector3(10, 3, 4), collisions.Root!.BoundsMax);
            var rootChild = Assert.Single(collisions.Root.Children).Bound;
            Assert.Equal(CollisionBoundType.Bvh, rootChild.Type);
            Assert.Equal(intact.Vertices, rootChild.Vertices);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int rootBound = Offset(Word(system, 0xEC));
            int intactAddress = Offset(Word(system, Offset(Word(system, rootBound + 0x80))));
            int fragmentChild = Offset(Word(system, Offset(Word(system, 0xD4))));
            int damagedAddress = Offset(Word(system, Offset(Word(system, fragmentChild + 0x94)) + 0xC0));
            Assert.Equal(8, Float(system, intactAddress + 0x6C), precision: 5);
            Assert.Equal(1, Float(system, damagedAddress + 0x6C), precision: 5);
            Assert.Equal(9.75f, Float(system, intactAddress + 0x64), precision: 5);
            VerifyBvh(system, intactAddress);
            VerifyBvh(system, damagedAddress);

            WftOpenFormats.Export(Path.Combine(directory.FullName, "roundtrip.oft"), imported);
            Assert.Equal(normalText, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(normal))));
            string updated = File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(damaged)));
            Assert.Contains("AABBMax 9 2 2", updated);
            Assert.Contains("VertexOffset 5 0 0", updated);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static void VerifyBvh(ReadOnlySpan<byte> system, int address)
        {
            int tree = Offset(Word(system, address + 0xE0));
            Assert.NotEqual(0, tree);
            Assert.Equal(3u, Word(system, tree + 4));
            int nodes = Offset(Word(system, tree));
            Assert.Equal(0, system[nodes + 14]);
            Assert.Equal(4, system[nodes + 16 + 14]);
            Assert.Equal(4, system[nodes + 32 + 14]);
            int polygons = Offset(Word(system, address + 0x8C));
            for (int i = 0; i < 8; i++)
            {
                var face = system.Slice(polygons + i * 32, 32);
                for (int edge = 0; edge < 3; edge++)
                {
                    int sibling = BinaryPrimitives.ReadInt16LittleEndian(face[(0x18 + edge * 2)..]);
                    Assert.InRange(sibling, (i / 4) * 4, (i / 4) * 4 + 3);
                    var adjacent = system.Slice(polygons + sibling * 32, 32);
                    Assert.Contains(i, new[]
                    {
                        (int)BinaryPrimitives.ReadInt16LittleEndian(adjacent[0x18..]),
                        BinaryPrimitives.ReadInt16LittleEndian(adjacent[0x1A..]),
                        BinaryPrimitives.ReadInt16LittleEndian(adjacent[0x1C..]),
                    });
                }
            }
        }
    }

    internal static byte[] CreateWithBvhChildren(string folder)
    {
        var descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n"));
        var children = Path.Combine(folder, "authored");
        ReplaceChildBound(Path.Combine(children, "hinge_0.child"), Build("0.5 0.5 0.5"));
        ReplaceChildBound(Path.Combine(children, "hinge_Damaged_0.child"), Build("0.25 0.25 0.25"));
        return WftOpenFormats.Import(descriptor);

        static string Build(string scale)
        {
            var bound = new StringBuilder($$"""
                Type BoundBVH
                CentroidPresent 0
                CGPresent 0
                Radius 10
                WorldRadius 10
                AABBMax 2 2 2
                AABBMin 0 0 0
                Margin 0.04 0.04 0.04
                VertexScale {{scale}}
                VertexOffset 0 0 0
                Polygons 8
                {
                """).AppendLine();
            int[] order = [5, 1, 7, 3, 4, 0, 6, 2];
            int[][] vertices = [[0, 2, 1], [0, 1, 3], [0, 3, 2], [1, 2, 3]];
            int[][] siblings = [[2, 3, 1], [0, 3, 2], [1, 3, 0], [0, 2, 1]];
            for (int i = 0; i < order.Length; i++)
            {
                int tetrahedron = order[i] / 4 * 4;
                int face = order[i] % 4;
                bound.AppendLine(FormattableString.Invariant($"Polygon {i}")).AppendLine("{")
                    .AppendLine(FormattableString.Invariant($"Material {face % 2}"))
                    .AppendLine("Vertices " + string.Join(' ', vertices[face].Select(vertex => vertex + tetrahedron)) + " 0")
                    .AppendLine("Siblings " + string.Join(' ', siblings[face].Select(sibling => Array.IndexOf(order, sibling + tetrahedron))) + " -1")
                    .AppendLine("}");
            }
            return bound.AppendLine("}").AppendLine("""
                Vertices 8
                {
                    0 0 0
                    4 0 0
                    0 6 0
                    0 0 8
                    12 0 0
                    16 0 0
                    12 6 0
                    12 0 8
                }
                Materials 2
                {
                    13 7 514
                    21 4 27
                }
                """).ToString();
        }
    }

    [Fact]
    public void RoundTripsDamagedCompositeWithNestedAndEmptySlotsAndNativeInactiveInertia()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-composite-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "edited.oft");
            WftOpenFormats.Export(descriptor, CreateWithDamagedComposite(directory.FullName));
            string normal = Path.Combine(directory.FullName, "edited", "hinge_bone_0.child");
            string damaged = Path.Combine(directory.FullName, "edited", "hinge_bone_Damaged_0.child");
            string source = File.ReadAllText(damaged);
            Assert.Contains("Type BoundComposite", source);
            Assert.Contains("Children 3", source);
            Assert.DoesNotContain("phBound 1\r\n", source);
            string changed = source.Replace("3.25 0 0\r\n", "4.25 0 0\r\n");
            Assert.NotEqual(source, changed);
            File.WriteAllText(damaged, changed);

            byte[] imported = WftOpenFormats.Import(descriptor);
            WftFragment.Load(imported, "edited.wft", out var collisions);
            Assert.Equal(CollisionBoundType.Sphere, Assert.Single(collisions.Intact).Bound.Type);
            Assert.Equal(CollisionBoundType.Sphere, Assert.Single(collisions.Root!.Children).Bound.Type);
            var composite = Assert.Single(collisions.Damaged);
            Assert.Equal(CollisionBoundType.Composite, composite.Bound.Type);
            Assert.Equal(new[] { 0, 2 }, composite.Bound.Children.Select(child => child.SourceIndex));
            Assert.Equal(13, composite.Bound.Children[0].Bound.MaterialId);
            var nested = composite.Bound.Children[1];
            var shape = Assert.Single(nested.Bound.Children);
            Assert.Equal(21, shape.Bound.MaterialId);
            Assert.Equal(new Vector3(5, 4.25f, 1), (shape.Transform * nested.Transform * composite.Transform).Translation);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int child = Offset(Word(system, Offset(Word(system, 0xD4))));
            int damage = Offset(Word(system, Offset(Word(system, child + 0x94)) + 0xC0));
            Assert.Equal(0xFF7FFFFFu, Word(system, damage + 0x6C));
            Assert.Equal(0xFF7FFFFFu, Word(system, damage + 0x60));
            int alternateInertia = Offset(Word(system, 0xF4));
            Assert.Equal(-float.MaxValue * 0.5f, Float(system, alternateInertia));
            int childPointers = Offset(Word(system, damage + 0x80));
            Assert.Equal(0u, Word(system, childPointers + 4));
            int transforms = Offset(Word(system, damage + 0x84));
            int previous = Offset(Word(system, damage + 0x88));
            Assert.True(system.Slice(transforms, 3 * 64).SequenceEqual(system.Slice(previous, 3 * 64)));

            WftOpenFormats.Export(Path.Combine(directory.FullName, "roundtrip.oft"), imported);
            Assert.Equal(changed, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(damaged))));
            ReplaceChildBound(normal, DamagedCompositeBound);
            Assert.Contains("only for damaged", Assert.Throws<NotSupportedException>(() => WftOpenFormats.Import(descriptor)).Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static byte[] CreateWithDamagedComposite(string folder)
    {
        var descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n"));
        ReplaceChildBound(Path.Combine(folder, "authored", "hinge_Damaged_0.child"), DamagedCompositeBound);
        return WftOpenFormats.Import(descriptor);
    }

    [Fact]
    public void RoundTripsCurvedChildrenAndTheirNativePhysics()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-curves-");
        try
        {
            string descriptor = Path.Combine(directory.FullName, "curves.oft");
            WftOpenFormats.Export(descriptor, CreateWithCurvedChildren(directory.FullName));
            string normal = Path.Combine(directory.FullName, "curves", "hinge_bone_0.child");
            string damaged = Path.Combine(directory.FullName, "curves", "hinge_bone_Damaged_0.child");
            string intactText = File.ReadAllText(normal);
            Assert.Contains("Type BoundCurvedGeometry", intactText);
            Assert.Contains("CurvedEdges 2", intactText);
            Assert.Contains("CenterOfMass 10 21 31", intactText);
            var changed = File.ReadAllText(damaged).Replace("unk_F 0.75", "unk_F 0.625");
            Assert.Contains("unk_F 0.625", changed);
            File.WriteAllText(damaged, changed);

            byte[] imported = WftOpenFormats.Import(descriptor);
            WftFragment.Load(imported, "curves.wft", out var collisions);
            var intact = Assert.Single(collisions.Intact).Bound;
            var alternate = Assert.Single(collisions.Damaged).Bound;
            Assert.Equal(CollisionBoundType.CurvedGeometry, intact.Type);
            Assert.Equal(CollisionBoundType.CurvedGeometry, alternate.Type);
            Assert.Equal(2, intact.CurvedEdges.Count);
            Assert.Equal(0.75f, intact.CurvedEdges[0].Value);
            Assert.Equal(0.625f, alternate.CurvedEdges[0].Value);
            Assert.Equal(1, alternate.CurvedEdges[0].Vertex1);
            Assert.Equal(intact.CurvedEdges[1], alternate.CurvedEdges[1]);
            Assert.Equal(new Vector3(2, 4, 6), alternate.Vertices[0]);
            Assert.Equal(intact.CurvedEdges, Assert.Single(collisions.Root!.Children).Bound.CurvedEdges);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int fragmentChild = Offset(Word(system, Offset(Word(system, 0xD4))));
            int intactAddress = Offset(Word(system, Offset(Word(system, fragmentChild + 0x90)) + 0xC0));
            int damagedAddress = Offset(Word(system, Offset(Word(system, fragmentChild + 0x94)) + 0xC0));
            Assert.Equal(2u, Word(system, intactAddress + 0x7C));
            Assert.Equal(1u, Word(system, damagedAddress + 0x7C));
            Assert.Equal(8, Float(system, intactAddress + 0x6C));
            Assert.Equal(8, Float(system, damagedAddress + 0x6C));
            Assert.Equal(2f / 3, Float(system, intactAddress + 0x60), precision: 5);
            int alternateInertia = Offset(Word(system, 0xF4));
            Assert.Equal(1f / 3, Float(system, alternateInertia), precision: 5);
            int archetype = Offset(Word(system, 0xE4));
            Assert.Equal(11.5f * 11.5f + 31 * 31 + 2f / 3, Float(system, archetype + 0x34), precision: 3);

            WftOpenFormats.Export(Path.Combine(directory.FullName, "roundtrip.oft"), imported);
            Assert.Equal(intactText, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(normal))));
            Assert.Equal(changed, File.ReadAllText(Path.Combine(directory.FullName, "roundtrip", Path.GetFileName(damaged))));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static byte[] CreateWithCurvedChildren(string folder)
    {
        var descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n"));
        var standalone = Path.Combine(folder, "curved.obn");
        GtaIvCollisionOpenFormats.Export(standalone, GtaIvCollisionTestFixture.CreateCurved(dictionary: false));
        string text = File.ReadAllText(standalone);
        const string start = "\tphBound\r\n\t{\r\n";
        var fields = text[(text.IndexOf(start, StringComparison.Ordinal) + start.Length)..text.LastIndexOf("\t}\r\n", StringComparison.Ordinal)];
        var sidecars = Path.Combine(folder, "authored");
        ReplaceChildBound(Path.Combine(sidecars, "hinge_0.child"),
            fields.Replace("CGPresent 0", "CGPresent 1\r\nCenterOfMass 10 21 31"));
        ReplaceChildBound(Path.Combine(sidecars, "hinge_Damaged_0.child"), fields
            .Replace("VertexOffset 10 20 30", "VertexOffset 3 4 5")
            .Replace("AABBMax 11 22 32", "AABBMax 4 6 7")
            .Replace("AABBMin 9 20 30", "AABBMin 2 4 5")
            .Replace("Centroid 10 21 31", "Centroid 3 5 6"));
        return WftOpenFormats.Import(descriptor);
    }

    [Fact]
    public void RoundTripsMultipleDirectChildrenBeforeTheirSubgroupChildren()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-group-children-");
        try
        {
            byte[] imported = CreateWithSeveralGroupChildren(directory.FullName);
            var model = WftFragment.Load(imported, "multi.wft", out var collisions);
            Assert.Equal(new[] { "hinge_bone", "base" }, model.FragmentGroups.Select(group => group.Name));
            Assert.Equal(0, model.FragmentGroups[1].ParentIndex);
            Assert.Equal(new[] { 0, 1, 2 }, model.Parts.Select(part => part.SourceIndex));
            Assert.Equal(new[] { 0, 0, 1 }, model.Parts.Select(part => part.GroupIndex));
            Assert.Equal(new[] { 1, 1, 0 }, model.Parts.Select(part => part.BoneIndex));
            Assert.Equal(new[] { new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(0, 0, 4) },
                collisions.Intact.Select(part => part.Transform.Translation));
            Assert.Equal(new[] { new Vector3(2, 1, 0), new Vector3(1, 3, 0), new Vector3(0, 0, 4) },
                collisions.Damaged.Select(part => part.Transform.Translation));

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int table = Offset(Word(system, 0xD0));
            int hingeGroup = Offset(Word(system, table)), subgroup = Offset(Word(system, table + 4));
            Assert.Equal(1, system[0x1F4]);
            Assert.Equal(0, system[hingeGroup + 0x10E]);
            Assert.Equal(2, system[hingeGroup + 0x10F]);
            Assert.Equal(2, system[subgroup + 0x10E]);
            Assert.Equal(1, system[subgroup + 0x10F]);
            Assert.Equal(3, Float(system, hingeGroup + 0x104));
            Assert.Equal(3, Float(system, subgroup + 0x104));
            int archetype = Offset(Word(system, 0xE4));
            Assert.Equal(6, Float(system, archetype + 0x1C));
            int matrices = Offset(Word(system, 0xF8));
            Assert.Equal(80, Float(system, matrices + 0x30));
            Assert.Equal(90, Float(system, matrices + 64 + 0x34));
            Assert.Equal(100, Float(system, matrices + 128 + 0x38));
            int children = Offset(Word(system, 0xD4));
            int firstChild = Offset(Word(system, children));
            int secondChild = Offset(Word(system, children + 4));
            int subgroupChild = Offset(Word(system, children + 8));
            int firstIntact = Offset(Word(system, firstChild + 0x90)), secondIntact = Offset(Word(system, secondChild + 0x90));
            int firstDamaged = Offset(Word(system, firstChild + 0x94)), secondDamaged = Offset(Word(system, secondChild + 0x94));
            AssertGroupCollisionCache(system, firstIntact, secondIntact);
            AssertGroupCollisionCache(system, firstDamaged, secondDamaged);
            Assert.Equal(0u, Word(system, secondIntact + 0xC4));
            Assert.Equal(0u, Word(system, secondDamaged + 0xC4));
            Assert.Equal(0u, Word(system, Offset(Word(system, subgroupChild + 0x90)) + 0xC4));

            string export = Path.Combine(directory.FullName, "export.oft");
            WftOpenFormats.Export(export, imported);
            string text = File.ReadAllText(export);
            Assert.Contains(@"child export\hinge_bone_0.child export\hinge_bone_Damaged_0.child", text);
            Assert.Contains(@"child export\hinge_bone_1.child export\hinge_bone_Damaged_1.child", text);
            Assert.Contains(@"child export\base_2.child null", text);
            Assert.Equal(5, Directory.GetFiles(Path.Combine(directory.FullName, "export"), "*.child").Length);
            WftFragment.Load(WftOpenFormats.Import(export), "export.wft", out var restored);
            Assert.Equal(collisions.Damaged.Select(part => part.Transform), restored.Damaged.Select(part => part.Transform));
            File.WriteAllText(export, text.Replace("2\r\n\t\t{\r\n\t\t\t1 0 0\r\n\t\t\t0 1 0\r\n\t\t\t0 0 1\r\n\t\t\t0 0 100\r\n\t\t}", ""));
            Assert.Contains("matrix list", Assert.Throws<InvalidDataException>(() => WftOpenFormats.Import(export)).Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void RoundTripsMixedPhysicalChildrenWhenAnIntactDrawableHasNoCollisionBound()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-oft-unbound-child-");
        try
        {
            CreateWithSeveralGroupChildren(directory.FullName);
            string descriptor = Path.Combine(directory.FullName, "authored.oft");
            string child = Path.Combine(directory.FullName, "authored", "extra.child");
            string text = File.ReadAllText(child);
            int bound = text.IndexOf("\tbound\r\n", StringComparison.Ordinal);
            File.WriteAllText(child, text[..bound] + "\tbound\r\n\t{\r\n\t\tempty\r\n\t}\r\n}\r\n");
            byte[] imported = WftOpenFormats.Import(descriptor);

            var model = WftFragment.Load(imported, "sparse.wft", out var collisions);
            Assert.Equal(new[] { 0, 1, 2 }, model.Parts.Select(part => part.SourceIndex));
            Assert.Equal(new[] { 0, 2 }, collisions.Intact.Select(part => part.SourceIndex));
            Assert.Equal(new[] { 0, 1, 2 }, collisions.Damaged.Select(part => part.SourceIndex));
            Assert.Null(collisions.RootError);
            Assert.Equal(2, collisions.Root!.Children.Count);

            var system = Rsc5Resource.ReadSegments(imported).Virtual.Span;
            int composite = Offset(Word(system, 0xEC));
            int slots = Offset(Word(system, composite + 0x80));
            int poses = Offset(Word(system, composite + 0x84));
            int boxes = Offset(Word(system, composite + 0x8C));
            Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(system[(composite + 0x90)..]));
            Assert.NotEqual(0u, Word(system, slots));
            Assert.Equal(0u, Word(system, slots + 4));
            Assert.NotEqual(0u, Word(system, slots + 8));
            Assert.Equal(3, Float(system, poses + 64 + 0x30));
            Assert.Equal(new byte[32], system.Slice(boxes + 32, 32).ToArray());
            int inertia = Offset(Word(system, 0xF0)) + 16;
            Assert.Equal(new[] { 1f, 1f, 1f }, new[] { Float(system, inertia), Float(system, inertia + 4), Float(system, inertia + 8) });
            Assert.Equal(6, Float(system, Offset(Word(system, 0xE4)) + 0x1C));

            int children = Offset(Word(system, 0xD4));
            int firstChild = Offset(Word(system, children));
            int secondChild = Offset(Word(system, children + 4));
            int firstIntact = Offset(Word(system, firstChild + 0x90));
            Assert.Equal(0u, Word(system, firstIntact + 0xC4));
            Assert.Equal(0u, Word(system, firstIntact + 0xCC));
            AssertGroupCollisionCache(system, Offset(Word(system, firstChild + 0x94)), Offset(Word(system, secondChild + 0x94)));

            string exported = Path.Combine(directory.FullName, "roundtrip.oft");
            WftOpenFormats.Export(exported, imported);
            string roundTripChild = Path.Combine(directory.FullName, "roundtrip", "hinge_bone_1.child");
            Assert.Contains("bound\r\n\t{\r\n\t\tempty\r\n\t}", File.ReadAllText(roundTripChild));
            WftFragment.Load(WftOpenFormats.Import(exported), "roundtrip.wft", out var restored);
            Assert.Equal(collisions.Intact.Select(part => part.SourceIndex), restored.Intact.Select(part => part.SourceIndex));
            Assert.Equal(collisions.Damaged.Select(part => part.Transform), restored.Damaged.Select(part => part.Transform));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    static void AssertGroupCollisionCache(ReadOnlySpan<byte> system, int first, int sibling)
    {
        int reserved = Offset(Word(system, first + 0xC4));
        int matrices = Offset(Word(system, first + 0xCC));
        Assert.Equal((ushort)64, BinaryPrimitives.ReadUInt16LittleEndian(system[(first + 0xC8)..]));
        Assert.Equal((ushort)64, BinaryPrimitives.ReadUInt16LittleEndian(system[(first + 0xCA)..]));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(system[(first + 0xD0)..]));
        Assert.Equal(new byte[256], system.Slice(reserved, 256).ToArray());
        Assert.Equal(system.Slice(sibling + 0x80, 64).ToArray(), system.Slice(matrices, 64).ToArray());
    }

    internal static byte[] CreateWithSeveralGroupChildren(string folder)
    {
        string descriptor = Path.Combine(folder, "authored.oft");
        WftOpenFormats.Export(descriptor, WftTestFixture.Create(openFormatsData: true));
        var sidecars = Path.Combine(folder, "authored");
        string child = File.ReadAllText(Path.Combine(sidecars, "hinge_0.child"));
        File.WriteAllText(Path.Combine(sidecars, "hinge_Damaged_0.child"), Place("0 1 0"));
        File.WriteAllText(Path.Combine(sidecars, "extra.child"), Place("1 0 0"));
        File.WriteAllText(Path.Combine(sidecars, "extra_Damaged.child"), Place("-1 3 0"));
        File.WriteAllText(Path.Combine(sidecars, "subgroup.child"), Place("0 0 4"));

        string text = File.ReadAllText(descriptor).Replace("group hinge\r\n", "group hinge_bone\r\n");
        const string first = "\t\tgroup hinge_bone\r\n\t\t{\r\n";
        int propertiesStart = text.IndexOf(first, StringComparison.Ordinal) + first.Length;
        int propertiesEnd = text.IndexOf("\t\t\tchild ", propertiesStart, StringComparison.Ordinal);
        string properties = text[propertiesStart..propertiesEnd];
        int groupEnd = text.IndexOf("\t\t}\r\n\t\tflags", propertiesEnd, StringComparison.Ordinal);
        string additionalChildren = $$"""
            child authored\extra.child authored\extra_Damaged.child
            {
                pristineMass 2
                damagedMass 1.25
                f50 [Temporarily|Unknown]
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    9 8 7
                }
            }
            group base
            {
            {{properties}}
            child authored\subgroup.child null
            {
                pristineMass 3
                damagedMass 0
                f50 [Temporarily|Unknown]
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    6 5 4
                }
            }
            }
            """;
        text = text.Insert(groupEnd, additionalChildren + "\n");
        int matrices = text.IndexOf("\tf8 ", StringComparison.Ordinal);
        File.WriteAllText(descriptor, text[..matrices] + """
            f8 [Temporarily|Unknown]
            {
                0
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    80 0 0
                }
                1
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    0 90 0
                }
                2
                {
                    1 0 0
                    0 1 0
                    0 0 1
                    0 0 100
                }
            }
            }
            """);
        return WftOpenFormats.Import(descriptor);

        string Place(string translation) => child.Replace("\t\t0 0 0\r\n\t}\r\n\tbound",
            "\t\t" + translation + "\r\n\t}\r\n\tbound");
    }

    const string DamagedCompositeBound = """
        Type BoundComposite
        CentroidPresent 0
        CGPresent 0
        Radius 8
        WorldRadius 8
        AABBMax 6 6 6
        AABBMin -1 -1 -1
        Margin 0.04 0.04 0.04
        Children 3
        {
            phBound 0
            {
                Type BoundSphere
                CentroidPresent 0
                CGPresent 0
                Radius 0.5
                WorldRadius 0.5
                AABBMax 0.5 0.5 0.5
                AABBMin -0.5 -0.5 -0.5
                Material 13 7 514
            }
            phBound 2
            {
                Type BoundComposite
                CentroidPresent 0
                CGPresent 0
                Radius 5
                WorldRadius 5
                AABBMax 5 5 5
                AABBMin -1 -1 -1
                Margin 0.04 0.04 0.04
                Children 1
                {
                    phBound 0
                    {
                        Type BoundSphere
                        CentroidPresent 0
                        CGPresent 0
                        Radius 0.25
                        WorldRadius 0.25
                        AABBMax 0.25 0.25 0.25
                        AABBMin -0.25 -0.25 -0.25
                        Material 21 4 27
                    }
                }
                ChildTransforms 1
                {
                    Matrix 0
                    {
                        1 0 0
                        0 1 0
                        0 0 1
                        3.25 0 0
                    }
                }
            }
        }
        ChildTransforms 3
        {
            Matrix 0
            {
                1 0 0
                0 1 0
                0 0 1
                0 2 0
            }
            Matrix 1
            {
                1 0 0
                0 1 0
                0 0 1
                0 0 0
            }
            Matrix 2
            {
                0 1 0
                -1 0 0
                0 0 1
                3 0 1
            }
        }
        """;

    static void ReplaceChildBound(string path, string boundText)
    {
        string data = File.ReadAllText(path);
        int bound = data.IndexOf("\tbound\r\n", StringComparison.Ordinal);
        File.WriteAllText(path, data[..bound] + "bound\n{\n" + boundText + "\n}\n}\n");
    }

    static int Offset(uint address) => (int)(address & 0x0FFFFFFF);
    static uint Word(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt32LittleEndian(data[index..]);
    static float Float(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadSingleLittleEndian(data[index..]);
}
