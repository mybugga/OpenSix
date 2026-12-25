using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>The game's vehicles and props, as animations and the in-game console take them.</summary>
public class Gta6SceneModelsTests
{
    const string Chest = "prop_am_con_chest_lockup_01a", Bench = "prop_am_bench_int_08a";

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);
    static readonly Lazy<Gta6SceneModels> Models = new(() => new Gta6SceneModels(Gta6GameFactAttribute.Folder, Keys.Value));

    [Fact]
    public void TheModelsUsedLastAreKept()
    {
        // Boxes are made without the game.
        var models = new Gta6SceneModels("", null!);
        Gta6SceneModel Box(int wide) => models.Load(new Gta6SceneObject { Name = "box", Kind = Gta6ObjectKind.Box, Size = new(wide, 1, 1) });
        var (first, second) = (Box(1), Box(2));
        for (int wide = 3; wide <= 2 * Gta6AnimationProject.MostObjects; wide++)
            Box(wide);
        Assert.Same(first, Box(1));
        Box(100);
        // For the newest, the one gives way that hasn't been used for longest.
        Assert.Same(first, Box(1));
        Assert.NotSame(second, Box(2));
    }

    [Gta6GameFact]
    public void AModelThatIsntThereIsLookedForAgain()
    {
        var none = new Gta6SceneObject { Name = "car", Kind = Gta6ObjectKind.Vehicle, Model = "no_such_vehicle" };
        for (int time = 0; time < 2; time++)
            Assert.Contains("no vehicle \"no_such_vehicle\"", Assert.Throws<ArgumentException>(() => Models.Value.Load(none)).Message);
        var car = new Gta6SceneObject { Name = "car", Kind = Gta6ObjectKind.Vehicle, Model = "Mammatus" };
        // Asked for by several at once, it is read once.
        Assert.Single(Enumerable.Range(0, 4).AsParallel().WithDegreeOfParallelism(4).Select(_ => Models.Value.Load(car)).ToArray().Distinct());
    }

    static string[] Found(Gta6ObjectKind kind, string words) => [.. Models.Value.Find(kind, words).Select(model => model.Name)];

    [Gta6GameFact]
    public void TheyAreFoundByWordsAndByHash()
    {
        Assert.Contains(Chest, Found(Gta6ObjectKind.Prop, "chest LOCKUP"));
        // As the console's near gives what it has no name for.
        Assert.Equal([Chest], Found(Gta6ObjectKind.Prop, $"0x{Rpf9Names.Hash(Chest):X16}"));
        Assert.Equal(["mammatus"], Found(Gta6ObjectKind.Vehicle, $"0x{Rpf9Names.Hash("mammatus"):x}"));
        Assert.Empty(Found(Gta6ObjectKind.Vehicle, $"0x{Rpf9Names.Hash(Chest):X16}"));
        Assert.Equal(["Lid"], Models.Value.WithParts(Models.Value.Find(Gta6ObjectKind.Prop, Chest)).Single().Parts.Select(part => part.Bone));
    }

    [Gta6GameFact]
    public void TheConsoleGetsTheirNamesOnce()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        Gta6Console.WriteNames(mods, "object", ["mine"]);
        Models.Value.NameForConsole(mods);
        var lines = File.ReadAllLines(Path.Combine(mods, "opensix", "console", "names.txt"));
        Assert.Equal("object mine", lines[0]);
        Assert.Equal(Found(Gta6ObjectKind.Vehicle, "").Select(name => "vehicle " + name), lines[1..]);
        Directory.Delete(mods, recursive: true);
    }

    // ------------------------------------------------------------------ ported ones

    /// <summary>
    /// A new mods folder with ports whose models are the game's own: my_plane, built on the mammatus and with its driver half a metre ahead,
    /// a statue, and one that is shown instead of a bench.
    /// </summary>
    internal static string WithPorts()
    {
        string mods = Directory.CreateTempSubdirectory("opensix-mods-").FullName;
        using var levels = Rpf9Archive.Open(Path.Combine(Gta6GameFactAttribute.Folder, "levels.rpf"), Keys.Value);
        (byte[] Data, Rpf9Entry Entry) Stock(string archive, string name)
        {
            using var nested = levels.OpenNested(levels.Entries.First(entry => entry.NameHash == Rpf9Names.Hash(archive)));
            var entry = nested.Entries.First(entry => entry.IsResource && entry.NameHash == Rpf9Names.Hash(name));
            return (nested.Extract(entry), entry);
        }
        string At(string file)
        {
            string path = Path.Combine(mods, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }
        void State(string file, object state) => File.WriteAllText(At(file), JsonSerializer.Serialize(state, Gta6PortOptions.Json));

        var pack = new Gta6VehiclePackManifest { Name = "my_plane", Donor = "mammatus", Class = "flyers", SeatMove = [0, 2.4f, 0], ClipSeat = [0.3f, 1, 1], ModelSeat = [0.3f, 1.5f, 1] };
        var files = new Dictionary<string, byte[]>();
        foreach (string body in new[] { "mammatus", "mammatus_hi" })
        {
            var (data, entry) = Stock(Gta6VehiclePort.NestedPath(pack.Class), body);
            pack.Entries.Add(new Gta6VehiclePackEntry(body, body + ".bin", entry.ResourceFlags!.Value, entry.Flags & 0xFF));
            files[body + ".bin"] = data;
        }
        string file = Path.Combine(Gta6ModsPaths.Packs, pack.Name + Gta6VehiclePackManifest.Extension);
        pack.Write(At(file), files);
        State(Gta6ModsPaths.VehicleState, new Gta6VehicleAddonState { Vehicles = [new(pack.Name, pack.Donor, pack.Class, file)] });

        string among = Models.Value.ClassOf(Gta6ObjectKind.Prop, Bench)!;
        var bench = Stock($"levels/americas/props/{among.Insert(among.LastIndexOf('/') + 1, "am_")}", Bench);
        Assert.Equal(Gta6DrawableFile.DrawableKind, bench.Entry.Flags & 0xFF);
        Gta6ObjectAddon[] props = [new() { Name = "statue" }, new() { Name = "wide_bench", Replaces = Bench }];
        foreach (var prop in props)
        {
            prop.Flags = bench.Entry.ResourceFlags!.Value;
            File.WriteAllBytes(At(Path.Combine(Gta6ModsPaths.ObjectModels, prop.Name + ".zdr")), bench.Data);
        }
        State(Gta6ModsPaths.ObjectState, new Gta6ObjectAddonState { Objects = [.. props] });
        return mods;
    }

    [Gta6GameFact]
    public void PortedOnesAreAmongTheGames()
    {
        string mods = WithPorts();
        try
        {
            var models = new Gta6SceneModels(Gta6GameFactAttribute.Folder, Keys.Value, mods);
            Gta6ModelName plane = new("my_plane", Gta6SceneModels.Ported), statue = new("statue", Gta6SceneModels.Ported), bench = new(Bench, Gta6SceneModels.Ported);
            Assert.Equal([plane], models.Find(Gta6ObjectKind.Vehicle, "ported"));
            Assert.Equal([bench, statue], models.Find(Gta6ObjectKind.Prop, "ported"));
            // They come first, and the bench that is shown differently isn't there twice.
            Assert.Equal([plane, .. Models.Value.Find(Gta6ObjectKind.Vehicle, "")], models.Find(Gta6ObjectKind.Vehicle, ""));
            Assert.Equal([bench], models.Find(Gta6ObjectKind.Prop, Bench));
            Assert.Empty(models.WithParts([bench, statue]));

            Gta6SceneModel Load(string name, Gta6ObjectKind kind = Gta6ObjectKind.Vehicle) => models.Load(new Gta6SceneObject { Name = "it", Kind = kind, Model = name });
            var (mine, donor) = (Load("My_Plane"), Load("mammatus"));
            Assert.Equal((donor.Low, donor.High, donor.Spots["yoke_dside"]), (mine.Low, mine.High, mine.Spots["yoke_dside"]));
            // Its driver sits where the pack says; ahead is -Y in a scene.
            Same(donor.Spots["seat_dside_f"].Position - Vector3.UnitY / 2, mine.Spots["seat_dside_f"].Position, 1e-4f);
            Assert.Equal(donor.Spots["seat_pside_f"], mine.Spots["seat_pside_f"]);
            Assert.NotEmpty(Load("statue", Gta6ObjectKind.Prop).Drawables);

            // What others need for a scene: the bench is there without the port too.
            var project = new Gta6AnimationProject();
            foreach (var (kind, model) in new[] { (Gta6ObjectKind.Vehicle, "my_plane"), (Gta6ObjectKind.Vehicle, "mammatus"), (Gta6ObjectKind.Prop, "statue"), (Gta6ObjectKind.Prop, "statue"), (Gta6ObjectKind.Prop, Bench) })
                project.AddObject(kind, model);
            Assert.Equal(["my_plane", "statue"], models.PortedIn(project));

            // Ported anew it is another model, once someone looks for models again. What isn't installed any more is gone.
            Assert.Same(mine, Load("my_plane"));
            File.SetLastWriteTimeUtc(Path.Combine(mods, Gta6ModsPaths.Packs, "my_plane.o6veh"), DateTime.UtcNow.AddMinutes(1));
            models.Find(Gta6ObjectKind.Vehicle, "");
            Assert.NotSame(mine, Load("my_plane"));
            File.Delete(Path.Combine(mods, Gta6ModsPaths.VehicleState));
            Assert.Empty(models.Find(Gta6ObjectKind.Vehicle, "ported"));
            Assert.Contains("no vehicle \"my_plane\"", Assert.Throws<ArgumentException>(() => Load("my_plane")).Message);
        }
        finally
        {
            Directory.Delete(mods, recursive: true);
        }
    }
}
