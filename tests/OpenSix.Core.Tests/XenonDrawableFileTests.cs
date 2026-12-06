using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public sealed class XenonDrawableFileTests
{
    const uint Base = 0x50000000;

    [Theory]
    [InlineData("detail.xdr", false, false)]
    [InlineData("detail.ydr", false, true)]
    [InlineData("detail.xdd", true, false)]
    [InlineData("detail.ydd", true, true)]
    public void ReadsXenonStaticStreamsMaterialsAndCollision(string name, bool dictionary, bool packedNormal)
    {
        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(Fixture(dictionary, packedNormal)), name);
        Assert.Empty(file.Issues);
        Assert.Empty(file.Collision.Issues);
        var drawable = Assert.Single(file.Drawables);
        Assert.Equal(dictionary ? "0xFDABC123" : "detail", drawable.Name);
        Assert.Equal(dictionary ? 0xFDABC123u : 0u, Assert.Single(file.Collision.Entries).Hash);
        Assert.Equal(new Vector3(-1, 0.5f, 1), drawable.BoundsMin);
        Assert.Equal(new Vector3(2, 2, 3), drawable.BoundsMax);
        Assert.Empty(drawable.Lods[0]);
        var mesh = Assert.Single(drawable.Lods[2]);
        Assert.Equal(1, mesh.ShaderIndex);
        Assert.Empty(drawable.Shaders[0].Textures);
        Assert.Equal("red_tile", drawable.Shaders[mesh.ShaderIndex].DiffuseTexture);
        Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.Indices);
        Assert.Equal(new Vector3(-1, 0.5f, 1), mesh.Positions()[0]);
        Assert.Equal(new Vector3(0, -1, 1), mesh.Normals()![0]);
        Assert.Equal(new Vector2(0.25f, 0.75f), mesh.TexCoords()![0]);
        Assert.True(mesh.LayoutMatchesStride());
    }

    [Fact]
    public void KeepsValidBuffersAndCollisionWhenAnotherBufferHasInvalidIndices()
    {
        byte[] system = Fixture(dictionary: false, packedNormal: false);
        Word(system.AsSpan(0x2B0), Base + 0x300);
        Word(system.AsSpan(0x2C0), Base + 0x340);
        Word(system.AsSpan(0x2B4), uint.MaxValue);
        Word(system.AsSpan(0x2C4), uint.MaxValue);
        Half(system.AsSpan(0x346), 3);
        Word(system.AsSpan(0x348), Base + 0x510);
        Half(system.AsSpan(0x510), 3);

        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system), "detail.xdr");

        Assert.Single(Assert.Single(file.Drawables).Lods[2]);
        Assert.Single(file.Collision.Entries);
        Assert.Contains("buffer 2: An Xbox 360 triangle index exceeds the vertex count", Assert.Single(file.Issues));
    }

    [Fact]
    public void ReportsUnrecognizedVertexFieldsAndPreservesTheCollision()
    {
        var system = Fixture(dictionary: false, packedNormal: false);
        BinaryPrimitives.WriteUInt64BigEndian(system.AsSpan(0x368), 0x0508600Ful);

        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system), "detail.xdr");

        Assert.Empty(file.Drawables);
        Assert.Single(file.Collision.Entries);
        Assert.Contains("Unknown Xbox 360 vertex field type 15", Assert.Single(file.Issues));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvesEmbeddedShaderTexturesAtSerializedOffsets(bool dictionary)
    {
        byte[] system = Fixture(dictionary, packedNormal: false);
        byte[] graphics = new byte[512];
        Word(system.AsSpan(0x104), Base + 0x520);
        Word(system.AsSpan(0x530), Base + 0x540);
        Half(system.AsSpan(0x534), 1);
        Half(system.AsSpan(0x536), 1);
        Word(system.AsSpan(0x538), Base + 0x550);
        Half(system.AsSpan(0x53C), 1);
        Half(system.AsSpan(0x53E), 1);
        Word(system.AsSpan(0x540), 0xDABC4321);
        Word(system.AsSpan(0x550), Base + 0x560);
        Word(system.AsSpan(0x580), Base + 0x200);
        Word(system.AsSpan(0x594), Base + 0x5A0);
        Half(system.AsSpan(0x598), 4);
        Half(system.AsSpan(0x59A), 4);
        Word(system.AsSpan(0x5C0), 1u << 22);
        Word(system.AsSpan(0x5C4), 0x60000052);
        Word(system.AsSpan(0x5D4), 0x200);
        new byte[] { 0xF8, 0, 0x07, 0xE0, 0, 0, 0, 0 }.CopyTo(graphics, 0);
        // The shader may point directly to the same dictionary member.
        Word(system.AsSpan(0x184), Base + 0x560);

        var result = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system, graphics), dictionary ? "detail.xdd" : "detail.xdr");

        Assert.Empty(result.Issues);
        var drawable = Assert.Single(result.Drawables);
        var embedded = Assert.Single(drawable.EmbeddedTextures!.Textures);
        Assert.Equal(drawable.Shaders[1].DiffuseTexture, embedded.Name);
        Assert.Equal(TextureFormat.DXT1, embedded.Format);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(embedded, 0)[..4]);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ReadsIndependentXenonParticleTextureAndDrawableDictionaries(bool badTextures, bool badDrawables, bool badMember)
    {
        byte[] system = Fixture(dictionary: true, packedNormal: true);
        Array.Resize(ref system, 4096);
        byte[] graphics = new byte[512];
        system.AsSpan(0, 0x20).CopyTo(system.AsSpan(0x800));
        system.AsSpan(0, 0x20).Clear();
        Point(8, 0x90);
        "effect_list\0"u8.CopyTo(system.AsSpan(0x90));
        Point(0x10, badTextures ? 0x1000u : 0x520u);
        Point(0x18, badDrawables ? 0x1000u : 0x800u);
        Point(0x530, 0x540);
        Point(0x538, 0x550);
        Half(system.AsSpan(0x534), 1);
        Half(system.AsSpan(0x536), 1);
        Half(system.AsSpan(0x53C), 1);
        Half(system.AsSpan(0x53E), 1);
        Word(system.AsSpan(0x540), 0x12345678);
        Point(0x550, 0x560);
        Point(0x580, 0x200);
        Point(0x594, 0x5A0);
        Half(system.AsSpan(0x598), 4);
        Half(system.AsSpan(0x59A), 4);
        Word(system.AsSpan(0x5C0), 1u << 22);
        Word(system.AsSpan(0x5C4), 0x60000052);
        Word(system.AsSpan(0x5D4), 0x200);
        new byte[] { 0xF8, 0, 0x07, 0xE0, 0, 0, 0, 0 }.CopyTo(graphics, 0);
        if (badMember)
        {
            Point(0x810, 0x840);
            Point(0x818, 0x848);
            foreach (int offset in new[] { 0x814, 0x816, 0x81C, 0x81E })
                Half(system.AsSpan(offset), 2);
            Word(system.AsSpan(0x840), 0xFDABC123);
            Word(system.AsSpan(0x844), 0xAABBCCDD);
            Point(0x848, 0x600);
            Point(0x84C, 0x1000);
        }
        byte[] file = XenonDrawableBoundsTests.Pack(system, graphics);
        Word(file.AsSpan(4), XenonParticleEffectsFile.ResourceVersion);
        Word(file.AsSpan(8), 0x41000000);

        var effects = XenonParticleEffectsFile.Load(file, hash => hash == 0xFDABC123 ? "particle_model" : null);

        Assert.Equal("effect_list", effects.Name);
        if (badTextures)
        {
            Assert.Null(effects.Textures);
            Assert.StartsWith("Particle textures: The console texture dictionary", Assert.Single(effects.Issues), StringComparison.Ordinal);
        }
        else
        {
            var texture = Assert.Single(effects.Textures!.Dictionary.Textures);
            Assert.Equal("red_tile", texture.Name);
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, BcDecoder.DecodeToBgra(texture, 0)[..4]);
        }
        if (badDrawables)
        {
            Assert.Empty(effects.DrawableHashes);
            Assert.Empty(effects.Drawables);
            Assert.Contains("Particle drawables: Invalid resource pointer", Assert.Single(effects.Issues));
        }
        else
        {
            uint[] hashes = badMember ? [0xFDABC123, 0xAABBCCDD] : [0xFDABC123];
            Assert.Equal(hashes, effects.DrawableHashes);
            var drawable = Assert.Single(effects.Drawables);
            Assert.Equal("particle_model", drawable.Name);
            var mesh = Assert.Single(drawable.Lods[2]);
            Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.Indices);
            Assert.Equal(new Vector3(-1, 0.5f, 1), mesh.Positions()[0]);
            Assert.Equal("red_tile", drawable.Shaders[mesh.ShaderIndex].DiffuseTexture);
            if (badMember)
                Assert.Contains("0xAABBCCDD: Invalid resource pointer", Assert.Single(effects.Issues));
            else if (!badTextures)
                Assert.Empty(effects.Issues);
        }

        void Point(int offset, uint destination) => Word(system.AsSpan(offset), Base + destination);
    }

    [Fact]
    public void RetainsShaderAndMeshWhenTheEmbeddedDictionaryIsInvalid()
    {
        byte[] system = Fixture(dictionary: false, packedNormal: false);
        Word(system.AsSpan(0x104), Base + 0x810);

        var result = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system), "detail.xdr");

        Assert.Contains("embedded textures", Assert.Single(result.Issues));
        var drawable = Assert.Single(result.Drawables);
        Assert.Null(drawable.EmbeddedTextures);
        Assert.Equal("red_tile", drawable.Shaders[1].DiffuseTexture);
        Assert.Single(drawable.Lods[2]);
    }

    [Theory]
    [InlineData("weighted.xdr", false)]
    [InlineData("weighted.xdd", true)]
    public void WeightsXenonGeometryUsingNativeBonePaletteAndBindMatrices(string name, bool dictionary)
    {
        var (system, graphics) = SkinnedFixture(dictionary);
        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system, graphics), name);

        Assert.Empty(file.Issues);
        var drawable = Assert.Single(file.Drawables);
        var skeleton = Assert.IsType<Skeleton>(drawable.Skeleton);
        Assert.Equal(("leaf", 1), (skeleton.Bones[1].Name, (int)skeleton.Bones[1].Tag));
        Assert.Equal(2, skeleton.Bones[1].Parent);
        Assert.True(Vector3.Distance(new(6, 1, 0), skeleton.Bones[1].Global.Translation) < 0.0001f);
        var mesh = Assert.Single(drawable.Lods[2]);
        Assert.True(mesh.LayoutMatchesStride());
        Assert.True(mesh.HasPackedBoneWeights);
        Assert.Null(mesh.RigidBoneIndex);
        Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.BonePalette.ToArray());
        Assert.Equal(new byte[] { 80, 64, 40, 71 }, mesh.Vertices[12..16]);
        Assert.Equal(new byte[] { 0, 1, 2, 2 }, mesh.Vertices[16..20]);
        var positions = mesh.Positions();
        Assert.True(Vector3.Distance(new(1769f / 255, 541f / 255, 0), positions[0]) < 0.0001f);
        Assert.True(Vector3.Distance(new(6, 1, 0), positions[1]) < 0.0001f);
        Assert.Equal(new Vector3(-1, -2, 1), positions[2]);
        Assert.True(Vector3.Distance(Vector3.UnitY, mesh.Normals()![0]) < 0.0001f);
        Assert.Equal(Vector3.UnitX, mesh.Normals()![2]);
        Assert.Equal(new Vector2(0.25f, 0.75f), mesh.TexCoords()![0]);
        Assert.Single(file.Collision.Entries);
    }

    [Fact]
    public void ReportsABadJointIndexWithoutDiscardingTheCollision()
    {
        var (system, graphics) = SkinnedFixture(dictionary: false);
        system[0x411] = 8;

        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system, graphics), "weighted.xdr");

        Assert.Empty(file.Drawables);
        Assert.Single(file.Collision.Entries);
        Assert.Contains("joint outside its geometry palette", Assert.Single(file.Issues));
    }

    [Fact]
    public void ReportsACyclicSkeletonAndStillRendersTheSourceVertices()
    {
        var (system, graphics) = SkinnedFixture(dictionary: false);
        Half(system.AsSpan(0x4D4), 1);

        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system, graphics), "weighted.xdr");

        Assert.Contains("bone hierarchy contains a cycle", Assert.Single(file.Issues));
        var mesh = Assert.Single(Assert.Single(file.Drawables).Lods[2]);
        Assert.False(mesh.HasPackedBoneWeights);
        Assert.Equal(new Vector3(2, 0, 0), mesh.Positions()[0]);
        Assert.Single(file.Collision.Entries);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(254, false)]
    [InlineData(255, false)]
    public void PlacesUnskinnedMeshesAtTheirBoneWithoutTheInverseBind(byte rigidBone, bool attached)
    {
        var (system, graphics) = SkinnedFixture(dictionary: false);
        system[0x255] = 0;
        system[0x257] = rigidBone;

        var file = XenonDrawableFile.Load(XenonDrawableBoundsTests.Pack(system, graphics), "attachment.xdr");

        Assert.Empty(file.Issues);
        var mesh = Assert.Single(Assert.Single(file.Drawables).Lods[2]);
        Assert.Equal(attached ? (int?)rigidBone : null, mesh.RigidBoneIndex);
        Assert.False(mesh.HasPackedBoneWeights);
        var expected = attached ? new Vector3(6, 3, 0) : new Vector3(2, 0, 0);
        Assert.True(Vector3.Distance(expected, mesh.Positions()[0]) < 0.0001f);
        Assert.True(Vector3.Distance(attached ? Vector3.UnitY : Vector3.UnitX, mesh.Normals()![0]) < 0.0001f);
        Assert.Equal(new Vector2(0.25f, 0.75f), mesh.TexCoords()![0]);
        Assert.Single(file.Collision.Entries);
    }

    [Theory]
    [InlineData("fixture.xft")]
    [InlineData("fixture.yft")]
    public void OpensTheMainDrawableFromAnXbox360Fragment(string name)
    {
        var fragment = XenonFragmentFile.Load(FragmentFixture(Base + 0x700), name);

        Assert.Empty(fragment.Issues);
        Assert.Equal("fixture", fragment.Drawable.Name);
        Assert.Empty(fragment.Drawable.Lods[0]);
        var mesh = Assert.Single(fragment.Drawable.Lods[2]);
        Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.Indices);
        Assert.Equal(new Vector3(-1, 0.5f, 1), mesh.Positions()[0]);
        Assert.Equal(new Vector3(0, -1, 1), mesh.Normals()![0]);
        Assert.Equal(new Vector2(0.25f, 0.75f), mesh.TexCoords()![0]);
        Assert.Equal("red_tile", fragment.Drawable.Shaders[mesh.ShaderIndex].DiffuseTexture);
        var root = Assert.IsType<CollisionBound>(fragment.RootCollision);
        Assert.Equal(CollisionBoundType.Box, root.Type);
        Assert.Equal(-Vector3.One, root.BoundsMin);
        Assert.Equal(Vector3.One, root.BoundsMax);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(uint.MaxValue, false)]
    [InlineData(Base + 0x800, true)]
    public void KeepsFragmentGeometryWhenTheOptionalRootCollisionIsMissingOrInvalid(uint pointer, bool invalid)
    {
        var fragment = XenonFragmentFile.Load(FragmentFixture(pointer), "fixture.xft");

        Assert.Null(fragment.RootCollision);
        Assert.Single(fragment.Drawable.Lods[2]);
        if (invalid)
            Assert.Contains("Root collision: Invalid resource pointer", Assert.Single(fragment.Issues));
        else
            Assert.Empty(fragment.Issues);
    }

    [Theory]
    [InlineData(Base + 0x900, false, true)]
    [InlineData(Base + 0x900, true, true)]
    [InlineData(Base + 0x900, false, false)]
    [InlineData(Base + 0x1000, false, true)]
    [InlineData(uint.MaxValue, false, true)]
    public void ReadsTheOptionalXenonClothDrawableUsingRootMaterials(uint pointer, bool clothOnly, bool rootHasMaterials)
    {
        byte[] system = Fixture(dictionary: true, packedNormal: true);
        Array.Resize(ref system, 4096);
        system.AsSpan(0, 0x9C).Clear();
        Word(system.AsSpan(0x20), Base + 0x600);
        Word(system.AsSpan(0x98), pointer);
        system.AsSpan(0x600, 0xC4).CopyTo(system.AsSpan(0x900));
        if (rootHasMaterials)
            Word(system.AsSpan(0x908), Base + 0x1000);
        else
            Word(system.AsSpan(0x608), 0);
        if (clothOnly)
            Word(system.AsSpan(0x648), 0);
        byte[] file = XenonDrawableBoundsTests.Pack(system);
        Word(file.AsSpan(4), XenonFragmentFile.ResourceVersion);
        Word(file.AsSpan(12), 0);

        var fragment = XenonFragmentFile.Load(file, "fixture.xft");

        Assert.Null(fragment.Drawable.DamagedDrawable);
        Assert.Equal(clothOnly, fragment.Drawable.Lods.All(lod => lod.Count == 0));
        if (pointer == Base + 0x900)
        {
            var cloth = Assert.IsType<DrawablePart>(fragment.ClothPart);
            Assert.Equal(-2, cloth.SourceIndex);
            Assert.Equal(Matrix4x4.Identity, cloth.Transform);
            var mesh = Assert.Single(cloth.Drawable.Lods[2]);
            Assert.Equal(new Vector3(-1, 0.5f, 1), mesh.Positions()[0]);
            Assert.Equal(new ushort[] { 2, 0, 1 }, mesh.Indices);
            if (rootHasMaterials)
                Assert.Equal("red_tile", cloth.Drawable.Shaders[mesh.ShaderIndex].DiffuseTexture);
            else
                Assert.Empty(cloth.Drawable.Shaders);
            Assert.Empty(fragment.Issues);
        }
        else
        {
            Assert.Null(fragment.ClothPart);
            if (pointer == uint.MaxValue)
                Assert.Empty(fragment.Issues);
            else
                Assert.StartsWith("Cloth geometry: Invalid resource pointer", Assert.Single(fragment.Issues), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectsWrongResourceVersionAndMissingMainDrawableForXbox360Fragments()
    {
        var file = XenonDrawableBoundsTests.Pack(new byte[2048]);
        Assert.Contains("version 160", Assert.Throws<InvalidDataException>(() => XenonFragmentFile.Load(file, "fixture.xft")).Message);
        Word(file.AsSpan(4), XenonFragmentFile.ResourceVersion);
        Assert.Contains("no main drawable", Assert.Throws<InvalidDataException>(() => XenonFragmentFile.Load(file, "fixture.yft")).Message);
    }

    [Theory]
    [InlineData(false, 2, 6, 0xD40u, 0x700u)]
    [InlineData(true, 0, 8, 0xD40u, 0x700u)]
    [InlineData(false, 2, 6, 0xD40u, 0x1000u)]
    [InlineData(false, 2, 6, 0x1000u, 0x700u)]
    public void PlacesXenonChildVariantsUsingNativeLodBindingsAndRootMaterials(bool authored, int mediumBone, int mediumX,
        uint damageOffset, uint damageBound)
    {
        var (data, graphics) = SkinnedFixture(dictionary: true);
        Array.Resize(ref data, 4096);
        data.AsSpan(0x90, 0x40).CopyTo(data.AsSpan(0x900));
        data.AsSpan(0, 0xA4).Clear();
        Point(0x08, 1, absolute: true);
        Point(0x20, 0x600);
        Point(0x94, 0x800);
        Point(0x80C, 0xA00);
        Point(0x60C, 0x900);
        Point(0x6C0, 0x700);
        Point(0xAB8, 0xB00);
        data[0xAE1] = 2;
        Point(0xB00, 0xB20);
        Point(0xB04, 0x1000);
        Half(data.AsSpan(0xB2E), 0);
        Point(0xBB0, 0xC60);
        Point(0xBB4, damageOffset);
        // This deliberately malformed child shader group must be overridden by the root.
        Point(0xC68, 0x1000);
        Point(0xC6C, 0x900);
        AddLod(0, 0xE20, 0xE40);
        AddLod(1, 0xE28, 0xE60);
        AddLod(2, 0xE30, 0xE80);
        data[0xE77] = authored ? (byte)0 : byte.MaxValue;
        data[0xE79] = authored ? (byte)1 : (byte)0;
        Point(0xD48, 0x1000);
        Point(0xD4C, 0x900);
        Point(0xD80, 0xEC0);
        Point(0xEC0, 0xEC8);
        Half(data.AsSpan(0xEC4), 1);
        Half(data.AsSpan(0xEC6), 1);
        Point(0xEC8, 0xEE0);
        data.AsSpan(0xE40, 0x1C).CopyTo(data.AsSpan(0xEE0));
        data[0xEF7] = 2;
        BoundMatrix(0xCE0, new(3, 4, 5));
        Point(0xD20, 0x700);
        BoundMatrix(0xDC0, new(-2, 5, 8));
        Point(0xE00, damageBound);
        Word(data.AsSpan(0x73C), 45);
        byte[] file = XenonDrawableBoundsTests.Pack(data, graphics);
        Word(file.AsSpan(4), XenonFragmentFile.ResourceVersion);
        Word(file.AsSpan(12), 0x08000000);

        var fragment = XenonFragmentFile.Load(file, "fixture.xft");

        Assert.Contains(fragment.Issues, issue => issue.StartsWith("Physics LOD 2: Child 2: Invalid resource pointer", StringComparison.Ordinal));
        var part = Assert.Single(fragment.Drawable.Parts);
        Assert.Equal(("root", 0, 0), (part.BoneName, part.BoneIndex, part.SourceIndex));
        Assert.Equal(Matrix4x4.Identity, part.Transform);
        var high = Assert.Single(part.Drawable.Lods[0]);
        var medium = Assert.Single(part.Drawable.Lods[1]);
        var low = Assert.Single(part.Drawable.Lods[2]);
        Assert.Equal(1, high.RigidBoneIndex);
        Assert.Equal(mediumBone, medium.RigidBoneIndex);
        Assert.Null(low.RigidBoneIndex);
        Assert.True(Vector3.Distance(new(6, 3, 0), high.Positions()[0]) < 0.0001f);
        Assert.True(Vector3.Distance(new(mediumX, 2, 0), medium.Positions()[0]) < 0.0001f);
        Assert.Equal(new Vector3(2, 0, 0), low.Positions()[0]);
        Assert.True(Vector3.Distance(Vector3.UnitY, medium.Normals()![0]) < 0.0001f);
        Assert.Equal("red_tile", part.Drawable.Shaders[medium.ShaderIndex].DiffuseTexture);
        Assert.Equal(CollisionBoundType.Box, fragment.RootCollision?.Type);
        var intactCollision = Assert.Single(fragment.ChildCollisions, collision => !collision.Damaged);
        Assert.Same(part, intactCollision.Part);
        Assert.Equal(CollisionBoundType.Box, intactCollision.Bound.Type);
        Assert.Equal(45, intactCollision.Bound.MaterialId);
        Assert.True(Vector3.Distance(new(4, 3, 5), intactCollision.Transform.Translation) < 0.0001f);
        Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, intactCollision.Transform)) < 0.0001f);
        Assert.Equal(1, intactCollision.Transform.M44);
        if (damageOffset == 0xD40)
        {
            var damaged = Assert.Single(fragment.Drawable.DamagedParts);
            Assert.Equal((part.BoneName, part.BoneIndex, part.SourceIndex), (damaged.BoneName, damaged.BoneIndex, damaged.SourceIndex));
            Assert.Equal(Matrix4x4.Identity, damaged.Transform);
            var model = Assert.Single(damaged.Drawable.Lods[0]);
            Assert.Equal(2, model.RigidBoneIndex);
            Assert.True(Vector3.Distance(new(6, 2, 0), model.Positions()[0]) < 0.0001f);
            Assert.Equal("red_tile", damaged.Drawable.Shaders[model.ShaderIndex].DiffuseTexture);
            if (damageBound == 0x700)
            {
                var damagedCollision = Assert.Single(fragment.ChildCollisions, collision => collision.Damaged);
                Assert.Same(damaged, damagedCollision.Part);
                Assert.Same(intactCollision.Bound, damagedCollision.Bound);
                Assert.True(Vector3.Distance(new(3, -2, 8), damagedCollision.Transform.Translation) < 0.0001f);
                Assert.Single(fragment.Issues);
            }
            else
            {
                Assert.Single(fragment.ChildCollisions);
                Assert.Contains(fragment.Issues, issue =>
                    issue.StartsWith("Physics LOD 2: Child 1 (damaged) collision: Invalid resource pointer", StringComparison.Ordinal));
            }
        }
        else
        {
            Assert.Empty(fragment.Drawable.DamagedParts);
            Assert.Single(fragment.ChildCollisions);
            Assert.Contains(fragment.Issues,
                issue => issue.StartsWith("Physics LOD 2: Child 1 (damaged): Invalid resource pointer", StringComparison.Ordinal));
        }

        void Point(int offset, uint destination, bool absolute = false) =>
            Word(data.AsSpan(offset), absolute ? destination : Base + destination);

        void BoundMatrix(int offset, Vector3 translation)
        {
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset), 1);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 20), 2);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 40), 3);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 48), translation.X);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 52), translation.Y);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 56), translation.Z);
            for (int i = 12; i < 64; i += 16)
                BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + i), float.NaN);
        }

        void AddLod(int index, int list, int model)
        {
            Point(0xCA0 + 4 * index, (uint)list);
            int item = 0xEA0 + index * 4;
            Point(list, (uint)item);
            Half(data.AsSpan(list + 4), 1);
            Half(data.AsSpan(list + 6), 1);
            Point(item, (uint)model);
            data.AsSpan(0x240, 0x1C).CopyTo(data.AsSpan(model));
            data[model + 0x15] = 0;
            data[model + 0x17] = byte.MaxValue;
        }
    }

    [Theory]
    [InlineData(2u, 3)]
    [InlineData(1u, 1)]
    [InlineData(9u, 1)]
    public void MaintainsStoredXenonPhysicsSlotsAndIsolatesAnUnreadableLevel(uint savedSlot, int selectedNumber)
    {
        byte[] data = Fixture(dictionary: true, packedNormal: true);
        Array.Resize(ref data, 4096);
        data.AsSpan(0, 0x98).Clear();
        Word(data.AsSpan(8), savedSlot);
        Point(0x20, 0x600);
        Point(0x94, 0x800);
        Point(0x808, 0x900);
        Point(0x80C, 0x1000);
        Point(0x810, 0xB00);

        Point(0x9B8, 0xA00);
        data[0x9E1] = 1;
        Point(0xA00, 0xA20);
        Point(0xAB0, 0x600);

        Point(0xBB8, 0xC00);
        data[0xBE1] = 2;
        Word(data.AsSpan(0xC00), uint.MaxValue);
        Point(0xC04, 0xC20);
        Point(0xCB0, 0x600);
        byte[] file = XenonDrawableBoundsTests.Pack(data);
        Word(file.AsSpan(4), XenonFragmentFile.ResourceVersion);
        Word(file.AsSpan(12), 0);

        var fragment = XenonFragmentFile.Load(file, "fixture.xft");

        Assert.Equal(new[] { 1, 3 }, fragment.PhysicsLods.Select(level => level.Number));
        Assert.Equal(0, Assert.Single(fragment.PhysicsLods[0].Parts).SourceIndex);
        Assert.Equal(1, Assert.Single(fragment.PhysicsLods[1].Parts).SourceIndex);
        Assert.Equal(selectedNumber, fragment.DefaultPhysicsLod?.Number);
        Assert.Same(Assert.Single(fragment.DefaultPhysicsLod!.Parts), Assert.Single(fragment.Drawable.Parts));
        Assert.StartsWith("Physics LOD 2: Invalid resource pointer", Assert.Single(fragment.Issues), StringComparison.Ordinal);

        void Point(int offset, uint address) => Word(data.AsSpan(offset), Base + address);
    }

    static byte[] FragmentFixture(uint collision)
    {
        byte[] system = Fixture(dictionary: true, packedNormal: true);
        system.AsSpan(0, 0xA4).Clear();
        Word(system.AsSpan(0x20), Base + 0x600);
        Word(system.AsSpan(0x68C), 0);
        Word(system.AsSpan(0x6C0), collision);
        byte[] file = XenonDrawableBoundsTests.Pack(system);
        Word(file.AsSpan(4), XenonFragmentFile.ResourceVersion);
        Word(file.AsSpan(12), 0);
        return file;
    }

    static (byte[] System, byte[] Graphics) SkinnedFixture(bool dictionary)
    {
        var system = Fixture(dictionary, packedNormal: false);
        var graphics = new byte[512];
        Word(system.AsSpan((dictionary ? 0x600 : 0) + 0x0C), Base + 0x90);
        Word(system.AsSpan(0xA4), Base + 0x520);
        Word(system.AsSpan(0xA8), 0x60000000);
        Word(system.AsSpan(0xB0), Base + 0x4D0);
        Half(system.AsSpan(0xCA), 3);
        Half(system.AsSpan(0x4D0), ushort.MaxValue);
        Half(system.AsSpan(0x4D2), 2);
        Half(system.AsSpan(0x4D4), 0);
        "root\0leaf\0pivot\0"u8.CopyTo(system.AsSpan(0x4A0));
        Bone(0, new(0, 0, 0.70710678f, 0.70710678f), new(8, 0, 0), 0);
        Bone(1, Quaternion.Identity, new(1, 0, 0), 5);
        Bone(2, Quaternion.Identity, new(0, 2, 0), 10);
        Matrix(0, Vector3.Zero);
        Matrix(1, new(0, -1, 0));
        Matrix(2, new(-1, 0, 0));

        system[0x255] = 1;
        Word(system.AsSpan(0x2D8), Base + 0x4E0);
        Half(system.AsSpan(0x2DE), 3);
        Half(system.AsSpan(0x4E0), 2);
        Half(system.AsSpan(0x4E2), 0);
        Half(system.AsSpan(0x4E4), 1);
        Half(system.AsSpan(0x304), 40);
        Word(system.AsSpan(0x360), 0x4F);
        BinaryPrimitives.WriteUInt64BigEndian(system.AsSpan(0x368), 0x05006996);
        Vertex(0, new(2, 0, 0), [71, 80, 64, 40], [2, 0, 1, 2]);
        Vertex(1, new(0, 1, 0), [0, 255, 0, 0], [0, 2, 0, 0]);
        Vertex(2, new(-1, -2, 1), [0, 255, 0, 0], [0, 254, 255, 255]);
        return (system, graphics);

        void Bone(int index, Quaternion rotation, Vector3 offset, int nameOffset)
        {
            var bone = system.AsSpan(0x520 + index * 64, 64);
            VectorAt(bone, new(rotation.X, rotation.Y, rotation.Z));
            BinaryPrimitives.WriteSingleBigEndian(bone[12..], rotation.W);
            VectorAt(bone[0x10..], offset);
            Word(bone[0x34..], Base + 0x4A0 + (uint)nameOffset);
            Half(bone[0x3C..], (ushort)index);
        }
        void Matrix(int index, Vector3 translation)
        {
            var matrix = graphics.AsSpan(index * 64, 64);
            BinaryPrimitives.WriteSingleBigEndian(matrix, 1f);
            BinaryPrimitives.WriteSingleBigEndian(matrix[20..], 1f);
            BinaryPrimitives.WriteSingleBigEndian(matrix[40..], 1f);
            BinaryPrimitives.WriteSingleBigEndian(matrix[60..], 1f);
            VectorAt(matrix[48..], translation);
        }
        void Vertex(int index, Vector3 position, byte[] weights, byte[] joints)
        {
            var vertex = system.AsSpan(0x400 + index * 40, 40);
            VectorAt(vertex, position);
            weights.CopyTo(vertex[12..]);
            joints.CopyTo(vertex[16..]);
            VectorAt(vertex[20..], Vector3.UnitX);
            BinaryPrimitives.WriteSingleBigEndian(vertex[32..], 0.25f);
            BinaryPrimitives.WriteSingleBigEndian(vertex[36..], 0.75f);
        }
        static void VectorAt(Span<byte> target, Vector3 value)
        {
            BinaryPrimitives.WriteSingleBigEndian(target, value.X);
            BinaryPrimitives.WriteSingleBigEndian(target[4..], value.Y);
            BinaryPrimitives.WriteSingleBigEndian(target[8..], value.Z);
        }
    }

    static byte[] Fixture(bool dictionary, bool packedNormal)
    {
        byte[] data = new byte[2048];
        int root = dictionary ? 0x600 : 0;
        if (dictionary)
        {
            ArrayAt(0x10, 0x80, 1);
            ArrayAt(0x18, 0x84, 1);
            WordAt(0x80, 0xFDABC123);
            Point(0x84, root);
        }
        Point(root + 8, 0x100);
        VectorAt(root + 0x20, new(-1, 0.5f, 1));
        VectorAt(root + 0x30, new(2, 2, 3));
        Point(root + 0x48, 0x210);
        Point(root + 0x8C, 0x700);
        data[0x708] = (byte)CollisionBoundType.Box;
        VectorAt(0x710, Vector3.One);
        VectorAt(0x720, -Vector3.One);

        ArrayAt(0x108, 0x130, 2);
        Point(0x134, 0x140);
        Point(0x140, 0x180);
        data[0x148] = 1;
        HalfAt(0x14C, 0x20);
        data[0x15B] = 1;
        Point(0x184, 0x1C0);
        WordAt(0x1A0, DrawableShader.DiffuseSampler);
        Point(0x1E0, 0x200);
        "red_tile\0"u8.CopyTo(data.AsSpan(0x200));

        ArrayAt(0x210, 0x220, 1);
        Point(0x220, 0x240);
        ArrayAt(0x244, 0x280, 1);
        Point(0x250, 0x290);
        HalfAt(0x25A, 1);
        Point(0x280, 0x2A0);
        HalfAt(0x290, 1);
        Point(0x2AC, 0x300);
        Point(0x2BC, 0x330);
        WordAt(0x2D0, 1);
        WordAt(0x30C, 3);
        Point(0x310, 0x400);
        Point(0x318, 0x360);
        HalfAt(0x336, 4);
        Point(0x338, 0x500);
        WordAt(0x360, 0x59);
        ulong types = packedNormal ? 0x0108A006ul : 0x05086006ul;
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(0x368), types);
        int stride = packedNormal ? 24 : 36;
        HalfAt(0x304, (ushort)stride);
        var positions = new Vector3[] { new(-1, 0.5f, 1), new(2, 0.5f, 1), new(0, 2, 3) };
        for (int i = 0; i < positions.Length; i++)
        {
            int vertex = 0x400 + i * stride;
            VectorAt(vertex, positions[i]);
            if (packedNormal)
            {
                WordAt(vertex + 12, (511u << 20) | (512u << 10));
                WordAt(vertex + 16, 0x44332211);
                HalfAt(vertex + 20, 0x3400);
                HalfAt(vertex + 22, 0x3A00);
            }
            else
            {
                VectorAt(vertex + 12, new(0, -1, 1));
                WordAt(vertex + 24, 0x44332211);
                FloatAt(vertex + 28, 0.25f);
                FloatAt(vertex + 32, 0.75f);
            }
        }
        HalfAt(0x500, 2);
        HalfAt(0x502, 0);
        HalfAt(0x504, 1);
        HalfAt(0x506, 99);
        return data;

        void Point(int offset, int target) => WordAt(offset, Base + (uint)target);
        void WordAt(int offset, uint value) => Word(data.AsSpan(offset), value);
        void HalfAt(int offset, ushort value) => Half(data.AsSpan(offset), value);
        void FloatAt(int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset), value);
        void VectorAt(int offset, Vector3 vector)
        {
            FloatAt(offset, vector.X);
            FloatAt(offset + 4, vector.Y);
            FloatAt(offset + 8, vector.Z);
        }
        void ArrayAt(int offset, int target, ushort count)
        {
            Point(offset, target);
            HalfAt(offset + 4, count);
            HalfAt(offset + 6, count);
        }
    }

    static void Half(Span<byte> data, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(data, value);
    static void Word(Span<byte> data, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data, value);
}
