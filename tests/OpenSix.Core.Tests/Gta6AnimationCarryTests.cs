using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Objects that peds carry, hand over, throw and drop.</summary>
public class Gta6AnimationCarryTests
{
    const float Gravity = 9.81f;

    // A box 20 cm wide that lies before ped1, whose right arm goes up.
    static Gta6AnimationProject Scene(string more = "")
    {
        return Edited(new Gta6AnimationProject(), """
            [{"op":"add","what":"box","name":"box","size":[0.2,0.2,0.2],"at":[0,-1,0]},
             {"op":"key","bone":"R_UpperArm","frame":0},{"op":"key","bone":"R_UpperArm","frame":30,"aim":"up"}MORE]
            """.Replace("MORE", more));
    }

    static Gta6Placement Box(Gta6AnimationProject project, float frame) => new Gta6Scene(project, Assets).Place(project.Object("box")!, frame);
    static Gta6Placement Hand(Gta6AnimationProject project, float frame, string ped = "ped1") => new Gta6Scene(project, Assets).Spot(ped, "SKEL_R_Hand", frame);

    [Fact]
    public void WhatIsHeldGoesWithTheHand()
    {
        var project = Scene(""",{"op":"hold","who":"box","on":"ped1","from":10,"to":40}""");
        Assert.Equal("SKEL_R_Hand", Assert.Single(project.Objects[0].Holds).Spot);
        // It comes into the hand from where it lies.
        Same(new(0, -1, Gta6Scene.Ground), Box(project, 0).Position);
        Same(new(0, -1, Gta6Scene.Ground), Box(project, 10).Position);
        foreach (int frame in new[] { 15, 22, 40 })
            Same(new(0.075f, 0, 0), Hand(project, frame).Undo(Box(project, frame)).Position);
        Assert.True(Box(project, 30).Position.Z > Box(project, 15).Position.Z + 0.3f);
        // Let go, it stays there, and its keys move it on from there.
        Same(Box(project, 40).Position, Box(project, 60).Position);
        var moved = Edited(project, """[{"op":"key","who":"box","frame":60,"place":[0,0,-0.5]}]""");
        Same(Box(project, 40).Position, Box(moved, 40).Position);
        Same(Box(project, 40).Position - new Vector3(0, 0, 0.5f), Box(moved, 60).Position);
    }

    [Fact]
    public void WhatFallsLiesOnTheGround()
    {
        var project = Scene(""",{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":0,"to":30,"falls":true}""");
        var let = Box(project, 30).Position;
        Same(let - new Vector3(0, 0, Gravity / 2 * 0.2f * 0.2f), Box(project, 36).Position);
        var lying = Box(project, 60);
        float lowest = Enumerable.Range(0, 8).Min(corner => lying.Apply(new Vector3((corner & 1) == 0 ? -0.1f : 0.1f, (corner & 2) == 0 ? -0.1f : 0.1f, (corner & 4) == 0 ? 0 : 0.2f)).Z);
        Assert.Equal(Gta6Scene.Ground, lowest, 3);
        Same(let with { Z = 0 }, lying.Position with { Z = 0 });
    }

    [Fact]
    public void WhatIsThrownFliesFromHandToHand()
    {
        var project = Scene("""
            ,{"op":"add","what":"ped","ped":"lucia","at":[0,-3,0],"heading":180},
             {"op":"hold","who":"box","on":"ped1","from":0,"to":20},{"op":"hold","who":"box","on":"ped2","from":40,"to":60,"thrown":true}
            """);
        Same(new(0.075f, 0, 0), Hand(project, 40, "ped2").Undo(Box(project, 40)).Position);
        // Half way it is above the line between the hands, by what it falls in half the time.
        var middle = (Box(project, 20).Position + Box(project, 40).Position) / 2;
        float half = 10 / project.FramesPerSecond;
        Same(middle + new Vector3(0, 0, Gravity / 2 * half * half), Box(project, 30).Position);
    }

    [Fact]
    public void WhatIsCaughtOnceIsntThrownAgain()
    {
        var project = Scene("""
            ,{"op":"add","what":"ped","ped":"lucia","at":[0,-3,0],"heading":180},
             {"op":"hold","who":"box","on":"ped1","from":0,"to":10},{"op":"hold","who":"box","on":"ped2","from":20,"to":60,"thrown":true},{"op":"hold","who":"box","on":"ped1","from":30,"to":40}
            """);
        Assert.Equal([(0, 10, "ped1", false), (20, 29, "ped2", true), (30, 40, "ped1", false), (41, 60, "ped2", false)], project.Objects[0].Holds.Select(hold => (hold.From, hold.To, hold.On, hold.Thrown)));
        // She takes it out of his hand again.
        Same(Box(project, 40).Position, Box(project, 41).Position);
        Same(new(0.075f, 0, 0), Hand(project, 46, "ped2").Undo(Box(project, 46)).Position);
    }

    [Fact]
    public void KeepLeavesItAsItIs()
    {
        var project = Scene(""",{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":0,"to":60,"keep":true}""");
        Same(new(0, -1, Gta6Scene.Ground), Box(project, 0).Position);
        var grip = Hand(project, 0).Undo(Box(project, 0));
        var later = Hand(project, 30).Undo(Box(project, 30));
        Same(grip.Position, later.Position);
        Assert.True(Vector3.Distance(Box(project, 0).Position, Box(project, 30).Position) > 0.5f);
    }

    [Fact]
    public void OnlyOneHasItAtATime()
    {
        var project = Scene(""",{"op":"add","what":"ped","at":[0,-1,0],"heading":180},{"op":"hold","who":"box","on":"ped1","from":0,"to":50},{"op":"hold","who":"box","on":"ped2","from":20,"to":30}""");
        Assert.Equal([("ped1", 0, 19), ("ped2", 20, 30), ("ped1", 31, 50)], project.Objects[0].Holds.Select(hold => (hold.On!, hold.From, hold.To)));
        string saved = project.Save();
        Assert.Equal(saved, Gta6AnimationProject.Load(saved).Save());
        Assert.Equal(saved, project.Clone().Save());
        Assert.Equal(("ped1", 0, 19), Assert.Single(Edited(project, """[{"op":"remove","who":"ped2"},{"op":"release","who":"box","from":40}]""").Objects[0].Holds.Select(hold => (hold.On!, hold.From, hold.To))));
    }

    [Theory]
    [InlineData("""{"op":"hold","who":"box","on":"ped1","from":0,"to":30},{"op":"key","who":"box","frame":10,"place":[0,0,1]}""", "held by ped1 from frame 0 to 30")]
    [InlineData("""{"op":"hold","who":"box","on":"ped1","from":0,"to":30,"falls":true},{"op":"key","who":"box","frame":40,"place":[0,0,1]}""", "falls when it is let go at frame 30")]
    [InlineData("""{"op":"hold","who":"box","on":"ped1","from":0,"thrown":true}""", "Nobody can have thrown box")]
    [InlineData("""{"op":"hold","who":"box","on":"ped1","from":0,"keep":true,"point":[0,0,0]}""", "keep, or point and turn")]
    [InlineData("""{"op":"hold","who":"box","on":"ped1","bone":"R_Hand","from":0}""", "on and spot say what holds it")]
    [InlineData("""{"op":"hold","who":"ped1","bone":"R_Hand","from":0,"falls":true}""", "for holding an object")]
    [InlineData("""{"op":"add","what":"box","name":"crate"},{"op":"hold","who":"box","on":"crate","from":0},{"op":"hold","who":"crate","on":"box","from":0}""", "on something that is on it")]
    public void MistakenHoldsSayWhy(string edits, string message) =>
        Assert.Contains(message, Assert.ThrowsAny<ArgumentException>(() => Scene("," + edits)).Message);
}
