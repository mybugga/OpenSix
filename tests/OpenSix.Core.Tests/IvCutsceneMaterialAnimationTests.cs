using System.Numerics;
using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneMaterialAnimationTests
{
    [Fact]
    public void BindsMaterialOnlyLinksToTheirNamedActorInSceneUpdateOrder()
    {
        var folder = Directory.CreateTempSubdirectory("opensix-cut-material-");
        try
        {
            var episode = IvCutscene.Episodes[1];
            using var cuts = LegacyArchive.Open(CreateGame(folder.FullName));
            var section = Assert.Single(IvCutscene.Load(cuts.Extract(cuts.Entries.Single(entry => entry.Path == "materials.cut"))));
            var wad = WadFile.Load(cuts.Extract(cuts.Entries.Single(entry => entry.Path == section.WadName)));
            var actor = section.Participants[0];
            var prop = IvCutscene.LoadProp(folder.FullName, episode, actor, path => LegacyArchive.Open(path));
            Assert.Null(prop.Model.Skeleton);
            Assert.Null(section.FindClip(wad, actor.Clip));
            Assert.Null(section.FindClip(wad, actor.SecondaryClip));
            var motion = section.BindMotion(wad, actor, null, prop.Model.Shaders.Count);
            Assert.Null(motion.Skeleton);
            Assert.Null(motion.Model);
            Assert.Equal(0.6f, motion.Duration);
            var material = Assert.Single(motion.MaterialAnimations);
            Assert.Equal(1, material.ShaderIndex);
            var first = wad.Animations.Single(clip => clip.Name == "scroll_fx_uv_0001");
            var second = wad.Animations.Single(clip => clip.Name == "highlight_fx_uv_0001");
            Assert.Same(wad.CompareCutsceneClipOrder(first, second) < 0 ? second : first, material.Animation);
            Assert.Equal(Matrix3x2.Identity, material.Sample(0.19));
            Assert.Equal(new Vector2(ReferenceEquals(material.Animation, second) ? 0.45f : 0.25f, 0.75f),
                Vector2.Transform(Vector2.Zero, material.Sample(0.21)));
            Assert.Empty(section.BindMotion(wad, actor, null, 1).MaterialAnimations);

            var mover = section.Participants[1];
            var moverMotion = section.BindMotion(wad, mover, null, prop.Model.Shaders.Count);
            Assert.Empty(moverMotion.MaterialAnimations);
            Assert.Equal(new Vector3(3, 4, 5), Assert.IsType<WadModelMotion>(moverMotion.Model).Sample(0.3f).Translation);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    internal static string CreateGame(string root)
    {
        var episode = IvCutscene.Episodes[1];
        string cuts = CreateImg(episode.CutsArchive);
        string props = CreateImg(episode.PropArchives[0]);
        const string moverClip = "slide";
        byte[] wad = WadResourceWriter.Write(
        [
            IvMapMaterialAnimationTests.CreateMaterialClip("scroll_fx", 1),
            IvMapMaterialAnimationTests.CreateMaterialClip("highlight_fx", 1, 0.45f),
            IvMapMaterialAnimationTests.CreateMaterialClip("poster", 0),
            new(moverClip, GtaHash.JoaatUtf16(moverClip), 2, 2, 0.6f, 0, 0, 0, [2],
            [
                new(5, 0, 0, [new(0, [new(0, false, 3, new float[] { 0, 0, 0, 3, 4, 5 }
                    .Select(BitConverter.SingleToUInt32Bits).ToArray())])]),
            ]),
        ]);
        byte[] definition = Encoding.ASCII.GetBytes("""
            [CUTSCENE_HEADER]
            1
            [/CUTSCENE_HEADER]
            [SECTION_START]
            [ANIM]
            materials
            [/ANIM]
            [MODELS]
            1 poster scroll_fx highlight_fx
            2 platform slide
            [/MODELS]
            [SECTION_END]
            """);
        LegacyArchiveEditPath.Update(cuts, null, null, archive =>
        {
            archive.AddFile("materials.cut", definition);
            return archive.AddFile("materials.wad", wad);
        });
        byte[] texture = WtdTestFixture.Create(compressed: true);
        LegacyArchiveEditPath.Update(props, null, null, archive =>
        {
            archive.AddFile("poster.wdr", IvMapMaterialAnimationTests.CreateMaterialDrawable());
            archive.AddFile("poster.wtd", texture);
            archive.AddFile("platform.wdr", IvMapMaterialAnimationTests.CreateMaterialDrawable(6));
            return archive.AddFile("platform.wtd", texture);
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
}
