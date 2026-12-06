using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6CreatureFurTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "packs.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // Creature fur names only a green 16x16 placeholder; it takes the colours of the skin it grows on: the coyote's body fur
    // draws with the body's texture, at texture coordinates of the body it covers.
    [Gta6GameFact]
    public void CreatureFurTakesTheColoursOfItsSkin()
    {
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
        string[] parts = ["crm_coyote_m_00_body_00", "crm_coyote_m_00_eye_00", "crm_coyote_m_00_fur_body_medium_00", "crm_coyote_m_00_fur_head_medium_00",
            "crm_coyote_m_00_head_00", "crm_coyote_m_00_teeth_00"];
        var coyote = Gta6PedAssembly.Load(Gta6Folder, keys, "crm_coyote_m_00", parts);
        int body = Array.IndexOf(parts, "crm_coyote_m_00_body_00"), head = Array.IndexOf(parts, "crm_coyote_m_00_head_00");
        int bodyFur = Array.IndexOf(parts, "crm_coyote_m_00_fur_body_medium_00"), headFur = Array.IndexOf(parts, "crm_coyote_m_00_fur_head_medium_00");
        Assert.Equal(coyote.Drawables[body].Shaders[0].DiffuseTexture, coyote.Drawables[bodyFur].Shaders[0].DiffuseTexture);
        Assert.Equal(coyote.Drawables[head].Shaders[0].DiffuseTexture, coyote.Drawables[headFur].Shaders[0].DiffuseTexture);
        Assert.All(coyote.Drawables[bodyFur].Shaders, shader => Assert.Equal(Gta6Fur.FurShader, shader.NameHash));
        // The fur's texture coordinates are the body's: they span its layout rather than running along each strand.
        var bodyUv = coyote.Drawables[body].Lods[0].SelectMany(geometry => geometry.TexCoords()!).ToHashSet();
        var furUv = coyote.Drawables[bodyFur].Lods[0].SelectMany(geometry => geometry.TexCoords()!).ToList();
        Assert.True(furUv.Count > 10_000);
        Assert.True(furUv.Count(bodyUv.Contains) > furUv.Count * 0.99, $"{furUv.Count(bodyUv.Contains)} of {furUv.Count} fur vertices on body coordinates");
    }
}
