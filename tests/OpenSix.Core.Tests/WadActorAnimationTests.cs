using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText;

namespace OpenSix.Core.Tests;

public class WadActorAnimationTests
{
    [Fact]
    public void BindsSequenceActionsByTagAndInterpolatesLocalTransforms()
    {
        var model = WftFragment.Load(WftTestFixture.Create(), "model.wft");
        var skeleton = Assert.IsType<OpenSix.Core.Formats.Gtav.Skeleton>(model.Skeleton);
        var dictionary = WadFile.Load(WadPlaybackTests.CreatePlaybackFixture());
        var clip = Assert.Single(dictionary.Animations);
        var actor = dictionary.BindActor(clip, skeleton);
        Assert.Equal(2, actor.MatchedTrackCount);
        Assert.Equal(1, actor.UnmatchedBlockCount);
        Assert.Equal(1, actor.UnsupportedBlockCount);
        Assert.Equal(1, actor.NonBoneBlockCount);

        var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[]
        {
            (Vector3.Zero, Quaternion.Identity, Vector3.One),
            (new Vector3(2, 0, 0), Quaternion.Identity, Vector3.One),
        };
        actor.Apply(clip.Duration * 1.5f / clip.FrameCount, pose);
        Assert.Equal(14.5f, pose[1].Translation.X, 4);
        Assert.Equal(15.5f, pose[1].Translation.Y, 4);
        Assert.Equal(16.5f, pose[1].Translation.Z, 4);
        Assert.Equal(MathF.Sqrt(0.5f), pose[0].Rotation.Y, 4);
        Assert.Equal(MathF.Sqrt(0.5f), pose[0].Rotation.Z, 4);
        Assert.Equal(Quaternion.Identity, pose[1].Rotation);

        actor.Apply(clip.Duration * 4 / clip.FrameCount, pose);
        Assert.Equal(new Vector3(70, 80, 90), pose[1].Translation);
        Assert.Equal(Quaternion.Identity, pose[0].Rotation);
        Assert.Equal(Vector3.One, pose[1].Scale);
    }

    [Fact]
    public void ReadsOnlyNativePlayerComponentsAndKeepsTheirMeshesOnTheSharedRig()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-player-actor-");
        try
        {
            var recipe = WadActorModels.Players[0];
            string path = Path.Combine(folder.FullName, recipe.ArchivePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Rpf2);
            LegacyArchiveEditPath.Update(path, null, null, archive =>
            {
                archive.AddFile("uppr_000_u.wdr", CreateActorComponent("shirt", 4, includeSkeleton: false));
                archive.AddFile("head_000_r.wdr", CreateActorComponent("face", 0));
                return archive.AddFile("head_001_r.wdr", CreateActorComponent("unrelated", 15));
            });
            using var opened = LegacyArchive.Open(path);
            var components = WadActorModels.ReadPlayerComponents(opened, recipe);
            Assert.Equal(new[] { "head_000_r", "uppr_000_u" }, components.Select(model => model.Name));
            var actor = WadActorModels.Assemble(recipe.Name, components);
            Assert.Same(components[0].Skeleton, actor.Skeleton);
            Assert.Null(components[1].Skeleton);
            Assert.Equal(5f, actor.BoundsMax.X);
            Assert.Equal("face", Assert.Single(actor.Shaders).DiffuseTexture);
            var upper = Assert.Single(actor.Parts);
            Assert.Equal(Matrix4x4.Identity, upper.Transform);
            Assert.Equal("shirt", Assert.Single(upper.Drawable.Shaders).DiffuseTexture);
            Assert.All(new[] { actor, upper.Drawable }, drawable =>
            {
                var geometry = Assert.Single(drawable.Lods[0]);
                Assert.True(geometry.HasPackedBoneWeights);
                Assert.Equal(new ushort[] { 1 }, geometry.BonePalette.ToArray());
            });

            var animations = WadFile.Load(WadPlaybackTests.CreatePlaybackFixture());
            var clip = Assert.Single(animations.Animations);
            var binding = animations.BindActor(clip, actor.Skeleton!);
            Assert.Equal(2, binding.MatchedTrackCount);
            var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[2];
            binding.Apply(clip.Duration * 4 / clip.FrameCount, pose);
            Assert.Equal(new Vector3(70, 80, 90), pose[1].Translation);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReadsDefaultComponentsFromRegisteredStreetActorDictionary()
    {
        uint head = GtaHash.JoaatUtf16("head_000_r");
        uint upper = GtaHash.JoaatUtf16("uppr_000_u");
        uint extra = GtaHash.JoaatUtf16("prop_000_m");
        uint alternate = GtaHash.JoaatUtf16("head_001_r");
        uint unnamed = GtaHash.JoaatUtf16("unknown");
        var folder = Directory.CreateTempSubdirectory("opensix-component-actor-");
        try
        {
            string path = Path.Combine(folder.FullName, WadActorModels.ComponentArchives[0].ArchivePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Img3);
            LegacyArchiveEditPath.Update(path, null, null, archive => archive.AddFile("fixture.wdd", CreateStreetDictionary()));

            using var opened = LegacyArchive.Open(path);
            var entry = Assert.Single(opened.Entries);
            var asset = opened.Extract(entry);
            Assert.Equal(2, WadActorModels.ReadStreetComponents(asset).Count);
            var parts = WadActorModels.ReadStreetComponents(asset, hash => hash == extra ? "path/prop_000_m.wdr" :
                hash == alternate ? "head_001_r" : hash == unnamed ? "other_000_r" : null);
            var expected = new[] { (head, "head_000_r"), (upper, "uppr_000_u"), (extra, "prop_000_m") }.OrderBy(item => item.Item1);
            Assert.Equal(expected.Select(item => item.Item2), parts.Select(part => part.Name));
            var actor = WadActorModels.Assemble("fixture", parts);
            Assert.Equal(2, actor.Parts.Count);
            Assert.Equal(9, actor.BoundsMax.X);
            Assert.Same(parts[0].Skeleton, actor.Skeleton);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsAnActorComponentWithAnIncompatibleSkeleton()
    {
        var first = WftFragment.LoadDrawables(CreateActorComponent("face", 0), "head.wdr").Single();
        var second = WftFragment.LoadDrawables(CreateActorComponent("shirt", 4, hingeTag: 99), "body.wdr").Single();
        Assert.Contains("different bone layout",
            Assert.Throws<InvalidDataException>(() => WadActorModels.Assemble("actor", [first, second])).Message);
    }

    internal static byte[] CreateActorComponent(string texture, float x, bool includeSkeleton = true, ushort hingeTag = 10) =>
        GtaIvDrawableResourceWriter.Write([CreateActorDefinition(texture, x, includeSkeleton, hingeTag)], dictionary: false);

    static byte[] CreateStreetDictionary() => GtaIvDrawableResourceWriter.Write(
    [
        CreateActorDefinition("unknown", 30) with { Hash = GtaHash.JoaatUtf16("unknown") },
        CreateActorDefinition("tiles", 4) with { Hash = GtaHash.JoaatUtf16("uppr_000_u") },
        CreateActorDefinition("variant", 20) with { Hash = GtaHash.JoaatUtf16("head_001_r") },
        CreateActorDefinition("prop", 8) with { Hash = GtaHash.JoaatUtf16("prop_000_m") },
        CreateActorDefinition("palette", 0) with { Hash = GtaHash.JoaatUtf16("head_000_r") },
    ], dictionary: true);

    internal static GtaIvDrawableImportText.Drawable CreateActorDefinition(string texture, float x, bool includeSkeleton = true, ushort hingeTag = 10)
    {
        var geometry = new Geometry(0,
            [
                new Vertex(new Vector3(x, 0, 0), Vector3.UnitZ, uint.MaxValue, Vector2.Zero, 255),
                new Vertex(new Vector3(x + 1, 0, 0), Vector3.UnitZ, uint.MaxValue, Vector2.UnitX, 255),
                new Vertex(new Vector3(x, 1, 0), Vector3.UnitZ, uint.MaxValue, Vector2.UnitY, 255),
            ], [0, 1, 2])
            { BonePalette = [1] };
        var model = new Model(0, [], [geometry]) { SkinBoneCount = 2 };
        var drawable = new GtaIvDrawableImportText.Drawable(0, Vector4.Zero, new Vector4(x, 0, 0, 0), new Vector4(x + 1, 1, 0, 0), 1,
            [new Shader("gta_default.sps", texture, null, 0, 0)], [new Lod(40, [model]), new Lod(80, []), new Lod(160, []), new Lod(400, [])]);
        if (includeSkeleton)
        {
            Vector4[] root = new Vector4[GtaIvSkeletonImport.BoneVectors.Length];
            root[2] = Vector4.UnitW;
            Vector4[] child = (Vector4[])root.Clone();
            child[0] = new Vector4(2, 0, 0, 0);
            drawable = drawable with
            {
                Skeleton = new GtaIvSkeletonImport.Skeleton("generated.skel", 1, 0,
                    [new("base", 0, 0, 0, -1, 0, root), new("hinge", 1, hingeTag, 1, 0, 0, child)]),
            };
        }
        return drawable;
    }
}
