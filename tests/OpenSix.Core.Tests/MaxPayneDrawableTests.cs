using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.MaxPayne3;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class MaxPayneDrawableTests
{
    [Fact]
    public void ReadsTheIntactFragmentDrawableWithItsOwnLodsAndTextures()
    {
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(FragmentFixture(), "machine.WFT"));
        Assert.Equal("machine", drawable.Name);
        Assert.Equal(new Vector3(0, 3, 1), Assert.Single(drawable.Lods[0]).Positions()[2]);
        Assert.Equal(new Vector3(5, -2, 0), Assert.Single(drawable.Lods[1]).Positions()[1]);
        Assert.Equal("panel_d", Assert.Single(drawable.Shaders).DiffuseTexture);
        Assert.Equal("panel_d", Assert.Single(drawable.EmbeddedTextures!.Textures).Name);
        Assert.Empty(drawable.CollisionEntries);

        var missing = Assert.Throws<InvalidDataException>(() => MaxPayneDrawable.LoadAll(FragmentFixture(drawable: 0), "empty.wft"));
        Assert.Contains("no intact main drawable", missing.Message);
        Assert.Throws<InvalidDataException>(() => MaxPayneDrawable.LoadAll(FragmentFixture(drawable: 0x50000600), "broken.wft"));
        Assert.Throws<InvalidDataException>(() => MaxPayneDrawable.LoadAll(Fixture(), "wrong.wft"));
    }

    [Fact]
    public void PlacesAnIntactChildUsingItsOwnRigidModelBindingAndMainMaterial()
    {
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(FragmentFixture(intactChild: true), "machine.wft"));
        Assert.Equal(new Vector3(0, 3, 1), Assert.Single(drawable.Lods[0]).Positions()[2]);

        var part = Assert.Single(drawable.Parts);
        Assert.Equal(1, part.SourceIndex);
        Assert.Empty(drawable.DamagedParts);
        Assert.Empty(part.Drawable.Shaders);
        Assert.Null(part.Drawable.EmbeddedTextures);
        Assert.Equal("panel_d", Assert.Single(drawable.Shaders).DiffuseTexture);
        var geometry = Assert.Single(part.Drawable.Lods[0]);
        Assert.Equal(0, geometry.ShaderIndex);
        Assert.InRange(Vector3.Distance(new Vector3(6, 2, -3), geometry.Positions()[1]), 0, 0.00001f);
        Assert.InRange(Vector3.Distance(new Vector3(1, 3, 2), geometry.Positions()[2]), 0, 0.00001f);
        Assert.InRange(Vector3.Distance(Vector3.UnitY, geometry.Normals()![0]), 0, 0.00001f);
        Assert.Single(part.Drawable.Lods[1]);
    }

    [Fact]
    public void DamagedFragmentReplacesOnlyChildrenWithAlternatesAndKeepsTheirVisibilityIndices()
    {
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(
            FragmentFixture(intactChild: true, damageVariants: true), "machine.wft"));
        Assert.Null(drawable.DamagedDrawable);
        Assert.Equal([1, 2], drawable.Parts.Select(part => part.SourceIndex));
        Assert.Equal([1, 2, 3], drawable.DamagedParts.Select(part => part.SourceIndex));
        Assert.Equal("Part 2", drawable.DamagedParts[0].BoneName);
        Assert.NotSame(drawable.Parts[1], drawable.DamagedParts[1]);
        Assert.Same(drawable.Parts[1].Drawable, drawable.DamagedParts[1].Drawable);
        var replacement = Assert.Single(drawable.DamagedParts[0].Drawable.Lods[0]);
        Assert.InRange(Vector3.Distance(new Vector3(6, 6, 0), replacement.Positions()[1]), 0, 0.00001f);
        Assert.Empty(drawable.DamagedParts[0].Drawable.Shaders);
    }

    [Fact]
    public void ReadsNativeNonvehicleGroupNamesHierarchyAndIntactAndDamagedChildRanges()
    {
        var (decodedSystem, graphics) = Rsc5Resource.ReadSegments(FragmentFixture(intactChild: true, damageVariants: true));
        var system = decodedSystem.ToArray();
        int table = system.Length, outer = table + 0x10, inner = table + 0x90;
        Array.Resize(ref system, table + 0x200);
        system[0x132] = 2;
        Put32(system, 0xD0, SystemPointer(table));
        Put32(system, table, SystemPointer(outer));
        Put32(system, table + 4, SystemPointer(inner));
        system[outer + 0x44] = 1;
        system[outer + 0x45] = 255;
        system[outer + 0x46] = 1;
        system[outer + 0x47] = 1;
        system[outer + 0x48] = 1;
        "Housing\0"u8.CopyTo(system.AsSpan(outer + 0x54));
        system[inner + 0x44] = 255;
        system[inner + 0x46] = 2;
        system[inner + 0x47] = 2;
        "Fasteners\0"u8.CopyTo(system.AsSpan(inner + 0x54));

        var model = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "machine.wft"));
        Assert.Equal([new("Housing", -1), new("Fasteners", 0)], model.FragmentGroups);
        Assert.Equal([(0, "Child: 1"), (1, "Child: 2")], model.Parts.Select(part => (part.GroupIndex, part.BoneName)));
        Assert.Equal([(0, "Child: 1"), (1, "Child: 2"), (1, "Child: 3")],
            model.DamagedParts.Select(part => (part.GroupIndex, part.BoneName)));

        system[inner + 0x47] = 3;
        model = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "machine.wft"));
        Assert.Empty(model.FragmentGroups);
        Assert.Equal([-1, -1], model.Parts.Select(part => part.GroupIndex));
        Assert.Equal(["Part 2", "Part 3"], model.Parts.Select(part => part.BoneName));
    }

    [Theory]
    [InlineData("chassis")]
    [InlineData("bodyshell")]
    public void ReadsVehicleSkeletonAndMatchesExactPhysicsGroupNamesToBones(string root)
    {
        var model = Assert.Single(MaxPayneDrawable.LoadAll(VehicleFragmentFixture(root), "vehicle.wft"));
        var bones = Assert.IsType<Skeleton>(model.Skeleton).Bones;
        Assert.Equal([(root, -1, 17), ("door_glass", 2, 120), ("door_l", 0, 0x4567)],
            bones.Select(bone => (bone.Name, bone.Parent, (int)bone.Tag)));
        Assert.Equal(new Vector3(2, 0, 3), bones[1].Global.Translation);
        Assert.Equal(1, Assert.Single(model.Lods[0]).RigidBoneIndex);
        Assert.Equal([(1, 2), (2, 2)], model.Parts.Select(part => (part.SourceIndex, part.BoneIndex)));
        Assert.Equal([(1, 2), (2, 2), (3, -1)], model.DamagedParts.Select(part => (part.SourceIndex, part.BoneIndex)));
        Assert.Contains(model.CollisionEntries, entry => entry.Name == "door_l · Child: 1 · damaged");
    }

    [Fact]
    public void RejectsACyclicFragmentBoneHierarchy()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            MaxPayneDrawable.LoadAll(FragmentFixture(intactChild: true, cyclicHierarchy: true), "cycle.wft"));
        Assert.Contains("cyclic bone hierarchy", error.Message);
    }

    [Theory]
    [InlineData(false, "actor.wdr")]
    [InlineData(true, "actor.wft")]
    public void AppliesPackedSkinningWithInverseBindPaletteAndNativeUnboundMarker(bool fragment, string name)
    {
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(SkinnedFixture(fragment), name));
        var mesh = Assert.Single(drawable.Lods[0]);
        var positions = mesh.Positions();
        Assert.InRange(Vector3.Distance(new Vector3(2, 383f / 255, 1), positions[0]), 0, 0.00001f);
        Assert.InRange(Vector3.Distance(new Vector3(3, 2, 0) * (192f / 255), positions[1]), 0, 0.00001f);
        Assert.Equal(new Vector3(0, 3, 0), positions[2]);
        var normal = Vector3.Normalize(new Vector3(-128, 127, 0));
        Assert.InRange(Vector3.Distance(normal, mesh.Normals()![0]), 0, 0.00001f);
        Assert.Equal(Vector2.UnitX, mesh.TexCoords()![1]);

        var error = Assert.Throws<InvalidDataException>(() =>
            MaxPayneDrawable.LoadAll(SkinnedFixture(fragment, invalidPaletteIndex: true), name));
        Assert.Contains("missing palette slot", error.Message);
    }

    [Fact]
    public void VehicleMasksPackedWeightsWithoutRenormalizingOrChangingTheAuthoredMesh()
    {
        var model = Assert.Single(MaxPayneDrawable.LoadAll(SkinnedFixture(fragment: true, vehicle: true), "vehicle.wft"));
        var geometry = Assert.Single(model.Lods[0]);
        Assert.True(geometry.HasBoneVisibility);
        Assert.False(geometry.HasPackedBoneWeights);
        var original = geometry.Positions();
        var positions = geometry.Positions();
        var normals = geometry.Normals()!;

        Assert.True(geometry.ApplyBoneVisibility(positions, [false, true], normals));
        Near(new Vector3(2, 1, 1) * (127f / 255), positions[0]);
        Near(new Vector3(3, 2, 0) * (192f / 255), positions[1]);
        Near(Vector3.UnitY, normals[0]);
        Assert.Equal(original[2], positions[2]);

        Assert.True(geometry.ApplyBoneVisibility(positions, [true, false], normals));
        Near(new Vector3(2, 2, 1) * (128f / 255), positions[0]);
        Assert.Equal(Vector3.Zero, positions[1]);
        Near(-Vector3.UnitX, normals[0]);
        Assert.Equal(Vector3.Zero, normals[1]);

        Assert.True(geometry.ApplyBoneVisibility(positions, [false, false], normals));
        Assert.Equal([Vector3.Zero, Vector3.Zero, original[2]], positions);
        Assert.Equal(original, geometry.Positions());
        Assert.True(geometry.ApplyBoneVisibility(positions, [true, true], normals));
        for (int i = 0; i < original.Length; i++)
            Near(original[i], positions[i]);

        static void Near(Vector3 expected, Vector3 actual) =>
            Assert.InRange(Vector3.Distance(expected, actual), 0, 0.00001f);
    }

    [Fact]
    public void LoadsParticleDrawableNamesAndSharedTexturesWhenOneModelCannotBeRead()
    {
        var effects = MaxPayneParticleEffectsFile.Load(ParticleFixture(), hash => hash == 0xC8762A65 ? "spray_outer" : null);
        Assert.Equal(["spray_outer", "0x872690AA"], effects.Drawables.Select(drawable => drawable.Name));
        Assert.All(effects.Drawables, drawable =>
        {
            Assert.Single(drawable.Lods[0]);
            Assert.Null(drawable.EmbeddedTextures);
            Assert.Equal("panel_d", Assert.Single(drawable.Shaders).DiffuseTexture);
        });
        var texture = Assert.Single(effects.Textures!.Textures);
        Assert.Equal("panel_d", texture.Name);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, texture.Data[..4]);
        Assert.Contains("0x1995EA28", Assert.Single(effects.Issues));

        var textureOnly = MaxPayneParticleEffectsFile.Load(ParticleFixture(texturesOnly: true));
        Assert.Empty(textureOnly.Drawables);
        Assert.Empty(textureOnly.Issues);
        Assert.Single(textureOnly.Textures!.Textures);
        Assert.Throws<InvalidDataException>(() => MaxPayneParticleEffectsFile.Load(Fixture()));
    }

    [Fact]
    public void ResolvesDrawableDictionaryMemberNamesAndKeepsAnUnknownHash()
    {
        byte[] fixture = Fixture(dictionary: true);
        var known = Assert.Single(MaxPayneDrawable.LoadAll(fixture, "weapons.wdd",
            hash => hash == 0xC8762A65 ? "slide_lod" : null));
        var unknown = Assert.Single(MaxPayneDrawable.LoadAll(fixture, "weapons.wdd", _ => null));
        Assert.Equal("slide_lod", known.Name);
        Assert.Equal("0xC8762A65", unknown.Name);
        Assert.Equal(Assert.Single(known.Lods[0]).Positions(), Assert.Single(unknown.Lods[0]).Positions());
    }
    [Fact]
    public void InspectsTheFragmentAndItsIntactAndDamagedPhysics4Bounds()
    {
        byte[] fixture = FragmentFixture(intactChild: true, damageVariants: true, collisionBounds: true);
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(fixture, "machine.wft"));
        Assert.All(drawable.CollisionEntries, entry => Assert.Null(entry.Error));
        var root = drawable.CollisionEntries.Single(entry => entry.Name == "Fragment root").Bound!;
        Assert.Equal(CollisionBoundType.Composite, root.Type);
        var nested = Assert.Single(root.Children);
        Assert.Equal(new Vector3(4, 5, 6), nested.Transform.Translation);
        Assert.Equal(CollisionBoundType.Box, nested.Bound.Type);
        Assert.Equal(new Vector3(-1, -2, -3), nested.Bound.BoundsMin);
        Assert.Equal(new Vector3(1, 2, 3), nested.Bound.BoundsMax);
        Assert.Equal(26, nested.Bound.MaterialId);

        var main = drawable.CollisionEntries.Single(entry => entry.Name == "Main drawable").Bound!;
        Assert.Equal(CollisionBoundType.Sphere, main.Type);
        Assert.Equal(2.5f, main.SphereRadius);
        Assert.Same(nested.Bound, drawable.CollisionEntries.Single(entry => entry.Name == "Part 2 · intact").Bound);
        var damaged = drawable.CollisionEntries.Single(entry => entry.Name == "Part 2 · damaged").Bound!;
        Assert.Equal(CollisionBoundType.Bvh, damaged.Type);
        Assert.Empty(damaged.Polygons);
        Assert.Equal(new Vector3(7, 8, 9), damaged.BoundsMax);

        var (decodedSystem, graphics) = Rsc5Resource.ReadSegments(fixture);
        var system = decodedSystem.ToArray();
        Put32(system, 0xF0, 0x5000FFFF);
        drawable = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "machine.wft"));
        Assert.NotNull(drawable.CollisionEntries.Single(entry => entry.Name == "Fragment root").Error);
        Assert.Single(drawable.Lods[0]);
    }

    [Theory]
    [InlineData(6f)]
    [InlineData(0f)]
    public void ReadsTheDedicatedCapsuleRadiusAndStraightHeight(float height)
    {
        var (decodedSystem, graphics) = Rsc5Resource.ReadSegments(FragmentFixture(collisionBounds: true));
        var system = decodedSystem.ToArray();
        int root = (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(0xF0)) & 0x0FFFFFFF);
        system[root + 8] = 1;
        system[root + 0x3C] = 29;
        PutFloat(system, root + 0x0C, 9);
        PutFloat(system, root + 0x70, 1.25f);
        PutFloat(system, root + 0x74, height);
        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "capsule.wft"));
        var capsule = drawable.CollisionEntries.Single(entry => entry.Name == "Fragment root").Bound!;
        Assert.Equal(CollisionBoundType.Capsule, capsule.Type);
        Assert.Equal(9f, capsule.SphereRadius);
        Assert.Equal([new Vector3(0, -height / 2, 0), new Vector3(0, height / 2, 0)], capsule.Vertices);
        Assert.Equal(new CollisionPolygon(CollisionPolygonType.Capsule, 0, 1, -1, -1, 1.25f, 29), Assert.Single(capsule.Polygons));

        PutFloat(system, root + 0x74, -1);
        drawable = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "broken-capsule.wft"));
        Assert.Contains("invalid dimensions", drawable.CollisionEntries.Single(entry => entry.Name == "Fragment root").Error);
        Assert.Single(drawable.Lods[0]);
    }

    [Theory]
    [InlineData(4, CollisionBoundType.Geometry)]
    [InlineData(8, CollisionBoundType.Bvh)]
    public void ReadsTriangleBoundsWithQuantizedPositionsPackedIndicesAndMappedMaterials(byte kind, CollisionBoundType type)
    {
        var (decodedSystem, graphics) = Rsc5Resource.ReadSegments(FragmentFixture());
        var system = decodedSystem.ToArray();
        int mesh = system.Length;
        Array.Resize(ref system, mesh + 0x200);
        int vertices = mesh + 0xE0, polygons = mesh + 0x100, materials = mesh + 0x130, mapping = mesh + 0x140;
        Put32(system, 0xF0, SystemPointer(mesh));
        system[mesh + 8] = kind;
        PutVector(system, mesh + 0x10, new Vector3(8, 16, 20));
        PutVector(system, mesh + 0x20, new Vector3(-8, 0, 0));
        Put32(system, mesh + 0x7C, SystemPointer(polygons));
        PutVector(system, mesh + 0x80, new Vector3(0.5f, 0.25f, 2));
        PutVector(system, mesh + 0x90, new Vector3(1, 10, 8));
        Put32(system, mesh + 0xA0, SystemPointer(vertices));
        Put32(system, mesh + 0xA4, 3);
        Put32(system, mesh + 0xA8, 2);
        Put32(system, mesh + 0xB0, SystemPointer(materials));
        Put32(system, mesh + 0xB8, SystemPointer(mapping));
        system[mesh + 0xBC] = 2;
        short[] positions = [-4, 2, 3, 2, -2, 3, 4, 8, -1];
        for (int i = 0; i < positions.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(system.AsSpan(vertices + 2 * i), positions[i]);
        Put16(system, polygons + 4, 0x8000);
        Put16(system, polygons + 6, 2);
        Put16(system, polygons + 8, 0x8001);
        system[polygons + 0x10] = 1;
        system[materials] = 40;
        system[materials + 8] = 66;
        system[mapping] = 1;

        var drawable = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "mesh.wft"));
        var root = Assert.Single(drawable.CollisionEntries).Bound!;
        Assert.Equal(type, root.Type);
        Assert.Equal([new Vector3(-1, 10.5f, 14), new Vector3(2, 9.5f, 14), new Vector3(3, 12, 6)], root.Vertices);
        Assert.Equal(new CollisionPolygon(CollisionPolygonType.Triangle, 0, 2, 1, -1, 0, 66), root.Polygons[0]);
        Assert.Equal(new CollisionPolygon(CollisionPolygonType.Sphere, -1, -1, -1, -1, 0, 40), root.Polygons[1]);

        Put16(system, polygons + 6, 3);
        drawable = Assert.Single(MaxPayneDrawable.LoadAll(Compress(system, graphics.ToArray(), 0x95), "bad-mesh.wft"));
        Assert.Contains("missing vertex", Assert.Single(drawable.CollisionEntries).Error);
        Assert.Single(drawable.Lods[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsTheTriangleAndItsModelLevels(bool wide)
    {
        var model = Assert.Single(MaxPayneDrawable.LoadAll(Fixture(wide: wide), "wall.wdr"));
        Assert.Equal("wall", model.Name);
        Assert.Equal(new Vector3(-5, -2, 0), model.BoundsMin);
        Assert.Equal(new Vector3(5, 3, 1), model.BoundsMax);
        Assert.Equal(0x86112792u, Assert.Single(model.Shaders).NameHash);
        var high = Assert.Single(model.Lods[0]);
        var medium = Assert.Single(model.Lods[1]);
        Assert.Empty(model.Lods[2]);
        Assert.Equal(new Vector3(0, 3, 1), high.Positions()[2]);
        Assert.Equal(new Vector3(5, -2, 0), medium.Positions()[1]);
        Assert.Equal(Vector3.UnitZ, high.Normals()![0]);
        Assert.Equal(new Vector2(0.75f, 0.5f), high.TexCoords()![2]);
        Assert.Equal(new ushort[] { 0, 1, 2 }, high.Indices);
        Assert.True(high.LayoutMatchesStride());
    }

    [Fact]
    public void LoadsDictionaryFromRpf4()
    {
        var temp = Directory.CreateTempSubdirectory("opensix-mp3-drawable-");
        string path = Path.Combine(temp.FullName, "level.rpf");
        try
        {
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf4);
            LegacyArchiveEditPath.Update(path, null, null, archive => archive.AddFile("wall.wdd", Fixture(dictionary: true)));
            using var archive = LegacyArchive.Open(path);
            var entry = Assert.Single(archive.Entries);
            Assert.True(entry.IsResource);
            Assert.Equal(0x90u, entry.ResourceVersion);
            var model = Assert.Single(MaxPayneDrawable.LoadAll(archive.Extract(entry), entry.Path));
            Assert.Equal("0xC8762A65", model.Name);
            Assert.Equal(new ushort[] { 0, 1, 2 }, Assert.Single(model.Lods[0]).Indices);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            temp.Delete();
        }
    }

    [Fact]
    public void RejectsProtectedMeshesWithoutReadingTheirVertexData()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            MaxPayneDrawable.LoadAll(Fixture(protectedGeometry: true), "locked.wdr"));
        Assert.Contains("protected geometry", error.Message);
    }

    [Fact]
    public void RejectsOutOfRangeIndices()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            MaxPayneDrawable.LoadAll(Fixture(badIndex: true), "broken.wdr"));
        Assert.Contains("missing vertex", error.Message);
    }

    [Fact]
    public void ConnectsShaderSamplersToEmbeddedAndAdjacentTextures()
    {
        var embedded = Assert.Single(MaxPayneDrawable.LoadAll(Fixture(embeddedTexture: true), "panel.wdr"));
        Assert.Equal("panel_d", Assert.Single(embedded.Shaders).DiffuseTexture);
        var texture = Assert.Single(embedded.EmbeddedTextures!.Textures);
        Assert.Equal("panel_d", texture.Name);
        Assert.Equal(2, texture.Width);
        Assert.Equal(8, texture.Stride);
        Assert.Equal(2, texture.Levels);
        Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255, 13, 14, 15, 255 }, texture.Data);

        var external = Assert.Single(MaxPayneDrawable.LoadAll(Fixture(embeddedTexture: false), "panel.wdr"));
        Assert.Null(external.EmbeddedTextures);
        Assert.Equal("panel_d", Assert.Single(external.Shaders).DiffuseTexture);
        var wtd = Assert.Single(MaxPayneDrawable.LoadTextures(TextureFixture()).Textures);
        Assert.Equal(texture.Name, wtd.Name);
        Assert.Equal(texture.Data, wtd.Data);
    }

    [Fact]
    public void ReportsBadTextureEntriesWithoutHidingGoodOnes()
    {
        var dictionary = MaxPayneDrawable.LoadTextures(TextureFixture(includeUnreadable: true), out var issues);
        Assert.Single(dictionary.Textures);
        Assert.Contains("Texture 2", Assert.Single(issues));
    }

    [Fact]
    public void ReadsEveryBlockCompressedMipDownToOneBlock()
    {
        var texture = Assert.Single(MaxPayneDrawable.LoadTextures(TextureFixture(blockCompressed: true)).Textures);
        Assert.Equal(TextureFormat.DXT1, texture.Format);
        Assert.Equal(4, texture.Levels);
        Assert.Equal(48, texture.GetLevelOffset(3));
        Assert.Equal(Enumerable.Range(1, 56).Select(value => (byte)value), texture.Data);
    }

    internal static byte[] Fixture(bool dictionary = false, bool wide = false, bool protectedGeometry = false,
        bool badIndex = false, bool? embeddedTexture = null)
    {
        var system = new byte[0x300];
        var graphics = new byte[0x100];
        int drawable = dictionary ? 0x40 : 0;
        if (dictionary)
        {
            Put32(system, 0x10, SystemPointer(0x30));
            Put16(system, 0x14, 1);
            Put16(system, 0x16, 1);
            Put32(system, 0x18, SystemPointer(0x34));
            Put16(system, 0x1C, 1);
            Put16(system, 0x1E, 1);
            Put32(system, 0x30, 0xC8762A65);
            Put32(system, 0x34, SystemPointer(drawable));
        }

        Put32(system, drawable + 8, SystemPointer(0xA0));
        Put32(system, 0xA8, SystemPointer(0xB8));
        Put16(system, 0xAC, 1);
        Put16(system, 0xAE, 1);
        Put32(system, 0xB8, SystemPointer(0xC0));
        Put32(system, 0xC4, 0x86112792);
        Put32(system, 0xD0, 0x20643DE8);
        if (embeddedTexture.HasValue)
        {
            if (embeddedTexture.Value)
                Put32(system, 0xA4, SystemPointer(0x240));
            Put32(system, 0xC0, SystemPointer(0x220));
            system[0xC8] = 1;
            Put16(system, 0xCC, 16);
            system[0xDB] = 1;
            Put32(system, 0x228, SystemPointer(0x280));
            Put32(system, 0x230, 0xF1FE2B71);
            WriteTexture(system, graphics, 0x240);
        }
        PutVector(system, drawable + 0x20, new Vector3(-5, -2, 0));
        PutVector(system, drawable + 0x30, new Vector3(5, 3, 1));
        Put32(system, drawable + 0x40, SystemPointer(0xE8));
        Put32(system, drawable + 0x44, SystemPointer(0xE8));
        Put32(system, 0xE8, SystemPointer(0xF0));
        Put16(system, 0xEC, 1);
        Put16(system, 0xEE, 1);
        Put32(system, 0xF0, SystemPointer(0x100));
        Put32(system, 0x104, SystemPointer(0x120));
        Put16(system, 0x108, 1);
        Put16(system, 0x10A, 1);
        Put32(system, 0x110, SystemPointer(0x124));
        Put16(system, 0x11A, 1);
        Put32(system, 0x120, SystemPointer(0x130));
        Put32(system, 0x13C, SystemPointer(0x180));
        Put32(system, 0x14C, SystemPointer(0x200));
        Put32(system, 0x15C, 3);
        Put32(system, 0x160, protectedGeometry ? 0u : 1u);
        Put16(system, 0x164, 3);
        Put16(system, 0x166, 3);

        int stride = wide ? 48 : 20;
        Put16(system, 0x184, stride);
        Put32(system, 0x18C, 3);
        Put32(system, 0x190, 0x60000000);
        Put32(system, 0x198, SystemPointer(0x1C0));
        Put32(system, 0x1C0, 0x49);
        system[0x1C4] = (byte)stride;
        system[0x1C6] = wide ? (byte)1 : (byte)0;
        system[0x1C7] = 3;
        Put32(system, 0x1C8, 0x0100A006);
        Put32(system, 0x204, 3);
        Put32(system, 0x208, 0x600000F0);
        Put16(graphics, 0xF0, 0);
        Put16(graphics, 0xF2, 1);
        Put16(graphics, 0xF4, badIndex ? 3 : 2);
        Vector3[] positions = [new(-5, -2, 0), new(5, -2, 0), new(0, 3, 1)];
        Vector2[] texCoords = [Vector2.Zero, Vector2.UnitX, new(0.75f, 0.5f)];
        for (int i = 0; i < positions.Length; i++)
        {
            int offset = i * stride;
            PutVector(graphics, offset, positions[i]);
            if (wide)
            {
                PutVector(graphics, offset + 16, Vector3.UnitZ);
                PutFloat(graphics, offset + 32, texCoords[i].X);
                PutFloat(graphics, offset + 36, texCoords[i].Y);
            }
            else
            {
                Put32(graphics, offset + 12, 511u << 20);
                BinaryPrimitives.WriteHalfLittleEndian(graphics.AsSpan(offset + 16), (Half)texCoords[i].X);
                BinaryPrimitives.WriteHalfLittleEndian(graphics.AsSpan(offset + 18), (Half)texCoords[i].Y);
            }
        }

        return Compress(system, graphics, 0x90);
    }

    internal static byte[] ParticleFixture(bool texturesOnly = false)
    {
        var (drawable, graphics) = Rsc5Resource.ReadSegments(Fixture(dictionary: true, embeddedTexture: false));
        const int dictionary = 0x100, hashes = 0x420, pointers = 0x430;
        var system = new byte[0x500];
        drawable.CopyTo(system.AsMemory(dictionary));
        for (int offset = dictionary; offset < dictionary + drawable.Length; offset += 4)
        {
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(offset));
            if (address >= 0x50000000 && address - 0x50000000 < drawable.Length)
                Put32(system, offset, address + dictionary);
        }
        Put32(system, 8, SystemPointer(dictionary + 0x240));
        if (!texturesOnly)
        {
            Put32(system, 0x10, SystemPointer(dictionary));
            Put32(system, dictionary + 0x10, SystemPointer(hashes));
            Put16(system, dictionary + 0x14, 3);
            Put16(system, dictionary + 0x16, 3);
            Put32(system, dictionary + 0x18, SystemPointer(pointers));
            Put16(system, dictionary + 0x1C, 3);
            Put16(system, dictionary + 0x1E, 3);
            Put32(system, hashes, 0xC8762A65);
            Put32(system, hashes + 4, 0x1995EA28);
            Put32(system, hashes + 8, 0x872690AA);
            Put32(system, pointers, SystemPointer(dictionary + 0x40));
            Put32(system, pointers + 4, 0x50010000);
            Put32(system, pointers + 8, SystemPointer(dictionary + 0x40));
        }
        return Compress(system, graphics.ToArray(), 0x30);
    }

    internal static byte[] TextureFixture(bool includeUnreadable = false, bool blockCompressed = false, bool cubemap = false)
    {
        var system = new byte[0x300];
        var graphics = new byte[0x100];
        WriteTexture(system, graphics, 0);
        if (blockCompressed)
        {
            Put16(system, 0x2A0, 8);
            Put16(system, 0x2A2, 8);
            Put16(system, 0x2A6, 4);
            Put32(system, 0x2A8, 0x31545844);
            system[0x2AD] = 4;
            for (int index = 0; index < 56; index++)
                graphics[0xA0 + index] = (byte)(index + 1);
        }
        if (cubemap)
        {
            Put16(system, 0x28E, 5);
            Put16(system, 0x2A4, 1);
            system[0x2AC] = 1;
            system[0x2AD] = 2;
            Put32(system, 0x2D0, 0x60000000);
            for (int face = 0; face < 6; face++)
            {
                if (blockCompressed)
                {
                    Span<byte> surface = graphics.AsSpan(face * 40, 40);
                    surface[..32].Fill((byte)(face + 1));
                    surface[32..].Fill((byte)(face + 11));
                }
                else
                {
                    // Each 2x2 face has two pitched rows, followed by its one-pixel mip.
                    Span<byte> surface = graphics.AsSpan(face * 30, 30);
                    surface[..8].Fill((byte)(face + 1));
                    surface.Slice(12, 8).Fill((byte)(face + 1));
                    surface.Slice(24, 4).Fill((byte)(face + 11));
                }
            }
        }
        if (includeUnreadable)
        {
            Put16(system, 0x14, 2);
            Put16(system, 0x16, 2);
            Put16(system, 0x1C, 2);
            Put16(system, 0x1E, 2);
            Put32(system, 0x268, SystemPointer(0x300));
        }
        return Compress(system, graphics, 0x0B);
    }

    internal static byte[] VolumeTextureFixture()
    {
        var system = new byte[0x300];
        var graphics = new byte[0x100];
        WriteTexture(system, graphics, 0);
        Put16(system, 0x2A0, 4);
        Put16(system, 0x2A4, 4);
        Put16(system, 0x2A6, 20);
        system[0x2AC] = 3;
        Put32(system, 0x2D0, 0x60000000);

        // The first mip has four 4x2 slices with pitch 20. The second has two 2x1 slices with pitch 10.
        for (int slice = 0; slice < 4; slice++)
        {
            graphics.AsSpan(slice * 40, 16).Fill((byte)(slice + 1));
            graphics.AsSpan(slice * 40 + 20, 16).Fill((byte)(slice + 1));
        }
        for (int slice = 0; slice < 2; slice++)
            graphics.AsSpan(160 + slice * 10, 8).Fill((byte)(slice + 11));
        return Compress(system, graphics, 0x0B);
    }

    internal static byte[] FragmentFixture(uint drawable = 0x50000200, bool intactChild = false,
        bool cyclicHierarchy = false, bool damageVariants = false, bool collisionBounds = false)
    {
        var (source, graphics) = Rsc5Resource.ReadSegments(Fixture(embeddedTexture: true));
        const int fragmentPage = 0x200;
        int headers = damageVariants ? 0x1100 : intactChild ? 0xC00 : fragmentPage + source.Length;
        int bounds = headers + 0x300;
        var system = new byte[bounds + (collisionBounds ? 0x400 : 0)];
        CopyDrawable(fragmentPage);
        CopyFragmentHeader(fragmentPage, headers);
        Put32(system, 0xB4, drawable == SystemPointer(fragmentPage) ? SystemPointer(headers) : drawable);
        if (intactChild)
        {
            const int childDrawable = 0x500, child = 0x820, skeleton = 0x900, parents = 0x950, bones = 0x960;
            CopyDrawable(childDrawable);
            system[0x133] = 2;
            Put32(system, 0xD4, SystemPointer(0x800));
            Put32(system, 0x804, SystemPointer(child));
            Put32(system, child + 0x90, SystemPointer(headers + 0x100));
            // The child metadata names bone zero, while its actual mesh binds to bone one.
            Put16(system, childDrawable + 0x117, 1);
            Put32(system, childDrawable + 0x0C, SystemPointer(skeleton));
            Put32(system, skeleton, SystemPointer(bones));
            Put32(system, skeleton + 4, SystemPointer(parents));
            Put16(system, skeleton + 0x14, 2);
            Put32(system, parents, ushort.MaxValue);
            Put32(system, parents + 4, cyclicHierarchy ? 1u : 0u);
            PutVector(system, bones + 0x20, new Vector3(4, 1, 0));
            PutFloat(system, bones + 0x48, 0.70710678f);
            PutFloat(system, bones + 0x4C, 0.70710678f);
            PutVector(system, bones + 0x100, new Vector3(1, 0, 2));
            PutFloat(system, bones + 0x124, 0.70710678f);
            PutFloat(system, bones + 0x12C, 0.70710678f);
            CopyFragmentHeader(childDrawable, headers + 0x100);
            if (damageVariants)
            {
                const int damagedDrawable = 0xC00, intactOnly = 0xF00, damagedOnly = 0xFC0;
                CopyDrawable(damagedDrawable);
                Put32(system, damagedDrawable + 0x0C, SystemPointer(skeleton));
                system[0x133] = 4;
                Put32(system, 0x808, SystemPointer(intactOnly));
                Put32(system, 0x80C, SystemPointer(damagedOnly));
                CopyFragmentHeader(damagedDrawable, headers + 0x200);
                Put32(system, child + 0x94, SystemPointer(headers + 0x200));
                Put32(system, intactOnly + 0x90, SystemPointer(headers + 0x100));
                Put32(system, intactOnly + 0x94, uint.MaxValue);
                Put32(system, damagedOnly + 0x94, SystemPointer(headers + 0x200));
            }
        }
        if (collisionBounds)
        {
            int root = bounds, mainSphere = bounds + 0x90, childBox = bounds + 0x110, damagedBvh = bounds + 0x190;
            int pointers = bounds + 0x240, transform = bounds + 0x250;
            Put32(system, 0xF0, SystemPointer(root));
            WriteBound(root, 10, new Vector3(-1, -1, -1), new Vector3(8, 9, 10));
            Put32(system, root + 0x70, SystemPointer(pointers));
            Put32(system, root + 0x74, SystemPointer(transform));
            Put16(system, root + 0x88, 1);
            Put16(system, root + 0x8A, 1);
            Put32(system, pointers, SystemPointer(childBox));
            PutVector(system, transform, Vector3.UnitX);
            PutVector(system, transform + 0x10, Vector3.UnitY);
            PutVector(system, transform + 0x20, Vector3.UnitZ);
            PutVector(system, transform + 0x30, new Vector3(4, 5, 6));
            PutFloat(system, transform + 0x3C, 1);
            Put32(system, headers + 0xC0, SystemPointer(mainSphere));
            WriteBound(mainSphere, 0, new Vector3(-2.5f), new Vector3(2.5f));
            PutFloat(system, mainSphere + 0x0C, 2.5f);
            Put32(system, headers + 0x1C0, SystemPointer(childBox));
            WriteBound(childBox, 3, new Vector3(-1, -2, -3), new Vector3(1, 2, 3));
            system[childBox + 0x3C] = 26;
            Put32(system, headers + 0x2C0, SystemPointer(damagedBvh));
            WriteBound(damagedBvh, 8, Vector3.Zero, new Vector3(7, 8, 9));
        }
        return Compress(system, graphics.ToArray(), 0x95);

        void CopyFragmentHeader(int original, int header) => system.AsSpan(original, 0x80).CopyTo(system.AsSpan(header));

        void WriteBound(int offset, byte type, Vector3 min, Vector3 max)
        {
            system[offset + 8] = type;
            PutVector(system, offset + 0x10, max);
            PutVector(system, offset + 0x20, min);
        }

        void CopyDrawable(int start)
        {
            source.CopyTo(system.AsMemory(start));
            // Move the authored drawable after the fragment root and fix its system pointers.
            for (int offset = start; offset < start + source.Length; offset += 4)
            {
                uint address = BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(offset));
                if (address >= 0x50000000 && address - 0x50000000 < source.Length)
                    Put32(system, offset, address + (uint)start);
            }
        }
    }

    internal static byte[] VehicleFragmentFixture(string root = "chassis", bool useExternalTexture = false)
    {
        var (oldSystem, graphics) = Rsc5Resource.ReadSegments(
            FragmentFixture(intactChild: true, damageVariants: true, collisionBounds: true));
        const int skeleton = 0x2000, parents = 0x2050, bones = 0x2060, names = 0x2300;
        const int groupPointers = 0x2340, firstGroup = 0x2350, secondGroup = 0x23D0;
        var system = new byte[0x2500];
        oldSystem.CopyTo(system);
        if (useExternalTexture)
            Put32(system, 0x2A4, 0);
        Put32(system, 0x110C, SystemPointer(skeleton));
        Put16(system, 0x317, 1);
        Put32(system, skeleton, SystemPointer(bones));
        Put32(system, skeleton + 4, SystemPointer(parents));
        Put16(system, skeleton + 0x14, 3);
        Put32(system, parents, ushort.MaxValue);
        Put32(system, parents + 4, 2);
        Put32(system, parents + 8, 0);
        WriteBone(0, root, 17, Vector3.Zero);
        WriteBone(1, "door_glass", 120, new Vector3(0, 0, 3));
        WriteBone(2, "door_l", 0x4567, new Vector3(2, 0, 0));

        system[0x132] = 2;
        Put32(system, 0xD0, SystemPointer(groupPointers));
        Put32(system, groupPointers, SystemPointer(firstGroup));
        Put32(system, groupPointers + 4, SystemPointer(secondGroup));
        // The fragment group hierarchy differs from the skeleton hierarchy.
        WriteGroup(firstGroup, "door_l", 1, 1, 2);
        WriteGroup(secondGroup, "DOOR_GLASS", byte.MaxValue, 3, 1);
        return Compress(system, graphics.ToArray(), 0x95);

        void WriteBone(int index, string name, ushort id, Vector3 local)
        {
            int row = bones + index * 0xE0;
            int nameOffset = names + index * 16;
            System.Text.Encoding.ASCII.GetBytes(name, system.AsSpan(nameOffset));
            Put32(system, row, SystemPointer(nameOffset));
            Put16(system, row + 0x14, (ushort)index);
            Put16(system, row + 0x16, id);
            PutVector(system, row + 0x20, local);
            PutFloat(system, row + 0x4C, 1);
        }

        void WriteGroup(int row, string name, byte parent, byte start, byte count)
        {
            system[row + 0x45] = parent;
            system[row + 0x46] = start;
            system[row + 0x47] = count;
            System.Text.Encoding.ASCII.GetBytes(name, system.AsSpan(row + 0x54));
        }
    }

    static void WriteTexture(byte[] system, byte[] graphics, int dictionary)
    {
        Put32(system, dictionary + 0x10, SystemPointer(0x270));
        Put16(system, dictionary + 0x14, 1);
        Put16(system, dictionary + 0x16, 1);
        Put32(system, dictionary + 0x18, SystemPointer(0x264));
        Put16(system, dictionary + 0x1C, 1);
        Put16(system, dictionary + 0x1E, 1);
        Put32(system, 0x264, SystemPointer(0x280));
        Put32(system, 0x270, 0x716198A3);
        Put32(system, 0x298, SystemPointer(0x2E0));
        Put16(system, 0x2A0, 2);
        Put16(system, 0x2A2, 2);
        Put16(system, 0x2A6, 12);
        Put32(system, 0x2A8, 21);
        system[0x2AD] = 2;
        Put32(system, 0x2D0, 0x600000A0);
        "textures:/panel_d.dds\0"u8.CopyTo(system.AsSpan(0x2E0));
        byte[] pixels = [1, 2, 3, 255, 4, 5, 6, 255, 0, 0, 0, 0, 7, 8, 9, 255, 10, 11, 12, 255, 0, 0, 0, 0, 13, 14, 15, 255, 0, 0];
        pixels.CopyTo(graphics, 0xA0);
    }

    internal static byte[] SkinnedFixture(bool fragment, bool invalidPaletteIndex = false, bool vehicle = false)
    {
        var (source, physical) = Rsc5Resource.ReadSegments(fragment ? FragmentFixture() : Fixture());
        var system = new byte[source.Length + 0x300];
        source.CopyTo(system);
        var graphics = physical.ToArray();
        int payload = fragment ? 0x200 : 0;
        int drawable = fragment ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(system.AsSpan(0xB4)) & 0x0FFFFFFF) : 0;
        int skeleton = source.Length, bones = skeleton + 0x40, parents = skeleton + 0x220;
        int inverse = skeleton + 0x230, palette = skeleton + 0x2B0;
        Put32(system, drawable + 0x0C, SystemPointer(skeleton));
        Put32(system, skeleton, SystemPointer(bones));
        Put32(system, skeleton + 4, SystemPointer(parents));
        Put32(system, skeleton + 0x0C, SystemPointer(inverse));
        Put16(system, skeleton + 0x14, 2);
        Put32(system, parents, ushort.MaxValue);
        Put32(system, parents + 4, 0);
        if (vehicle)
        {
            Put32(system, bones, SystemPointer(skeleton + 0x2C0));
            Put32(system, bones + 0xE0, SystemPointer(skeleton + 0x2D0));
            Put16(system, bones + 0x16, 17);
            Put16(system, bones + 0xF6, 120);
            "chassis\0"u8.CopyTo(system.AsSpan(skeleton + 0x2C0));
            "door_l\0"u8.CopyTo(system.AsSpan(skeleton + 0x2D0));
        }
        PutVector(system, bones + 0x20, new Vector3(2, 1, 0));
        PutFloat(system, bones + 0x48, 0.70710678f);
        PutFloat(system, bones + 0x4C, 0.70710678f);
        PutVector(system, bones + 0x100, new Vector3(0, 2, 0));
        PutFloat(system, bones + 0x12C, 1);
        WriteMatrix(inverse, Matrix4x4.CreateTranslation(-1, 0, 0));
        WriteMatrix(inverse + 64, Matrix4x4.CreateRotationZ(-MathF.PI / 2));

        system[payload + 0x115] = 1;
        Put32(system, payload + 0x168, SystemPointer(palette));
        Put16(system, payload + 0x16E, 2);
        Put16(system, palette, 1);
        Put16(system, palette + 2, 0);
        const int stride = 44;
        Put16(system, payload + 0x184, stride);
        Put32(system, payload + 0x1C0, 0x5F);
        system[payload + 0x1C4] = stride;
        system[payload + 0x1C7] = 6;
        Put32(system, payload + 0x1C8, 0x05096996);
        Vector3[] positions = [new(2, 0, 1), new(3, 1, 0), new(0, 3, 0)];
        byte[][] influences =
        [
            [128, 127, 0, 0, invalidPaletteIndex ? (byte)2 : (byte)1, 0, 250, 250],
            [0, 0, 192, 0, 1, 1, 0, 255],
            [255, 0, 0, 0, 254, 255, 255, 255],
        ];
        for (int i = 0; i < positions.Length; i++)
        {
            int offset = i * stride;
            PutVector(graphics, offset, positions[i]);
            influences[i].CopyTo(graphics, offset + 12);
            PutVector(graphics, offset + 20, Vector3.UnitY);
            PutFloat(graphics, offset + 36, i == 1 ? 1 : 0);
            PutFloat(graphics, offset + 40, i == 2 ? 1 : 0);
        }
        return Compress(system, graphics, fragment ? 0x95u : 0x90u);

        void WriteMatrix(int offset, Matrix4x4 matrix)
        {
            PutVector(system, offset, new Vector3(matrix.M11, matrix.M12, matrix.M13));
            PutVector(system, offset + 16, new Vector3(matrix.M21, matrix.M22, matrix.M23));
            PutVector(system, offset + 32, new Vector3(matrix.M31, matrix.M32, matrix.M33));
            PutVector(system, offset + 48, matrix.Translation);
            PutFloat(system, offset + 60, 1);
        }
    }

    static byte[] Compress(byte[] system, byte[] graphics, uint type)
    {
        using var result = new MemoryStream();
        result.Write("RSC\x05"u8);
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header, type);
        uint systemPages = (uint)system.Length / 256;
        uint graphicsPages = (uint)graphics.Length / 256;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 0xC0000000 | systemPages | (graphicsPages << 15));
        result.Write(header);
        using (var zlib = new ZLibStream(result, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(system);
            zlib.Write(graphics);
        }
        return result.ToArray();
    }

    static uint SystemPointer(int offset) => 0x50000000u + (uint)offset;
    static void Put32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    static void Put16(byte[] data, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), checked((ushort)value));
    static void PutFloat(byte[] data, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);

    static void PutVector(byte[] data, int offset, Vector3 value)
    {
        PutFloat(data, offset, value.X);
        PutFloat(data, offset + 4, value.Y);
        PutFloat(data, offset + 8, value.Z);
    }
}
