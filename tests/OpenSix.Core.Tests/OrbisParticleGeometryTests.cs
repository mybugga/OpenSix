using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class OrbisParticleGeometryTests
{
    static readonly Vector3[] Positions = [new(-1, -1, 0), new(1, -1, 0), new(-1, 1, 0), new(1, 1, 1)];
    static readonly Vector2[] TexCoords = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsStaticOrbisParticleGeometryFromItsGnmBuffers(bool float4)
    {
        var file = OrbisParticleEffectsFile.Load(Fixture(float4));
        Assert.Null(file.Textures);
        Assert.Equal(new uint[] { 0x12345678, 0xAABBCCDD }, file.DrawableHashes);
        var model = Assert.Single(file.Drawables);
        Assert.Equal("0x12345678", model.Name);
        Assert.Equal(new Vector3(-1, -1, 0), model.BoundsMin);
        Assert.Equal(Vector3.One, model.BoundsMax);
        foreach (int lod in new[] { 0, 2 })
        {
            var geometry = Assert.Single(model.Lods[lod]);
            Assert.Equal(Positions, geometry.Positions());
            Assert.Equal(Enumerable.Repeat(Vector3.UnitZ, Positions.Length), geometry.Normals());
            Assert.Equal(TexCoords, geometry.TexCoords());
            Assert.Equal(new ushort[] { 0, 1, 2 }, geometry.Indices);
        }
        Assert.Empty(model.Lods[1]);
        Assert.Empty(model.Lods[3]);
        Assert.Contains("0xAABBCCDD: The drawable has no indexed triangle geometry", Assert.Single(file.DrawableIssues));
    }

    [Fact]
    public void KeepsTheDrawableInventoryWhenGeometryContainsAnInvalidIndex()
    {
        var file = OrbisParticleEffectsFile.Load(Fixture(float4: false, invalidIndex: true));
        Assert.Empty(file.Drawables);
        Assert.Equal(2, file.DrawableHashes.Count);
        Assert.Contains("0x12345678: The geometry contains an index outside its vertex buffer", file.DrawableIssues[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsMaterialSlotsAndResolvesEmbeddedDiffuseTextureReferences(bool drawableLocal)
    {
        var file = OrbisParticleEffectsFile.Load(Fixture(float4: false, material: new(drawableLocal)));
        var model = Assert.Single(file.Drawables);
        var geometry = Assert.Single(model.Lods[0]);
        Assert.Equal(1, geometry.ShaderIndex);
        Assert.Equal(2, model.Shaders.Count);
        Assert.Null(model.Shaders[0].DiffuseTexture);
        Assert.Equal("diffuse", model.Shaders[geometry.ShaderIndex].DiffuseTexture);
        Assert.Single(model.Shaders[1].Textures);
        var dictionary = drawableLocal ? model.EmbeddedTextures : file.Textures?.Dictionary;
        Assert.NotNull(dictionary);
        var texture = Assert.Single(dictionary.Textures);
        Assert.Equal("diffuse", texture.Name);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
    }

    [Fact]
    public void KeepsMeshWhenTheSamplerHashTableIsMalformed()
    {
        var file = OrbisParticleEffectsFile.Load(Fixture(float4: false, material: new(false, InvalidHashes: true)));
        var model = Assert.Single(file.Drawables);
        Assert.Single(model.Lods[0]);
        Assert.Null(model.Shaders[1].DiffuseTexture);
        Assert.Contains("material 1: The PlayStation 4 shader parameter table has inconsistent offsets or counts", file.DrawableIssues[0]);
    }

    [Theory]
    [InlineData("fixture.odr", false, "fixture")]
    [InlineData("fixture.ydr", false, "fixture")]
    [InlineData("fixture.odd", true, "0x12345678")]
    [InlineData("fixture.ydd", true, "0x12345678")]
    public void OpensOrbisDrawableResourcesWithTheirNativeRootAndMaterial(string fileName, bool dictionary, string expectedName)
    {
        var resource = Rsc7Resource.Load(Fixture(float4: dictionary, material: new(true)));
        var system = new byte[4096].AsSpan();
        resource.Virtual.AsSpan().CopyTo(system);
        // The same native gtaDrawable layout is rooted directly for ODR and through a pgDictionary64 for ODD.
        (dictionary ? system.Slice(0x80, 0x40) : system.Slice(0x100, 0x80)).CopyTo(system);
        if (dictionary)
            Quad(system[0xD8..], 0x50000800);
        var file = OrbisDrawableFile.Load(PackResource(system, resource.Physical, 165), fileName);
        var drawable = Assert.Single(file.Drawables);
        Assert.Equal(expectedName, drawable.Name);
        Assert.Equal(Positions, Assert.Single(drawable.Lods[0]).Positions());
        Assert.Equal(TexCoords, Assert.Single(drawable.Lods[2]).TexCoords());
        Assert.Equal("diffuse", drawable.Shaders[1].DiffuseTexture);
        Assert.Equal("diffuse", Assert.Single(drawable.EmbeddedTextures!.Textures).Name);
        if (dictionary)
            Assert.Contains("0xAABBCCDD: The drawable has no indexed triangle geometry", Assert.Single(file.Issues));
        else
            Assert.Empty(file.Issues);
    }

    [Fact]
    public void RefusesParticleOrTextDataOnTheStandaloneDrawableRoute()
    {
        Assert.Throws<InvalidDataException>(() => OrbisDrawableFile.Load(Fixture(float4: false), "fixture.odr"));
        Assert.Throws<InvalidDataException>(() => OrbisDrawableFile.Load("Version 110 12\n"u8.ToArray(), "fixture.odr"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrbisModelAppliesPackedOrFloat4WeightsToNativeBindTransforms(bool float4)
    {
        var file = OrbisDrawableFile.Load(SkinnedDrawableFixture(float4), "weighted.odr");

        Assert.Empty(file.Issues);
        var model = Assert.Single(file.Drawables);
        var geometry = Assert.Single(model.Lods[0]);
        Assert.True(geometry.HasPackedBoneWeights);
        Assert.Equal(new ushort[] { 1, 0 }, geometry.BonePalette.ToArray());
        Assert.Equal(new ushort[] { 0, 1, 2 }, geometry.Indices);
        Assert.Equal(TexCoords, geometry.TexCoords());
        Assert.Equal("diffuse", model.Shaders[geometry.ShaderIndex].DiffuseTexture);
        float weight = float4 ? 0.5f : 128f / 255;
        foreach (var (original, decoded) in Positions.Zip(geometry.Positions()))
        {
            var jointResult = new Vector3(-original.Y, original.X + 2, original.Z);
            Assert.Equal(Vector3.Lerp(original, jointResult, weight), decoded, new CloseVector());
        }
        Vector3 normal = Vector3.Normalize(new Vector3(1 - weight, weight, 0));
        Assert.All(geometry.Normals()!, actual => Assert.Equal(normal, actual, new CloseVector()));
    }

    [Fact]
    public void OrbisModelRejectsOutOfRangeWeightedJointSlots()
    {
        var file = OrbisDrawableFile.Load(SkinnedDrawableFixture(float4: true, invalidJoint: true), "weighted.odr");
        Assert.Empty(file.Drawables);
        Assert.Contains("outside its geometry palette", Assert.Single(file.Issues));
    }

    [Theory]
    [InlineData("shapes.odd")]
    [InlineData("shapes.ydd")]
    public void OrbisDrawableDictionaryAssociatesBoundsWithTheCorrectMember(string fileName)
    {
        var file = OrbisDrawableFile.Load(DrawableCollisionFixture(dictionary: true), fileName);

        Assert.Empty(file.Issues);
        Assert.Equal(2, file.Drawables.Count);
        var model = file.Drawables[0];
        Assert.Equal("0x12345678", model.Name);
        Assert.NotEmpty(model.Lods[0]);
        Assert.Equal(CollisionBoundType.Box, file.CollisionBounds[model].Type);
        var collisionOnly = file.Drawables[1];
        Assert.Equal("0xAABBCCDD", collisionOnly.Name);
        Assert.All(collisionOnly.Lods, Assert.Empty);
        var compound = file.CollisionBounds[collisionOnly];
        Assert.Equal(CollisionBoundType.Composite, compound.Type);
        var child = Assert.Single(compound.Children);
        Assert.Equal(new Vector3(1, 2, 3), child.Transform.Translation);
        Assert.Equal(CollisionBoundType.Sphere, child.Bound.Type);
        Assert.Equal(0.5f, child.Bound.SphereRadius);
    }

    [Fact]
    public void OrbisDrawableKeepsGeometryWhenStandaloneCollisionPointerIsInvalid()
    {
        var file = OrbisDrawableFile.Load(DrawableCollisionFixture(dictionary: false, invalidBound: true), "fixture.odr");

        Assert.NotEmpty(Assert.Single(file.Drawables).Lods[0]);
        Assert.Empty(file.CollisionBounds);
        Assert.StartsWith("fixture collision:", Assert.Single(file.Issues));
    }

    static byte[] DrawableCollisionFixture(bool dictionary, bool invalidBound = false)
    {
        const ulong systemBase = 0x50000000;
        var source = Rsc7Resource.Load(Fixture(float4: false, material: new(true)));
        byte[] system = new byte[4096];
        source.Virtual.CopyTo(system, 0);
        int drawableRoot = dictionary ? 0x100 : 0;
        if (dictionary)
        {
            source.Virtual.AsSpan(0x80, 0x40).CopyTo(system);
            Quad(system.AsSpan(0xD8), systemBase + 0x800);
        }
        else
        {
            source.Virtual.AsSpan(0x100, 0x70).CopyTo(system);
        }

        Quad(system.AsSpan(drawableRoot + 0xC8), systemBase + (invalidBound ? 0x1000UL : 0xA00UL));
        system[0xA10] = (byte)CollisionBoundType.Box;
        WriteVector(system.AsSpan(0xA20), new(2, 3, 4));
        WriteVector(system.AsSpan(0xA30), new(-2, -3, -4));
        Quad(system.AsSpan(0x8C8), systemBase + 0xB00);
        system[0xB10] = (byte)CollisionBoundType.Composite;
        WriteVector(system.AsSpan(0xB20), new(3, 4, 5));
        WriteVector(system.AsSpan(0xB30), new(-2, -2, -2));
        Quad(system.AsSpan(0xB70), systemBase + 0xC00);
        Quad(system.AsSpan(0xB78), systemBase + 0xC40);
        Half(system.AsSpan(0xBA0), 1);
        Half(system.AsSpan(0xBA2), 1);
        Quad(system.AsSpan(0xC00), systemBase + 0xD00);
        WriteVector(system.AsSpan(0xC40), Vector3.UnitX);
        WriteVector(system.AsSpan(0xC50), Vector3.UnitY);
        WriteVector(system.AsSpan(0xC60), Vector3.UnitZ);
        WriteVector(system.AsSpan(0xC70), new(1, 2, 3));
        Single(system.AsSpan(0xD14), 0.5f);
        WriteVector(system.AsSpan(0xD20), new(0.5f));
        WriteVector(system.AsSpan(0xD30), new(-0.5f));
        return PackResource(system, source.Physical, 165);
    }

    static byte[] SkinnedDrawableFixture(bool float4, bool invalidJoint = false)
    {
        const ulong systemBase = 0x50000000;
        var source = Rsc7Resource.Load(Fixture(float4: false, material: new(true)));
        byte[] system = new byte[4096];
        source.Virtual.CopyTo(system, 0);
        source.Virtual.AsSpan(0x100, 0x70).CopyTo(system);
        Quad(system.AsSpan(0x18), systemBase + 0x800);
        Quad(system.AsSpan(0x820), systemBase + 0x880);
        Quad(system.AsSpan(0x828), systemBase + 0xA00);
        Quad(system.AsSpan(0x838), systemBase + 0x940);
        Half(system.AsSpan(0x85E), 2);
        Single(system.AsSpan(0x88C), 1);
        WriteVector(system.AsSpan(0x890), Vector3.UnitX);
        Single(system.AsSpan(0x8D8), MathF.Sqrt(0.5f));
        Single(system.AsSpan(0x8DC), MathF.Sqrt(0.5f));
        WriteVector(system.AsSpan(0x8E0), new(0, 2, 0));
        Half(system.AsSpan(0x914), 0x1234);
        Half(system.AsSpan(0x940), ushort.MaxValue);
        Quad(system.AsSpan(0x3A8), systemBase + 0x980);
        Half(system.AsSpan(0x3B2), 2);
        Half(system.AsSpan(0x980), 1);

        for (int i = 0; i < 2; i++)
        {
            var inverse = system.AsSpan(0xA00 + i * 64);
            WriteVector(inverse, Vector3.UnitX);
            WriteVector(inverse[16..], Vector3.UnitY);
            WriteVector(inverse[32..], Vector3.UnitZ);
            WriteVector(inverse[48..], i == 0 ? -Vector3.UnitX : Vector3.UnitY);
            Single(inverse[60..], 1);
        }

        byte[] graphics = source.Physical;
        ushort stride = float4 ? (ushort)68 : (ushort)40;
        Half(system.AsSpan(0x3C8), stride);
        Word(system.AsSpan(0x480), 0x4F);
        Half(system.AsSpan(0x484), stride);
        system[0x486] = float4 ? (byte)1 : (byte)0;
        Quad(system.AsSpan(0x488), 0x6896 | 5UL << 24);
        for (int i = 0; i < Positions.Length; i++)
        {
            var row = graphics.AsSpan(i * stride, stride);
            row.Clear();
            WriteVector(row, Positions[i]);
            WriteVector(row[(float4 ? 16 : 20)..], Vector3.UnitX);
            Single(row[32..], TexCoords[i].X);
            Single(row[36..], TexCoords[i].Y);
            if (float4)
            {
                Single(row[48..], 0.5f);
                Single(row[52..], 0.5f);
                row[64] = invalidJoint ? (byte)4 : (byte)0;
                row[65] = 1;
            }
            else
            {
                row[12] = 128;
                row[13] = 127;
                row[17] = 1;
            }
        }
        return PackResource(system, graphics, 165);
    }

    [Fact]
    public void ReadsAnOrbisFragmentWithTexturedRootAndBonePlacedChildren()
    {
        var file = OrbisFragmentFile.Load(FragmentFixture(), "fixture.oft");

        Assert.Empty(file.Issues);
        Assert.Equal("fixture", file.Drawable.Name);
        Assert.Equal("diffuse", file.Drawable.Shaders[1].DiffuseTexture);
        Assert.Equal(Positions, Assert.Single(file.Drawable.Lods[0]).Positions());
        var part = Assert.Single(file.Drawable.Parts);
        Assert.Equal("door", part.BoneName);
        Assert.Equal(0, part.SourceIndex);
        Assert.Equal(Positions, Assert.Single(part.Drawable.Lods[0]).Positions());
        Assert.Equal(new Vector3(1, 5, 0), Vector3.Transform(Vector3.Zero, part.Transform), new CloseVector());
        Assert.Equal(new Vector3(1, 6, 0), Vector3.Transform(Vector3.UnitX, part.Transform), new CloseVector());
    }

    [Fact]
    public void KeepsTheOrbisFragmentRootWhenAChildHasAnUnresolvedBoneOrInvalidModel()
    {
        var file = OrbisFragmentFile.Load(FragmentFixture(invalidChildren: true), "fixture.yft");

        Assert.Equal(Positions, Assert.Single(file.Drawable.Lods[0]).Positions());
        Assert.Single(file.Drawable.Parts);
        Assert.Collection(file.Issues,
            issue => Assert.Contains("Child 2: fragment bone 0xBEEF is unavailable", issue),
            issue => Assert.StartsWith("Physics LOD 1: Child 3:", issue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OrbisFragmentKeepsNativePhysicsLodSlotsAndTheirSeparateChildren(bool firstLodPresent)
    {
        var source = Rsc7Resource.Load(FragmentFixture());
        byte[] system = new byte[8192];
        source.Virtual.CopyTo(system, 0);
        const ulong systemBase = 0x50000000;
        if (!firstLodPresent)
            Quad(system.AsSpan(0x810), ulong.MaxValue);
        Quad(system.AsSpan(0x818), systemBase + 0x1FFF);
        Quad(system.AsSpan(0x820), systemBase + 0x1080);
        Quad(system.AsSpan(0x1150), systemBase + 0x1200);
        system[0x119D] = 1;
        Quad(system.AsSpan(0x1200), systemBase + 0x1220);
        Quad(system.AsSpan(0x12C0), systemBase + 0xB00);
        Quad(system.AsSpan(0x12C8), systemBase + 0x100);
        Quad(system.AsSpan(0xEB8), systemBase + 0xF40);
        "root\0"u8.CopyTo(system.AsSpan(0xF40));

        var file = OrbisFragmentFile.Load(PackResource(system, source.Physical, 162), "levels.oft");
        Assert.Equal(firstLodPresent ? new[] { 1, 3 } : new[] { 3 }, file.PhysicsLods.Select(level => level.Number));
        Assert.StartsWith("Physics LOD 2:", Assert.Single(file.Issues));
        if (firstLodPresent)
        {
            Assert.Equal("door", Assert.Single(file.PhysicsLods[0].Parts).BoneName);
            Assert.Empty(file.PhysicsLods[0].DamagedParts);
        }
        var last = file.PhysicsLods[^1];
        var lastPart = Assert.Single(last.Parts);
        Assert.Equal("root", lastPart.BoneName);
        Assert.Equal(new Vector3(1, 2, 0), lastPart.Transform.Translation);
        Assert.Equal(lastPart.SourceIndex, Assert.Single(last.DamagedParts).SourceIndex);
        Assert.Same(file.PhysicsLods[0].Parts[0], Assert.Single(file.Drawable.Parts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrbisFragmentPreservesGroupParentsAndPrefersStreamedGroupNames(bool invalidStreamedName)
    {
        var source = Rsc7Resource.Load(FragmentFixture());
        byte[] system = new byte[8192];
        source.Virtual.CopyTo(system, 0);
        const ulong systemBase = 0x50000000;
        system[0x95A] = 3;
        Quad(system.AsSpan(0x900), systemBase + 0x1020);
        Quad(system.AsSpan(0x908), systemBase + 0x1000);
        Quad(system.AsSpan(0x1000), systemBase + 0x1080);
        Quad(system.AsSpan(0x1008), systemBase + 0x1180);
        Quad(system.AsSpan(0x1028), systemBase + (invalidStreamedName ? 0x2000UL : 0x1280UL));
        system[0x10CD] = byte.MaxValue;
        system[0x11CD] = 0;
        "  Front  "u8.CopyTo(system.AsSpan(0x1100));
        "Side"u8.CopyTo(system.AsSpan(0x1200));
        "Side assembly\0"u8.CopyTo(system.AsSpan(0x1280));
        system[0x990] = 1;
        system[0x991] = 0xEE;
        Quad(system.AsSpan(0xA28), systemBase + 0x100);

        var file = OrbisFragmentFile.Load(PackResource(system, source.Physical, 162), "groups.oft");
        var level = Assert.Single(file.PhysicsLods);
        Assert.Equal(level.Groups, file.Drawable.FragmentGroups);
        Assert.Equal(new DrawableFragmentGroup[] { new("Front", -1), new(invalidStreamedName ? "Side" : "Side assembly", 0), new("", -1) },
            level.Groups);
        Assert.Equal(1, Assert.Single(level.Parts).GroupIndex);
        Assert.Equal(1, Assert.Single(level.DamagedParts).GroupIndex);
        if (invalidStreamedName)
            Assert.StartsWith("Physics LOD 1: Group 2:", Assert.Single(file.Issues));
        else
            Assert.Empty(file.Issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrbisFragmentLoadsNativeChildBoundsWithSeparateDamageTransforms(bool invalidDamageBound)
    {
        var source = Rsc7Resource.Load(FragmentFixture());
        byte[] system = new byte[8192];
        source.Virtual.CopyTo(system, 0);
        const ulong systemBase = 0x50000000;
        system.AsSpan(0xB00, 0x70).CopyTo(system.AsSpan(0x1200));
        Quad(system.AsSpan(0xA28), systemBase + 0x1200);
        WriteTransform(system.AsSpan(0xBB0), new(2, 0, 3));
        WriteTransform(system.AsSpan(0x12B0), new(0, 3, 0));
        // Bounds store three-float rows with padding, including the translation row.
        Single(system.AsSpan(0xBBC), float.NaN);
        Single(system.AsSpan(0xBEC), float.NaN);
        Quad(system.AsSpan(0xBF0), systemBase + 0x1500);
        Quad(system.AsSpan(0x12F0), systemBase + (invalidDamageBound ? 0x2000UL : 0x1680UL));

        system[0x1510] = (byte)CollisionBoundType.Composite;
        WriteVector(system.AsSpan(0x1520), new(4, 4, 4));
        WriteVector(system.AsSpan(0x1530), new(-2, -2, -2));
        Quad(system.AsSpan(0x1570), systemBase + 0x1700);
        Quad(system.AsSpan(0x1578), systemBase + 0x1720);
        Half(system.AsSpan(0x15A0), 2);
        Half(system.AsSpan(0x15A2), 2);
        Quad(system.AsSpan(0x1700), systemBase + 0x1600);
        Quad(system.AsSpan(0x1708), systemBase + 0x1680);
        WriteTransform(system.AsSpan(0x1720), new(0, 1, 0));
        WriteTransform(system.AsSpan(0x1760), new(0, 0, 2));
        Single(system.AsSpan(0x1614), 0.75f);
        WriteVector(system.AsSpan(0x1620), new(0.75f));
        WriteVector(system.AsSpan(0x1630), new(-0.75f));
        system[0x1690] = (byte)CollisionBoundType.Box;
        WriteVector(system.AsSpan(0x16A0), new(1, 2, 3));
        WriteVector(system.AsSpan(0x16B0), new(-1, -2, -3));

        var file = OrbisFragmentFile.Load(PackResource(system, source.Physical, 162), "collision.oft");
        var level = Assert.Single(file.PhysicsLods);
        var intact = Assert.Single(level.Collisions);
        Assert.Equal(0, intact.SourceIndex);
        Assert.Equal(CollisionBoundType.Composite, intact.Bound.Type);
        Assert.Equal(CollisionBoundType.Sphere, intact.Bound.Children[0].Bound.Type);
        Assert.Equal(0.75f, intact.Bound.Children[0].Bound.SphereRadius);
        Assert.Equal(CollisionBoundType.Box, intact.Bound.Children[1].Bound.Type);
        Assert.Equal(new Vector3(0, 0, 2), intact.Bound.Children[1].Transform.Translation);
        Assert.Equal(new Vector3(1, 7, 3), intact.Transform.Translation, new CloseVector());
        Assert.Equal(new Vector3(1, 8, 3), Vector3.Transform(Vector3.UnitX, intact.Transform), new CloseVector());
        Assert.Equal(1, intact.Transform.M44);
        if (invalidDamageBound)
        {
            Assert.Empty(level.DamagedCollisions);
            Assert.Single(level.DamagedParts);
            Assert.StartsWith("Physics LOD 1: Child 1 (damaged) collision:", Assert.Single(file.Issues));
        }
        else
        {
            var damaged = Assert.Single(level.DamagedCollisions);
            Assert.Equal(intact.SourceIndex, damaged.SourceIndex);
            Assert.Equal(CollisionBoundType.Box, damaged.Bound.Type);
            Assert.Equal(new Vector3(-2, 5, 0), damaged.Transform.Translation, new CloseVector());
            Assert.Empty(file.Issues);
        }

        static void WriteTransform(Span<byte> transform, Vector3 translation)
        {
            WriteVector(transform, Vector3.UnitX);
            WriteVector(transform[16..], Vector3.UnitY);
            WriteVector(transform[32..], Vector3.UnitZ);
            WriteVector(transform[48..], translation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrbisFragmentSelectsTheIndexedDamageRootAndMatchesEachDamageChildToItsNormalRecord(bool invalidDamage)
    {
        var source = Rsc7Resource.Load(FragmentFixture());
        byte[] system = new byte[8192];
        source.Virtual.CopyTo(system, 0);
        const ulong systemBase = 0x50000000;
        const ulong graphicsBase = 0x60000000;
        Quad(system.AsSpan(0x38), systemBase + 0x1000);
        Word(system.AsSpan(0x48), 2);
        Word(system.AsSpan(0x4C), 1);
        Quad(system.AsSpan(0x1000), systemBase + 0x100);
        Quad(system.AsSpan(0x1008), invalidDamage ? systemBase + 0x1FFF : systemBase + 0x1100);
        Quad(system.AsSpan(0xA28), systemBase + 0x1100);
        system.AsSpan(0x100, 0x70).CopyTo(system.AsSpan(0x1100));
        Quad(system.AsSpan(0x1150), systemBase + 0x1200);
        WritePointerArray(system.AsSpan(0x1200), systemBase + 0x1220);
        Quad(system.AsSpan(0x1220), systemBase + 0x1240);
        WritePointerArray(system.AsSpan(0x1248), systemBase + 0x1280);
        Quad(system.AsSpan(0x1280), systemBase + 0x1300);
        system.AsSpan(0x340, 0x64).CopyTo(system.AsSpan(0x1300));
        Quad(system.AsSpan(0x1338), systemBase + 0x1380);
        Word(system.AsSpan(0x1388), 3);
        Quad(system.AsSpan(0x1390), graphicsBase + 0x1C6);

        var file = OrbisFragmentFile.Load(PackResource(system, source.Physical, 162), "fixture.oft");
        var normalPart = Assert.Single(file.Drawable.Parts);
        var damagedPart = Assert.Single(file.Drawable.DamagedParts);
        Assert.Equal(normalPart.SourceIndex, damagedPart.SourceIndex);
        Assert.Equal(normalPart.BoneName, damagedPart.BoneName);
        Assert.Equal(normalPart.Transform, damagedPart.Transform);
        Assert.Equal(new ushort[] { 0, 1, 2 }, Assert.Single(normalPart.Drawable.Lods[0]).Indices);
        Assert.Equal(new ushort[] { 1, 3, 2 }, Assert.Single(damagedPart.Drawable.Lods[0]).Indices);
        if (invalidDamage)
        {
            Assert.Null(file.Drawable.DamagedDrawable);
            Assert.StartsWith("Damaged root:", Assert.Single(file.Issues));
        }
        else
        {
            Assert.Empty(file.Issues);
            Assert.Equal("fixture (damaged)", file.Drawable.DamagedDrawable!.Name);
            Assert.Equal(new ushort[] { 1, 3, 2 }, Assert.Single(file.Drawable.DamagedDrawable.Lods[0]).Indices);
        }
    }

    sealed class CloseVector : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-9;
        public int GetHashCode(Vector3 vector) => 0;
    }

    static byte[] FragmentFixture(bool invalidChildren = false)
    {
        const ulong systemBase = 0x50000000;
        var source = Rsc7Resource.Load(Fixture(float4: false, material: new(true)));
        byte[] system = new byte[4096];
        source.Virtual.AsSpan().CopyTo(system);
        system.AsSpan(0, 0x100).Clear();
        Quad(system.AsSpan(0x30), systemBase + 0x100);
        Quad(system.AsSpan(0xF0), systemBase + 0x800);
        Quad(system.AsSpan(0x810), systemBase + 0x840);
        Quad(system.AsSpan(0x910), systemBase + 0x960);
        system[0x95D] = invalidChildren ? (byte)3 : (byte)1;
        Quad(system.AsSpan(0x960), systemBase + 0x980);
        Half(system.AsSpan(0x992), 0x1234);
        Quad(system.AsSpan(0xA20), systemBase + 0xB00);
        if (invalidChildren)
        {
            Quad(system.AsSpan(0x968), systemBase + 0xC00);
            Half(system.AsSpan(0xC12), 0xBEEF);
            Quad(system.AsSpan(0xCA0), systemBase + 0xB00);
            Quad(system.AsSpan(0x970), systemBase + 0xD00);
            Half(system.AsSpan(0xD12), 0x1234);
            Quad(system.AsSpan(0xDA0), systemBase + 0xFF0);
        }
        system.AsSpan(0x100, 0x70).CopyTo(system.AsSpan(0xB00));
        Quad(system.AsSpan(0x118), systemBase + 0xE00);
        Quad(system.AsSpan(0xE20), systemBase + 0xE80);
        Quad(system.AsSpan(0xE38), systemBase + 0xF28);
        Half(system.AsSpan(0xE5E), 2);
        Single(system.AsSpan(0xE88), MathF.Sqrt(0.5f));
        Single(system.AsSpan(0xE8C), MathF.Sqrt(0.5f));
        WriteVector(system.AsSpan(0xE90), new(1, 2, 0));
        Single(system.AsSpan(0xEDC), 1);
        WriteVector(system.AsSpan(0xEE0), new(3, 0, 0));
        Quad(system.AsSpan(0xF08), systemBase + 0xF30);
        Half(system.AsSpan(0xF14), 0x1234);
        Half(system.AsSpan(0xF28), ushort.MaxValue);
        "door\0"u8.CopyTo(system.AsSpan(0xF30));
        return PackResource(system, source.Physical, OrbisFragmentFile.ResourceVersion);
    }

    sealed record Material(bool DrawableLocal, bool InvalidHashes = false);

    static byte[] Fixture(bool float4, bool invalidIndex = false, Material? material = null)
    {
        const ulong systemBase = 0x50000000;
        const ulong graphicsBase = 0x60000000;
        byte[] system = new byte[2048];
        byte[] graphics = new byte[512];
        Quad(system.AsSpan(0x30), systemBase + 0x80);
        Quad(system.AsSpan(0xA0), systemBase + 0xC0);
        Half(system.AsSpan(0xA8), 2);
        Half(system.AsSpan(0xAA), 2);
        Quad(system.AsSpan(0xB0), systemBase + 0xD0);
        Half(system.AsSpan(0xB8), 2);
        Half(system.AsSpan(0xBA), 2);
        Word(system.AsSpan(0xC0), 0x12345678);
        Word(system.AsSpan(0xC4), 0xAABBCCDD);
        Quad(system.AsSpan(0xD0), systemBase + 0x100);
        Quad(system.AsSpan(0xD8), systemBase + 0x180);

        WriteVector(system.AsSpan(0x130), new(-1, -1, 0));
        WriteVector(system.AsSpan(0x140), Vector3.One);
        Quad(system.AsSpan(0x150), systemBase + 0x200);
        Quad(system.AsSpan(0x160), systemBase + 0x240);
        Quad(system.AsSpan(0x198), systemBase + 0x680);
        WritePointerArray(system.AsSpan(0x200), systemBase + 0x220);
        Quad(system.AsSpan(0x220), systemBase + 0x280);
        WritePointerArray(system.AsSpan(0x240), systemBase + 0x260);
        Quad(system.AsSpan(0x260), systemBase + 0x2C0);
        WritePointerArray(system.AsSpan(0x288), systemBase + 0x310);
        WritePointerArray(system.AsSpan(0x2C8), systemBase + 0x320);
        Quad(system.AsSpan(0x310), systemBase + 0x340);
        Quad(system.AsSpan(0x320), systemBase + 0x340);

        Quad(system.AsSpan(0x358), systemBase + 0x3C0);
        Quad(system.AsSpan(0x378), systemBase + 0x440);
        Word(system.AsSpan(0x39C), 1);
        system[0x3A2] = 3;
        ushort stride = float4 ? (ushort)84 : (ushort)32;
        Half(system.AsSpan(0x3C8), stride);
        Word(system.AsSpan(0x3D8), (uint)Positions.Length);
        Quad(system.AsSpan(0x3E0), graphicsBase);
        Quad(system.AsSpan(0x3F0), systemBase + 0x480);
        Word(system.AsSpan(0x448), 6);
        Quad(system.AsSpan(0x450), graphicsBase + 0x1C0);

        // Native declaration kind 1 places float4 position, normal, binormal, tangent and UV before packed color.
        Word(system.AsSpan(0x480), float4 ? 0x14059u : 0x49u);
        Half(system.AsSpan(0x484), stride);
        system[0x486] = float4 ? (byte)1 : (byte)0;
        Quad(system.AsSpan(0x488), 6 | 6UL << 12 | 5UL << 24);
        for (int i = 0; i < Positions.Length; i++)
        {
            Span<byte> vertex = graphics.AsSpan(i * stride, stride);
            WriteVector(vertex, Positions[i]);
            WriteVector(vertex[(float4 ? 16 : 12)..], Vector3.UnitZ);
            if (float4)
            {
                WriteVector(vertex[32..], Vector3.UnitY);
                WriteVector(vertex[48..], Vector3.UnitX);
            }
            int texCoord = float4 ? 64 : 24;
            Single(vertex[texCoord..], TexCoords[i].X);
            Single(vertex[(texCoord + 4)..], TexCoords[i].Y);
        }
        ushort[] indices = [0, 1, invalidIndex ? (ushort)4 : (ushort)2, 1, 3, 2];
        for (int i = 0; i < indices.Length; i++)
            Half(graphics.AsSpan(0x1C0 + 2 * i), indices[i]);
        if (material != null)
            WriteMaterials(system, graphics, material);

        return PackResource(system, graphics, 68);
    }

    static byte[] PackResource(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, uint version)
    {
        using var file = new MemoryStream();
        byte[] header = new byte[16];
        "RSC7"u8.CopyTo(header);
        Word(header.AsSpan(4), version);
        uint systemPages = system.Length switch
        {
            2048 => 0x02000000u,
            4096 => 0x01000000u,
            8192 => 0x00020000u,
            _ => throw new ArgumentOutOfRangeException(nameof(system)),
        };
        Word(header.AsSpan(8), (version & 0xF0u) << 24 | systemPages);
        Word(header.AsSpan(12), (version & 0xFu) << 28 | 0x08000000);
        file.Write(header);
        using (var deflate = new DeflateStream(file, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(system);
            deflate.Write(graphics);
        }
        return file.ToArray();
    }

    static void WriteMaterials(Span<byte> system, Span<byte> graphics, Material material)
    {
        const ulong systemBase = 0x50000000;
        const ulong graphicsBase = 0x60000000;
        Quad(system[0x110..], systemBase + 0x4A0);
        Quad(system[(material.DrawableLocal ? 0x4A8 : 0x20)..], systemBase + 0x600);
        Quad(system[0x4B0..], systemBase + 0x4C0);
        Half(system[0x4B8..], 2);
        Half(system[0x4BA..], 2);
        Quad(system[0x4C8..], systemBase + 0x4D0);
        Quad(system[0x2A0..], systemBase + 0x550);
        Quad(system[0x2E0..], systemBase + 0x550);
        Half(system[0x550..], 1);

        // Each on-disk 16-byte sampler record carries a texture pointer at +8.
        Quad(system[0x4D0..], systemBase + 0x510);
        system[0x4E0] = 2;
        Half(system[0x4E4..], material.InvalidHashes ? (ushort)0 : (ushort)0x20);
        system[0x4F7] = 2;
        Quad(system[0x518..], systemBase + 0x5B0);
        Quad(system[0x528..], systemBase + 0x560);
        Word(system[0x530..], GtaHash.Joaat("BumpSampler"));
        Word(system[0x534..], DrawableShader.DiffuseSampler);
        Quad(system[0x588..], systemBase + 0x5A0);
        Quad(system[0x5D8..], systemBase + 0x5E0);
        "diffuse"u8.CopyTo(system[0x5A0..]);
        "decoy"u8.CopyTo(system[0x5E0..]);

        WritePointerArray(system[0x620..], systemBase + 0x640);
        WritePointerArray(system[0x630..], systemBase + 0x648);
        Word(system[0x640..], GtaHash.Joaat("diffuse"));
        Quad(system[0x648..], systemBase + 0x660);
        system[0x670] = 71;
        system[0x671] = 1;
        Half(system[0x678..], 4);
        Half(system[0x67A..], 4);
        Quad(system[0x688..], systemBase + 0x5A0);
        Quad(system[0x6A8..], graphicsBase + 0x180);
        Word(system[0x6B0..], 8);
        Quad(system[0x6B8..], systemBase + 0x700);
        Half(system[0x700..], 8);
        Half(graphics[0x180..], 0xF800);
    }

    static void WritePointerArray(Span<byte> bytes, ulong items)
    {
        Quad(bytes, items);
        Half(bytes[8..], 1);
        Half(bytes[10..], 1);
    }

    static void WriteVector(Span<byte> bytes, Vector3 value)
    {
        Single(bytes, value.X);
        Single(bytes[4..], value.Y);
        Single(bytes[8..], value.Z);
    }

    static void Single(Span<byte> bytes, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
    static void Word(Span<byte> bytes, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    static void Half(Span<byte> bytes, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
    static void Quad(Span<byte> bytes, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
}
