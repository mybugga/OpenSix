using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationPartsTests;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Planes and helicopters: what they are flown with, their engines and rotors, and the two flights to start from.</summary>
public class Gta6SceneFlightTests
{
    const float Degree = MathF.PI / 180;

    static readonly Quaternion Still = Quaternion.Identity;

    static (Vector3, Vector3)? Drawn(float x, float y, float z, float size) => (new(x - size, y - size, z - size), new(x + size, y + size, z + size));

    // As the game's mammatus and maverick have them, in the game's model space: the front at +Y, the left at -X. A propeller's bone lies on its back.
    static readonly Gta6SceneModel Plane = Jointed(
        ("chassis", -1, default, Still, (new(-7.4f, -7.55f, -1.18f), new(7.4f, 3.76f, 2.22f))),
        ("seat_dside_f", 0, new(-0.28f, 0.55f, 0.26f), Still, null), ("seat_pside_f", 0, new(0.28f, 0.55f, 0.26f), Still, null),
        ("yoke_dside", 0, new(-0.33f, 1.16f, 0.45f), Still, Drawn(-0.33f, 1.16f, 0.45f, 0.1f)), ("ik_yoke_dside_hand_l", 3, new(-0.12f, -0.28f, 0.09f), Still, null),
        ("ik_yoke_dside_hand_r", 3, new(0.12f, -0.28f, 0.09f), Still, null), ("yoke_pside", 0, new(0.33f, 1.16f, 0.45f), Still, Drawn(0.33f, 1.16f, 0.45f, 0.1f)),
        ("prop_1", 0, new(0, 3.28f, 0.49f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 90 * Degree), Drawn(0, 3.28f, 0.49f, 1)), ("prop_1_slow", 7, default, Still, Drawn(0, 3.28f, 0.49f, 0.9f)),
        ("prop_1_tip", 8, new(0, 1, 0), Still, null), ("aileron_l", 0, new(-5.3f, -0.56f, 1.14f), Still, Drawn(-5.3f, -0.56f, 1.14f, 0.5f)),
        ("aileron_r", 0, new(5.3f, -0.56f, 1.14f), Still, Drawn(5.3f, -0.56f, 1.14f, 0.5f)), ("rudder", 0, new(0, -6.5f, 1.13f), Still, Drawn(0, -6.5f, 1.13f, 0.6f)));

    static readonly Gta6SceneModel Helicopter = Jointed(
        ("chassis", -1, default, Still, (new(-1.47f, -8.8f, -0.82f), new(1.47f, 6.75f, 2.98f))), ("seat_dside_f", 0, new(-0.36f, 1.16f, 0.5f), Still, null),
        ("cyclic_dside_mover", 0, new(-0.36f, 1.4f, 0), Still, Drawn(-0.36f, 1.4f, 0.3f, 0.3f)), ("hbgrip_dside_r", 2, new(0, -0.04f, 0.7f), Still, null),
        ("collective_dside_mover", 0, new(-0.6f, 1.1f, 0.35f), Still, Drawn(-0.6f, 1.2f, 0.4f, 0.1f)), ("hbgrip_dside_l", 4, new(0, 0.25f, 0.2f), Still, null),
        ("ROTOR_MAIN", 0, new(0, -0.6f, 2.88f), Still, Drawn(0, -0.6f, 2.88f, 5)), ("rotor_main_fast", 6, default, Still, Drawn(0, -0.6f, 2.88f, 4.9f)), ("main_tip", 7, new(5, 0, 0), Still, null),
        ("ROTOR_REAR", 0, new(-0.26f, -8, 1.49f), Still, Drawn(-0.26f, -8, 1.49f, 0.8f)), ("rear_tip", 9, new(0, 0, 0.8f), Still, null));

    // One who sits with both hands before them, where neither the plane's nor the helicopter's controls are far.
    static readonly Gta6ClipDictionary Flies = MakeFlies();

    static Gta6ClipDictionary MakeFlies()
    {
        var project = Edited(new Gta6AnimationProject { Name = "fly", LastFrame = 10 }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car"},{"op":"key","bone":"L_Thigh","frame":0,"aim":"0.1,-1,0.1"},{"op":"key","bone":"R_Thigh","frame":0,"aim":"-0.1,-1,0.1"}]
            """);
        var (scene, ped) = (new Gta6Scene(project, Assets), project.Peds[0]);
        foreach (var (hand, palm) in new[] { ("SKEL_L_Hand", new Vector3(0.2f, -0.26f, 0.17f)), ("SKEL_R_Hand", new Vector3(-0.03f, -0.27f, 0.24f)) })
        {
            var turn = scene.Spot(ped.Name, hand, 0).Turn;
            scene.Reach(ped, hand, 0, scene.Place(ped, 0).Apply(palm) - Vector3.Transform(Gta6Scene.Palm, turn), turn: turn);
        }
        var (data, flags) = Gta6ClipDictionaryWriter.Write("flies", [Assert.Single(new Gta6Scene(project, Assets).ToClips()).Clip]);
        return Gta6ClipDictionary.Load(data, flags);
    }

    /// <summary>With a plane and a helicopter, the clip that both are flown with, and one to walk with.</summary>
    internal static readonly Gta6SceneAssets Hangar = Gta6AnimationPlayTests.Walks with
    {
        Model = thing => thing.Model switch { "mammatus" => Plane, "maverick" => Helicopter, _ => Assets.Model(thing) },
        Clips = (dictionary, female) => dictionary == "flies" ? Flies : Gta6AnimationPlayTests.Walks.Clips!(dictionary, female),
        Sits = (_, _) => ("flies", "fly"),
    };

    static Gta6AnimationProject Edit(string json, int lastFrame = 60) => Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { Name = "flight", LastFrame = lastFrame }, Gta6AnimationEdit.Read(json), Hangar);

    static Gta6Placement Spot(Gta6AnimationProject project, string on, string? spot, float frame) => new Gta6Scene(project, Hangar).Spot(on, spot, frame);

    static string[][] Lines(Gta6AnimationProject project, string kind) => [.. Gta6SceneFile.Write(project, Hangar).Split('\n').Select(line => line.Split(' ')).Where(words => words[0] == kind)];

    // ------------------------------------------------------------------ engines

    [Fact]
    public void ARunningEngineTurnsTheRotors()
    {
        const string Both = """{"op":"add","what":"vehicle","model":"maverick","name":"heli"},{"op":"add","what":"vehicle","model":"mammatus","name":"plane"}""";
        var stands = Edit($"[{Both}]");
        var runs = Edit($$"""[{{Both}},{"op":"set","who":"heli","engineOn":true},{"op":"set","who":"plane","engineOn":true}]""");
        // From its axle, a tip in the thing's own space.
        static Vector3 Tip(Gta6AnimationProject project, string on, string axle, string tip, float frame) =>
            Vector3.Transform(Spot(project, on, tip, frame).Position - Spot(project, on, axle, frame).Position, Quaternion.Conjugate(Spot(project, on, null, frame).Turn));
        foreach (int frame in new[] { 0, 1, 3, 40 })
        {
            // Seen from above to the left; the tail rotor and the propeller stand upright.
            var (sine, cosine) = MathF.SinCos(25 * frame * Degree);
            Same(5 * new Vector3(-cosine, -sine, 0), Tip(runs, "heli", "rotor_main", "main_tip", frame));
            Same(0.8f * new Vector3(0, sine, cosine), Tip(runs, "heli", "rotor_rear", "rear_tip", frame));
            Same(new(-sine, 0, cosine), Tip(runs, "plane", "prop_1", "prop_1_tip", frame));
            Same(new(-5, 0, 0), Tip(stands, "heli", "rotor_main", "main_tip", frame));
        }
        // One that has keys goes by those.
        runs = Gta6AnimationEdit.ApplyAll(runs, Gta6AnimationEdit.Read("""[{"op":"key","who":"heli","bone":"ROTOR_MAIN","frame":0,"turn":[0,0,90]}]"""), Hangar);
        Same(new(0, -5, 0), Tip(runs, "heli", "rotor_main", "main_tip", 7));
        Assert.NotEqual(0.8f, Tip(runs, "heli", "rotor_rear", "rear_tip", 7).Z, 2);
    }

    [Fact]
    public void OnlyAVehicleHasAnEngine()
    {
        var project = Edit("""[{"op":"add","what":"vehicle","model":"bison","name":"car","engineOn":true},{"op":"add","what":"box"}]""");
        Assert.True(project.Objects[0].EngineOn && project.Clone().Objects[0].EngineOn);
        string saved = project.Save();
        Assert.True(Gta6AnimationProject.Load(saved).Objects[0].EngineOn);
        // It alone is nothing that a clip could do.
        Assert.False(project.Objects[0].Acts);
        project = Gta6AnimationEdit.ApplyAll(project, [new() { Op = Gta6EditKind.Set, Who = "car", EngineOn = false }], Hangar);
        Assert.DoesNotContain("EngineOn", project.Save());
        foreach (string who in new[] { "ped1", "box" })
            Assert.Contains($"{who} is no vehicle", Assert.Throws<ArgumentException>(() => Gta6AnimationEdit.ApplyAll(project, [new() { Op = Gta6EditKind.Set, Who = who, EngineOn = true }], Hangar)).Message);
    }

    [Fact]
    public void TheGameIsToldWhatFliesAndHowFast()
    {
        // 45 m/s ahead, whatever way it is headed, 60 m up.
        const string Flown = """
            [{"op":"add","what":"vehicle","model":"mammatus","name":"plane","at":[5,5,60],"heading":130,"engineOn":true},{"op":"set","who":"ped1","seat":"plane"},
             {"op":"key","who":"plane","frame":0,"ease":"linear"},{"op":"key","who":"plane","frame":60,"place":WAY}]
            """;
        var way = Vector3.Transform(new Vector3(0, -90, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 130 * Degree));
        string Place(Vector3 to) => string.Create(CultureInfo.InvariantCulture, $"[{to.X},{to.Y},{to.Z}]");
        var project = Edit(Flown.Replace("WAY", Place(way)));
        Assert.Equal(["vehicle", "plane", "flight_plane", "mammatus", "high"], Assert.Single(Lines(project, "vehicle")));
        float Speed(Gta6AnimationProject flown) => float.Parse(Assert.Single(Lines(flown, "engine"))[1], CultureInfo.InvariantCulture);
        Assert.Equal(45, Speed(project), 1);
        // Backwards is less than nothing, and what comes to rest has none.
        Assert.Equal(-9, Speed(Edit(Flown.Replace("WAY", Place(way / -5)))), 1);
        Assert.InRange(Speed(Edit(Flown.Replace("WAY", Place(way)).Replace("linear", "smooth"))), 0, 4);
        // A little over the ground it stands on that, and one of the world is where it is.
        string Written(string more) => string.Join(' ', Lines(Edit($$"""[{"op":"add","what":"vehicle","model":"mammatus","name":"plane"{{more}}}]"""), "vehicle")[0]);
        Assert.Equal("vehicle plane - mammatus", Written(""","at":[0,-5,0.25],"engineOn":true"""));
        Assert.Equal("vehicle plane - mammatus high", Written(""","at":[0,-5,0.5]"""));
        Assert.Equal("vehicle plane - mammatus world", Written(""","at":[0,-5,30],"inWorld":true"""));
        Assert.Empty(Lines(Edit("""[{"op":"add","what":"vehicle","model":"mammatus"}]"""), "engine"));
    }

    // ------------------------------------------------------------------ the two flights

    [Theory]
    [InlineData("fly-plane", "plane", "yoke_dside", "yoke_dside")]
    [InlineData("fly-heli", "heli", "collective_dside_mover", "cyclic_dside_mover")]
    public void ThePilotsHandsStayOnWhatTheyFlyItWith(string template, string craft, string left, string right)
    {
        var project = Gta6SceneTemplate.Find(template).Create(Hangar);
        Assert.Equal((craft, "seat_dside_f"), (project.Peds[0].SeatOf, project.Peds[0].Seat));
        foreach (var (hand, control) in new[] { ("SKEL_L_Hand", left), ("SKEL_R_Hand", right) })
        {
            Vector3 Held(int frame) => Spot(project, craft, control, frame).Undo(Spot(project, "ped1", hand, frame).Position);
            for (int frame = 0; frame <= project.LastFrame; frame += 9)
                Same(Held(0), Held(frame), 0.01f);
            // The control moves meanwhile, in the craft.
            var chassis = Spot(project, craft, null, 0).Undo(Spot(project, craft, control, 0));
            Assert.Contains(Enumerable.Range(0, 18), step => MathF.Abs(Quaternion.Dot(chassis.Turn, Spot(project, craft, null, 10 * step).Undo(Spot(project, craft, control, 10 * step)).Turn)) < MathF.Cos(2 * Degree));
        }
    }

    [Fact]
    public void ThePlaneLeansIntoItsTurn()
    {
        var project = Gta6SceneTemplate.Find("fly-plane").Create(Hangar);
        var (scene, plane) = (new Gta6Scene(project, Hangar), project.Objects[0]);
        Assert.True(plane.EngineOn);
        Gta6Placement At(int frame) => scene.Place(plane, frame);
        // Level at both ends, and in between on its left side: down goes the wing it turns to.
        static float Leans(Gta6Placement place) => MathF.Asin(Vector3.Transform(-Vector3.UnitX, place.Turn).Z) / Degree;
        Assert.Equal([0, 38, 0], new[] { 0, 90, 180 }.Select(frame => MathF.Round(Leans(At(frame)))));
        float heading = Gta6MoverTravel.Heading(At(180).Turn)!.Value;
        Assert.InRange(heading / Degree, 20, 60);
        Assert.True(At(180).Position.X > 30 && At(180).Position.Y < -150);
        // It goes where its nose is, at 45 m/s all the way, and so the game goes on with it.
        for (int frame = 0; frame < 180; frame += 5)
        {
            var step = At(frame).Undo(At(frame + 1).Position) * 30;
            Assert.InRange(-step.Y, 44, 46);
            Assert.InRange(MathF.Abs(step.X), 0, 1.5f);
        }
        Assert.Equal(45, float.Parse(Assert.Single(Lines(project, "engine"))[1], CultureInfo.InvariantCulture), 0);
        // The yoke is turned to the left, the way that is down, while it rolls there, then level, and to the right to come out of it.
        float Turned(int frame) => Leans(At(frame).Undo(scene.Spot("plane", "yoke_dside", frame)));
        Assert.True(Turned(40) > 10 && MathF.Abs(Turned(90)) < 2 && Turned(135) < -10);
    }

    [Fact]
    public void TheHelicopterDipsItsNoseToFlyOff()
    {
        var project = Gta6SceneTemplate.Find("fly-heli").Create(Hangar);
        var (scene, heli) = (new Gta6Scene(project, Hangar), project.Objects[0]);
        Gta6Placement At(int frame) => scene.Place(heli, frame);
        Same(At(0).Position, At(20).Position, 0.05f);
        float Nose(int frame) => Vector3.Transform(-Vector3.UnitY, At(frame).Turn).Z;
        Assert.True(MathF.Abs(Nose(0)) < 0.01f && Nose(70) < -0.2f && Nose(180) > Nose(70));
        Assert.True(At(180).Position.Y < At(0).Position.Y - 10 && Gta6MoverTravel.Heading(At(180).Turn) > 10 * Degree);
        // The stick goes the way the nose does: ahead and down.
        Vector3 Stick(int frame) => At(frame).Undo(scene.Spot("heli", "hbgrip_dside_r", frame).Position);
        Assert.True(Stick(70).Y < Stick(0).Y - 0.05f);
    }

    [Theory]
    [InlineData("fly-plane", "plane")]
    [InlineData("fly-heli", "heli")]
    public void TwoCamerasFlyAlong(string template, string craft)
    {
        var project = Gta6SceneTemplate.Find(template).Create(Hangar);
        Assert.Equal([(0, "outside"), (70, "cockpit"), (120, "outside")], project.Cuts.Select(cut => (cut.Key, cut.Value!)));
        var scene = new Gta6Scene(project, Hangar);
        for (int frame = 0; frame <= project.LastFrame; frame += 15)
        {
            var (outside, cockpit) = (scene.View(project.Camera("outside")!, frame), scene.View(project.Camera("cockpit")!, frame));
            // The one outside stays level and has the craft near the middle of what it sees.
            Assert.Equal(0, Vector3.Transform(Vector3.UnitX, outside.Place.Turn).Z, 3);
            float Off(Gta6CameraView view, Vector3 seen) => MathF.Acos(Math.Min(1, Vector3.Dot(view.Forward, Vector3.Normalize(seen - view.Place.Position)))) / Degree;
            Assert.InRange(Off(outside, scene.Middle(project.Object(craft)!, null, frame)), 0, 12);
            // The one inside is fixed: it leans with the craft and sees the pilot from the same place.
            Same(Spot(project, craft, null, 0).Undo(scene.View(project.Camera("cockpit")!, 0).Place.Position), Spot(project, craft, null, frame).Undo(cockpit.Place.Position), 0.01f);
            Assert.InRange(Off(cockpit, scene.Middle(project.Peds[0], null, frame)), 0, 5);
        }
    }
}
