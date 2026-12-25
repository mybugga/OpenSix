using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationPartsTests;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Scenes that go over and over: what is done at the end goes over into what is done at the start.</summary>
public class Gta6LoopTests
{
    static Gta6AnimationProject Edit(string json, Gta6AnimationProject? project = null) =>
        Gta6AnimationEdit.ApplyAll(project ?? new Gta6AnimationProject { Name = "again", LastFrame = 60 }, Gta6AnimationEdit.Read(json), Things);

    static (Gta6AnimationProject Project, string Said) Looped(Gta6AnimationProject project, string more = "")
    {
        var (looped, result) = Gta6AnimationEdit.Steps(project, Gta6AnimationEdit.Read($$"""[{"op":"loop"{{more}}}]"""), Things)[^1];
        Assert.True(looped.Play.Loops);
        return (looped, result.Text);
    }

    // How far the last frame of a clip is from its first, besides where its mover has gone: what jumps each time it starts over.
    static float Jump(Gta6AnimationProject project, int clip = 0)
    {
        var made = new Gta6Scene(project, Things).ToClips()[clip].Clip;
        return Enumerable.Range(0, made.Tracks.Count).Where(i => made.Tracks[i].BoneId != 0).Max(i =>
        {
            var (first, last) = (made.Values[i][0], made.Values[i][^1]);
            return Math.Min(Vector4.Distance(first, last), made.Tracks[i].Type == Gta6ClipMatch.BoneRotation ? Vector4.Distance(first, -last) : float.MaxValue);
        });
    }

    const float Still = 2e-3f;

    // ------------------------------------------------------------------ objects

    [Fact]
    public void ALidGoesToAgainOverTheLastFrames()
    {
        var open = Edit("""[{"op":"add","what":"prop","model":"chest"},{"op":"key","who":"chest","bone":"Lid","frame":10},{"op":"key","who":"chest","bone":"Lid","frame":30,"turnBy":[0,-80,0]}]""");
        Assert.True(Jump(open) > 0.5f);
        var (project, said) = Looped(open);
        Assert.Equal("made ped1 and chest end at frame 60 as at frame 0, to loop", said);
        Assert.True(Jump(project) < Still);
        // It stays open until then.
        Assert.Equal([0, 10, 30, 50, 60], project.Objects[0].Keys["Lid"].Keys);
        Assert.Equal(open.Objects[0].Sample("Lid", 30).Rotation, project.Objects[0].Sample("Lid", 50).Rotation);
        Assert.Equal([0, 10, 30, 35, 60], Looped(open, ""","who":"chest","frames":25""").Project.Objects[0].Keys["Lid"].Keys);
        // Once more changes nothing.
        Assert.Equal(project.Save(), Looped(project).Project.Save());
    }

    [Fact]
    public void WhatGoesAllTheWayRoundKeepsItsKeys()
    {
        Gta6AnimationProject Turned(string turns) => Edit($$"""[{"op":"add","what":"prop","model":"mill"},{"op":"spin","who":"mill","bone":"Blades","axis":"back","turns":{{turns}}}]""");
        var round = Turned("2");
        Assert.Equal(round.Objects[0].Keys["Blades"], Looped(round).Project.Objects[0].Keys["Blades"]);
        Assert.True(Jump(Turned("2.5")) > 0.5f);
        Assert.True(Jump(Looped(Turned("2.5")).Project) < Still);
    }

    [Fact]
    public void WhatWasMovedAwayComesBackWhenItIsNamed()
    {
        var moved = Edit("""
            [{"op":"add","what":"box","at":[0,-2,0]},{"op":"key","who":"box","frame":0},{"op":"key","who":"box","frame":40,"place":[0,-1,0]},
             {"op":"add","what":"box","name":"drum","at":[2,0,0]},{"op":"key","who":"drum","frame":20},{"op":"key","who":"drum","frame":60,"place":[0,0,0.2],"turn":[0,0,90]}]
            """);
        Vector3 At(Gta6AnimationProject project, int thing, int frame) => new Gta6Scene(project, Things).Place(project.Objects[thing], frame).Position;
        var (project, said) = Looped(moved);
        Assert.Equal("made ped1 and box and drum end at frame 60 as at frame 0, to loop; box is somewhere else by then: loop a thing alone to bring it back", said);
        Same(new(0, -3, -1), At(project, 0, 60));
        Same(At(moved, 1, 0), At(project, 1, 60));
        (project, said) = Looped(moved, ""","who":"box" """);
        Assert.Equal("made box end at frame 60 as at frame 0, to loop", said);
        Same(new(0, -2, -1), At(project, 0, 60));
        Same(new(0, -3, -1), At(project, 0, 50));
        // The other one was not asked to.
        Assert.Equal(moved.Objects[1].Keys["PLACE"], project.Objects[1].Keys["PLACE"]);
    }

    [Fact]
    public void WhatIsCarriedStaysWhereItIsLeft()
    {
        static Gta6AnimationProject Carried(string when) => Edit($$"""
            [{"op":"add","what":"box","name":"ball","size":[0.2,0.2,0.2],"at":[-0.4,-0.4,1]},{"op":"key","bone":"R_UpperArm","frame":0},{"op":"key","bone":"R_UpperArm","frame":40,"aim":"forward"},
             {"op":"hold","who":"ball","on":"ped1","spot":"R_Hand",{{when}}}]
            """);
        Assert.Equal("made ped1 and ball end at frame 60 as at frame 0, to loop; ball is somewhere else by then", Looped(Carried("\"from\":10,\"to\":40")).Said);
        // One that is in the hand all the time goes wherever the ped goes.
        var walks = Edit("""[{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":60,"place":[0,-2,0]}]""", Carried("\"from\":0"));
        Assert.Equal("made ped1 and ball end at frame 60 as at frame 0, to loop", Looped(walks).Said);
    }

    [Fact]
    public void ACameraIsNotLooped() => Assert.Equal("film is a camera: loop is for peds and objects.",
        Assert.Throws<ArgumentException>(() => Looped(Edit("""[{"op":"add","what":"camera","name":"film"}]"""), ""","who":"film" """)).Message);

    // ------------------------------------------------------------------ peds

    [Theory]
    // It only sways, and is played in place.
    [InlineData("""{"op":"key","bone":"ROOT","frame":60,"place":[0.1,-0.2,0.05]}""", 0f, 0f, 0f)]
    // It walks on, but no higher.
    [InlineData("""{"op":"key","bone":"ROOT","frame":60,"place":[0.1,-2,0.05]}""", 0.1f, -2f, 0f)]
    [InlineData("""{"op":"set","who":"ped1","climbs":true},{"op":"key","bone":"ROOT","frame":60,"place":[0,0.1,1.5]}""", 0f, 0.1f, 1.5f)]
    // It turns on the spot, its hips beside it: they are on that side of it again.
    [InlineData("""{"op":"key","bone":"ROOT","frame":0,"place":[0.2,0,0]},{"op":"key","bone":"ROOT","frame":60,"place":[0.1,0.1,0],"turn":[10,0,90]}""", 0f, 0.2f, 0f)]
    // Whoever sits stays in the seat.
    [InlineData("""{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car"},{"op":"key","bone":"ROOT","frame":60,"place":[0.6,0,0],"turn":[0,0,40]}""", 0f, 0f, 0f)]
    public void APedComesBackButForItsWay(string edits, float x, float y, float z)
    {
        var project = Looped(Edit($$"""[{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"R_UpperArm","frame":0},{"op":"key","bone":"R_UpperArm","frame":20,"aim":"up"},{{edits}}]""")).Project;
        Same(new(x, y, z), project.Peds[0].Sample(Gta6ScenePed.RootBone, 60).Offset);
        Assert.True(Jump(project) < Still, $"{Jump(project)}");
        // The arm is up until the last ten frames.
        Assert.Equal([0, 20, 50, 60], project.Peds[0].Keys["SKEL_R_UpperArm"].Keys);
    }

    [Fact]
    public void AShortOneLoopsToo() =>
        Assert.True(Jump(Looped(Edit("""[{"op":"set","lastFrame":2},{"op":"key","bone":"Head","frame":0},{"op":"key","bone":"Head","frame":2,"turnBy":[0,30,0]}]""")).Project) < Still);

    // What ped1's hands and feet are on and what it looks at, and in which frames.
    static string Held(Gta6AnimationProject project) => string.Join(", ", project.Peds[0].Holds.Select(hold => $"{Gta6AnimationEdit.ShortName(hold.Limb)} {hold.From}-{hold.To}")
        .Concat(project.Peds[0].Looks.Select(look => $"look {look.From}-{look.To}")));

    [Theory]
    [InlineData("R_Hand 0-60", "R_Hand 0-60")]
    [InlineData("R_Hand 0-58", "R_Hand 0-60")]
    [InlineData("R_Hand 0-20", "R_Hand 0-20, R_Hand 60-60")]
    // The hand is on its way there at the start already.
    [InlineData("R_Hand 3-20", "R_Hand 3-20, R_Hand 63-63")]
    [InlineData("R_Hand 3-60", "R_Hand 3-57")]
    // What starts later is over by the end, if there is time for it.
    [InlineData("R_Hand 20-50", "R_Hand 20-50")]
    [InlineData("R_Hand 20-60", "R_Hand 20-55")]
    [InlineData("R_Hand 57-60", "")]
    // A hand that is back by the end goes on into the start. What the other one does has nothing to do with it.
    [InlineData("R_Hand 0-20, R_Hand 45-60", "R_Hand 0-20, R_Hand 45-60")]
    [InlineData("R_Hand 0-20, L_Hand 45-60", "R_Hand 0-20, L_Hand 45-55, R_Hand 60-60")]
    [InlineData("look 0-60", "look 0-60")]
    [InlineData("look 10-30", "look 10-30, look 70-70")]
    [InlineData("look 30-60", "look 30-48")]
    public void HandsAndHeadsAreAgainWhereTheyWere(string held, string after)
    {
        string edits = string.Concat(held.Split(", ").Select(one => one.Split(' ', '-')).Select(one => one[0] == "look" ? $$""",{"op":"look","lookAt":"box","from":{{one[1]}},"to":{{one[2]}}}"""
            : $$""",{"op":"hold","bone":"{{one[0]}}","from":{{one[1]}},"to":{{one[2]}},"on":"box","point":[0,0,0.45]}"""));
        var looped = Looped(Edit($$"""
            [{"op":"add","what":"box","size":[0.4,0.4,0.4],"at":[-0.2,-0.5,1]},{"op":"key","bone":"R_UpperArm","frame":0},{"op":"key","bone":"R_UpperArm","frame":30,"aim":"up"}{{edits}}]
            """)).Project;
        Assert.Equal(after, Held(looped));
        Assert.True(Jump(looped) < Still, $"{Jump(looped)}");
        Assert.All(looped.Peds[0].Holds, hold => Assert.Equal("box", hold.On));
        Assert.Equal(looped.Save(), Looped(looped).Project.Save());
    }

    [Fact]
    public void WhatAWalkerPassesIsLeftBehind()
    {
        // The left foot stands at first, a hand is on a box that stays behind, and the eyes are on it.
        var project = Edit("""
            [{"op":"add","what":"box","size":[0.4,0.4,0.4],"at":[-0.3,-0.6,1]},{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":60,"place":[0,-2,0]},
             {"op":"hold","bone":"L_Foot","from":0,"to":10},{"op":"hold","bone":"R_Hand","from":0,"to":60,"on":"box","point":[0,0,0.4]},{"op":"look","lookAt":"box"}]
            """);
        Assert.True(Jump(project) > 0.1f);
        var looped = Looped(project).Project;
        Assert.Equal("L_Foot 0-10, R_Hand 0-55, L_Foot 60-60, R_Hand 60-60, look 0-48, look 60-60", Held(looped));
        Assert.True(Jump(looped) < Still, $"{Jump(looped)}");
        foreach (string bone in new[] { "L_Foot", "R_Hand", "Head" })
            Same(BoneAt(looped, "ped1", bone, 0) - new Vector3(0, 2, 0), BoneAt(looped, "ped1", bone, 60), 5e-3f);
        Assert.Equal(looped.Save(), Looped(looped).Project.Save());
    }

    [Fact]
    public void TwoWhoHoldHandsAreLoopedTogether()
    {
        var project = Edit("""
            [{"op":"add","what":"ped","ped":"lucia","at":[0,-0.8,0],"heading":180},{"op":"key","who":"ped2","bone":"R_UpperArm","frame":0,"aim":"0.2,-0.6,-0.8"},
             {"op":"key","who":"ped2","bone":"R_UpperArm","frame":30,"aim":"0.1,-0.8,-0.3"},{"op":"hold","bone":"R_Hand","from":0,"to":40,"on":"ped2","spot":"R_Hand"}]
            """);
        var looped = Looped(project).Project;
        Assert.Equal("R_Hand 0-40, R_Hand 60-60", Held(looped));
        Assert.All(looped.Peds[0].Holds, hold => Assert.Equal("ped2", hold.On));
        Assert.True(Jump(looped, 0) < Still && Jump(looped, 1) < Still, $"{Jump(looped, 0)} {Jump(looped, 1)}");
        // Alone, he comes back to where her hand was.
        var alone = Looped(project, ""","who":"ped1" """).Project;
        Assert.Equal("R_Hand 0-40, R_Hand 60-60", Held(alone));
        Assert.Null(alone.Peds[0].Holds[1].On);
        Assert.True(Jump(alone, 0) < Still && Jump(alone, 1) > 0.05f, $"{Jump(alone, 0)} {Jump(alone, 1)}");
    }
}
