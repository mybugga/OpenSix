using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>How the game plays an animation: with what of the body, over and over, and what the ped does meanwhile.</summary>
public class Gta6AnimationPlayTests
{
    // Four rounds of 20 frames, two metres each, of a walk that is not quite the same each time.
    static readonly Gta6AnimationProject Walk = MakeWalk();

    static Gta6AnimationProject MakeWalk()
    {
        var walk = new Gta6AnimationProject { Name = "walk", LastFrame = 80 };
        var ped = walk.Peds[0];
        for (int frame = 0; frame <= 80; frame++)
        {
            float round = frame / 20f * 2 * MathF.PI, drift = frame / 4000f;
            void Swing(string bone, float angle) => ped.SetKey(new("SKEL_" + bone, frame), new Gta6PoseKey(Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle + drift), default, Gta6KeyEase.Linear));
            Swing("L_Thigh", 0.5f * MathF.Sin(round));
            Swing("R_Thigh", -0.5f * MathF.Sin(round));
            Swing("L_UpperArm", -0.3f * MathF.Sin(round));
            Swing("R_UpperArm", 0.3f * MathF.Sin(round));
            // The hips go up and down twice a round.
            ped.SetKey(new(Gta6ScenePed.RootBone, frame), new Gta6PoseKey(Quaternion.Identity, new(0, -frame / 10f, 0.03f * MathF.Cos(2 * round)), Gta6KeyEase.Linear));
        }
        return walk;
    }

    static readonly Gta6ClipDictionary Clips = MakeClips();

    /// <summary>With a clip to walk with, whatever is asked for.</summary>
    internal static readonly Gta6SceneAssets Walks = Assets with { Clips = (_, _) => Clips };

    static Gta6ClipDictionary MakeClips()
    {
        var clip = Assert.Single(new Gta6Scene(Walk, Assets).ToClips()).Clip;
        var (data, flags) = Gta6ClipDictionaryWriter.Write("walks", [clip with { Name = Gta6ClipLibrary.Ahead }]);
        return Gta6ClipDictionary.Load(data, flags);
    }

    static Gta6AnimationProject Changed(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), Walks);

    static string Refused(string json) => Assert.ThrowsAny<ArgumentException>(() => Changed(new Gta6AnimationProject(), json)).Message;

    // ------------------------------------------------------------------ settings

    [Theory]
    [InlineData(Gta6PlayPart.Body, 0u, 0, 0)]
    [InlineData(Gta6PlayPart.Upper, 0xD89921AEu, 1, 0x8000)]
    [InlineData(Gta6PlayPart.Arms, 0x16F1D420u, 1, 0x8000)]
    [InlineData(Gta6PlayPart.RightArm, 0xE0D61CDCu, 1, 0x8000)]
    [InlineData(Gta6PlayPart.LeftArm, 0x67B52A94u, 1, 0x8000)]
    [InlineData(Gta6PlayPart.Head, 0x2992A656u, 1, 0x8000)]
    public void APartOfTheBodyPlaysThroughItsMask(Gta6PlayPart part, uint mask, ulong task, ulong limbs)
    {
        var play = new Gta6PlaySettings { Part = part };
        Assert.Equal(mask, play.Mask == null ? 0 : GtaHash.Joaat(play.Mask));
        Assert.Equal(new Gta6PlayFlags(0, task, limbs, 0), play.Flags);
        Assert.Equal(part == Gta6PlayPart.Body, play.Bones == null);
    }

    [Fact]
    public void TheSettingsAreBitsForTheGame()
    {
        Assert.Equal(new Gta6PlayFlags(0, 0, 0, 0), Gta6PlaySettings.Default.Flags);
        Assert.Equal(new Gta6PlayFlags(3, 2, 0, 0), new Gta6PlaySettings { Loops = true, KeepsPose = true, StopsWhenMoving = true }.Flags);
        Assert.Equal(new Gta6PlayFlags(0x200000001, 0x21, 0x8200, 512), new Gta6PlaySettings { Part = Gta6PlayPart.Upper, Loops = true, Extra = new(0x200000000, 0x20, 0x200, 512) }.Flags);
    }

    [Fact]
    public void TheSettingsAreChangedAndKept()
    {
        var project = Changed(new Gta6AnimationProject(), """[{"op":"set","part":"upper","loops":true,"speed":1.5,"blendIn":0.4}]""");
        Assert.Equal(new Gta6PlaySettings { Part = Gta6PlayPart.Upper, Loops = true, Speed = 1.5f, BlendIn = 0.4f }, project.Play);
        project = Changed(project, """[{"op":"set","loops":false,"keepsPose":true,"stopsWhenMoving":true,"blendOut":0,"flags":[4,0,32768,512]}]""");
        var play = new Gta6PlaySettings { Part = Gta6PlayPart.Upper, KeepsPose = true, StopsWhenMoving = true, Speed = 1.5f, BlendIn = 0.4f, BlendOut = 0, Extra = new(4, 0, 32768, 512) };
        Assert.Equal(play, project.Play);
        Assert.Equal(play, Gta6AnimationProject.Load(project.Save()).Play);
        Assert.Equal(play, project.Clone().Play);
        Assert.Equal("Once, then keeps the last pose, with the upper body while you walk or drive, until you move", play.Describe());
        Assert.Null(Changed(project, """[{"op":"set","flags":[0,0,0,0]}]""").Play.Extra);
        // An animation that plays as they all did has nothing of it in its file.
        Assert.DoesNotContain("Play", new Gta6AnimationProject().Save());
    }

    [Theory]
    [InlineData("""{"op":"set","speed":0}""", "speed is 0.05 to 10")]
    [InlineData("""{"op":"set","blendIn":-1}""", "0 to 10 seconds")]
    [InlineData("""{"op":"set","flags":[1,2]}""", "four numbers")]
    [InlineData("""{"op":"set","flags":[0,0,0,4294967296]}""", "four numbers")]
    [InlineData("""{"op":"loop","frames":61}""", "1 to 60 frames")]
    [InlineData("""{"op":"loop","who":"box"}""", "\"box\"")]
    [InlineData("""{"op":"take","clips":"walks","cycle":true,"frame":5}""", "from frame 0 on")]
    [InlineData("""{"op":"take","clips":"walks","cycle":true,"to":15}""", "doesn't come back")]
    public void WhatCantBePlayedIsRefused(string edit, string message) => Assert.Contains(message, Refused($"[{edit}]"));

    // ------------------------------------------------------------------ over and over

    [Fact]
    public void ALoopEndsInThePoseItStartsIn()
    {
        var project = Edited(new Gta6AnimationProject { LastFrame = 30 }, """
            [{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":30,"place":[0.2,-3,0.1]},
             {"op":"key","bone":"R_UpperArm","frame":0,"turnBy":[0,30,0]},{"op":"key","bone":"R_UpperArm","frame":15,"turnBy":[0,-60,0]},{"op":"key","bone":"R_UpperArm","frame":28,"turnBy":[0,10,0]},
             {"op":"key","bone":"Head","frame":0,"turn":[0,10,0]}]
            """);
        var arm = BoneAt(project, "ped1", "R_Hand", 0) - BoneAt(project, "ped1", "ROOT", 0);
        var middle = BoneAt(project, "ped1", "R_Hand", 15) - BoneAt(project, "ped1", "ROOT", 15);
        project = Edited(project, """[{"op":"loop","frames":8}]""");
        Assert.True(project.Play.Loops);
        Same(arm, BoneAt(project, "ped1", "R_Hand", 30) - BoneAt(project, "ped1", "ROOT", 30));
        Same(middle, BoneAt(project, "ped1", "R_Hand", 15) - BoneAt(project, "ped1", "ROOT", 15));
        // What the ped has walked stays; that it stood higher in the end does not.
        Same(new(0.2f, -3, 0), BoneAt(project, "ped1", "ROOT", 30));
        Assert.Equal([0, 15, 30], project.Peds[0].Keys["SKEL_R_UpperArm"].Keys);
        // A bone that never moves needs no second key.
        Assert.Single(project.Peds[0].Keys["SKEL_Head"]);
    }

    [Fact]
    public void ALoopThatTurnsGoesOnTurned()
    {
        var project = new Gta6AnimationProject { LastFrame = 20 };
        var rest = Skeleton.RestRotation[Skeleton.Root];
        Quaternion About(Vector3 axis, float degrees) => Quaternion.Conjugate(rest) * Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180) * rest;
        project.Peds[0].SetKey(new(Gta6ScenePed.RootBone, 0), Gta6PoseKey.Rest);
        // It has turned left, and leans.
        project.Peds[0].SetKey(new(Gta6ScenePed.RootBone, 20), new Gta6PoseKey(About(Vector3.UnitZ, 90) * About(Vector3.UnitX, 15)));
        project = Edited(project, """[{"op":"loop"}]""");
        var end = project.Peds[0].Sample(Gta6ScenePed.RootBone, 20).Rotation;
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(end, About(Vector3.UnitZ, 90))), 4);
    }

    [Fact]
    public void OneRoundOfAWalkIsTaken()
    {
        var project = Changed(new Gta6AnimationProject(), """[{"op":"take","clips":"walks","cycle":true}]""");
        Assert.Equal((20, true), (project.LastFrame, project.Play.Loops));
        Same(BoneAt(project, "ped1", "L_Foot", 0) - new Vector3(0, 2, 0), BoneAt(project, "ped1", "L_Foot", 20), 0.01f);
        Same(BoneAt(Walk, "ped1", "L_Foot", 9), BoneAt(project, "ped1", "L_Foot", 9), 0.03f);
        // From another moment of the walk on.
        project = Changed(new Gta6AnimationProject(), """[{"op":"take","clips":"walks","cycle":true,"from":5}]""");
        Assert.Equal(20, project.LastFrame);
        Assert.All(project.Peds[0].Keys, track => Assert.InRange(track.Value.Keys[^1], 0, 20));
    }

    [Theory]
    [InlineData("walk", 20)]
    [InlineData("run", 20)]
    public void ATemplateIsOneRoundOfTheGamesOwnWalk(string template, int last)
    {
        var project = Gta6SceneTemplate.Find(template).Create(Walks);
        Assert.Equal((last, true), (project.LastFrame, project.Play.Loops));
    }

    // ------------------------------------------------------------------ meanwhile

    [Fact]
    public void ThePedWalksOnUnderAnUpperBodyAnimation()
    {
        var project = Edited(new Gta6AnimationProject { LastFrame = 80, FramesPerSecond = 30 }, """
            [{"op":"set","part":"upper"},{"op":"key","bone":"ROOT","frame":0,"place":[0,-3,0]},
             {"op":"key","bone":"R_UpperArm","frame":0,"aim":"up"},{"op":"key","bone":"L_Thigh","frame":0,"aim":"forward"},
             {"op":"hold","bone":"L_Foot","from":0,"to":80,"point":[0.1,-1,-0.6]}]
            """);
        var ped = project.Peds[0];
        var alone = new Gta6Scene(project, Walks);
        var game = new Gta6Scene(project, Walks, Gta6Scene.Walking(Walks, 30));
        int At(string bone) => Array.IndexOf(Skeleton.Bones, "SKEL_" + bone);
        for (int frame = 0; frame < 80; frame += 7)
        {
            var (seen, keyed, walk) = (game.Bones(ped, frame).Position, alone.Bones(ped, frame).Position, new Gta6Scene(Walk, Assets).Bones(Walk.Peds[0], frame).Position);
            // The arm does what the animation says, the legs walk, and the ped stays on the spot in the picture.
            Same(keyed[At("R_Hand")] - keyed[At("Spine0")], seen[At("R_Hand")] - seen[At("Spine0")], 0.01f);
            Same(walk[At("L_Foot")] - walk[At("ROOT")], seen[At("L_Foot")] - seen[At("ROOT")], 0.02f);
            Same(default, seen[At("ROOT")] with { Z = 0 }, 0.02f);
        }
        // The whole body plays an animation alone.
        project = Edited(project, """[{"op":"set","part":"body"}]""");
        Same(new Gta6Scene(project, Walks).Bones(project.Peds[0], 9).Position[At("L_Foot")], new Gta6Scene(project, Walks, Gta6Scene.Walking(Walks, 30)).Bones(project.Peds[0], 9).Position[At("L_Foot")]);
    }

    [Fact]
    public void ASeatedPedStaysSeated()
    {
        var project = Edited(new Gta6AnimationProject(), """
            [{"op":"add","what":"vehicle","model":"asterope2","name":"car"},{"op":"set","who":"ped1","seat":"car/seat_dside_f","part":"arms"},{"op":"key","bone":"L_Thigh","frame":0,"aim":"forward"}]
            """);
        var ped = project.Peds[0];
        int foot = Array.IndexOf(Skeleton.Bones, "SKEL_L_Foot");
        Same(new Gta6Scene(project, Walks).Bones(ped, 4).Position[foot], new Gta6Scene(project, Walks, Gta6Scene.Walking(Walks, 30)).Bones(ped, 4).Position[foot]);
    }
}
