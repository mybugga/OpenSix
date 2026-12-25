using System.Globalization;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

/// <summary>Particle effects in animations: what they go with, when they play, and what the in-game console is told of them.</summary>
public class Gta6SceneEffectsTests
{
    // One effect that goes on and one that ends by itself. Their particles live for half a second and stay where they are made.
    static readonly Gta6ParticleEffects Dictionary = MakeDictionary();

    static Gta6ParticleEffects MakeDictionary()
    {
        static Gta6KeyframeProperty Property(string name, float x, float y, float z = 0) => new(GtaHash.Joaat(name), [new Gta6Keyframe(0, new Vector4(x, y, z, 0))]);
        static Gta6ParticleEffectRule Effect(string name, bool loops) => new(name, [new("puff", "puff")], [], []) { Loops = loops, Duration = (1, 1) };
        return new Gta6ParticleEffects("fx", [Effect("fx_smoke", true), Effect("fx_burst", false)],
            [new("puff", [], [Property("ptxEmitterRule:m_spawnRateOverTimeKFP", 60, 60), Property("ptxEmitterRule:m_particleLifeKFP", 0.5f, 0.5f)])],
            [new("puff", [new("ptxu_Size", null, [Property("ptxu_Size:m_whdMinKFP", 0.1f, 0.1f, 0.1f), Property("ptxu_Size:m_whdMaxKFP", 0.1f, 0.1f, 0.1f)])], [], [], [])], [], [], []);
    }

    internal static readonly Gta6SceneAssets Assets = Gta6AnimationSceneTests.Assets with
    {
        Effects = name => name.Equals("fx", StringComparison.OrdinalIgnoreCase) ? Dictionary : throw new ArgumentException($"The game has no particle dictionary \"{name}\"."),
    };

    static Gta6AnimationProject Edited(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), Assets);

    static Gta6SceneEffect Added(string json) => Assert.Single(Edited(new Gta6AnimationProject { LastFrame = 30 }, json).Effects);

    static void Same(Gta6Placement expected, Gta6Placement actual)
    {
        Gta6AnimationSceneTests.Same(expected.Position, actual.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(expected.Turn, actual.Turn)) > 0.9999f, $"{expected.Turn} vs {actual.Turn}");
    }

    // His hand goes up, a car drives off, and there is smoke at a place, on the hand, on the car and on its wheel.
    static Gta6AnimationProject Smoky() => Edited(new Gta6AnimationProject { Name = "smoky", LastFrame = 40 }, """
        [{"op":"key","bone":"R_UpperArm","frame":0,"aim":"down"},{"op":"key","bone":"R_UpperArm","frame":40,"aim":"up"},
         {"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,0,0]},
         {"op":"key","who":"car","frame":0},{"op":"key","who":"car","frame":40,"place":[0,-4,0],"turnBy":[0,0,50]},
         {"op":"add","what":"effect","effect":"fx/fx_smoke","name":"ground","at":[1,-2,0.5],"heading":90,"from":5,"to":20,"scale":2},
         {"op":"add","what":"effect","effect":"fx/fx_smoke","name":"hand","on":"ped1","spot":"R_Hand","at":[0.1,0.2,0.3],"turn":[20,30,40]},
         {"op":"add","what":"effect","effect":"fx/fx_burst","name":"bang","on":"car","at":[0,2,0.1],"turn":[90,0,0],"from":10},
         {"op":"add","what":"effect","effect":"fx/fx_smoke","name":"wheel","on":"car","spot":"WHEEL_LR","from":15}]
        """);

    [Fact]
    public void AnEffectGoesWithWhatItIsOn()
    {
        var project = Smoky();
        var scene = new Gta6Scene(project, Assets);
        var smoke = project.Effect("ground")!;
        Same(new(new(1, -2, -0.5f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)), scene.Place(smoke, 0));
        Assert.Equal((5, 20, 2f, null), (smoke.From, smoke.To, smoke.Scale, smoke.On));

        var turned = Gta6AnimationProject.FromAngles(new(20, 30, 40));
        foreach (int frame in new[] { 0, 17, 40 })
        {
            Same(scene.Spot("ped1", "SKEL_R_Hand", frame).Apply(new Gta6Placement(new(0.1f, 0.2f, 0.3f), turned)), scene.Place(project.Effect("hand")!, frame));
            Same(scene.Place(project.Object("car")!, frame).Apply(new Gta6Placement(new(0, 2, 0.1f), Gta6AnimationProject.FromAngles(new(90, 0, 0)))), scene.Place(project.Effect("bang")!, frame));
            Same(scene.Spot("car", "wheel_lr", frame), scene.Place(project.Effect("wheel")!, frame));
        }
        // A ped always has it on a bone, the right hand if nothing is said; one is put before the first ped if no place is.
        Assert.Equal("SKEL_R_Hand", Added("""[{"op":"add","what":"effect","effect":"fx/fx_smoke","on":"ped1"}]""").Spot);
        Assert.Equal(new Vector3(0, -1, 0.5f), Added("""[{"op":"add","what":"effect","effect":"FX/FX_smoke"}]""").At);
    }

    [Theory]
    [InlineData("""{"op":"add","what":"effect"}""", "Say which effect")]
    [InlineData("""{"op":"add","what":"effect","effect":"smoke"}""", "is no effect")]
    [InlineData("""{"op":"add","what":"effect","effect":"none/fx_smoke"}""", "no particle dictionary")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/other"}""", "other")]
    [InlineData("""{"op":"add","what":"effect","effect":"mine.o6fx"}""", "There is no file")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","on":"car"}""", "The scene has no \"car\"")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","on":"ped1","spot":"R_Hoof"}""", "R_Hoof")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","on":"wall"}""", "is a box")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","on":"smoke"}""", "is an effect itself")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","spot":"R_Hand"}""", "on what")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","from":20,"to":10}""", "before it starts")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","from":31}""", "31")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_smoke","scale":0}""", "scale")]
    [InlineData("""{"op":"add","what":"effect","effect":"fx/fx_burst","to":20}""", "ends by itself")]
    [InlineData("""{"op":"set","who":"smoke","seat":"car"}""", "is no ped")]
    [InlineData("""{"op":"set","who":"smoke","model":"bison"}""", "is no object")]
    [InlineData("""{"op":"set","who":"ped1","effect":"fx/fx_smoke"}""", "is no effect")]
    [InlineData("""{"op":"set","who":"wall","to":10}""", "is no effect")]
    [InlineData("""{"op":"key","who":"smoke","frame":0}""", "has no keys")]
    [InlineData("""{"op":"hold","who":"wall","on":"smoke","from":0,"to":10}""", "smoke")]
    public void WhatCantBeIsRefused(string edit, string why)
    {
        var project = Edited(new Gta6AnimationProject { LastFrame = 30 }, """[{"op":"add","what":"box","name":"wall"},{"op":"add","what":"effect","effect":"fx/fx_smoke","name":"smoke"}]""");
        string before = project.Save();
        Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(() => Edited(project, $"[{edit}]")).Message);
        Assert.Equal(before, project.Save());
    }

    [Fact]
    public void AnEffectIsPutElsewhere()
    {
        var project = Smoky();
        // Taken off the hand, it stays where it was when it starts.
        var at = new Gta6Scene(project, Assets).Place(project.Effect("hand")!, 0).Position;
        project = Edited(project, """[{"op":"set","who":"hand","on":""}]""");
        Assert.Equal((null, null), (project.Effect("hand")!.On, project.Effect("hand")!.Spot));
        Gta6AnimationSceneTests.Same(at, new Gta6Scene(project, Assets).Place(project.Effect("hand")!, 30).Position);
        // On something else it starts from there; the whole of it when no spot is given.
        project = Edited(project, """[{"op":"set","who":"hand","on":"car","spot":""},{"op":"set","who":"wheel","spot":"seat_dside_f"},{"op":"set","who":"ground","to":-1}]""");
        Assert.Equal(("car", null, Vector3.Zero), (project.Effect("hand")!.On, project.Effect("hand")!.Spot, project.Effect("hand")!.At));
        Assert.Equal("seat_dside_f", project.Effect("wheel")!.Spot);
        Assert.Null(project.Effect("ground")!.To);
        // It goes on with what it is on under another name, and goes with that.
        project = Edited(project, """[{"op":"set","who":"car","name":"truck"}]""");
        Assert.All(new[] { "hand", "bang", "wheel" }, name => Assert.Equal("truck", project.Effect(name)!.On));
        Assert.Equal("ground", Assert.Single(Edited(project, """[{"op":"remove","who":"truck"}]""").Effects).Name);
    }

    [Fact]
    public void OnlyWhatGoesOnCanBeStopped()
    {
        var project = Smoky();
        var scene = new Gta6Scene(project, Assets);
        Assert.Equal([20, 40, null, 40], project.Effects.Select(scene.StopFrame));
        // One that ends by itself takes the place of one that was stopped.
        project = Edited(project, """[{"op":"set","who":"ground","effect":"fx/fx_burst"}]""");
        Assert.Null(project.Effect("ground")!.To);
    }

    [Fact]
    public void AnEffectOfOnesOwnIsOneInTheScene()
    {
        var project = Smoky();
        var own = new Gta6ParticleProject { Name = "my_smoke", Dictionary = "fx", Effect = "fx_smoke" }.Adjust(null, made => made with { Size = 3 });
        project.SetParticles(project.Effect("ground")!, own, true, Assets);
        project.SetParticles(project.Effect("hand")!, own, true, Assets);
        Assert.Equal(("my_smoke", "my_smoke"), project.Effect("hand")!.Plays);
        Assert.Same(own, Assert.Single(project.OwnEffects));
        // Changed on one, it is changed on the other.
        var larger = own.Adjust(null, made => made with { Size = 4 });
        project.SetParticles(project.Effect("hand")!, larger, true, Assets);
        Assert.Same(larger, project.Effect("ground")!.Particles);

        string saved = project.Save();
        var loaded = Gta6AnimationProject.Load(saved);
        Assert.Equal(saved, loaded.Save());
        Assert.Equal(4, Assert.Single(loaded.OwnEffects).Changes.Size);
        Assert.Equal(project.Effects.Select(effect => (effect.Name, effect.Plays, effect.From, effect.To, effect.Scale, effect.On, effect.Spot, effect.At, effect.Heading)),
            loaded.Effects.Select(effect => (effect.Name, effect.Plays, effect.From, effect.To, effect.Scale, effect.On, effect.Spot, effect.At, effect.Heading)));
        Same(project.Effect("hand")!.Placed, loaded.Effect("hand")!.Placed);
        foreach (string bad in new[] { saved.Replace("\"On\": \"car\"", "\"On\": \"cart\""), saved.Replace("\"Scale\": 2", "\"Scale\": 0"), saved.Replace("\"From\": 5", "\"From\": 25") })
        {
            Assert.NotEqual(saved, bad);
            Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(bad));
        }
    }

    [Fact]
    public void TheGameIsToldOfEachEffect()
    {
        var project = Smoky();
        project.LastFrame = 18;
        project.AddEffect(new Gta6ParticleProject { Name = "my_bang", Dictionary = "fx", Effect = "fx_burst" }, true, "own").From = 19;
        string[][] Written() => [.. Gta6SceneFile.Write(project, Assets).Split('\n').Select(line => line.Split(' ')).Where(words => words[0] == "effect")];
        // One that starts after the last frame is left out; what goes on ends with the scene.
        var lines = Written();
        Assert.Equal([["ground", "fx", "fx_smoke", "5", "18", "2", "-", "-"], ["hand", "fx", "fx_smoke", "0", "18", "1", "ped1", "SKEL_R_Hand"],
            ["bang", "fx", "fx_burst", "10", "-", "1", "car", "-"], ["wheel", "fx", "fx_smoke", "15", "18", "1", "car", "wheel_lr"]], lines.Select(words => words[1..9]));
        project.Effect("own")!.From = 18;
        Assert.Equal(["own", "my_bang", "my_bang", "18", "-", "1", "-", "-"], Written()[^1][1..9]);

        static Gta6Placement Place(string[] words)
        {
            float[] n = [.. words[9..].Select(word => float.Parse(word, CultureInfo.InvariantCulture))];
            return new(new(n[0], n[1], n[2]), Quaternion.Normalize(new(n[3], n[4], n[5], n[6])));
        }
        // Where the game's bone is, with what is written, the effect is where the scene has it.
        var scene = new Gta6Scene(project, Assets);
        Gta6Placement InGame(Gta6Placement bone) => new(new(-bone.Position.X, -bone.Position.Y, bone.Position.Z), Quaternion.Normalize(Gta6SceneModel.Facing * bone.Turn));
        // Measured from the first ped, who stands at the scene's middle.
        Same(scene.Place(project.Effect("ground")!, 5).InGame, Place(lines[0]));
        Same(scene.Place(project.Effect("hand")!, 12).InGame, InGame(scene.Spot("ped1", "SKEL_R_Hand", 12)).Apply(Place(lines[1])));
        Same(scene.Place(project.Effect("bang")!, 12).InGame, scene.Place(project.Object("car")!, 12).InGame.Apply(Place(lines[2])));
        var wheel = scene.Spot("car", "wheel_lr", 16);
        Same(scene.Place(project.Effect("wheel")!, 16).InGame, InGame(wheel with { Turn = wheel.Turn * Gta6SceneModel.Facing }).Apply(Place(lines[3])));
    }

    [Fact]
    public void ThePreviewShowsThemWhereTheyAre()
    {
        const int Side = 400;
        // From the front: the scene's left, +X, is right on the picture. 50 pixels a metre.
        var camera = new Gta6PictureCamera(new(0, -10, 0), Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, 50, new(Side / 2, Side / 2), true);
        // The lit part of the picture of one effect at a frame, in metres.
        static (int Count, Vector2 Low, Vector2 High) Shown(Gta6AnimationProject project, string effect, int frame, Gta6PictureCamera camera)
        {
            var alone = project.Clone();
            foreach (var other in alone.Effects.Where(other => other.Name != effect).ToArray())
                alone.Remove(other);
            var particles = new Gta6SceneParticles(new Gta6Scene(alone, Assets), Assets);
            var pixels = new uint[Side * Side];
            particles.Draw(pixels, Side, Side, camera, frame);
            Vector2[] lit = [.. Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != 0).Select(i => new Vector2(i % Side - Side / 2, Side / 2 - i / Side) / 50)];
            return (particles.Count, lit.Aggregate(new Vector2(99), Vector2.Min), lit.Aggregate(new Vector2(-99), Vector2.Max));
        }
        var project = Smoky();
        var scene = new Gta6Scene(project, Assets);

        Assert.Equal(0, Shown(project, "ground", 4, camera).Count);
        var (count, low, high) = Shown(project, "ground", 12, camera);
        Assert.InRange(count, 10, 16);
        Vector2 middle = (low + high) / 2, size = high - low;
        Assert.True(Vector2.Distance(middle, new Vector2(1, -0.5f)) < 0.05f, $"{middle}");
        // Twice as large as the effect makes them.
        Assert.InRange(size.X, 0.1f, 0.25f);
        // Stopped at frame 20, the last ones live for half a second more.
        Assert.InRange(Shown(project, "ground", 25, camera).Count, 5, 25);
        Assert.Equal(0, Shown(project, "ground", 40, camera).Count);

        // On the hand that goes up: the new ones are at the hand, those made before are where it was.
        (count, low, high) = Shown(project, "hand", 24, camera);
        Vector3 now = scene.Place(project.Effect("hand")!, 24).Position, before = scene.Place(project.Effect("hand")!, 10).Position;
        Assert.InRange(count, 25, 35);
        Assert.True(now.Z - before.Z > 0.2f);
        Assert.True(MathF.Abs(high.Y - now.Z) < 0.12f && MathF.Abs(low.Y - before.Z) < 0.12f, $"{low.Y} to {high.Y}, the hand from {before.Z} to {now.Z}");

        // Nothing but its time ends one that ends by itself.
        Assert.InRange(Shown(project, "bang", 38, camera).Count, 25, 35);
    }

    [Gta6GameFact]
    public void APictureOfASceneHasItsEffects()
    {
        const int Size = 300;
        string game = Gta6GameFactAttribute.Folder;
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName))!;
        var library = new Gta6ParticleLibrary(game, keys);
        Assert.Same(library.Read("anm_fire"), library.Read("ANM_FIRE"));
        Assert.Throws<ArgumentException>(() => library.Read("anm_no_such"));
        var jason = Gta6PedAssembly.LoadDefault(game, keys, false);
        var models = new Gta6SceneModels(game, keys);
        var assets = new Gta6SceneAssets(_ => Gta6TargetSkeleton.From(jason.ViewSkeleton), models.Load, null, library.Read);
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { LastFrame = 60 }, Gta6AnimationEdit.Read("""
            [{"op":"add","what":"effect","effect":"anm_fire/anm_fire_smoke_bbq","name":"smoke","at":[1.5,0,0.2],"from":10,"to":40}]
            """), assets);

        // The pixels that are not alike with the effect and without it, in the pictures of frames 0, 40 and 50.
        var frames = new[] { 0, 40, 50 };
        uint[] Picture(Gta6AnimationProject project, string? near)
        {
            var (bgra, width, height) = PngCodec.Read(Gta6PosePicture.Draw(_ => jason, models, project, new Gta6PosePictureOptions(frames, [Gta6PoseView.Front], Size, near), null, library.Read));
            Assert.Equal((frames.Length * Size + 2 * 4, Size), (width, height));
            return [.. Enumerable.Range(0, width * height).Select(i => BitConverter.ToUInt32(bgra, i * 4) & 0xFFFFFF)];
        }
        var still = project.Clone();
        still.Effect("smoke")!.From = 60;
        uint[] with = Picture(project, null), without = Picture(still, null);
        int Changed(int column) => Enumerable.Range(0, Size * Size).Count(i => i / Size * (frames.Length * Size + 8) + column * (Size + 4) + i % Size is var at && with[at] != without[at]);
        Assert.Equal(0, Changed(0));
        Assert.True(Changed(1) > 200 && Changed(2) > 200, $"{Changed(1)}, {Changed(2)}");
        // Its mark is there while it plays.
        int Marks(int column) => Enumerable.Range(0, Size * Size).Count(i => with[i / Size * (frames.Length * Size + 8) + column * (Size + 4) + i % Size] == 0xFF7A00);
        Assert.Equal((0, 0), (Marks(0), Marks(2)));
        Assert.True(Marks(1) > 10);
    }
}
