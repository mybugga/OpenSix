using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Tools;
using OpenSix.Core.Tools;

namespace OpenSix.Core.Tests;

/// <summary>What a vehicle port tells somebody who watches it, and that watching changes nothing of what it makes.</summary>
public sealed class Gta6VehicleStagesTests
{
    static string Gta6Folder => Environment.GetEnvironmentVariable("OPENSIX_GTA6") ?? "";

    sealed class Gta6GameFactAttribute : FactAttribute
    {
        public Gta6GameFactAttribute()
        {
            if (!File.Exists(Path.Combine(Gta6Folder, "levels.rpf")) || !File.Exists(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName)))
                Skip = "The GTA VI Xbox Series files are not available.";
        }
    }

    // A gently bent sheet of side x side squares.
    static Gta6VehiclePart Sheet(string bone, string kind, int side, Vector3 at, Vector3 across, Vector3 along, string material = "")
    {
        var up = Vector3.Normalize(Vector3.Cross(across, along));
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int y = 0; y <= side; y++)
            for (int x = 0; x <= side; x++)
                positions.Add(at + across * x / side + along * y / side + up * (0.02f * MathF.Sin(x * MathF.PI / side)));
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int a = y * (side + 1) + x, b = a + 1, c = a + side + 1, d = c + 1;
                indices.AddRange([a, b, d, a, d, c]);
            }
        return new(bone, bone, material, "", "", [.. positions], [.. positions.Select(_ => up)],
            [.. positions.Select((_, i) => new Vector2(i % (side + 1), i / (side + 1)) / side)], [.. indices], kind);
    }

    static byte[] Pixels(int side) => [.. Enumerable.Range(0, side * side).SelectMany(i => new byte[] { (byte)(i % side), 90, 200, 255 })];

    static int TrianglesOf(Core.Formats.Gtav.Drawable level) => level.Lods[0].Sum(geometry => geometry.Indices.Length / 3);

    [Fact]
    public void AVehiclesStepsShowItsPartsAndLeaveThemAsTheyAre()
    {
        Gta6VehiclePart body = Sheet("chassis", Gta6VehiclePart.Paint, 4, default, Vector3.UnitX, Vector3.UnitY),
            seats = Sheet("chassis", Gta6VehiclePart.Tiled, 4, default, Vector3.UnitX, Vector3.UnitY, "leather"),
            window = Sheet("window_lf", Gta6VehiclePart.Glass, 4, default, Vector3.UnitX, Vector3.UnitY), bar = Sheet("siren1", Gta6VehiclePart.Textured, 4, default, Vector3.UnitX, Vector3.UnitY);
        var textures = new Gta6VehicleTextures("o6_car", Pixels(16), 16, 16) { Tiles = [new("leather", Pixels(8), 8, 8, 4, default, 0, 1)] };
        string before = Hash(body, seats, window, bar), map = Convert.ToHexString(textures.Bgra);
        var stages = new List<Gta6PortStage>();
        var log = new List<string>();
        var told = new Gta6VehicleStages("o6_car", stages.Add, log.Add);
        told.Read([window, body, seats, bar], textures);
        told.Placed([window, body, seats, bar], new Gta6VehicleFit(new(2, 1, 1), new(0, 0, 3)));
        // (A door that opens as another of the donor's keeps its shape.)
        told.Trimmed([window with { Bone = "window_rf" }, body, seats]);
        told.Hull([new("hull", "chassis", [default, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]), new("box", "chassis", body.Positions, body.Indices, "box")]);
        told.Hull([]);
        Assert.Empty(log);

        Assert.Equal([Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Placed, Gta6PortStep.Trimmed, Gta6PortStep.Hull], stages.Select(stage => stage.Step));
        Assert.Equal([128, 128, 128, 96, 1], stages.Select(stage => TrianglesOf(Assert.Single(stage.Levels))));
        Assert.All(stages, stage => Assert.All(stage.Levels[0].Lods[0], geometry =>
            Assert.Contains(stage.Looks[0].Textures, texture => texture.Name == stage.Levels[0].Shaders[geometry.ShaderIndex].DiffuseTexture)));
        // What is seen through is drawn last, and a repeated map's coordinates go over it as often as it repeats.
        var coloured = stages[1].Levels[0].Lods[0];
        Assert.Equal(coloured.Max(geometry => geometry.ShaderIndex), coloured[^1].ShaderIndex);
        Assert.Contains(coloured, geometry => geometry.TexCoords()!.Max(at => at.X) == 4);
        Assert.All(stages[1].Moved!, way => Assert.Equal(0, way));
        Assert.Equal(3, stages[2].Moved!.Min(), 3);
        Assert.Null(stages[3].Moved);
        Assert.Contains(stages[4].Levels[0].Lods[0][0].Positions(), at => at == new Vector3(2, 0, 3));

        Assert.Equal(before, Hash(body, seats, window, bar));
        Assert.Equal(map, Convert.ToHexString(textures.Bgra));
        // The port encodes its maps itself, under its own names.
        Assert.Equal("o6_car_atlas", textures.Atlas().Name);
        Assert.Equal("o6_car_tile0", textures.TileColour(0).Name);
    }

    [Fact]
    public void AStepThatCantBeShownLeavesThePortAlone()
    {
        var part = Sheet("chassis", Gta6VehiclePart.Paint, 4, default, Vector3.UnitX, Vector3.UnitY);
        var stages = new List<Gta6PortStage>();
        var log = new List<string>();
        var told = new Gta6VehicleStages("o6_car", stages.Add, log.Add);
        told.Read([part with { Positions = null! }], null);
        told.Built(new([1, 2, 3], 0, 0, 0, []), 0);
        Assert.Empty(stages);
        Assert.Equal(2, log.Count);
        told.Read([part], null);
        Assert.Single(stages);

        var cancelled = new Gta6VehicleStages("o6_car", _ => throw new OperationCanceledException(), log.Add);
        Assert.Throws<OperationCanceledException>(() => cancelled.Read([part], null));
        var failing = new Gta6VehicleStages("o6_car", _ => throw new InvalidOperationException("no window"), log.Add);
        failing.Read([part], null);
        Assert.Contains("no window", log[^1]);
    }

    [Theory]
    [InlineData(380, true)]
    [InlineData(400, false)]
    public void OnlyAVehicleTooFineToTurnIsShownThinner(int side, bool whole)
    {
        var part = Sheet("chassis", Gta6VehiclePart.Paint, side, default, Vector3.UnitX, Vector3.UnitY);
        var stages = new List<Gta6PortStage>();
        var told = new Gta6VehicleStages("o6_car", stages.Add, line => Assert.Fail(line));
        told.Read([part], null);
        told.Placed([part], Gta6VehicleFit.None);
        Assert.Equal([Gta6PortStep.Read, Gta6PortStep.Placed], stages.Select(stage => stage.Step));
        Assert.All(stages, stage =>
        {
            int triangles = TrianglesOf(Assert.Single(stage.Levels));
            if (whole)
                Assert.Equal(side * side * 2, triangles);
            else
                Assert.InRange(triangles, Gta6PortStage.MostTurned / 2, Gta6PortStage.MostTurned);
        });
    }

    // Every square with texture coordinates of its own: nothing but seams, which hold the simplifier up.
    [Fact]
    public void AVehicleOfNothingButSeamsIsThinnedToo()
    {
        var whole = Sheet("chassis", Gta6VehiclePart.Textured, 400, default, Vector3.UnitX, Vector3.UnitY);
        var part = whole with { Positions = [.. whole.Indices.Select(i => whole.Positions[i])], Normals = [.. whole.Indices.Select(i => whole.Normals[i])],
            TexCoords = [.. whole.Indices.Select((i, corner) => whole.TexCoords[i] + new Vector2(corner / 6 % 7, 0))], Indices = [.. Enumerable.Range(0, whole.Indices.Length)] };
        var stages = new List<Gta6PortStage>();
        new Gta6VehicleStages("o6_car", stages.Add, line => Assert.Fail(line)).Read([part], null);
        Assert.InRange(TrianglesOf(Assert.Single(Assert.Single(stages).Levels)), Gta6PortStage.MostTurned / 2, Gta6PortStage.MostTurned);
    }

    // From an export as Blender leaves it, so the port has everything but the reading.
    [Gta6GameFact]
    public async Task WatchingAPortOfAVehicleChangesNothingOfIt()
    {
        string folder = Directory.CreateTempSubdirectory("opensix-vehicle-stages-").FullName;
        try
        {
            string model = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "mod")).FullName, "o6car.yft"), work = Directory.CreateDirectory(Path.Combine(folder, "work")).FullName;
            File.WriteAllText(model, "");
            File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddHours(-1));
            // (Written out on their first use, and an export older than they are is made again.)
            foreach (string script in new[] { "export_vehicle.py", "export_collision.py" })
                BlenderRunner.ScriptPath(script);
            WriteExport(Path.Combine(work, "o6car"));
            var keys = Rpf9Keys.FindInExecutable(Path.Combine(Gta6Folder, Rpf9Keys.ExecutableName))!;
            async Task<IReadOnlyList<(string, string)>> Port(Action<Gta6PortStage>? watch) =>
                Contents(await Gta6VehiclePort.PortAsync(model, "o6car", Gta6Folder, keys, "no-blender", work, watch: watch));

            var stages = new List<Gta6PortStage>();
            var unwatched = await Port(null);
            // (Nothing but the watcher's cancelling stops a port: this one fails at every step. A port takes some 25 seconds.)
            Assert.Equal(unwatched, await Port(stage =>
            {
                stages.Add(stage);
                throw new InvalidDataException();
            }));
            Gta6PortStep[] steps = [Gta6PortStep.Read, Gta6PortStep.Coloured, Gta6PortStep.Placed, Gta6PortStep.Hull, Gta6PortStep.Built, Gta6PortStep.Finished];
            Assert.Equal(steps, stages.Select(stage => stage.Step));
            Assert.True(stages[^1].Levels.Count > stages[^2].Levels.Count);
            File.Delete(Path.Combine(work, "o6car" + Gta6VehiclePackManifest.Extension));
            await Assert.ThrowsAsync<OperationCanceledException>(() => Port(_ => throw new OperationCanceledException()));
            Assert.False(File.Exists(Path.Combine(work, "o6car" + Gta6VehiclePackManifest.Extension)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A car of a few sheets, with its bones and its collision.
    static void WriteExport(string stem)
    {
        var bones = new Dictionary<string, Vector3>
        {
            ["chassis"] = default, ["wheel_lf"] = new(-0.8f, 1.4f, 0), ["wheel_rf"] = new(0.8f, 1.4f, 0), ["wheel_lr"] = new(-0.8f, -1.4f, 0), ["wheel_rr"] = new(0.8f, -1.4f, 0),
            ["seat_dside_f"] = new(-0.4f, 0.1f, 0.2f), ["seat_pside_f"] = new(0.4f, 0.1f, 0.2f), ["steeringwheel"] = new(-0.4f, 0.6f, 0.5f), ["windscreen"] = new(0, 0.7f, 0.6f),
        };
        var parts = new List<Gta6VehiclePart>
        {
            Sheet("chassis", Gta6VehiclePart.Paint, 12, new(-0.9f, -2.2f, 0.5f), new(1.8f, 0, 0), new(0, 4.4f, 0)),
            Sheet("chassis", Gta6VehiclePart.Textured, 12, new(-0.8f, -2, 0), new(1.6f, 0, 0), new(0, 4, 0)),
            Sheet("windscreen", Gta6VehiclePart.Glass, 6, new(-0.7f, 0.9f, 0.5f), new(1.4f, 0, 0), new(0, -0.5f, 0.5f)),
        };
        foreach (var (bone, at) in bones.Where(bone => bone.Key.StartsWith("wheel_", StringComparison.Ordinal)))
            foreach (float turn in new[] { 0, MathF.PI / 2 })
                parts.Add(Sheet(bone, Gta6VehiclePart.Textured, 6, at + new Vector3(-0.1f, -0.33f * MathF.Cos(turn), -0.33f * MathF.Sin(turn)), new(0.2f, 0, 0), new(0, 0.66f * MathF.Cos(turn), 0.66f * MathF.Sin(turn))));

        var blob = new MemoryStream();
        using var writer = new BinaryWriter(blob);
        var listed = new List<object>();
        foreach (var part in parts)
        {
            listed.Add(new { bone = part.Bone, @object = part.Object, material = part.Material, shader = part.Shader, layer = part.Layer, category = part.Category,
                vertices = part.Positions.Length, indices = part.Indices.Length, at = (int)blob.Position });
            for (int v = 0; v < part.Positions.Length; v++)
                foreach (float value in new[] { part.Positions[v].X, part.Positions[v].Y, part.Positions[v].Z, part.Normals[v].X, part.Normals[v].Y, part.Normals[v].Z, part.TexCoords[v].X, part.TexCoords[v].Y })
                    writer.Write(value);
            foreach (int index in part.Indices)
                writer.Write(index);
        }
        writer.Flush();
        File.WriteAllBytes(stem + ".bin", blob.ToArray());
        File.WriteAllBytes(stem + "_atlas.bgra", [.. BitConverter.GetBytes(64), .. BitConverter.GetBytes(64), .. Pixels(64)]);
        File.WriteAllText(stem + "_collision.json", JsonSerializer.Serialize(new { bounds = new[] { new { bound = "hull", bone = "chassis", type = "geometry",
            positions = parts[0].Positions.Concat(parts[1].Positions).SelectMany(at => new[] { at.X, at.Y, at.Z }).ToArray(),
            indices = parts[0].Indices.Concat(parts[1].Indices.Select(index => index + parts[0].Positions.Length)).ToArray() } } }));
        // (Indented: the port looks for "wheels": true as Blender's Python writes it.)
        File.WriteAllText(stem + ".json", JsonSerializer.Serialize(new { wheels = true, parts = listed, bones = bones.ToDictionary(bone => bone.Key, bone => new[] { bone.Value.X, bone.Value.Y, bone.Value.Z }) },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    static string Hash(params Gta6VehiclePart[] parts) => string.Join(' ', parts.Select(part =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(part, new JsonSerializerOptions { IncludeFields = true })))));

    static IReadOnlyList<(string, string)> Contents(string pack)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(pack);
        return [.. zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            return (entry.FullName, Convert.ToHexString(SHA256.HashData(stream)));
        })];
    }
}
