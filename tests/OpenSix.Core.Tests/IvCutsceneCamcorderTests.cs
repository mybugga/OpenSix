using System.Text;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public sealed class IvCutsceneCamcorderTests
{
    [Fact]
    public void ReadsGlobalInclusiveCamcorderCuesAcrossCutsceneHeaders()
    {
        var document = IvCutscene.LoadDocument(Encoding.ASCII.GetBytes(Definition));
        Assert.Equal(2, document.Sections.Count);
        Assert.Equal([new(200, 450), new(1350, 1600), new(1750, 1810)], document.CamcorderCues);
        var cue = document.CamcorderCues[1];
        Assert.False(cue.Contains(1349));
        Assert.True(cue.Contains(1350));
        Assert.True(cue.Contains(1600));
        Assert.False(cue.Contains(1601));
        Assert.Equal(document.Sections.Count, IvCutscene.Load(Encoding.ASCII.GetBytes(Definition)).Count);
    }

    [Fact]
    public void RejectsInvalidAndUnclosedCamcorderBlocks()
    {
        var invalid = Definition.Replace("200 450", "200 unavailable", StringComparison.Ordinal);
        Assert.Contains("requires two millisecond values", Assert.Throws<InvalidDataException>(() =>
            IvCutscene.LoadDocument(Encoding.ASCII.GetBytes(invalid))).Message);
        var open = Definition.Replace("[/CAMCORDER]", "", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => IvCutscene.LoadDocument(Encoding.ASCII.GetBytes(open)));
    }

    internal static string CreateGame(string root)
    {
        string cuts = IvCutsceneTests.CreateGame(root);
        LegacyArchiveEditPath.Update(cuts, null, null, edit => edit.AddFile("camcorder.cut", Encoding.ASCII.GetBytes(Definition)));
        string textures = Path.Combine(root, "pc", "textures");
        Directory.CreateDirectory(textures);
        File.WriteAllBytes(Path.Combine(textures, "cutscene.wtd"), WtdTextureDictionaryWriter.Write(
        [
            Solid("camcorder_background", 255, 255, 255, 64),
            Solid("camcorder_rec", 255, 0, 0, 255),
            Solid("camcorder_meter", 0, 0, 255, 255),
            Solid("camcorder_battery", 0, 255, 0, 255),
        ]));
        return cuts;
    }

    const string Definition = """
        [CUTSCENE_HEADER]
        1
        [/CUTSCENE_HEADER]
        [CAMCORDER]
        200 450
        1350 1600
        [/CAMCORDER]
        [SECTION_START]
        [ANIM]
        entry
        [/ANIM]
        [MODELS]
        12 valve open_valve
        [/MODELS]
        [CAMERA]
        shot_cam
        [/CAMERA]
        [SECTION_END]
        [CUTSCENE_HEADER]
        1
        [/CUTSCENE_HEADER]
        [CAMCORDER]
        1750 1810
        [/CAMCORDER]
        [SECTION_START]
        [ANIM]
        entry
        [/ANIM]
        [MODELS]
        13 platform slide_platform platform_rotation
        [/MODELS]
        [CAMERA]
        shot_cam
        [/CAMERA]
        [SECTION_END]
        """;

    static Texture Solid(string name, byte red, byte green, byte blue, byte alpha) => new()
    {
        Name = name, Width = 2, Height = 2, Levels = 1, Stride = 8, Format = TextureFormat.A8R8G8B8,
        Data = [blue, green, red, alpha, blue, green, red, alpha, blue, green, red, alpha, blue, green, red, alpha],
    };
}
