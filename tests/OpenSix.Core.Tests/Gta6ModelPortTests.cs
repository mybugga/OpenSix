using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>The model porter's choices: where each drawable goes, what is cut, the colour atlas, the addon's outfits.</summary>
public class Gta6ModelPortTests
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

    static Rpf9Keys? keys;
    static Rpf9Keys Keys => keys ??= Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;

    // ex_dtchdt_m_00's default outfit: eight parts.
    static readonly string[] DemonParts =
    [
        "schelmetdemon_mr1_000_regular_ws00_full", "schornsdemon_mr1_000_regular_ws00_full", "scupperaccsdemon_mr1_001_regular_ws00_full",
        "sc_slow_demon_bodylowergen_mr1_000_o_full", "scloweraccsdemon_mr1_001_regular_ws00_full", "sc_slow_demon_head_mr1_gen_000_o_full",
        "sc_slow_demon_bodyuppergen_mr1_000_o_full", "sc_slow_demon_head_mr1_gen_000_o_eyes_full",
    ];

    static Gta6PortOptions Options(params string[] drawables) =>
        new() { Parts = [.. drawables.Select(d => new Gta6PortPart { Drawable = d })] };

    // Ezio keeps his torso and legs in accs and task: with every component chosen, each gets a part (none is left out
    // while a template part sits hidden), and nothing goes into the eyes.
    [Fact]
    public void EveryChosenDrawableGetsATemplatePart()
    {
        var options = Options("accs_000_u", "berd_000_u", "feet_000_u", "hair_000_u", "hand_000_r", "head_000_r", "task_000_u", "teef_000_u");
        Gta6ModelPort.AutoMap(options, DemonParts);
        Assert.All(options.Parts, part => Assert.Single(part.Targets));
        Assert.DoesNotContain(options.Parts, part => part.Targets[0].Contains("_eyes", StringComparison.Ordinal));
        Assert.Equal(["sc_slow_demon_head_mr1_gen_000_o_eyes_full"], options.Hide);
        Assert.Equal(8, options.Parts.Select(p => p.Targets[0]).Distinct().Count() + 1);
    }

    // More drawables than template parts: the rest are built with a related one (a vest over the torso).
    [Fact]
    public void DrawablesBeyondTheTemplatesPartsShareARelatedOne()
    {
        var options = Options("accs_000_u", "berd_000_u", "feet_000_u", "hair_000_u", "hand_000_r", "head_000_r", "jbib_000_u", "lowr_000_u",
            "task_000_u", "teef_000_u", "uppr_000_u");
        Gta6ModelPort.AutoMap(options, DemonParts);
        Assert.All(options.Parts, part => Assert.Single(part.Targets));
        string Target(string drawable) => options.Parts.First(p => p.Drawable == drawable).Targets[0];
        Assert.Equal("sc_slow_demon_bodyuppergen_mr1_000_o_full", Target("uppr_000_u"));
        Assert.Equal("sc_slow_demon_bodylowergen_mr1_000_o_full", Target("lowr_000_u"));
        // Seven non-eye parts for eleven drawables: four share, each with the torso (task, jbib, accs) or the head (berd).
        Assert.Equal(7, options.Parts.Select(p => p.Targets[0]).Distinct().Count());
        foreach (string shared in options.Parts.GroupBy(p => p.Targets[0]).Where(g => g.Count() > 1).Select(g => g.Key))
            Assert.Contains(shared, (string[])["sc_slow_demon_bodyuppergen_mr1_000_o_full", "sc_slow_demon_head_mr1_gen_000_o_full"]);
        Assert.Equal(["sc_slow_demon_head_mr1_gen_000_o_eyes_full"], options.Hide);
    }

    // Only the shaders that draw see-through are cut: Red Skull's plain "ped" legs (junk in their alpha) stay whole.
    [Fact]
    public void OnlySeeThroughShadersAreCut()
    {
        DrawableShader Shader(string name, string texture)
        {
            var shader = new DrawableShader { NameHash = GtaHash.Joaat(name) };
            shader.Textures[DrawableShader.DiffuseSampler] = texture;
            return shader;
        }
        var redSkull = new[] { Shader("ped", "lowr_diff_000_a_uni") };
        Assert.False(Gta6PortColours.MaySeeThrough(redSkull, "lowr_diff_000_a_uni"));
        var hair = new[] { Shader("ped_hair_cutout_alpha", "hair_diff_000_a_whi"), Shader("ped", "head_diff_000_a_whi") };
        Assert.True(Gta6PortColours.MaySeeThrough(hair, "hair_diff_000_a_whi"));
        Assert.False(Gta6PortColours.MaySeeThrough(hair, "head_diff_000_a_whi.001"));
        // One colour map on a solid shader and a see-through fringe (Mai's shorts): the import numbers the second material.
        var shorts = new[] { Shader("ped", "lowr_diff_000_a_uni"), Shader("ped_alpha", "lowr_diff_000_a_uni") };
        string[] materials = ["lowr_diff_000_a_uni", "lowr_diff_000_a_uni.001"];
        Assert.False(Gta6PortColours.MaySeeThrough(shorts, materials[0], materials));
        Assert.True(Gta6PortColours.MaySeeThrough(shorts, materials[1], materials));
        // Numbered across the whole import (another drawable took ".001"): still in order.
        Assert.True(Gta6PortColours.MaySeeThrough(shorts, "lowr_diff_000_a_uni.004", ["lowr_diff_000_a_uni", "lowr_diff_000_a_uni.004"]));
        // Materials named after their shader, and a model file (nothing known): as named, else cut.
        Assert.True(Gta6PortColours.MaySeeThrough(null, "ped_hair_cutout_alpha"));
        Assert.False(Gta6PortColours.MaySeeThrough(null, "ped.002"));
        Assert.True(Gta6PortColours.MaySeeThrough(null, "Material_12"));
    }

    static Texture Solid(string name, int size, byte blue, byte green, byte red)
    {
        var data = new byte[size * size * 4];
        for (int i = 0; i < data.Length; i += 4)
            (data[i], data[i + 1], data[i + 2], data[i + 3]) = (blue, green, red, 255);
        return new Texture { Name = name, Width = size, Height = size, Levels = 1, Stride = size * 4, Format = TextureFormat.A8R8G8B8, Data = data };
    }

    // Several colour maps side by side in one; each geometry's UVs land inside its own map's cell, so it shows its colours.
    [Fact]
    public void ColourMapsGoSideBySideAndUvsFollow()
    {
        var maps = new[] { Solid("red", 256, 0, 0, 255), Solid("green", 128, 0, 255, 0), Solid("blue", 64, 255, 0, 0) };
        var atlas = Gta6PortColours.Build(maps, 2048, "test_atlas");
        Assert.Equal((512, 512), (atlas.Width, atlas.Height));
        Assert.Equal(TextureFormat.DXT1, atlas.Texture.Format);
        Assert.Equal(3, atlas.Cells.Count);

        // A geometry of the glTF reader's layout (uv0 f32x2 at +32) whose UVs span its whole map, one corner past it.
        const int Stride = 40;
        Vector2[] uvs = [new(0, 0), new(1, 0), new(0.5f, 1), new(1.5f, 0.25f)];
        var vertices = new byte[uvs.Length * Stride];
        for (int v = 0; v < uvs.Length; v++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 32), uvs[v].X);
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 36), uvs[v].Y);
        }
        var geometry = new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = uvs.Length, Stride = Stride, ComponentFlags = 0b100_1111,
            ComponentTypes = 6ul | 8ul << 4 | 9ul << 8 | 6ul << 12 | 5ul << 24, Vertices = vertices, Indices = [0, 1, 2, 1, 3, 2],
        };
        for (int cell = 0; cell < maps.Length; cell++)
        {
            var (offset, scale) = atlas.Cells[cell];
            var moved = Gta6PortColours.IntoCell(geometry, offset, scale).TexCoords(0)!;
            var colour = maps[cell].Data.AsSpan(0, 4).ToArray();
            foreach (var uv in moved)
            {
                Assert.InRange(uv.X, offset.X, offset.X + scale.X);
                Assert.InRange(uv.Y, offset.Y, offset.Y + scale.Y);
                int x = (int)(uv.X * atlas.Width), y = (int)(uv.Y * atlas.Height);
                Assert.Equal(colour[..3], atlas.Pixels.AsSpan((y * atlas.Width + x) * 4, 3).ToArray());
            }
        }
        // The source geometry is left as it was.
        Assert.Equal(uvs, geometry.TexCoords(0));
    }

    static DrawableGeometry Box(Vector3 low, Vector3 high)
    {
        const int Stride = 40;
        Vector3[] corners = [low, high, new(low.X, high.Y, low.Z)];
        var vertices = new byte[corners.Length * Stride];
        for (int v = 0; v < corners.Length; v++)
            for (int c = 0; c < 3; c++)
                BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + c * 4), corners[v][c]);
        return new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = corners.Length, Stride = Stride, ComponentFlags = 0b100_1111,
            ComponentTypes = 6ul | 8ul << 4 | 9ul << 8 | 6ul << 12 | 5ul << 24, Vertices = vertices, Indices = [0, 1, 2],
        };
    }

    // A hair's layers are kept down to its scalp only when they are shells round one another (Thor's, head-sized), not
    // when the "hair" holds a hood, shirt and sleeves (Ezio's: one layer a metre wide).
    [Fact]
    public void OnlyShellLayersAreTreatedAsHair()
    {
        DrawableGeometry[] thor = [Box(new(-0.08f, -0.14f, 0.68f), new(0.08f, 0.02f, 0.80f)), Box(new(-0.08f, -0.14f, 0.60f), new(0.08f, 0.08f, 0.80f))];
        DrawableGeometry[] ezio = [Box(new(-0.1f, -0.14f, 0.39f), new(0.1f, 0.11f, 0.63f)), Box(new(-0.5f, -0.18f, 0.01f), new(0.5f, 0.17f, 0.83f))];
        Assert.True(Gta6ModelPort.AreShells(thor, 0));
        Assert.False(Gta6ModelPort.AreShells(ezio, 0));
    }

    // A small character's size stays within the outfit scales the game's own peds use: below them it had no effect.
    [Fact]
    public void SizesStayWithinTheGamesOwn()
    {
        Assert.Equal(0.86f, Gta6PortSource.LeastScale);
        Assert.Equal(1.11f, Gta6PortSource.MostScale);
    }

    // A cut keeps a geometry's opaque triangles and drops one that is all see-through.
    [Fact]
    public void CutOutDropsSeeThroughTriangles()
    {
        var pixels = new byte[2 * 1 * 4];
        (pixels[3], pixels[7]) = (255, 0);   // left half opaque, right half clear
        const int Stride = 40;
        Vector2[] uvs = [new(0.1f, 0.5f), new(0.2f, 0.5f), new(0.15f, 0.6f), new(0.8f, 0.5f), new(0.9f, 0.5f), new(0.85f, 0.6f)];
        var vertices = new byte[uvs.Length * Stride];
        for (int v = 0; v < uvs.Length; v++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 32), uvs[v].X);
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(v * Stride + 36), uvs[v].Y);
        }
        var geometry = new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = uvs.Length, Stride = Stride, ComponentFlags = 0b100_1111,
            ComponentTypes = 6ul | 8ul << 4 | 9ul << 8 | 6ul << 12 | 5ul << 24, Vertices = vertices, Indices = [0, 1, 2, 3, 4, 5],
        };
        var (kept, dropped, total) = Gta6AddonParts.CutOut(geometry, pixels, 2, 1);
        Assert.Equal((1, 2), (dropped, total));
        Assert.Equal([0, 1, 2], kept!.Indices);
        Assert.Null(Gta6AddonParts.CutOut(new DrawableGeometry
        {
            ShaderIndex = 0, VertexCount = uvs.Length, Stride = Stride, ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes, Vertices = vertices, Indices = [3, 4, 5],
        }, pixels, 2, 1).Kept);
    }

    // An addon gets only its template's default outfit: cs_mandy has nine, and the game dresses a ped in any of them, so
    // the eight a port doesn't replace came out as Mandy.
    [Gta6GameFact]
    public void AnAddonGetsOnlyItsTemplatesDefaultOutfit()
    {
        using var packs = Rpf9Archive.Open(Path.Combine(Gta6Folder, "packs.rpf"), Keys);
        var entry = packs.Entries.First(e => !e.IsArchive && !e.IsResource && e.NameHash == Rpf9Names.Hash(Gta6AddonPeds.KitpedPath));
        var kitped = packs.Extract(entry);
        var mandy = Gta6CharacterKits.PedOutfitsOf(Gta6Pso.Load(kitped), "cs_mandy");
        Assert.True(mandy.Count > 1);

        var written = Gta6AddonPeds.OwnOutfits(kitped, [("opensix_test_mandy", "cs_mandy", new Dictionary<uint, uint>(), 0.55f)]);
        var outfits = Gta6CharacterKits.PedOutfitsOf(Gta6Pso.Load(written), "opensix_test_mandy");
        var only = Assert.Single(outfits);
        Assert.Equal((mandy[0].Name, mandy[0].Outfit), (only.Name, only.Outfit));
        Assert.Equal(0.55f, only.Scale);
        // The template's own list is as it was.
        Assert.Equal(mandy, Gta6CharacterKits.PedOutfitsOf(Gta6Pso.Load(written), "cs_mandy"));
    }
}
