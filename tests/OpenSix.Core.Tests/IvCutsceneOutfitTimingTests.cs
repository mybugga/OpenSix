using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneOutfitTimingTests
{
    [Fact]
    public void AppliesSignedAndUnsortedOutfitCuesInChronologicalOrderPerSlot()
    {
        var directory = Directory.CreateTempSubdirectory("opensix-cut-outfit-timing-");
        try
        {
            string cutsPath = CreateGame(directory.FullName);
            using var cuts = LegacyArchive.Open(cutsPath);
            var scenes = IvCutscene.Load(cuts.Extract(cuts.Entries.Single(entry => entry.Path == "wardrobe.cut")));
            Assert.Equal(2, scenes.Count);
            var actor = Assert.Single(scenes[0].Participants);
            Assert.Equal([350, 250, -25, 100, 250, -100, 500], actor.Variations.Select(cue => cue.Milliseconds).ToArray());
            var prop = IvCutscene.LoadProp(directory.FullName, IvCutscene.Episodes[1], actor, path => LegacyArchive.Open(path));
            var outfit = Assert.IsType<IvCutsceneOutfit>(prop.Outfit);

            AssertParts(outfit.VisibleAt(0), "head_001_r", "hair_000_u");
            AssertParts(outfit.VisibleAt(0.100f), "head_002_r", "hair_000_u");
            AssertParts(outfit.VisibleAt(0.250f), "head_002_r", "hair_001_u");
            AssertParts(outfit.VisibleAt(0.349f), "head_002_r", "hair_001_u");
            AssertParts(outfit.VisibleAt(0.350f), "head_001_r", "hair_001_u");
            AssertParts(outfit.VisibleAt(0.500f), "head_001_r", "hair_000_u");
            AssertParts(outfit.VisibleAt(0), "head_001_r", "hair_000_u");

            void AssertParts(IReadOnlySet<Drawable> parts, params string[] expected)
            {
                string Name(Drawable model) => ReferenceEquals(model, prop.Model) ? "head_000_r" : model.Name;
                Assert.Equal(expected.Order(), parts.Select(Name).Order());
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static string CreateGame(string root)
    {
        string cuts = IvCutsceneTests.CreateGame(root);
        string cutpeds = Path.Combine(root, IvCutscene.Episodes[1].PropArchives[1]);
        LegacyArchiveEditPath.Update(cutpeds, null, null, edit =>
        {
            edit.Replace("street_actor.wdd", GtaIvDrawableResourceWriter.Write(
            [
                WadActorAnimationTests.CreateActorDefinition("head_default", 0) with { Hash = GtaHash.JoaatUtf16("head_000_r") },
                WadActorAnimationTests.CreateActorDefinition("head_first", 20) with { Hash = GtaHash.JoaatUtf16("head_001_r") },
                WadActorAnimationTests.CreateActorDefinition("head_second", 40) with { Hash = GtaHash.JoaatUtf16("head_002_r") },
                WadActorAnimationTests.CreateActorDefinition("hair_default", 4, includeSkeleton: false) with { Hash = GtaHash.JoaatUtf16("hair_000_u") },
                WadActorAnimationTests.CreateActorDefinition("hair_first", 60, includeSkeleton: false) with { Hash = GtaHash.JoaatUtf16("hair_001_u") },
            ], dictionary: true));
            return edit.Replace("street_actor.wtd", WtdTextureDictionaryWriter.Write(
            [
                Solid("head_default", 255, 255, 0), Solid("head_first", 255, 0, 0), Solid("head_second", 0, 0, 255),
                Solid("hair_default", 0, 255, 0), Solid("hair_first", 255, 0, 255),
            ]));
        });
        const string header = """
            [CUTSCENE_HEADER]
            1
            [/CUTSCENE_HEADER]
            [VARIATION]
            16 0 1 0 350
            16 7 0 0 250
            16 0 1 0 -25
            16 0 2 0 100
            16 7 1 0 250
            16 0 2 0 -100
            16 7 0 0 500
            [/VARIATION]
            """;
        const string section = """
            [SECTION_START]
            [ANIM]
            entry
            [/ANIM]
            [MODELS]
            16 street_actor open_valve facial
            [/MODELS]
            [CAMERA]
            shot_cam
            [/CAMERA]
            [SECTION_END]
            """;
        LegacyArchiveEditPath.Update(cuts, null, null, edit =>
            edit.AddFile("wardrobe.cut", Encoding.ASCII.GetBytes(header + "\n" + section + "\n" + section)));
        return cuts;
    }

    static Texture Solid(string name, byte red, byte green, byte blue) => new()
    {
        Name = name, Width = 2, Height = 2, Levels = 1, Stride = 8, Format = TextureFormat.A8R8G8B8,
        Data = [blue, green, red, 255, blue, green, red, 255, blue, green, red, 255, blue, green, red, 255],
    };
}
