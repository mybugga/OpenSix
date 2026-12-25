using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Poses that the user saves, for any animation and any ped.</summary>
public class Gta6OwnPosesTests
{
    // Lucia is smaller than Jason here, all of her by as much.
    const float Smaller = 0.9f;

    static readonly Gta6TargetSkeleton Small = Skeleton with { RestTranslation = [.. Skeleton.RestTranslation.Select(at => at * Smaller)] };
    static readonly Gta6SceneAssets Both = Assets with { Skeleton = female => female ? Small : Skeleton };

    // The test's own data folder.
    sealed class DataFolder : IDisposable
    {
        readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("opensix-poses-");

        public DataFolder() => AppDataFolder.Instead.Value = folder.FullName;

        public string FileOf(string pose) => Path.Combine(folder.FullName, "poses", pose + ".o6pose");

        public void Dispose()
        {
            AppDataFolder.Instead.Value = null;
            folder.Delete(recursive: true);
        }
    }

    static Gta6AnimationProject Made(string edits, Gta6AnimationProject? of = null, Gta6SceneAssets? assets = null) =>
        Gta6AnimationEdit.ApplyAll(of ?? new Gta6AnimationProject { LastFrame = 60 }, Gta6AnimationEdit.Read(edits), assets ?? Both);

    static void Save(Gta6AnimationProject project, string ped, int frame, string name, bool replace = false) => Gta6OwnPoses.Save(project, project.Ped(ped)!, frame, name, replace, Both);

    // Every bone of a ped, from where the ped is and as it faces there.
    static Gta6Placement[] Body(Gta6AnimationProject project, string who, float frame)
    {
        var scene = new Gta6Scene(project, Both);
        var ped = project.Ped(who)!;
        var place = scene.Place(ped, frame);
        var (rotation, position) = scene.Bones(ped, frame);
        return [.. position.Zip(rotation, (at, turn) => place.Undo(new Gta6Placement(at, turn)))];
    }

    static int Bone(string name) => Array.IndexOf(Skeleton.Bones, "SKEL_" + name);

    static void SameBody(IEnumerable<Gta6Placement> expected, Gta6Placement[] actual) => Assert.All(expected.Zip(actual), pair =>
    {
        Same(pair.First.Position, pair.Second.Position, 1e-3f);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(pair.First.Turn, pair.Second.Turn)), 1e-4f);
    });

    // Bent down with a finger and a toe turned, the head after a ball and a hand kept on it.
    static Gta6AnimationProject Busy() => Made("""
        [{"op":"set","who":"ped1","at":[2,1,0],"heading":70},{"op":"pose","pose":"lift-low","frame":0},{"op":"key","bone":"R_Finger20","frame":0,"turnBy":[0,30,0]},
         {"op":"key","bone":"R_Toe0","frame":20,"turnBy":[25,0,0]},{"op":"add","what":"box","name":"ball","size":[0.3,0.3,0.3],"at":[2.6,1.1,0.4]},
         {"op":"look","lookAt":"ball"},{"op":"hold","bone":"L_Hand","on":"ball","from":5,"to":25,"point":[0,0,0.2]}]
        """);

    [Fact]
    public void APoseIsKeptAsItIsSeen()
    {
        using var folder = new DataFolder();
        var project = Busy();
        var seen = Body(project, "ped1", 15);
        // The hand is held, and the head looks.
        var keyed = Body(Made("""[{"op":"release","who":"ped1"}]""", project), "ped1", 15);
        Assert.True(Vector3.Distance(seen[Bone("L_Hand")].Position, keyed[Bone("L_Hand")].Position) > 0.05f);
        Assert.True(MathF.Abs(Quaternion.Dot(seen[Bone("Head")].Turn, keyed[Bone("Head")].Turn)) < 0.99f);
        Save(project, "ped1", 15, "Busy with a ball");

        // For Jason and Lucia, in another animation, whatever they did before; her feet are on the ground as his are.
        var other = Made("""
            [{"op":"add","what":"ped","ped":"lucia"},{"op":"set","who":"ped2","at":[-1,0,0],"heading":-20},{"op":"key","who":"ped2","bone":"L_Toe0","frame":0,"turnBy":[0,20,0]},
             {"op":"pose","who":"ped1","pose":"busy with a ball","frame":40},{"op":"pose","who":"ped2","pose":"Busy with a ball","frame":40}]
            """);
        SameBody(seen, Body(other, "ped1", 40));
        SameBody(seen.Select(bone => bone with { Position = bone.Position * Smaller }), Body(other, "ped2", 40));
    }

    [Fact]
    public void APedStaysWhereItIsAndFacesAsItDoes()
    {
        using var folder = new DataFolder();
        // Bent down, turned a little and half a step back; the other one goes three steps and turns.
        var project = Made("""
            [{"op":"pose","pose":"lift-low","frame":0},{"op":"key","bone":"ROOT","frame":0,"turnBy":[0,0,12]},{"op":"add","what":"ped","ped":"jason"},
             {"op":"key","who":"ped2","bone":"ROOT","frame":0,"place":[1,0,0]},{"op":"key","who":"ped2","bone":"ROOT","frame":30,"place":[1,-3,0.1],"turn":[0,0,130]}]
            """);
        Save(project, "ped1", 0, "low");
        var low = Body(project, "ped1", 0);
        var hips = low[0].Position;
        Assert.True(hips.Y > 0.2f && hips.Z < -0.4f);
        var there = new Gta6Placement(new Vector3(1, -3, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 118 * MathF.PI / 180));
        var stands = low.Select(bone => there.Apply(bone with { Position = bone.Position - hips with { Z = 0 } })).ToArray();
        // Trying it again and again takes the ped no further.
        for (int time = 0; time < 3; time++)
        {
            project = Made("""[{"op":"pose","who":"ped2","pose":"low","frame":30}]""", project);
            SameBody(stands, Body(project, "ped2", 30));
        }

        // How far it has gone and turned is no part of its pose.
        Save(project, "ped2", 30, "after the walk");
        project = Made("""[{"op":"add","what":"ped","ped":"jason"},{"op":"pose","who":"ped3","pose":"after the walk","frame":0}]""", project);
        var straight = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -12 * MathF.PI / 180);
        SameBody(low.Select(bone => new Gta6Placement(Vector3.Transform(bone.Position - hips with { Z = 0 }, straight), straight * bone.Turn)), Body(project, "ped3", 0));
    }

    [Fact]
    public void AClimberKeepsItsHeightAndASeatedOneItsSeat()
    {
        using var folder = new DataFolder();
        var project = Made("""
            [{"op":"set","who":"ped1","climbs":true},{"op":"pose","pose":"climb-left","frame":0},{"op":"key","bone":"ROOT","frame":30,"place":[0,0,1.5]},
             {"op":"add","what":"vehicle","model":"asterope2","name":"car","at":[3,0,0]},{"op":"add","what":"ped","ped":"lucia"},{"op":"set","who":"ped2","seat":"car"},
             {"op":"pose","who":"ped2","pose":"drive","frame":0}]
            """);
        Save(project, "ped1", 0, "up");
        Save(project, "ped2", 0, "wheel");
        project = Made("""[{"op":"pose","pose":"up","frame":30},{"op":"key","who":"ped2","bone":"Head","frame":0,"turnBy":[0,40,0]},{"op":"pose","who":"ped2","pose":"wheel","frame":20}]""", project);
        Assert.Equal(1.5f, project.Peds[0].KeyAt(new("SKEL_ROOT", 30))!.Offset.Z, 1e-4f);
        Assert.Equal(Gta6PoseKey.Rest.Rotation, project.Ped("ped2")!.KeyAt(new("SKEL_Head", 20))!.Rotation);
        Same(project.Ped("ped2")!.KeyAt(new("SKEL_ROOT", 0))!.Offset, project.Ped("ped2")!.KeyAt(new("SKEL_ROOT", 20))!.Offset, 1e-5f);
    }

    [Fact]
    public void TheyAreFilesOfTheUsers()
    {
        using var folder = new DataFolder();
        Assert.Empty(Gta6OwnPoses.All);
        var project = Busy();
        Save(project, "ped1", 15, " kick ");
        Save(project, "ped1", 0, "Bow");
        Assert.Equal(["Bow", "kick"], Gta6OwnPoses.All.Select(pose => pose.Name));
        Assert.All(Gta6OwnPoses.All, pose => Assert.True(pose.IsOwn));
        Assert.DoesNotContain(Gta6ReadyPose.All, pose => pose.IsOwn);

        // Another one takes the name only when it may.
        Assert.Contains("a pose \"kick\" already", Assert.Throws<ArgumentException>(() => Save(project, "ped1", 0, "Kick")).Message);
        Save(project, "ped1", 0, "Kick", replace: true);
        Assert.Equal(["Bow", "kick"], Gta6OwnPoses.All.Select(pose => pose.Name));
        Assert.Equal(File.ReadAllText(folder.FileOf("Bow")), File.ReadAllText(folder.FileOf("kick")));

        Gta6OwnPoses.Delete("BOW");
        Assert.False(Gta6OwnPoses.Has("bow"));
        Assert.Contains("no pose \"bow\"", Assert.Throws<ArgumentException>(() => Gta6OwnPoses.Delete("bow")).Message);
        string message = Assert.Throws<ArgumentException>(() => Made("""[{"op":"pose","pose":"bow","frame":0}]""")).Message;
        Assert.Contains("aim-rifle, kick", message);
    }

    [Theory]
    [InlineData("", 0, "has letters, digits")]
    [InlineData("a/b", 0, "has letters, digits")]
    [InlineData("..", 0, "has letters, digits")]
    [InlineData("a name that goes on and on and on for ever", 0, "40 at most")]
    [InlineData("Stand", 0, "comes with OpenSix")]
    [InlineData("late", 61, "frames 0 to 60")]
    public void WhatCannotBeSavedIsSaid(string name, int frame, string expected)
    {
        using var folder = new DataFolder();
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Save(Busy(), "ped1", frame, name)).Message);
        Assert.Empty(Gta6OwnPoses.All);
    }

    [Theory]
    [InlineData("nothing of the kind", "is damaged")]
    [InlineData("null", "is damaged")]
    [InlineData("""{"Version":1,"Leg":0.8,"Hips":[0,0],"Bones":{}}""", "is damaged")]
    [InlineData("""{"Version":1,"Leg":0,"Hips":[0,0,0],"Bones":{}}""", "is damaged")]
    [InlineData("""{"Version":1,"Leg":0.8,"Hips":[0,0,0],"Bones":{"SKEL_Head":[0,0,0,0]}}""", "is damaged")]
    [InlineData("""{"Version":2}""", "a newer OpenSix")]
    public void AFileThatCannotBeReadLeavesTheOthers(string text, string expected)
    {
        using var folder = new DataFolder();
        Save(Busy(), "ped1", 0, "good");
        File.WriteAllText(folder.FileOf("bad"), text);
        Assert.Equal(["good"], Gta6OwnPoses.All.Select(pose => pose.Name));
        Assert.True(Gta6OwnPoses.Has("bad"));
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Made("""[{"op":"pose","pose":"bad","frame":0}]""")).Message);
        Save(Busy(), "ped1", 0, "bad", replace: true);
        Assert.Equal(["bad", "good"], Gta6OwnPoses.All.Select(pose => pose.Name));
    }

    [Fact]
    public void AFileThatAnotherProgramHasOpenIsSaid()
    {
        using var folder = new DataFolder();
        Save(Busy(), "ped1", 0, "good");
        Save(Busy(), "ped1", 0, "taken");
        using var open = new FileStream(folder.FileOf("taken"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(["good"], Gta6OwnPoses.All.Select(pose => pose.Name));
        Assert.Contains("can't be read", Assert.Throws<ArgumentException>(() => Made("""[{"op":"pose","pose":"taken","frame":0}]""")).Message);
    }

    [Gta6GameFact]
    public void ThePlayersTakeEachOthersPoses()
    {
        string game = Gta6GameFactAttribute.Folder;
        var keys = Rpf9Keys.FindInExecutable(Path.Combine(game, Rpf9Keys.ExecutableName))!;
        var players = new[] { Gta6ClipMatch.DefaultMaleBody, Gta6ClipMatch.DefaultFemaleBody }
            .Select(body => Gta6TargetSkeleton.From(Gta6PedAssembly.LoadBodySkeleton(game, keys, body).ToSkeleton())).ToArray();
        var assets = Assets with { Skeleton = female => players[female ? 1 : 0] };
        using var folder = new DataFolder();
        var project = Made("""[{"op":"pose","pose":"lift-low","frame":0},{"op":"key","bone":"R_UpperArm","frame":0,"turnBy":[20,-35,10]}]""", assets: assets);
        Gta6OwnPoses.Save(project, project.Peds[0], 0, "low", false, assets);
        project = Made("""[{"op":"add","what":"ped","ped":"lucia","at":[0,0,0],"heading":0},{"op":"pose","who":"ped2","pose":"low","frame":0}]""", project, assets);
        var scene = new Gta6Scene(project, assets);
        var bent = project.Peds.Select(ped => scene.Bones(ped, 0).Position).ToArray();
        var rest = players.Select(player => Gta6AnimationRetarget.Forward(player.Parents, player.RestRotation, player.RestTranslation).Position).ToArray();
        Vector3 At(Vector3[][] peds, int ped, string bone) => peds[ped][Array.IndexOf(players[ped].Bones, "SKEL_" + bone)];
        // Every limb goes the same way, and the feet stay on the ground.
        foreach (string side in new[] { "L_", "R_" })
        {
            foreach (var (from, to) in new[] { ("Thigh", "Calf"), ("Calf", "Foot"), ("UpperArm", "Forearm"), ("Forearm", "Hand") })
            {
                Vector3 Way(int ped) => Vector3.Normalize(At(bent, ped, side + to) - At(bent, ped, side + from));
                Assert.True(Vector3.Dot(Way(0), Way(1)) > MathF.Cos(4 * MathF.PI / 180), $"{side}{from}: {Way(0)} vs {Way(1)}");
            }
            float Risen(int ped) => At(bent, ped, side + "Foot").Z - At(rest, ped, side + "Foot").Z;
            Assert.Equal(Risen(0), Risen(1), 0.02f);
        }
    }
}
