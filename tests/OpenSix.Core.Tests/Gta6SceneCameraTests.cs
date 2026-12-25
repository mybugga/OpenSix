using System.Globalization;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Imaging;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>The cameras a scene is seen through: where they are and look, how they move and zoom, and the cuts between them.</summary>
public class Gta6SceneCameraTests
{
    static Vector3 Right(Gta6CameraView view) => Vector3.Transform(-Vector3.UnitX, view.Place.Turn);

    static Vector3 Angles(Gta6CameraView view) => Gta6CameraView.ToAngles(view.Place.Turn);

    static Gta6AnimationProject Film(string edits, int lastFrame = 60) => Edited(new Gta6AnimationProject { Name = "film", LastFrame = lastFrame }, edits);

    static Gta6SceneCamera Camera(string edits) => Assert.Single(Film(edits).Cameras);

    // A keyed camera at a place, turned as a tripod turns it.
    static Gta6SceneCamera Turning(params (int Frame, Vector3 Angles, Gta6KeyEase Ease)[] keys)
    {
        var camera = new Gta6SceneCamera { Name = "camera", At = new(1, 2, 3), Heading = 25 };
        foreach (var (frame, angles, ease) in keys)
            camera.KeyPlace(frame, new Gta6Placement(new(frame, 0, 0), Gta6CameraView.FromAngles(angles)), ease);
        return camera;
    }

    // ------------------------------------------------------------------ looking

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(30, 0, 0)]
    [InlineData(-20, 10, 135)]
    [InlineData(80, -45, -170)]
    [InlineData(90, 0, 40)]
    [InlineData(-90, 0, -40)]
    public void ItsAnglesAreThoseOfATripod(float down, float lean, float left)
    {
        var view = new Gta6CameraView(new Gta6Placement(default, Gta6CameraView.FromAngles(new(down, lean, left))), 50);
        Same(new(down, lean, left), Angles(view), 0.05f);
        // Tilted down from the horizon, and turned to the left of where a ped looks: that is +X.
        var ((downwards, level), (aside, ahead)) = (MathF.SinCos(down * MathF.PI / 180), MathF.SinCos(left * MathF.PI / 180));
        Same(new(level * aside, -level * ahead, -downwards), view.Forward);
        // Leaning to its left, its right side goes up.
        Assert.Equal(MathF.Sin(lean * MathF.PI / 180) * level, Right(view).Z, 3);
    }

    [Fact]
    public void ItLooksAtAPointWithoutLeaning()
    {
        var from = new Vector3(1, -2, 0.5f);
        foreach (var to in new Vector3[] { new(3, 1, 2), new(-1, -4, -2), new(1.5f, -2, -9), new(1, 5, 0.5f) })
        {
            var view = new Gta6CameraView(new Gta6Placement(from, Gta6CameraView.Towards(from, to, Quaternion.Identity)), 50);
            Same(Vector3.Normalize(to - from), view.Forward);
            Assert.Equal(0, Right(view).Z, 4);
            Assert.True(view.Up.Z > 0);
        }
        // Straight down, the upper edge of its picture is where it looked before.
        var down = new Gta6CameraView(new Gta6Placement(from, Gta6CameraView.Towards(from, from - Vector3.UnitZ, Gta6CameraView.FromAngles(new(20, 0, 90)))), 50);
        Same(-Vector3.UnitZ, down.Forward);
        Same(Vector3.UnitX, down.Up);
        Assert.Throws<ArgumentException>(() => Gta6CameraView.Towards(from, from, Quaternion.Identity));
    }

    [Fact]
    public void ItPansAndTiltsAsOnATripod()
    {
        // The short way from 170 to -150 is by the back.
        var camera = Turning((0, new(50, 0, 170), Gta6KeyEase.Linear), (10, new(-30, 0, -150), Gta6KeyEase.Linear));
        Same(new(30, 0, -180), Angles(camera.View(2.5f)) with { Z = -MathF.Abs(Angles(camera.View(2.5f)).Z) }, 0.05f);
        Same(new(10, 0, -170), Angles(camera.View(5)), 0.05f);
        Same(new(5, 0, 1), camera.View(5).At);
        // Its horizon stays level, however it goes through its keys.
        foreach (var ease in Enum.GetValues<Gta6KeyEase>())
        {
            camera = Turning((0, new(60, 0, 0), ease), (10, new(-50, 0, 100), ease), (30, new(0, 0, 250), ease));
            for (float frame = 0; frame <= 30; frame += 0.5f)
                Assert.True(MathF.Abs(Right(camera.View(frame)).Z) < 1e-3f, $"{ease}, frame {frame}: {Angles(camera.View(frame))}");
            Same(new(-50, 0, 100), Angles(camera.View(10)), 0.05f);
        }
    }

    [Fact]
    public void KeysMoveItFromWhereItWasPut()
    {
        var camera = Turning((0, new(10, 0, 40), Gta6KeyEase.Smooth), (20, new(0, 5, 90), Gta6KeyEase.Smooth));
        Same(new(0, 5, 90), Angles(camera.View(20)), 0.05f);
        Same(new(20, 0, 1), camera.View(20).At);
        // Put somewhere at a frame, it is there at that one only.
        camera.Put(10, new Gta6Placement(new(5, 6, 0), Gta6CameraView.FromAngles(new(0, 0, -30))));
        Same(new(5, 6, 1), camera.View(10).At);
        Same(new(0, 0, -30), Angles(camera.View(10)), 0.05f);
        Same(new(20, 0, 1), camera.View(20).At);
        // So it is with what it sees, from its key before on.
        camera.PutFieldOfView(20, 30);
        Assert.Equal([50, 50, 40, 30, 30], new[] { 0f, 10, 15, 20, 60 }.Select(frame => camera.View(frame).FieldOfView));
        // Without keys it is there all the time.
        var still = new Gta6SceneCamera { Name = "still" };
        still.Put(10, new Gta6Placement(new(5, 6, 0), Gta6CameraView.FromAngles(new(15, -5, -30))));
        Assert.Empty(still.Keys);
        Same(new(15, -5, -30), Angles(still.View(50)), 0.05f);
        Assert.Equal((new Vector3(5, 6, 1), -30f), (still.At, MathF.Round(still.Heading, 2)));
        still.PutFieldOfView(10, 30);
        Assert.Equal((0, 30f), (still.Keys.Count, still.View(0).FieldOfView));
        Assert.Throws<ArgumentException>(() => still.PutFieldOfView(0, 0));
    }

    // ------------------------------------------------------------------ edits

    [Fact]
    public void ANewCameraSeesTheFirstPed()
    {
        var project = Film("""[{"op":"set","who":"ped1","at":[4,1,0],"heading":90},{"op":"add","what":"camera"}]""");
        var view = Assert.Single(project.Cameras).View(0);
        // Before him, who looks to +X, a little to his left.
        Same(new(4 + 3 / MathF.Sqrt(1.16f), 1 + 1.2f / MathF.Sqrt(1.16f), 1.5f), view.At);
        Assert.Equal(50, view.FieldOfView);
        Same(Vector3.Normalize(BoneAt(project, "ped1", "Spine4", 0) - view.Place.Position), view.Forward);
        Assert.Equal("camera", project.CameraAt(0)?.Name);
        // One who sits is seen from farther off, with what they sit in.
        var seated = Film("""[{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car/seat_dside_f"},{"op":"add","what":"camera"}]""");
        Assert.Equal(5.5f, ((new Gta6Scene(seated, Assets).Place(seated.Peds[0], 0).Position - seated.Cameras[0].At) with { Z = 0 }).Length(), 2);
    }

    [Fact]
    public void ItLooksAtWhatItIsTold()
    {
        const string Raised = """{"op":"key","bone":"R_UpperArm","frame":0,"aim":"down"},{"op":"key","bone":"R_UpperArm","frame":40,"aim":"up"},{"op":"add","what":"box","name":"box","size":[1,1,2],"at":[3,0,0]}""";
        var project = Film($$"""[{{Raised}},{"op":"add","what":"camera","at":[1,-4,1.2],"lookAt":"0,-1,0.4","fov":35},{"op":"key","who":"camera","frame":0},{"op":"key","who":"camera","frame":40,"lookAt":"ped1/R_Hand"},{"op":"key","who":"camera","frame":60,"at":[0,-3,2],"lookAt":"box"}]""");
        var camera = project.Cameras[0];
        void Sees(int frame, Vector3 at, Vector3 target)
        {
            var view = camera.View(frame);
            Same(at, view.At);
            Same(Vector3.Normalize(target - view.Place.Position), view.Forward);
        }
        // A point's height is counted from the ground, as a camera's is.
        Sees(0, new(1, -4, 1.2f), new(0, -1, -0.6f));
        // The hand is looked at where it is by then.
        Sees(40, new(1, -4, 1.2f), BoneAt(project, "ped1", "R_Hand", 40));
        Sees(60, new(0, -3, 2), new(3, 0, 0));
        Assert.Equal(35, camera.View(60).FieldOfView);

        // Turned further about its own axes, or to a heading without another tilt.
        Same(new(30, 0, -10), Angles(Camera("""[{"op":"add","what":"camera","turn":[30,0,20]},{"op":"set","who":"camera","heading":-10}]""").View(0)), 0.05f);
        Same(new(10, 0, 20), Angles(Camera("""[{"op":"add","what":"camera","turn":[30,0,20]},{"op":"key","who":"camera","frame":0,"turnBy":[-20,0,0]}]""").View(0)), 0.05f);
        // Moved as a whole, its keys go with it.
        var moved = Camera("""[{"op":"add","what":"camera","at":[0,-3,1]},{"op":"key","who":"camera","frame":0},{"op":"key","who":"camera","frame":60,"at":[2,-3,1]},{"op":"set","who":"camera","at":[0,-5,1]}]""");
        Same(new(2, -5, 1), moved.View(60).At);
    }

    [Fact]
    public void ItZoomsFromItsKeyBefore()
    {
        const string Start = """[{"op":"add","what":"camera","at":[0,-4,1]},{"op":"key","who":"camera","bone":"PLACE","frame":10,"ease":"linear"},""";
        var camera = Camera(Start + """{"op":"key","who":"camera","frame":50,"at":[0,-2,1],"fov":30}]""");
        Assert.Equal([50, 50, 40, 30, 30], new[] { 0f, 10, 30, 50, 60 }.Select(frame => camera.View(frame).FieldOfView));
        // One that has not been keyed before has it from the start, as a bone has the pose of its first key.
        Assert.Equal(30, Camera("""[{"op":"add","what":"camera"},{"op":"key","who":"camera","frame":50,"fov":30}]""").View(0).FieldOfView);
        // The other way round, one that has zoomed moves from there.
        camera = Camera("""[{"op":"add","what":"camera","at":[0,-4,1]},{"op":"key","who":"camera","bone":"FOV","frame":10,"fov":40,"ease":"linear"},{"op":"key","who":"camera","bone":"PLACE","frame":20,"at":[0,-2,1]}]""");
        Same(new(0, -3, 1), camera.View(15).At);
        // Keyed without anything, all of it stays as it is there.
        Assert.Equal(["FOV", "PLACE"], Camera("""[{"op":"add","what":"camera"},{"op":"key","who":"camera","frame":5}]""").Keys.Keys);
        Assert.Equal(["FOV"], Camera("""[{"op":"add","what":"camera"},{"op":"key","who":"camera","bone":"fov","frame":5}]""").Keys.Keys);
        // One that flows through its keys doesn't see more than the game shows.
        camera = Camera("""[{"op":"add","what":"camera"},{"op":"key","who":"camera","frame":0,"fov":20,"ease":"flow"},{"op":"key","who":"camera","frame":10,"fov":1,"ease":"flow"},{"op":"key","who":"camera","frame":12,"fov":1.1,"ease":"flow"},{"op":"key","who":"camera","frame":40,"fov":60}]""");
        Assert.All(Enumerable.Range(0, 121), i => Assert.InRange(camera.View(i / 2f).FieldOfView, 1, 130));
    }

    [Theory]
    [InlineData("""{"op":"add","what":"camera","name":"player"}""", "can't be called")]
    [InlineData("""{"op":"add","what":"camera","name":"None"}""", "can't be called")]
    [InlineData("""{"op":"set","who":"front","name":"cuts"}""", "can't be called")]
    [InlineData("""{"op":"add","what":"camera","name":"box"}""", "box")]
    [InlineData("""{"op":"add","what":"camera","fov":0}""", "1 to 130 degrees")]
    [InlineData("""{"op":"add","what":"camera","fov":131}""", "1 to 130 degrees")]
    [InlineData("""{"op":"add","what":"camera","lookAt":"car"}""", "The scene has no \"car\" to look at")]
    [InlineData("""{"op":"add","what":"camera","lookAt":"ped1/Hoof"}""", "Hoof")]
    [InlineData("""{"op":"add","what":"camera","lookAt":"1,2"}""", "lookAt")]
    [InlineData("""{"op":"set","who":"front","lookAt":"front"}""", "can't look at itself")]
    [InlineData("""{"op":"set","who":"front","lookAt":"ped1","turn":[0,0,0]}""", "Give one of")]
    [InlineData("""{"op":"add","what":"camera","frame":61}""", "Frame 61")]
    [InlineData("""{"op":"add","what":"box","frame":10}""", "through a camera")]
    [InlineData("""{"op":"set","who":"moves","lookAt":"ped1"}""", "is moved by its keys")]
    [InlineData("""{"op":"set","who":"moves","fov":20}""", "zooms by its keys")]
    [InlineData("""{"op":"set","who":"ped1","fov":20}""", "is no camera")]
    [InlineData("""{"op":"key","who":"box","frame":0,"at":[0,0,0]}""", "is no camera")]
    [InlineData("""{"op":"key","who":"box","frame":0,"lookAt":"ped1"}""", "is no camera")]
    [InlineData("""{"op":"set","who":"front","seat":"box"}""", "is no ped")]
    [InlineData("""{"op":"set","who":"front","model":"bison"}""", "is no object")]
    [InlineData("""{"op":"set","who":"front","scale":2}""", "is no effect")]
    [InlineData("""{"op":"key","who":"front","frame":0,"place":[0,0,0]}""", "is a camera")]
    [InlineData("""{"op":"key","who":"front","bone":"Head","frame":0}""", "is a camera")]
    [InlineData("""{"op":"spin","who":"front","bone":"FOV","axis":"up"}""", "can't turn")]
    [InlineData("""{"op":"hold","who":"front","on":"ped1","from":0,"to":10}""", "nobody holds")]
    [InlineData("""{"op":"hold","who":"box","on":"front","from":0,"to":10}""", "front")]
    [InlineData("""{"op":"pose","who":"front","pose":"stand","frame":0}""", "is no ped")]
    [InlineData("""{"op":"cut","frame":0}""", "Say what the scene is seen through")]
    [InlineData("""{"op":"cut","frame":0,"who":"box"}""", "no camera \"box\"")]
    [InlineData("""{"op":"cut","frame":61,"who":"front"}""", "Frame 61")]
    [InlineData("""{"op":"cut","frame":3,"who":"none"}""", "has cuts at 0")]
    public void WhatCantBeIsRefused(string edit, string why)
    {
        var project = Film("""
            [{"op":"add","what":"box","name":"box"},{"op":"add","what":"camera","name":"front"},{"op":"add","what":"camera","name":"moves"},
             {"op":"key","who":"moves","frame":0},{"op":"key","who":"moves","frame":30,"at":[1,-3,1]}]
            """);
        string before = project.Save();
        Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(() => Edited(project, $"[{edit}]")).Message);
        Assert.Equal(before, project.Save());
    }

    [Fact]
    public void SetPutsItElsewhereAndLeavesItsZoom()
    {
        var camera = Film("""
            [{"op":"add","what":"camera","at":[0,-3,1.5],"turn":[0,0,180]},{"op":"key","who":"camera","frame":0,"fov":50},{"op":"key","who":"camera","frame":30,"fov":20},
             {"op":"set","who":"camera","at":[4,0,1.5],"lookAt":"0,0,1.5"}]
            """).Cameras[0];
        Assert.Equal(["FOV"], camera.Keys.Keys);
        Same(new(4, 0, 1.5f), camera.View(30).At);
        Same(-Vector3.UnitX, camera.View(30).Forward);
        Assert.Equal((50, 20), (camera.View(0).FieldOfView, camera.View(30).FieldOfView));
    }

    [Fact]
    public void ThereAreOnlySoMany()
    {
        string all = string.Join(',', Enumerable.Repeat("""{"op":"add","what":"camera"}""", Gta6AnimationProject.MostCameras));
        Assert.Equal(["camera", "camera2", "camera3"], Film($"[{all}]").Cameras.Take(3).Select(camera => camera.Name));
        Assert.Contains("8 cameras", Assert.Throws<ArgumentException>(() => Film($$"""[{{all}},{"op":"add","what":"camera"}]""")).Message);
    }

    // ------------------------------------------------------------------ going along

    // A car that goes 10 m ahead, comes round to its left and leans over to that side.
    const string Drives = """
        {"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,1,0],"heading":20},{"op":"key","who":"car","frame":0},
        {"op":"key","who":"car","frame":40,"place":[0,-10,0],"turn":[0,30,70]}
        """;

    static Gta6CameraView Seen(Gta6AnimationProject project, float frame, string camera = "camera") => new Gta6Scene(project, Assets).View(project.Camera(camera)!, frame);

    static Gta6Placement Car(Gta6AnimationProject project, float frame) => new Gta6Scene(project, Assets).Place(project.Object("car")!, frame);

    static void SameView(Gta6CameraView expected, Gta6CameraView actual)
    {
        Same(expected.Place.Position, actual.Place.Position, 5e-3f);
        Assert.True(MathF.Abs(Quaternion.Dot(expected.Place.Turn, actual.Place.Turn)) > 0.99999f, $"{Angles(expected)} vs {Angles(actual)}");
        Assert.Equal(expected.FieldOfView, actual.FieldOfView, 2);
    }

    [Fact]
    public void ItGoesAlongWithAWholeCarAndStaysLevel()
    {
        var project = Film($$"""[{{Drives}},{"op":"add","what":"camera","on":"car","at":[0,6,2]}]""");
        Assert.Equal(("car", null), (project.Cameras[0].On, project.Cameras[0].Spot));
        foreach (var (frame, heading) in new[] { (0, 20f), (40, 90f), (60, 90f) })
        {
            // Six metres behind it and two over its middle, however it leans, and it is what is looked at.
            var (car, view) = (Car(project, frame), Seen(project, frame));
            Same(car.Position + Vector3.Transform(new Vector3(0, 6, 2), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading * MathF.PI / 180)), view.Place.Position);
            Assert.Equal(heading, Angles(view).Z, 1);
            Assert.Equal(0, Right(view).Z, 4);
        }
        Same(Vector3.Normalize(new Gta6Scene(project, Assets).Middle(project.Objects[0], null, 0) - Seen(project, 0).Place.Position), Seen(project, 0).Forward);
        // Turned over, the car is headed as it was before that.
        project = Edited(project, """[{"op":"key","who":"car","frame":60,"place":[0,-10,0],"turn":[0,180,70]}]""");
        Assert.Equal(90, Angles(Seen(project, 60)).Z, 1);
    }

    [Fact]
    public void OnASpotItTurnsEveryWayWithThat()
    {
        var project = Film($$"""
            [{{Drives}},{"op":"add","what":"camera","on":"car","spot":"SteeringWheel","at":[0.2,0.5,0.3],"turn":[5,0,0]},
             {"op":"key","bone":"Head","frame":0},{"op":"key","bone":"Head","frame":40,"turnBy":[30,20,50]},{"op":"key","bone":"ROOT","frame":40,"place":[0,-1,0]},
             {"op":"add","what":"camera","name":"face","on":"ped1","spot":"Head","at":[0,-0.8,0.1],"turn":[0,0,180]}]
            """);
        foreach (int frame in new[] { 0, 25, 40 })
        {
            var wheel = new Gta6Scene(project, Assets).Spot("car", "steeringwheel", frame);
            SameView(new(wheel.Apply(new Gta6Placement(new(0.2f, 0.5f, 0.3f), Gta6CameraView.FromAngles(new(5, 0, 0)))), 50), Seen(project, frame));
        }
        // Its horizon leans with the car.
        Assert.Equal(0.5f, Right(Seen(project, 40)).Z, 1);
        // Before a face it stays there. The bone's own axes lie another way, but the places are along the ped's sides.
        var scene = new Gta6Scene(project, Assets);
        var (head, before) = (scene.Spot("ped1", "SKEL_Head", 0), Seen(project, 0, "face"));
        Same(head.Position + new Vector3(0, -0.8f, 0.1f), before.Place.Position);
        Same(Vector3.UnitY, before.Forward);
        Same(head.Undo(before.Place.Position), scene.Spot("ped1", "SKEL_Head", 40).Undo(Seen(project, 40, "face").Place.Position));
    }

    [Fact]
    public void ItGoesAlongWithAPedButNotUpAndDownWithEachStep()
    {
        const string Steps = """
            {"op":"set","who":"ped1","at":[2,0,0],"heading":90},{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":10,"place":[0.1,-1,0.05],"turnBy":[0,0,8]},
            {"op":"key","bone":"ROOT","frame":20,"place":[0,-2,0]}
            """;
        var project = Film($$"""[{{Steps}},{"op":"add","what":"camera","on":"ped1","at":[0,-3,0.5]}]""");
        // Three metres before the ped, who looks and goes to +X.
        Same(new(5, 0, 0.5f), Seen(project, 0).Place.Position);
        Same(new(6, 0.1f, 0.5f), Seen(project, 10).Place.Position);
        Same(new(7, 0, 0.5f), Seen(project, 20).Place.Position);
        Same(-Vector3.UnitX, Seen(project, 10).Forward with { Z = 0 }, 0.05f);
        // One who climbs is followed upwards.
        project = Edited(project, """[{"op":"set","who":"ped1","climbs":true},{"op":"key","bone":"ROOT","frame":20,"place":[0,0,3]}]""");
        Same(new(5, 0, 3.5f), Seen(project, 20).Place.Position);
        // From where they begin.
        project = Edited(project, """[{"op":"key","bone":"ROOT","frame":0,"place":[0,0,2]}]""");
        Same(new(5, 0, 2.5f), Seen(project, 0).Place.Position);
        Same(new(5, 0, 3.5f), Seen(project, 20).Place.Position);
    }

    [Fact]
    public void ItSeesTheSameWhenItGoesWithSomethingElse()
    {
        var project = Film($$"""
            [{{Drives}},{"op":"add","what":"camera","at":[0,-4,1],"lookAt":"car"},{"op":"key","who":"camera","frame":10,"fov":40,"ease":"linear"},{"op":"key","who":"camera","frame":40,"at":[4,-4,2],"lookAt":"car"},
             {"op":"add","what":"camera","name":"still","at":[1,-6,1.5],"lookAt":"ped1"}]
            """);
        foreach (string on in new[] { "\"on\":\"car\"", "\"on\":\"car\",\"spot\":\"wheel_lr\"", "\"on\":\"ped1\"", "\"on\":\"ped1\",\"spot\":\"R_Hand\"" })
        {
            var along = Edited(project, $$"""[{"op":"set","who":"camera",{{on}}},{"op":"set","who":"still",{{on}}}]""");
            Assert.Equal(project.Cameras[0].Keys["PLACE"].Select(key => (key.Key, key.Value.Ease)), along.Cameras[0].Keys["PLACE"].Select(key => (key.Key, key.Value.Ease)));
            foreach (int frame in new[] { 10, 40 })
                SameView(Seen(project, frame), Seen(along, frame));
            SameView(Seen(project, 0, "still"), Seen(along, 0, "still"));
            // Let go, it is where it has been at its keys, and one without keys where it was at the start.
            foreach (string leave in new[] { """{"op":"set","who":"camera","on":""},{"op":"set","who":"still","on":""}""", """{"op":"remove","who":"car"}""" })
            {
                if (leave.Contains("remove") && !on.Contains("car"))
                    continue;
                var free = Edited(along, $"[{leave}]");
                Assert.All(free.Cameras, camera => Assert.Equal((null, null), (camera.On, camera.Spot)));
                SameView(Seen(project, 10), Seen(free, 10));
                SameView(Seen(project, 40), Seen(free, 40));
                SameView(Seen(project, 0, "still"), Seen(free, 0, "still"));
            }
        }
    }

    [Fact]
    public void FromWhatItGoesWithItIsPutAndLooksAtThings()
    {
        var project = Film($$"""
            [{{Drives}},{"op":"add","what":"camera","on":"car","at":[2,0,1]},{"op":"key","who":"camera","frame":0},{"op":"key","who":"camera","frame":40,"at":[-2,0,1],"lookAt":"ped1/Head"},
             {"op":"set","who":"car","name":"van"}]
            """);
        Assert.Equal("van", project.Cameras[0].On);
        var scene = new Gta6Scene(project, Assets);
        var (van, view) = (scene.Place(project.Objects[0], 40), Seen(project, 40));
        // Its right side is where it was headed from.
        Same(van.Position + new Vector3(0, -2, 1), view.Place.Position);
        Same(Vector3.Normalize(scene.Spot("ped1", "SKEL_Head", 40).Position - view.Place.Position), view.Forward);
        string saved = project.Save();
        foreach (var other in new[] { Gta6AnimationProject.Load(saved), project.Clone() })
        {
            Assert.Equal(saved, other.Save());
            SameView(Seen(project, 25), Seen(other, 25));
        }
        Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(saved.Replace("\"On\": \"van\"", "\"On\": \"bus\"")));
        // The game is told where it is, not what it goes with.
        string[] told = Gta6SceneFile.Write(project, Assets).Split('\n').Single(line => line.StartsWith("view 40 ")).Split(' ');
        var expected = project.Peds[0].Standing.Undo(view.Place).InGame.Position;
        Same(expected, new(float.Parse(told[2], CultureInfo.InvariantCulture), float.Parse(told[3], CultureInfo.InvariantCulture), float.Parse(told[4], CultureInfo.InvariantCulture)), 1e-3f);
    }

    [Theory]
    [InlineData("""{"op":"set","who":"camera","on":"bus"}""", "no \"bus\" to go with")]
    [InlineData("""{"op":"set","who":"camera","on":"front"}""", "front is a camera")]
    [InlineData("""{"op":"set","who":"camera","on":"car","spot":"roof"}""", "car has no \"roof\"")]
    [InlineData("""{"op":"set","who":"camera","on":"ped1","spot":"wing"}""", "no bone \"wing\"")]
    [InlineData("""{"op":"set","who":"camera","spot":"steeringwheel"}""", "on what the spot is")]
    [InlineData("""{"op":"set","who":"ped1","on":"car"}""", "ped1 is no effect or camera")]
    public void WhatItCantGoWithIsRefused(string edit, string why)
    {
        var project = Film("""[{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"add","what":"camera"},{"op":"add","what":"camera","name":"front"}]""");
        Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(() => Edited(project, $"[{edit}]")).Message);
    }

    // ------------------------------------------------------------------ cuts

    // A dash is the player's own.
    static string[] On(Gta6AnimationProject project) => [.. new[] { 0, 19, 20, 39, 40, 49, 50, 60 }.Select(frame => project.CameraAt(frame)?.Name ?? "-")];

    // The first camera, one at its side from frame 20, the first again, and in the end the player's own; one is never used.
    static Gta6AnimationProject Cut() => Film("""
        [{"op":"add","what":"camera","at":[0,-3,1.5]},{"op":"add","what":"camera","name":"side","at":[3,0,1.5],"frame":20},{"op":"add","what":"camera","name":"spare"},
         {"op":"cut","frame":40,"who":"camera"},{"op":"cut","frame":50,"who":"player"}]
        """);

    [Fact]
    public void ACutLastsUntilTheNext()
    {
        var project = Cut();
        Assert.Equal(["camera", "camera", "side", "side", "camera", "camera", "-", "-"], On(project));
        Assert.Equal([(0, 20, "camera"), (20, 40, "side"), (40, 50, "camera"), (50, 60, null)], project.Film);
        project.LastFrame = 30;
        Assert.Equal([(0, 20, "camera"), (20, 30, "side")], project.Film);
        project.LastFrame = 60;
        // Under another name it is on at the same frames.
        project = Edited(project, """[{"op":"set","who":"side","name":"left"},{"op":"cut","frame":50,"who":"none"}]""");
        string[] renamed = ["camera", "camera", "left", "left", "camera", "camera", "camera", "camera"];
        Assert.Equal(renamed, On(project));
        string saved = project.Save();
        var loaded = Gta6AnimationProject.Load(saved);
        Assert.Equal((saved, saved), (loaded.Save(), project.Clone().Save()));
        Assert.Equal(renamed, On(loaded));
        Assert.Equal(renamed, On(project.Clone()));
        // Moved, a cut takes the place of another.
        var moved = project.Clone();
        moved.MoveCut(40, 20);
        moved.MoveCut(0, 45);
        Assert.Equal(["-", "-", "camera", "camera", "camera", "camera", "camera", "camera"], On(moved));
        Assert.Equal((0, 20, null), moved.Film[0]);
        // What was seen before a camera that is taken out goes on.
        Assert.Equal(Enumerable.Repeat("camera", 8), On(Edited(project, """[{"op":"remove","who":"left"}]""")));
        Assert.Equal(["-", "-", "left", "left", "left", "left", "left", "left"], On(Edited(project, """[{"op":"remove","who":"camera"}]""")));
    }

    [Fact]
    public void ItIsSavedWithItsKeys()
    {
        var project = Film("""
            [{"op":"add","what":"camera","at":[1,-3,1.5],"turn":[5,10,170],"fov":35},{"op":"key","who":"camera","frame":0},{"op":"key","who":"camera","frame":45,"at":[2,-1,1],"turn":[-5,0,90],"fov":20,"ease":"hold"}]
            """);
        string saved = project.Save();
        var loaded = Gta6AnimationProject.Load(saved);
        Assert.Equal(saved, loaded.Save());
        foreach (float frame in new[] { 0, 20.5f, 45, 60 })
        {
            var (before, after) = (project.Cameras[0].View(frame), loaded.Cameras[0].View(frame));
            Same(before.At, after.At);
            Same(Angles(before), Angles(after), 0.05f);
            Assert.Equal(before.FieldOfView, after.FieldOfView, 3);
        }
        foreach (string bad in new[] { saved.Replace("\"FieldOfView\": 35", "\"FieldOfView\": 0"), saved.Replace("\"FOV\"", "\"HEAD\""), saved.Replace("\"Camera\": \"camera\"", "\"Camera\": \"side\"") })
        {
            Assert.NotEqual(saved, bad);
            Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(bad));
        }
    }

    // ------------------------------------------------------------------ the game and pictures

    [Fact]
    public void TheGameIsToldWhatEachCameraSees()
    {
        var project = Edited(Cut(), """
            [{"op":"set","who":"ped1","at":[1,2,0],"heading":90},{"op":"set","who":"side","fov":33.3},
             {"op":"key","who":"camera","frame":10},{"op":"key","who":"camera","frame":13,"at":[0,-2,1.5],"turn":[10,0,190],"fov":40,"ease":"hold"},{"op":"key","who":"camera","frame":30,"at":[0,-2,2]}]
            """);
        string[][] lines = [.. Gta6SceneFile.Write(project, Assets).Split('\n').Select(line => line.Split(' ')).Where(words => words[0] is "camera" or "view" or "cut")];
        // The spare one is left out. One that moves is given for each frame meanwhile, and for the last one before.
        Assert.Equal([.. new[] { "camera camera", "view 0", "view 10", "view 11", "view 12", "view 13", "view 29", "view 30", "camera side", "view 0", "cut 0", "cut 20", "cut 40", "cut 50" }],
            lines.Select(words => $"{words[0]} {words[1]}"));
        Assert.Equal(["camera", "side", "camera", "-"], lines[^4..].Select(words => words[2]));
        // From the first ped, whose place and heading in the game are the console's to choose, along the game's axes.
        var ped = project.Peds[0].Standing;
        foreach (var words in lines.Where(words => words[0] == "view").Take(7))
        {
            float[] n = [.. words[2..].Select(word => float.Parse(word, CultureInfo.InvariantCulture))];
            var (seen, told) = (project.Cameras[0].View(int.Parse(words[1])), new Gta6Placement(new(n[0], n[1], n[2]), Quaternion.Normalize(new(n[3], n[4], n[5], n[6]))));
            var expected = ped.Undo(seen.Place).InGame;
            Same(expected.Position, told.Position, 1e-4f);
            Assert.True(MathF.Abs(Quaternion.Dot(expected.Turn, told.Turn)) > 0.999999f);
            // A game camera without a turn looks along +Y: what it looks at there is what it looks at here.
            Same(Vector3.Transform(seen.Forward, Quaternion.Conjugate(ped.Turn)) * new Vector3(-1, -1, 1), Vector3.Transform(Vector3.UnitY, told.Turn));
            Assert.Equal(seen.FieldOfView, n[7], 4);
        }
        // Cuts after the last frame are none of the scene.
        project.LastFrame = 45;
        Assert.DoesNotContain("cut 50", Gta6SceneFile.Write(project, Assets));
    }

    [Gta6GameFact]
    public void APictureShowsWhatACameraSees()
    {
        const int Width = 320, High = 180, Gap = 4;
        string game = Gta6GameFactAttribute.Folder;
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName))!;
        var jason = Gta6PedAssembly.LoadDefault(game, keys, false);
        var models = new Gta6SceneModels(game, keys);
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { LastFrame = 60 }, Gta6AnimationEdit.Read("""
            [{"op":"add","what":"camera","name":"front","at":[0,-4,1],"turn":[0,0,180],"fov":40},{"op":"add","what":"camera","name":"away","at":[0,-4,1],"turn":[0,0,0],"frame":20},
             {"op":"add","what":"camera","name":"aside","at":[0,-4,1],"turn":[0,0,170],"fov":40,"frame":40},{"op":"cut","frame":50,"who":"player"}]
            """), new Gta6SceneAssets(_ => Gta6TargetSkeleton.From(jason.ViewSkeleton), models.Load));
        (uint[] Pixels, int Width, int Height) Draw(string camera, params int[] frames)
        {
            var (bgra, width, height) = PngCodec.Read(Gta6PosePicture.Draw(_ => jason, models, project, new Gta6PosePictureOptions(frames, [], Width, Camera: camera)));
            return ([.. Enumerable.Range(0, width * height).Select(i => BitConverter.ToUInt32(bgra, i * 4) & 0xFFFFFF)], width, height);
        }
        var (pixels, width, height) = Draw(Gta6AnimationProject.AllCuts, 0, 19, 20, 40, 55);
        // Four in a row, 16 to 9.
        Assert.Equal((4 * Width + 3 * Gap, 2 * High + Gap), (width, height));
        uint[] Picture(int index) => [.. Enumerable.Range(0, Width * High).Select(i => pixels[(index / 4 * (High + Gap) + i / Width) * width + index % 4 * (Width + Gap) + i % Width])];
        // The ped is drawn grey, the floor and the sky are a little blue.
        static int[] Ped(uint[] picture) => [.. Enumerable.Range(0, picture.Length).Where(i => (picture[i] >> 16 & 255) == (picture[i] & 255) && picture[i] != 0xFFFFFF)];
        var before = Ped(Picture(0));
        Assert.Equal(before, Ped(Picture(1)));
        // Four metres off, a metre is 62 pixels: his feet are a metre below the middle, his head some 80 cm above it.
        Assert.InRange(before.Min() / Width, 36, 48);
        Assert.InRange(before.Max() / Width, 150, 158);
        Assert.InRange(before.Average(i => i % Width), Width / 2 - 8, Width / 2 + 8);
        Assert.Empty(Ped(Picture(2)));
        // Turned ten degrees to its right, it has him on the left, by the tangent of that.
        Assert.InRange(Ped(Picture(3)).Average(i => i % Width), 160 - 44 - 4, 160 - 44 + 4);
        Assert.All(Picture(4), pixel => Assert.Equal(0xFFFFFFu, pixel));

        Assert.Equal(Picture(2), Draw("away", 0).Pixels);
        Assert.Contains("no camera \"top\"", Assert.Throws<ArgumentException>(() => Draw("top", 0)).Message);
        Assert.Contains("not both", Assert.Throws<ArgumentException>(() => Gta6PosePicture.Draw(_ => jason, models, project, new Gta6PosePictureOptions([0], [], Width, "ped1", Camera: "front"))).Message);
        project = new Gta6AnimationProject();
        Assert.Contains("no cuts", Assert.Throws<ArgumentException>(() => Draw(Gta6AnimationProject.AllCuts, 0)).Message);
    }
}
