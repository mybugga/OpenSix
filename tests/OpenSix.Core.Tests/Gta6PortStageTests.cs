using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>What a port tells somebody who watches it, and that watching changes nothing of what it makes.</summary>
public sealed class Gta6PortStageTests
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

    static Texture Colour(string name, byte red) =>
        TextureEncoder.Encode(name, 16, 16, [.. Enumerable.Repeat(new byte[] { 40, 90, red, 255 }, 256).SelectMany(pixel => pixel)], TextureFormat.DXT1, 1);

    // The upper half of a ball about its origin.
    static StaticDrawable Hat(string name, string texture)
    {
        const int rings = 8, sides = 20;
        var vertices = new List<StaticDrawableVertex>();
        for (int r = 0; r <= rings; r++)
            for (int s = 0; s <= sides; s++)
            {
                float down = r * MathF.PI / 2 / rings, round = s * MathF.Tau / sides;
                var normal = new Vector3(MathF.Cos(down), MathF.Sin(down) * MathF.Cos(round), MathF.Sin(down) * MathF.Sin(round));
                vertices.Add(new StaticDrawableVertex(normal * 0.12f, normal, 0xFFFFFFFF) { Texcoord = new(s / (float)sides, r / (float)rings) });
            }
        var indices = new List<ushort>();
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < sides; s++)
            {
                int a = r * (sides + 1) + s, b = a + 1, c = a + sides + 1, d = c + 1;
                indices.AddRange([(ushort)a, (ushort)c, (ushort)d, (ushort)a, (ushort)d, (ushort)b]);
            }
        var definition = StaticDrawableFormats.Default;
        var shader = new StaticDrawableShader(definition, [.. definition.Parameters.Select(parameter =>
            new StaticDrawableShaderValue(parameter.DefaultValue ?? Vector4.Zero, parameter.Name == "DiffuseSampler" ? new(texture) : null))]);
        var bounds = new StaticDrawableBounds(new(-0.12f), new(0.12f));
        var model = new StaticDrawableModel(0, 0xFF, [bounds], [new StaticDrawableGeometry(0, [.. vertices], [.. indices]) { Layout = definition.Layout }]);
        return new StaticDrawable(name, Vector3.Zero, 0.21f, new(bounds.Min, float.NaN), new(bounds.Max, float.NaN), [shader],
            [new(200, [model]), new(400, []), new(600, []), new(800, [])]);
    }

    // A hat in two colours, as a mod's folder has it.
    static void WriteHat(string folder)
    {
        File.WriteAllBytes(Path.Combine(folder, "p_head_000.ydd"), LegacyDrawableWriter.WriteDictionary([new(1, Hat("p_head_000", "p_head_diff_000_a"))], protectMesh: false));
        foreach (var (letter, red) in new[] { ("a", (byte)200), ("b", (byte)20) })
        {
            var colours = new TextureDictionary();
            colours.Textures.Add(Colour($"p_head_diff_000_{letter}", red));
            File.WriteAllBytes(Path.Combine(folder, $"p_head_diff_000_{letter}.ytd"), colours.Save());
        }
    }

    [Gta6GameFact]
    public void WatchingAPortOfClothesChangesNothingOfItsPack()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-stages-").FullName;
        try
        {
            string mod = Path.Combine(folder, "hat");
            Directory.CreateDirectory(mod);
            WriteHat(mod);
            var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
            string Port(string name, Action<Gta6PortStage>? watch)
            {
                string pack = Path.Combine(folder, name + Gta6ModelPack.Extension);
                Gta6ClothingPort.Build(mod, new Gta6ClothingOptions { Name = "hat", Wearer = "jason", Watch = watch }, Gta6Folder, keys, Path.Combine(folder, name), pack);
                return pack;
            }
            var stages = new List<Gta6PortStage>();
            string plain = Port("plain", null), watched = Port("watched", stage =>
            {
                stages.Add(stage with { Moved = stage.Moved?.ToList() });
                // What is done to a stage stays with it.
                foreach (var geometry in stage.Levels.SelectMany(level => level.Lods[0]))
                    Array.Clear(geometry.Indices);
            });
            Assert.Equal(Contents(plain), Contents(watched));

            Gta6PortStep[] steps = [Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Placed, Gta6PortStep.Fitted, Gta6PortStep.Finished];
            Assert.Equal(steps, stages.Select(stage => stage.Step));
            Assert.All(stages, stage =>
            {
                Assert.Equal("p_head_000", stage.Thing);
                Assert.Equal(["a", "b"], stage.Looks.Select(look => look.Name));
                Assert.All(stage.Levels, level => Assert.All(stage.Looks, look =>
                    Assert.All(level.Lods[0], geometry => Assert.Contains(look.Textures, texture => texture.Name == level.Shaders[geometry.ShaderIndex].DiffuseTexture))));
            });
            Assert.Equal(3, stages[^1].Levels.Count);

            foreach (var step in steps)
            {
                string pack = Path.Combine(folder, $"stopped{step}{Gta6ModelPack.Extension}");
                Assert.Throws<OperationCanceledException>(() => Port($"stopped{step}", stage =>
                {
                    if (stage.Step == step)
                        throw new OperationCanceledException();
                }));
                Assert.False(File.Exists(pack));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Gta6GameFact]
    public void WatchingAPortOfAPropChangesNothingOfIt()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-stages-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "o6_dome.ydr"), LegacyDrawableWriter.Write(Hat("o6_dome", "dome"), protectMesh: false));
            var colours = new TextureDictionary();
            colours.Textures.Add(Colour("dome", 200));
            File.WriteAllBytes(Path.Combine(folder, "o6_dome.ytd"), colours.Save());
            var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
            string Port(float? floor, Action<Gta6PortStage>? watch) =>
                Convert.ToHexString(Assert.Single(Gta6ObjectPort.Convert(folder, Gta6Folder, keys, null, null, null, [], floor: floor, watch: watch)).Data);

            foreach (var (floor, steps) in new (float?, Gta6PortStep[])[]
                { (null, [Gta6PortStep.Read, Gta6PortStep.Finished]), (1, [Gta6PortStep.Read, Gta6PortStep.Placed, Gta6PortStep.Finished]) })
            {
                var stages = new List<Gta6PortStage>();
                Assert.Equal(Port(floor, null), Port(floor, stages.Add));
                Assert.Equal(steps, stages.Select(stage => stage.Step));
                Assert.All(stages, stage => Assert.All(stage.Levels, level => Assert.All(level.Lods[0], geometry =>
                    Assert.Contains(Assert.Single(stage.Looks).Textures, texture => texture.Name == level.Shaders[geometry.ShaderIndex].DiffuseTexture && texture.Width == 16))));
                if (floor != null)
                    Assert.All(stages[1].Moved!, way => Assert.Equal(1.12f, way, 2));
                foreach (var step in steps)
                    Assert.Throws<OperationCanceledException>(() => Port(floor, stage =>
                    {
                        if (stage.Step == step)
                            throw new OperationCanceledException();
                    }));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    static IReadOnlyList<(string, string)> Contents(string pack)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(pack);
        return [.. zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            return (entry.FullName, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
        })];
    }

    static List<DrawableGeometry> Strip(int vertices, Vector3 shift) => Gta6PortWatch.Geometries([.. Enumerable.Range(0, vertices).Select(v => Place(v) + shift)], [], [], Triangles(vertices));

    static Vector3 Place(int vertex) => new(vertex / 2, vertex % 2, 0);

    static int[] Triangles(int vertices) => [.. Enumerable.Range(0, vertices - 2).SelectMany(v => new[] { v, v + 1, v + 2 })];

    [Fact]
    public void AStepThatCantBeShownDoesNotStopThePort()
    {
        var (stages, log) = (new List<Gta6PortStage>(), new List<string>());
        var watch = new Gta6PortWatch(stages.Add, log);
        watch.Try("shirt", () => watch.Reached("shirt", Gta6PortStep.Read, [Strip(6, default)]));
        // A geometry without positions.
        watch.Try("shirt", () => watch.Reached("shirt", Gta6PortStep.Trimmed, [[new DrawableGeometry { ShaderIndex = 0, VertexCount = 3, Stride = 0, ComponentFlags = 0, ComponentTypes = 0,
            Vertices = [], Indices = [0, 1, 2] }]]));
        watch.Try("shirt", () => watch.Reached("shirt", Gta6PortStep.Placed, [Strip(6, new(3, 4, 0))]));
        Assert.Equal([Gta6PortStep.Read, Gta6PortStep.Placed], stages.Select(stage => stage.Step));
        Assert.Equal(Enumerable.Repeat(5f, 6), stages[1].Moved);
        Assert.StartsWith("shirt: a step can't be shown", Assert.Single(log));
        // Cancelling does.
        Assert.Throws<OperationCanceledException>(() => watch.Try("shirt", () => throw new OperationCanceledException()));
    }

    [Fact]
    public void AStepSaysHowFarItMovedTheVerticesOfTheOneBefore()
    {
        var stages = new List<Gta6PortStage>();
        var watch = new Gta6PortWatch(stages.Add);
        var look = Gta6PortWatch.Look("a", [Colour("some_name", 1)]);
        watch.Reached("shirt", Gta6PortStep.Coloured, [Strip(6, default)], [look]);
        watch.Reached("shirt", Gta6PortStep.Placed, [Strip(6, new(3, 4, 0))]);
        // Other triangles, and then another thing.
        watch.Reached("shirt", Gta6PortStep.Fitted, [Strip(7, default)]);
        watch.Reached("shoes", Gta6PortStep.Read, [Strip(7, default)]);
        Assert.Null(stages[0].Moved);
        Assert.Equal(Enumerable.Repeat(5f, 6), stages[1].Moved);
        Assert.Null(stages[2].Moved);
        Assert.Null(stages[3].Moved);
        Assert.Equal([1, 1, 1, 0], stages.Select(stage => stage.Looks.Count));
        Assert.Equal((new Vector3(3, 4, 0), new Vector3(5, 5, 0)), (stages[1].Levels[0].BoundsMin, stages[1].Levels[0].BoundsMax));
    }

    [Theory]
    [InlineData(ushort.MaxValue)]
    [InlineData(ushort.MaxValue + 1)]
    [InlineData(150_000)]
    public void AMeshOfAnySizeIsShownWhole(int vertices)
    {
        var geometries = Strip(vertices, default);
        Assert.Equal(vertices > ushort.MaxValue, geometries.Count > 1);
        Assert.All(geometries, geometry => Assert.True(geometry.LayoutMatchesStride()));
        var corners = geometries.SelectMany(geometry =>
        {
            var positions = geometry.Positions();
            return geometry.Indices.Select(index => positions[index]);
        });
        Assert.True(corners.SequenceEqual(Triangles(vertices).Select(Place)));
    }
}
