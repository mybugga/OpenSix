using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>What the in-game console is told of an animation: how it is played, and where its peds and objects are.</summary>
public class Gta6SceneFileTests
{
    static string[][] Lines(Gta6AnimationProject project, string kind) =>
        [.. Gta6SceneFile.Write(project, Assets).Split('\n').Select(line => line.Split(' ')).Where(words => words[0] == kind)];

    static string[] Line(Gta6AnimationProject project, string kind) => Assert.Single(Lines(project, kind));

    static float[] Numbers(IEnumerable<string> words) => [.. words.Select(word => float.Parse(word, CultureInfo.InvariantCulture))];

    // x y z qx qy qz qw
    static Gta6Placement Place(IEnumerable<string> words) => Numbers(words) is var n ? new(new(n[0], n[1], n[2]), Quaternion.Normalize(new(n[3], n[4], n[5], n[6]))) : default;

    static void Same(Gta6Placement expected, Gta6Placement actual)
    {
        Gta6AnimationSceneTests.Same(expected.Position, actual.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(expected.Turn, actual.Turn)) > 0.9999f, $"{expected.Turn} vs {actual.Turn}");
    }

    [Fact]
    public void SaysHowTheGamePlaysIt()
    {
        var project = Edited(new Gta6AnimationProject { Name = "Wave", LastFrame = 45 }, """[{"op":"key","bone":"R_UpperArm","frame":0,"aim":"up"}]""");
        Assert.Equal(["scene", "2", "builder_wave", "30", "46"], Line(project, "scene"));
        Assert.Equal(["plays", "0", "0", "0", "0", "-", "1", "0.125", "0.125"], Line(project, "plays"));
        Assert.Equal(["ped", "ped1", "wave", "player_story000_01", "stands", "0", "0", "-0.027", "0"], Line(project, "ped"));
        project.Play = new Gta6PlaySettings { Loops = true, Part = Gta6PlayPart.RightArm, Speed = 1.5f, BlendIn = 0.5f, Extra = new Gta6PlayFlags(256, 0, 0, 2) };
        Assert.Equal(["plays", "257", "1", "32768", "2", "BONEMASK_ARMONLY_R", "1.5", "0.5", "0.125"], Line(project, "plays"));
    }

    [Fact]
    public void AWalkSaysHowFastItGoes()
    {
        static Gta6AnimationProject Goes(string place) => Edited(new Gta6AnimationProject { Name = "stroll", LastFrame = 45 },
            $$"""[{"op":"set","who":"ped1","heading":30},{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":45,"place":{{place}}}]""");
        Assert.Equal(["walks", "1.4"], Line(Goes("[0,-2.1,0]"), "walks"));
        // What only sways or rises stays where it is.
        Assert.Empty(Lines(Goes("[0.1,-0.2,0.8]"), "walks"));
        var seated = Edited(Goes("[0,-2.1,0]"), """[{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car"}]""");
        Assert.Empty(Lines(seated, "walks"));
    }

    [Fact]
    public void PedsAreGivenFromTheFirst()
    {
        // She stands a metre before him, to his left, and looks at him; he faces +X in the scene.
        var project = Edited(new Gta6AnimationProject { Name = "talk" }, """
            [{"op":"set","who":"ped1","at":[1,2,0],"heading":90},
             {"op":"add","what":"ped","ped":"lucia","at":[2,2.5,0],"heading":270},
             {"op":"key","who":"ped1","bone":"Head","frame":0,"turnBy":[0,0,10]}]
            """);
        var peds = Lines(project, "ped");
        Assert.Equal(["ped1", "talk_ped1", "player_story000_01", "stands"], peds[0][1..5]);
        // Nothing moves her: she is only there.
        Assert.Equal(["ped2", "-", "player_story000_00", "stands"], peds[1][1..5]);
        // 0.973 m over the ground, which is a metre under the scene's height 0.
        Assert.Equal([0, 0, -0.027f, 0], Numbers(peds[0][5..]));
        var hers = Numbers(peds[1][5..]);
        // To the right, ahead, up.
        Gta6AnimationSceneTests.Same(new(-0.5f, 1, -0.027f), new(hers[0], hers[1], hers[2]));
        Assert.Equal(180, MathF.Abs(hers[3]), 2);
        // The middle of the scene is behind him to his right, on the ground.
        var middle = Numbers(Line(project, "middle")[1..]);
        Gta6AnimationSceneTests.Same(new(2, -1, -1), new(middle[0], middle[1], middle[2]));
        Assert.Equal(-90, middle[3], 2);
    }

    [Fact]
    public void AnObjectsWayIsWrittenWhereItChanges()
    {
        var project = Edited(new Gta6AnimationProject { Name = "push", LastFrame = 30 }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[0,-4,0]},
             {"op":"key","who":"car","frame":10},{"op":"key","who":"car","frame":14,"place":[0,-1,0],"turnBy":[0,0,40]}]
            """);
        Assert.Equal(["vehicle", "car", "push_car", "bison"], Line(project, "vehicle"));
        var at = Lines(project, "at");
        // Still until frame 10 and from frame 14.
        Assert.Equal(["0", "10", "11", "12", "13", "14"], at.Select(words => words[1]));
        Same(new(new(0, 4, -1 + 0.504f), Quaternion.Identity), Place(at[1][2..]));
        Same(new(new(0, 5, -1 + 0.504f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 40 * MathF.PI / 180)), Place(at[^1][2..]));

        var still = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"vehicle","model":"bison","name":"car","at":[0,-4,0]},{"op":"key","bone":"Head","frame":0}]""");
        Assert.Equal(["vehicle", "car", "-", "bison"], Line(still, "vehicle"));
        Assert.Equal("0", Line(still, "at")[1]);
    }

    [Fact]
    public void WhatCarriesAnObjectIsWrittenAsTheGameAttachesIt()
    {
        var project = Edited(new Gta6AnimationProject { Name = "carry", LastFrame = 40 }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[0.6,-0.4,0]},{"op":"add","what":"vehicle","model":"asterope2","name":"load","at":[-1,0.3,1]},
             {"op":"key","bone":"R_UpperArm","frame":0,"aim":"forward"},{"op":"key","bone":"R_UpperArm","frame":40,"aim":"up"},
             {"op":"key","who":"car","frame":0},{"op":"key","who":"car","frame":40,"place":[0,-1,0],"turnBy":[0,0,70]},
             {"op":"hold","who":"load","from":10,"to":20,"on":"ped1","spot":"R_Hand","point":[0.1,0.2,0.3],"turn":[20,30,40]},
             {"op":"hold","who":"load","from":25,"to":40,"on":"car","spot":"steeringwheel","point":[0.1,0.2,0.3],"turn":[20,30,40]}]
            """);
        var held = Lines(project, "held");
        // It takes a moment to come right in the hand.
        Assert.Equal([["15", "20", "ped1", "SKEL_R_Hand"], ["30", "40", "car", "steeringwheel"]], held.Select(words => words[1..5]));
        // Between the first and the last frame it is carried in, it has no place of its own.
        var frames = Gta6SceneFile.Write(project, Assets).Split("vehicle load")[1].Split('\n').Where(line => line.StartsWith("at ")).Select(line => int.Parse(line.Split(' ')[1])).ToArray();
        Assert.Equal([15, 20, 25, 26, 27, 28, 29, 30, 40], frames.Where(frame => frame >= 15));

        // Where the game's bone is, with what is written, the object is where the scene has it.
        var scene = new Gta6Scene(project, Assets);
        Gta6Placement InGame(Gta6Placement bone) => new(new(-bone.Position.X, -bone.Position.Y, bone.Position.Z), Quaternion.Normalize(Gta6SceneModel.Facing * bone.Turn));
        Same(scene.Place(project.Object("load")!, 18).InGame, InGame(scene.Spot("ped1", "SKEL_R_Hand", 18)).Apply(Place(held[0][5..])));
        // An object's bones are turned as the model is: the car's wheel isn't turned in it.
        var wheel = scene.Spot("car", "steeringwheel", 35);
        Same(scene.Place(project.Object("load")!, 35).InGame, InGame(wheel with { Turn = wheel.Turn * Gta6SceneModel.Facing }).Apply(Place(held[1][5..])));
    }

    [Fact]
    public void ASceneIsPutAroundWhatIsThere()
    {
        var project = Edited(new Gta6AnimationProject { Name = "lean" }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[0,-2,0],"heading":90,"inWorld":true},
             {"op":"key","who":"car","frame":0,"turn":[0,8,0]},{"op":"add","what":"box","name":"wall","at":[0,3,0]},
             {"op":"key","bone":"Head","frame":0}]
            """);
        Assert.Equal(["around", "car"], Line(project, "around"));
        Assert.Equal(["vehicle", "car", "lean_car", "bison", "world"], Line(project, "vehicle"));
        Assert.Equal(["needs", "wall"], Line(project, "needs"));
        // By the car's heading alone, not as it leans.
        Same(new(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -8 * MathF.PI / 180)), Place(Line(project, "at")[2..]));
        // He stands to the car's left in the scene, which faces +X there, and a ped's origin is higher than the car's.
        var his = Numbers(Line(project, "ped")[5..]);
        Gta6AnimationSceneTests.Same(new(-2, 0, 0.973f - 0.504f), new(his[0], his[1], his[2]));
        Assert.Equal(-90, his[3], 2);
    }

    [Theory]
    // Two metres away and 0.3 thick, from the front and askew.
    [InlineData("4,0.3,6", "0,-2,0", 0, 0, "needs wall 0 1.85 0 0")]
    [InlineData("4,0.3,6", "0.8,-2,0", 30, 0, "needs wall 0 2.2887 0 30")]
    // By its narrow side, and by one who looks to the left.
    [InlineData("4,0.3,6", "0,-4,0", 90, 0, "needs wall 0 2 0 0")]
    [InlineData("0.3,4,6", "2,0,0", 0, 90, "needs wall 0 1.85 0 0")]
    // What is lower or higher than the ped's middle, a metre over the ground, is looked at in its own.
    [InlineData("2,1,0.8", "0,-2,0", 0, 0, "needs wall 0 1.5 -0.6 0")]
    [InlineData("2,1,0.4", "0,-2,2", 0, 0, "needs wall 0 1.5 1.2 0")]
    // Beside, behind and under the ped, and past which it looks.
    [InlineData("2,1,3", "3,0,0", 0, 0, "needs wall")]
    [InlineData("4,0.3,6", "0,2,0", 0, 0, "needs wall")]
    [InlineData("4,4,0.1", "0,0,0", 0, 0, "needs wall")]
    [InlineData("2,1,3", "1.5,-2,0", 0, 0, "needs wall")]
    public void WhatTheFirstPedLooksAtHasASide(string size, string at, float heading, float looks, string line)
    {
        var project = Edited(new Gta6AnimationProject { Name = "x" }, FormattableString.Invariant($$"""
            [{"op":"set","who":"ped1","heading":{{looks}}},{"op":"key","bone":"Head","frame":0},
             {"op":"add","what":"box","name":"wall","size":[{{size}}],"at":[{{at}}],"heading":{{heading}}}]
            """));
        Assert.Equal(line, string.Join(' ', Line(project, "needs")));
    }

    [Fact]
    public void OnlyTheNearestUprightSideIsLookedAt()
    {
        var project = Edited(new Gta6AnimationProject { Name = "x" }, """
            [{"op":"key","bone":"Head","frame":0},{"op":"add","what":"box","name":"house","size":[4,1,6],"at":[0,-4,0]},
             {"op":"add","what":"box","name":"fence","size":[4,0.2,2],"at":[0,-2,0]}]
            """);
        string[] Needs() => [.. Lines(project, "needs").Select(words => string.Join(' ', words))];
        Assert.Equal(["needs house", "needs fence 0 1.9 0 0"], Needs());
        project = Edited(project, """[{"op":"key","who":"fence","frame":0,"turn":[60,0,0]}]""");
        Assert.Equal(["needs house 0 3.5 0 0", "needs fence"], Needs());
        // Beside something that is in the game already it stands where that has it.
        project = Edited(project, """[{"op":"add","what":"vehicle","model":"bison","name":"car","at":[5,0,0],"inWorld":true}]""");
        Assert.Equal(["needs house", "needs fence"], Needs());
        Assert.Equal(["needs", "wall", "0", "0.45", "0", "0"], Line(Gta6SceneTemplate.Find("wall-climb").Create(Assets), "needs"));
    }

    [Fact]
    public void ASeatIsGivenByItsBoneAndTheGamesNumber()
    {
        var project = Edited(new Gta6AnimationProject { Name = "drive" }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"add","what":"ped","ped":"lucia"},
             {"op":"set","who":"ped1","seat":"car"},{"op":"set","who":"ped2","seat":"car/seat_pside_f"},{"op":"pose","pose":"drive","frame":0}]
            """);
        Assert.Equal(["around", "car"], Line(project, "around"));
        Assert.Equal([["ped1", "drive_ped1", "player_story000_01", "sits", "car", "seat_dside_f", "-1"], ["ped2", "-", "player_story000_00", "sits", "car", "seat_pside_f", "0"]],
            Lines(project, "ped").Select(words => words[1..]));
    }
}
