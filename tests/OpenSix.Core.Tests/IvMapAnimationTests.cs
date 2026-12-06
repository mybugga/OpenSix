using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using OpenSix.Core.Resources;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public sealed class IvMapAnimationTests
{
    [Fact]
    public void LoadsTheExactWholeModelMotionForARigidMapDrawable()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-rigid-map-animation-");
        try
        {
            CreateRigidGame(directory.FullName);
            var item = Assert.Single(IvMapAnimation.LoadCatalog(directory.FullName, IvMapAnimation.Episodes[1]));
            using var img = LegacyArchive.Open(item.ArchivePath);
            var preview = IvMapAnimation.LoadPreview(img, item);
            Assert.Null(preview.Model.Skeleton);
            Assert.Equal("moving_platform", preview.Animation.Name);
            Assert.Equal("own.wtd", Assert.Single(preview.TextureEntries).Path);
            var motion = Assert.IsType<WadModelMotion>(WadModelMotion.Bind(preview.Dictionary, preview.Animation));
            Assert.Equal(Matrix4x4.Identity, motion.Sample(0));
            var translatedAndRotated = Vector3.Transform(Vector3.UnitX, motion.Sample(0.3f));
            Assert.True(Vector3.Distance(new Vector3(3, 5, 5), translatedAndRotated) < 0.0001f);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void LoadsRegisteredAnimatedModelsAndLinksOnlyTheirMatchingWadAndWddRecords()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-map-animation-");
        try
        {
            var (basePath, episodePath) = CreateGame(directory.FullName);
            var ordinary = Assert.Single(IvMapAnimation.LoadCatalog(directory.FullName, IvMapAnimation.Episodes[0]));
            Assert.Equal(basePath, ordinary.DefinitionPath);
            Assert.Null(ordinary.DrawableDictionary);

            var episode = IvMapAnimation.LoadCatalog(directory.FullName, IvMapAnimation.Episodes[1]);
            var chosen = Assert.Single(episode);
            Assert.Equal(episodePath, chosen.DefinitionPath);
            Assert.Equal("catalog", chosen.DrawableDictionary);
            Assert.Equal("episode_motion", chosen.AnimationName);

            using var img = LegacyArchive.Open(chosen.ArchivePath);
            var preview = IvMapAnimation.LoadPreview(img, chosen);
            Assert.Equal("shutter", preview.Model.Name);
            Assert.Equal("tiles", Assert.Single(preview.Model.Shaders).DiffuseTexture);
            Assert.Equal(GtaHash.JoaatUtf16(chosen.Name), preview.Animation.Hash);
            Assert.Equal(new[] { "own.wtd", "shared.wtd" }, preview.TextureEntries.Select(entry => entry.Path));
            var binding = preview.Dictionary.BindActor(preview.Animation, preview.Model.Skeleton!);
            Assert.Equal(2, binding.MatchedTrackCount);
            var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[2];
            float elapsed = preview.Animation.Duration * 4 / preview.Animation.FrameCount;
            binding.Apply(elapsed, pose);
            Assert.Equal(new Vector3(70, 80, 90), pose[1].Translation);
            var modelMotion = Assert.IsType<WadModelMotion>(WadModelMotion.Bind(preview.Dictionary, preview.Animation));
            Assert.Equal(new Vector3(68, 83, 94.5f), Vector3.Transform(pose[1].Translation, modelMotion.Sample(elapsed)));

            var wrongModel = chosen with { Name = "unmatched" };
            Assert.Contains("has no animation", Assert.Throws<InvalidDataException>(() => IvMapAnimation.LoadPreview(img, wrongModel)).Message);
            using var baseImg = LegacyArchive.Open(ordinary.ArchivePath);
            Assert.Equal("shutter", IvMapAnimation.LoadPreview(baseImg, ordinary).Model.Name);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static (string BaseIde, string EpisodeIde) CreateGame(string root)
    {
        const string parameters = "100, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2";
        string baseIde = Write("pc/data/maps/base.ide", $"anim\nshutter, own, base_motion, {parameters}, null\nend\n");
        string episodeIde = Write("TLAD/pc/data/maps/episode.ide", $"""
            objs
            ignored, own, episode_motion, {parameters}, catalog
            end
            tanm
            shutter, own, episode_motion, {parameters}, catalog, 16777215 # GTA IV timed object
            end
            txdp
            own, shared
            end
            """);
        Write("pc/data/maps/unregistered.ide", File.ReadAllText(baseIde).Replace("shutter", "unregistered"));
        Write(IvMapAnimation.BaseManifest, "# Model configuration\nIDE platform:/data/maps/base.ide\n");
        Write("TLAD/content.dat", "DELAYED_IDE TLAD/pc/data/maps/episode.ide\n");

        byte[] wad = CreateMapWad("shutter");
        string baseImg = Path.ChangeExtension(baseIde, ".img");
        LegacyArchiveEditPath.Create(baseImg, LegacyArchiveFormat.Img3);
        LegacyArchiveEditPath.Update(baseImg, null, null, archive =>
        {
            archive.AddFile("shutter.wdr", WadActorAnimationTests.CreateActorComponent("tiles", 0));
            return archive.AddFile("base_motion.wad", wad);
        });

        string episodeImg = Path.ChangeExtension(episodeIde, ".img");
        LegacyArchiveEditPath.Create(episodeImg, LegacyArchiveFormat.Img3);
        LegacyArchiveEditPath.Update(episodeImg, null, null, archive =>
        {
            archive.AddFile("catalog.wdd", GtaIvDrawableResourceWriter.Write(
            [
                WadActorAnimationTests.CreateActorDefinition("palette", 20) with { Hash = GtaHash.JoaatUtf16("unmatched") },
                WadActorAnimationTests.CreateActorDefinition("tiles", 0) with { Hash = GtaHash.JoaatUtf16("shutter") },
            ], dictionary: true));
            archive.AddFile("episode_motion.wad", wad);
            archive.AddFile("own.wtd", WtdTestFixture.Create(compressed: true));
            return archive.AddFile("shared.wtd", WtdTestFixture.Create(compressed: true));
        });
        return (baseIde, episodeIde);

        string Write(string path, string text)
        {
            string fullPath = Path.GetFullPath(path, root);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, text);
            return fullPath;
        }
    }

    static byte[] CreateMapWad(string name)
    {
        byte[] fixture = WadPlaybackTests.CreatePlaybackFixture(unnamed: true);
        var (system, _) = Rsc5Resource.ReadSegments(fixture);
        byte[] edited = system.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(edited.AsSpan(0x20), GtaHash.JoaatUtf16(name));
        using var output = new MemoryStream();
        output.Write(fixture.AsSpan(0, 12));
        using (var compression = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            compression.Write(edited);
        return output.ToArray();
    }

    internal static void CreateRigidGame(string root)
    {
        const string name = "moving_platform";
        string ide = Path.Combine(root, "TLAD", "pc", "data", "maps", "platform.ide");
        Directory.CreateDirectory(Path.GetDirectoryName(ide)!);
        File.WriteAllText(Path.Combine(root, "TLAD", "content.dat"), "IDE TLAD/pc/data/maps/platform.ide\n");
        File.WriteAllText(ide, $"anim\n{name}, own, platform_motion, 100, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, null\nend\n");

        var drawable = WadActorAnimationTests.CreateActorDefinition("tiles", 0, includeSkeleton: false);
        var lod = drawable.Lods[0];
        var model = lod.Models[0];
        var geometry = model.Geometries[0] with { BonePalette = [] };
        drawable.Lods[0] = lod with { Models = [model with { SkinBoneCount = 0, Geometries = [geometry] }] };
        const float halfYaw = 0.70710678f;
        byte[] wad = WadResourceWriter.Write(
        [
            new(name, GtaHash.JoaatUtf16(name), 2, 2, 0.6f, 0, 0, 0, [2],
            [
                new(5, 0, 0, [Raw(0, 3, 0, 0, 0, 3, 4, 5)]),
                new(6, 1, 0, [Raw(1, 4, 0, 0, 0, 1, 0, 0, halfYaw, halfYaw)]),
            ]),
        ]);
        string archivePath = Path.ChangeExtension(ide, ".img");
        LegacyArchiveEditPath.Create(archivePath, LegacyArchiveFormat.Img3);
        LegacyArchiveEditPath.Update(archivePath, null, null, archive =>
        {
            archive.AddFile(name + ".wdr", GtaIvDrawableResourceWriter.Write([drawable], dictionary: false));
            archive.AddFile("platform_motion.wad", wad);
            return archive.AddFile("own.wtd", WtdTestFixture.Create(compressed: true));
        });

        static ImportedFrames Raw(byte type, int components, params float[] samples) =>
            new(0, [new(type, false, components, samples.Select(BitConverter.SingleToUInt32Bits).ToArray())]);
    }
}
