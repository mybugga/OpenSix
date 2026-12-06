using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Formats.GtaIv.WadOpenFormats;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneTests
{
    [Theory]
    [InlineData("\uFEFF\r\n# Copyright notice\r\n  [cutscene_header]  \r\n", true)]
    [InlineData("# [CUTSCENE_HEADER]\n", false)]
    [InlineData("RBF0", false)]
    public void RecognizesTextHeaderForLooseCutsceneRouting(string content, bool expected)
    {
        using var file = new MemoryStream(Encoding.UTF8.GetBytes(content));
        Assert.Equal(expected, IvCutscene.HasTextHeader(file));
    }

    [Fact]
    public void ReadsCutsceneSectionsAndBindsTheExactParticipantClipAndEpisodeProp()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-cutscene-");
        try
        {
            var episode = IvCutscene.Episodes[1];
            string path = CreateGame(folder.FullName);
            using var cuts = LegacyArchive.Open(path);
            var scenes = IvCutscene.Load(cuts.Extract(cuts.Entries.Single(item => item.Path == "sample.cut")));
            Assert.Equal(2, scenes.Count);
            var section = scenes[1];
            Assert.Equal("entry.wad", section.WadName);
            Assert.Equal(new Vector3(1, 2, 3), section.Offset);
            Assert.Equal("0 18", section.AnimationRange);
            Assert.Equal(0.6f, section.DeclaredDuration);
            var actor = section.Participants[0];
            Assert.Equal(new IvCutsceneParticipant(12, "valve", "open_valve", "facial"), actor);

            var wad = WadFile.Load(cuts.Extract(cuts.Entries.Single(item => item.Path == section.WadName)));
            var cameraClip = Assert.IsType<WadAnimation>(section.FindClip(wad, section.CameraClip));
            Assert.Equal(1.25f, cameraClip.Duration);
            var camera = Assert.IsType<WadCameraMotion>(WadCameraMotion.Bind(wad, cameraClip));
            var halfway = camera.Sample(cameraClip.Duration / 6);
            Assert.Equal(new Vector3(0.5f, -7, 2), halfway.Position);
            Assert.Equal(45, halfway.VerticalFieldOfView);
            var held = camera.Sample(cameraClip.Duration / 2);
            Assert.Equal(new Vector3(1, -6, 2), held.Position);
            Assert.Equal(50, held.VerticalFieldOfView);
            var last = camera.Sample(cameraClip.Duration);
            Assert.True(Vector3.Distance(-Vector3.UnitX, last.LookDirection) < 0.0001f);
            Assert.True(Vector3.Distance(Vector3.UnitZ, last.UpDirection) < 0.0001f);
            var animation = Assert.IsType<WadAnimation>(section.FindClip(wad, actor.Clip));
            Assert.Equal("open_valve", animation.Name);
            Assert.Equal("facial", section.FindClip(wad, actor.SecondaryClip)?.Name);

            var prop = IvCutscene.LoadProp(folder.FullName, episode, actor, file => LegacyArchive.Open(file));
            Assert.Equal(Path.Combine(folder.FullName, episode.PropArchives[0]), prop.ArchivePath);
            Assert.Equal("valve.wtd", prop.TexturePath);
            Assert.Equal("tiles", Assert.Single(prop.Model.Shaders).DiffuseTexture);
            var binding = wad.BindActor(animation, prop.Model.Skeleton!);
            Assert.Equal(1, binding.MatchedTrackCount);
            var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[2];
            binding.Apply(0.3f, pose);
            Assert.Equal(new Vector3(2, 4, 6), pose[1].Translation);

            var rigid = section.Participants[1];
            var rigidProp = IvCutscene.LoadProp(folder.FullName, episode, rigid, file => LegacyArchive.Open(file));
            Assert.Null(rigidProp.Model.Skeleton);
            var rigidClip = Assert.IsType<WadAnimation>(section.FindClip(wad, rigid.Clip));
            var motion = Assert.IsType<WadModelMotion>(WadModelMotion.Bind(wad, rigidClip));
            var transformedPoint = Vector3.Transform(Vector3.UnitX, motion.Sample(0.3f));
            Assert.Equal(new Vector3(4, 4, 5), transformedPoint);
            Assert.Null(WadModelMotion.Bind(wad, animation));

            Assert.True(section.Participants[2].IsPlayer);
            using var player = LegacyArchive.Open(Path.Combine(folder.FullName, episode.Player.ArchivePath));
            var parts = WadActorModels.ReadPlayerComponents(player, episode.Player);
            Assert.Equal(7, parts.Count);
            var assembled = WadActorModels.Assemble(episode.Player.Name, parts);
            Assert.Equal(6, assembled.Parts.Count);

            var npc = section.Participants.Single(participant => participant.Model == "street_actor");
            var composed = IvCutscene.LoadProp(folder.FullName, episode, npc, file => LegacyArchive.Open(file));
            Assert.True(composed.AssembledComponents);
            Assert.Equal(Path.Combine(folder.FullName, episode.PropArchives[1]), composed.ArchivePath);
            Assert.Equal("street_actor.wtd", composed.TexturePath);
            Assert.Contains(composed.Model.Parts, part => part.Drawable.Name == "hair_000_u");
            Assert.Equal(21, composed.Model.BoundsMax.X);
            Assert.Equal("tiles", Assert.Single(composed.Model.Shaders).DiffuseTexture);
            Assert.Equal(1, wad.BindActor(animation, composed.Model.Skeleton!).MatchedTrackCount);
            Assert.Equal([new IvCutsceneVariation(16, 7, 0, 3, 0), new IvCutsceneVariation(16, 0, 1, 0, 350)], npc.Variations);
            Assert.Empty(rigid.Variations);
            var outfit = Assert.IsType<IvCutsceneOutfit>(composed.Outfit);
            Assert.Contains(composed.Model, outfit.VisibleAt(0.349f));
            Assert.DoesNotContain(composed.Model, outfit.VisibleAt(0.35f));
            Assert.Contains(outfit.VisibleAt(0.35f), drawable => drawable.Name == "head_001_r");
            Assert.Equal(2, outfit.VisibleAt(0.6f).Count);
            Assert.Contains(composed.Model, outfit.VisibleAt(0));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PlaysBothCutsceneClipsWithNativeChannelPrecedence()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-cutscene-layers-");
        try
        {
            using var cuts = LegacyArchive.Open(CreateGame(folder.FullName));
            var section = IvCutscene.Load(cuts.Extract(cuts.Entries.Single(item => item.Path == "sample.cut")))[1];
            var wad = WadFile.Load(cuts.Extract(cuts.Entries.Single(item => item.Path == section.WadName)));
            var actor = section.Participants[0];
            var rigid = section.Participants[1];
            var npc = section.Participants[4];
            var episode = IvCutscene.Episodes[1];
            var model = IvCutscene.LoadProp(folder.FullName, episode, actor, path => LegacyArchive.Open(path)).Model;

            // The shipped lookup3 routine and bucket traversal place the secondary before the primary in both pairs.
            Assert.True(wad.CompareCutsceneClipOrder(section.FindClip(wad, actor.SecondaryClip)!, section.FindClip(wad, actor.Clip)!) < 0);
            Assert.True(wad.CompareCutsceneClipOrder(section.FindClip(wad, rigid.SecondaryClip)!, section.FindClip(wad, rigid.Clip)!) < 0);
            var motion = section.BindMotion(wad, actor, model.Skeleton);
            var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[2];
            Assert.Equal(2, motion.Skeleton!.MatchedTrackCount);
            motion.Skeleton.Apply(0.3f, pose);
            Assert.Equal(new Vector3(2, 4, 6), pose[1].Translation);
            Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, pose[1].Rotation)) < 0.0001f);

            var rigidMotion = section.BindMotion(wad, rigid, null);
            Assert.Equal(new Vector3(2, 4, 5), Vector3.Transform(Vector3.UnitX, rigidMotion.Model!.Sample(0.3f)));
            Assert.Equal(Vector3.UnitX, Vector3.Transform(Vector3.UnitX, rigidMotion.Model.Sample(0)));

            var secondaryOnly = section.BindMotion(wad, actor with { Clip = "missing" }, model.Skeleton);
            Assert.Equal(1, secondaryOnly.Skeleton!.MatchedTrackCount);
            var primaryOnly = section.BindMotion(wad, actor with { SecondaryClip = "missing" }, model.Skeleton);
            Assert.Equal(1, primaryOnly.Skeleton!.MatchedTrackCount);
            var repeated = section.BindMotion(wad, actor with { SecondaryClip = actor.Clip }, model.Skeleton);
            Assert.Equal(1, repeated.Skeleton!.MatchedTrackCount);

            var overlap = section.BindMotion(wad, npc, model.Skeleton);
            Assert.Equal(0.9f, overlap.Duration);
            overlap.Skeleton!.Apply(0.45f, pose);
            Assert.Equal(new Vector3(2, 4, 6), pose[1].Translation);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsATruncatedSectionWithoutReadingSiblingAssets()
    {
        byte[] bytes = Encoding.ASCII.GetBytes("[CUTSCENE_HEADER]\n1\n[/CUTSCENE_HEADER]\n[SECTION_START]\n[ANIM]\nentry\n[/ANIM]\n");
        Assert.Contains("Unterminated", Assert.Throws<InvalidDataException>(() => IvCutscene.Load(bytes)).Message);
    }

    [Fact]
    public void VariationRowsStayWithinTheirCutsceneAndKeepFileOrder()
    {
        const string header = "[CUTSCENE_HEADER]\n1\n[/CUTSCENE_HEADER]\n";
        const string section = "[SECTION_START]\n[ANIM]\nentry\n[/ANIM]\n[MODELS]\n16 street_actor open_valve\n[/MODELS]\n[SECTION_END]\n";
        const string outfit = "[VARIATION]\n16 0 1 0 350\n16 0 2 0 100\n[/VARIATION]\n";
        var scenes = IvCutscene.Load(Encoding.ASCII.GetBytes(header + section + outfit + header + section));
        var variants = Assert.Single(scenes[0].Participants).Variations;
        Assert.Equal([350, 100], variants.Select(variation => variation.Milliseconds).ToArray());
        Assert.Empty(Assert.Single(scenes[1].Participants).Variations);
    }

    internal static string CreateGame(string root)
    {
        var episode = IvCutscene.Episodes[1];
        byte[] cut = Encoding.ASCII.GetBytes("""
            [CUTSCENE_HEADER]
            1
            [/CUTSCENE_HEADER]
            [VARIATION]
            16 7 0 3
            16 0 1 0 350
            [/VARIATION]
            [SECTION_START]
            [ANIM]
            missing
            [/ANIM]
            [SECTION_END]
            [SECTION_START]
            [MODELS]
            12 valve open_valve facial
            13 platform slide_platform platform_rotation
            14 player open_valve
            15 missing_prop open_valve
            16 street_actor open_valve actor_conflict
            [/MODELS]
            [OFFSET]
            1 2 3
            [/OFFSET]
            [DURATION]
            0.6
            [/DURATION]
            [ANIM]
            entry
            [/ANIM]
            [ANIMRANGE]
            0 18
            [/ANIMRANGE]
            [CAMERA]
            shot_cam
            [/CAMERA]
            [SECTION_END]
            """);
        const float halfYaw = 0.70710678f;
        byte[] wad = WadResourceWriter.Write(
        [
            new("shot_cam", GtaHash.JoaatUtf16("shot_cam"), 3, 3, 1.25f, 0, 0, 0, [3],
            [
                new(7, 0, 0, [Raw(0, 3, 0, -8, 2, 1, -6, 2, 3, -4, 3)]),
                new(8, 1, 0, [Raw(1, 4, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, halfYaw, halfYaw)]),
                new(136, 2, 0, [Raw(2, 1, 40, 50, 60)]),
                new(144, 2, 0, [Raw(2, 1, -1, 0, -1)]),
            ]),
            new("open_valve", GtaHash.JoaatUtf16("open_valve"), 2, 2, 0.6f, 0, 0, 0, [2],
                [new(0, 0, 10, [Raw(0, 3, 2, 0, 0, 2, 4, 6)])]),
            new("facial", GtaHash.JoaatUtf16("facial"), 2, 2, 0.6f, 0, 0, 0, [2],
                [new(1, 1, 10, [Raw(1, 4, 0, 0, 0, 1, 0, 0, halfYaw, halfYaw)])]),
            new("actor_conflict", GtaHash.JoaatUtf16("actor_conflict"), 2, 2, 0.9f, 0, 0, 0, [2],
                [new(0, 0, 10, [Raw(0, 3, 2, 0, 0, 100, 200, 300)])]),
            new("secondary_bone", GtaHash.JoaatUtf16("secondary_bone"), 2, 2, 0.6f, 0, 0, 0, [2],
                [new(0, 0, 20, [Raw(0, 3, 0, 0, 0, 1, 1, 1)])]),
            new("slide_platform", GtaHash.JoaatUtf16("slide_platform"), 2, 2, 0.6f, 0, 0, 0, [2],
                [new(5, 0, 0, [Raw(0, 3, 0, 0, 0, 3, 4, 5)])]),
            new("platform_rotation", GtaHash.JoaatUtf16("platform_rotation"), 2, 2, 0.6f, 0, 0, 0, [2],
            [
                new(5, 0, 0, [Raw(0, 3, 0, 0, 0, 100, 200, 300)]),
                new(6, 1, 0, [Raw(1, 4, 0, 0, 0, 1, 0, 0, 1, 0)]),
            ]),
        ]);
        string cuts = CreateImg(episode.CutsArchive);
        LegacyArchiveEditPath.Update(cuts, null, null, edit =>
        {
            edit.AddFile("sample.cut", cut);
            return edit.AddFile("entry.wad", wad);
        });
        string tlad = CreateImg(episode.PropArchives[0]);
        LegacyArchiveEditPath.Update(tlad, null, null, edit =>
        {
            edit.AddFile("valve.wdr", WadActorAnimationTests.CreateActorComponent("tiles", 0));
            var rigid = WadActorAnimationTests.CreateActorDefinition("tiles", 0, includeSkeleton: false);
            var lod = rigid.Lods[0];
            var model = lod.Models[0];
            var geometry = model.Geometries[0] with { BonePalette = [] };
            rigid.Lods[0] = lod with { Models = [model with { SkinBoneCount = 0, Geometries = [geometry] }] };
            edit.AddFile("platform.wdr", GtaIvDrawableResourceWriter.Write([rigid], dictionary: false));
            return edit.AddFile("valve.wtd", WtdTestFixture.Create(compressed: true));
        });
        string baseProps = CreateImg(IvCutscene.Episodes[0].PropArchives[0]);
        LegacyArchiveEditPath.Update(baseProps, null, null, edit =>
            edit.AddFile("valve.wdr", WadActorAnimationTests.CreateActorComponent("palette", 0)));
        string cutPeds = CreateImg(episode.PropArchives[1]);
        LegacyArchiveEditPath.Update(cutPeds, null, null, edit =>
        {
            edit.AddFile("street_actor.wdd", GtaIvDrawableResourceWriter.Write(
            [
                WadActorAnimationTests.CreateActorDefinition("tiles", 0) with { Hash = GtaHash.JoaatUtf16("head_000_r") },
                WadActorAnimationTests.CreateActorDefinition("tiles", 4, includeSkeleton: false) with { Hash = GtaHash.JoaatUtf16("hair_000_u") },
                WadActorAnimationTests.CreateActorDefinition("tiles", 20) with { Hash = GtaHash.JoaatUtf16("head_001_r") },
            ], dictionary: true));
            return edit.AddFile("street_actor.wtd", WtdTestFixture.Create(compressed: true));
        });
        string player = Path.GetFullPath(episode.Player.ArchivePath, root);
        Directory.CreateDirectory(Path.GetDirectoryName(player)!);
        LegacyArchiveEditPath.Create(player, LegacyArchiveFormat.Rpf2);
        LegacyArchiveEditPath.Update(player, null, null, edit =>
        {
            for (int i = 0; i < episode.Player.Models.Count; i++)
                edit.AddFile(episode.Player.Models[i], WadActorAnimationTests.CreateActorComponent("tiles", i * 2, includeSkeleton: i == 0));
            return edit.AddFile("tiles.wtd", WtdTestFixture.Create(compressed: true));
        });
        return cuts;

        string CreateImg(string relative)
        {
            string path = Path.GetFullPath(relative, root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LegacyArchiveEditPath.Create(path, LegacyArchiveFormat.Img3);
            return path;
        }
    }

    static ImportedFrames Raw(byte type, int components, params float[] samples) =>
        new(0, [new(type, false, components, samples.Select(BitConverter.SingleToUInt32Bits).ToArray())]);
}
