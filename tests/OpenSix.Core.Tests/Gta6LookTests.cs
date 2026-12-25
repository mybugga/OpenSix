using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Heads that follow someone, something or a point.</summary>
public class Gta6LookTests
{
    const float Degree = MathF.PI / 180;

    static readonly Quaternion[] AtRest = Gta6AnimationRetarget.Forward(Skeleton.Parents, Skeleton.RestRotation, Skeleton.RestTranslation).World;

    static int Index(string bone) => Array.IndexOf(Skeleton.Bones, "SKEL_" + bone);

    // How a bone is turned in the scene from how it is at rest in a ped at the scene's middle.
    static Quaternion Turned(Gta6AnimationProject project, string ped, string bone, float frame) =>
        new Gta6Scene(project, Assets).Bones(project.Ped(ped)!, frame).Rotation[Index(bone)] * Quaternion.Conjugate(AtRest[Index(bone)]);

    static Vector3 Eyes(Gta6AnimationProject project, string ped, float frame) => Gta6HeadLook.EyesOf(Skeleton, new Gta6Scene(project, Assets).Spot(ped, "SKEL_Head", frame));

    // How many degrees a ped looks past a point.
    static float Off(Gta6AnimationProject project, string ped, float frame, Vector3 point)
    {
        var way = Vector3.Normalize(point - Eyes(project, ped, frame));
        return MathF.Acos(Math.Clamp(Vector3.Dot(way, Vector3.Transform(-Vector3.UnitY, Turned(project, ped, "Head", frame))), -1, 1)) / Degree;
    }

    static void LooksAt(Gta6AnimationProject project, string ped, float frame, Vector3 point, float degrees = 1) =>
        Assert.True(Off(project, ped, frame, point) < degrees, $"{Off(project, ped, frame, point)} degrees past {point} at frame {frame}");

    // How far down, leaning and to the left the head is turned from the chest, in degrees.
    static Vector3 Neck(Gta6AnimationProject project, float frame) =>
        Gta6CameraView.ToAngles(Quaternion.Conjugate(Turned(project, "ped1", "Spine4", frame)) * Turned(project, "ped1", "Head", frame));

    static Vector3 Middle(Gta6AnimationProject project, string part, float frame) => new Gta6Scene(project, Assets).Middle(project.Part(part)!, null, frame);

    // A box that goes by before ped1, who has turned a little and leans forward.
    static Gta6AnimationProject Passing(string look) => Edited(new Gta6AnimationProject { LastFrame = 60 }, $$"""
        [{"op":"set","who":"ped1","at":[1,2,0],"heading":130},{"op":"key","bone":"Spine2","frame":0,"turnBy":[9,5,-7]},
         {"op":"add","what":"box","name":"ball","size":[0.3,0.3,0.3],"at":[2.5,2.6,1.2]},
         {"op":"key","who":"ball","frame":0},{"op":"key","who":"ball","frame":60,"place":[0,2,0.4]},{{look}}]
        """);

    [Fact]
    public void AHeadFollowsWhatGoesBy()
    {
        var project = Passing("""{"op":"look","lookAt":"ball"}""");
        foreach (float frame in new[] { 0, 13, 30.5f, 60 })
            LooksAt(project, "ped1", frame, Middle(project, "ball", frame));
        // The neck goes half of the way with it.
        var (chest, neck, head) = (Turned(project, "ped1", "Spine4", 0), Turned(project, "ped1", "Neck1", 0), Turned(project, "ped1", "Head", 0));
        static float Way(Quaternion from, Quaternion to) => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(from, to)))) / Degree;
        Assert.InRange(Way(chest, head), 10, 80);
        Assert.Equal(Way(chest, head) / 2, Way(chest, neck), 0.1f);
        // Nothing else moves.
        var without = Passing("""{"op":"set","name":"without"}""");
        Assert.All(new[] { "Spine4", "R_Hand", "L_Foot" }, bone => Same(BoneAt(without, "ped1", bone, 30), BoneAt(project, "ped1", bone, 30), 1e-5f));
    }

    [Fact]
    public void ItTurnsThereInTimeAndBackAgain()
    {
        var project = Passing("""{"op":"look","lookAt":"1.5,5,1","from":20,"to":40}""");
        var point = new Vector3(1.5f, 5, 0);
        var without = Passing("""{"op":"set","name":"without"}""");
        foreach (int frame in new[] { 0, 8, 52, 60 })
            Same(Neck(without, frame), Neck(project, frame), 0.05f);
        foreach (int frame in new[] { 20, 30, 40 })
            LooksAt(project, "ped1", frame, point);
        var (rest, there) = (Neck(without, 14), Neck(project, 20));
        Assert.True(MathF.Abs(there.Z - rest.Z) > 20);
        Same((rest + there) / 2, Neck(project, 14), 1.5f);
        Same((rest + there) / 2, Neck(project, 46), 1.5f);
        // One look goes over into the next.
        project = Edited(project, """[{"op":"look","lookAt":"ball","from":31}]""");
        Assert.Equal([(20, 30, null), (31, 60, "ball")], project.Peds[0].Looks.Select(look => (look.From, look.To, look.On)));
        LooksAt(project, "ped1", 19, point, 2);
        LooksAt(project, "ped1", 31, Middle(project, "ball", 31));
    }

    [Theory]
    // To its left, to its right, up and down as far as a head goes.
    [InlineData(4, 0.7f, 1.65f, 80, 0)]
    [InlineData(-4, 0.7f, 1.65f, -80, 0)]
    [InlineData(0, -2, 9, 0, -50)]
    [InlineData(0, -0.5f, -4, 0, 55)]
    // Nothing is to be turned for what is behind.
    [InlineData(0.1f, 5, 1.65f, 0, 0)]
    // What is right above has no side.
    [InlineData(0.01f, -0.1f, 4, 0, -50)]
    public void AHeadTurnsOnlySoFar(float x, float y, float z, float left, float down)
    {
        var project = new Gta6AnimationProject();
        project.Peds[0].Look(new Gta6Look(0, 60, null, null, new Vector3(x, y, z) + Gta6Scene.OnGround));
        Same(new(down, 0, left), Neck(project, 5), 4);
    }

    [Fact]
    public void HowItLeansIsLeftToItsKeys()
    {
        var project = new Gta6AnimationProject();
        var lean = Quaternion.Conjugate(AtRest[Index("Head")]) * Gta6CameraView.FromAngles(new(0, 15, 0)) * AtRest[Index("Head")];
        project.Peds[0].SetKey(new Gta6KeyPlace("SKEL_Head", 0), new Gta6PoseKey(lean));
        Same(new(0, 15, 0), Neck(project, 0), 0.05f);
        project = Edited(project, """[{"op":"look","lookAt":"1.5,-2,1.2"}]""");
        LooksAt(project, "ped1", 0, new(1.5f, -2, 0.2f));
        Assert.Equal(15, Neck(project, 0).Y, 0.05f);
    }

    // A ped whose upper body leans, by one bone of its back.
    static Gta6AnimationProject Leaning(Quaternion chest)
    {
        var project = new Gta6AnimationProject();
        Turn(project, "Spine2", chest);
        return project;
    }

    // Turns a bone, and all that is on it, from how it is at rest.
    static void Turn(Gta6AnimationProject project, string bone, Quaternion turn) =>
        project.Peds[0].SetKey(new Gta6KeyPlace("SKEL_" + bone, 0), new Gta6PoseKey(Quaternion.Conjugate(AtRest[Index(bone)]) * turn * AtRest[Index(bone)]));

    [Theory]
    // Sitting back as a driver does, bent forward as a rider, and leaning to a side.
    [InlineData(-14, 0)]
    [InlineData(24, 0)]
    [InlineData(10, 15)]
    public void WhoLeansLooksToASideWithLevelEyes(float forward, float aside)
    {
        var chest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, aside * Degree) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, forward * Degree);
        var project = Leaning(chest);
        Turn(project, "Head", Quaternion.Conjugate(chest));
        Same(-Vector3.UnitY, Vector3.Transform(-Vector3.UnitY, Turned(project, "ped1", "Head", 0)), 1e-3f);
        var point = Eyes(project, "ped1", 0) + new Vector3(3, -1.5f, 0);
        project.Peds[0].Look(new Gta6Look(0, 60, null, null, point));
        LooksAt(project, "ped1", 0, point);
        // From one eye to the other it neither rises nor falls.
        Assert.Equal(0, Vector3.Transform(Vector3.UnitX, Turned(project, "ped1", "Head", 0)).Z, 0.02f);
    }

    [Fact]
    public void WhoFliesLooksAheadAsFarAsTheNeckLets()
    {
        var project = Leaning(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 90 * Degree));
        project.Peds[0].Look(new Gta6Look(0, 60, null, null, new Vector3(0, -90, 0)));
        Same(new(-75, 0, 0), Neck(project, 0), 1);
    }

    [Fact]
    public void TwoLookEachOtherInTheEyesAndADriverAtWhoStandsOutside()
    {
        var project = Edited(new Gta6AnimationProject(), """
            [{"op":"add","what":"ped","ped":"lucia","at":[0.6,-1.5,0],"heading":150},{"op":"look","who":"ped1","lookAt":"ped2"},{"op":"look","who":"ped2","lookAt":"ped1"}]
            """);
        LooksAt(project, "ped1", 3, Eyes(project, "ped2", 3));
        LooksAt(project, "ped2", 3, Eyes(project, "ped1", 3));

        project = Edited(project, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[0,3,0],"heading":90},{"op":"set","who":"ped1","seat":"car"},{"op":"release","who":"ped2"},
             {"op":"set","who":"ped2","at":[2.5,1.2,0]}]
            """);
        LooksAt(project, "ped1", 3, Eyes(project, "ped2", 3));
        // A bone of hers instead of her eyes.
        project = Edited(project, """[{"op":"look","who":"ped1","lookAt":"ped2/r hand"}]""");
        LooksAt(project, "ped1", 3, BoneAt(project, "ped2", "R_Hand", 3));
    }

    [Fact]
    public void WhatIsInTheirOwnHandCanBeLookedAt()
    {
        var assets = Gta6SceneEffectsTests.Assets;
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject { LastFrame = 20 }, Gta6AnimationEdit.Read("""
            [{"op":"add","what":"box","name":"phone","size":[0.1,0.1,0.2]},{"op":"hold","who":"phone","on":"ped1","spot":"R_Hand","from":0},
             {"op":"add","what":"effect","effect":"fx/fx_smoke","name":"smoke","on":"ped1","spot":"R_Hand"},
             {"op":"key","bone":"R_Hand","frame":0,"reach":[-0.15,-0.4,0.5]},{"op":"key","bone":"R_Hand","frame":20,"reach":[0.1,-0.4,0.6]}]
            """), assets);
        foreach (string at in new[] { "phone", "ped1/R_Hand", "smoke" })
        {
            var edited = Gta6AnimationEdit.ApplyAll(project, [new Gta6AnimationEdit { Op = Gta6EditKind.Look, LookAt = at }], assets);
            var (part, spot) = Gta6AnimationEdit.FindSpot(edited, at, assets);
            foreach (int frame in new[] { 0, 11, 20 })
                LooksAt(edited, "ped1", frame, new Gta6Scene(edited, assets).Middle(part, spot, frame));
        }
    }

    [Fact]
    public void ALookGoesOnIntoACamera()
    {
        var project = Edited(new Gta6AnimationProject { LastFrame = 30 }, """
            [{"op":"add","what":"camera","at":[-1,-2,1.8]},{"op":"key","who":"camera","frame":0},{"op":"key","who":"camera","frame":30,"at":[1,-2,1.4]},{"op":"look","lookAt":"camera"}]
            """);
        foreach (int frame in new[] { 0, 15, 30 })
            LooksAt(project, "ped1", frame, project.Camera("camera")!.View(frame).Place.Position);
    }

    [Fact]
    public void TheClipHasItForEachFrame()
    {
        var project = Edited(new Gta6AnimationProject { Name = "look", LastFrame = 30 }, """[{"op":"look","lookAt":"1,-2,1.5","from":10,"to":20}]""");
        Assert.True(project.HasKeys);
        var clip = Assert.Single(new Gta6Scene(project, Assets).ToClips()).Clip;
        var scene = new Gta6Scene(project, Assets);
        var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[Skeleton.Bones.Length];
        foreach (int frame in new[] { 0, 5, 15, 30 })
        {
            for (int bone = 0; bone < pose.Length; bone++)
                pose[bone] = (Skeleton.RestTranslation[bone], Skeleton.RestRotation[bone], Vector3.One);
            scene.Pose(project.Peds[0], frame, pose);
            Assert.Equal(frame is 5 or 15, MathF.Abs(Quaternion.Dot(Skeleton.RestRotation[Index("Head")], pose[Index("Head")].Rotation)) < 0.999f);
            for (int bone = 1; bone < pose.Length; bone++)
            {
                var made = Track(clip, GtaHash.Joaat(Skeleton.Bones[bone]), Gta6ClipMatch.BoneRotation)[frame];
                Assert.Equal(1, MathF.Abs(Quaternion.Dot(pose[bone].Rotation, new Quaternion(made.X, made.Y, made.Z, made.W))), 1e-4f);
            }
        }
    }

    [Fact]
    public void ItIsKeptAndGoesWithWhatIsLookedAt()
    {
        var project = Passing("""{"op":"look","lookAt":"ball","from":0,"to":20},{"op":"look","lookAt":"1,-2.5,1.5","from":30,"to":50}""");
        var loaded = Gta6AnimationProject.Load(project.Save());
        Assert.Equal(project.Peds[0].Looks, loaded.Peds[0].Looks);
        Assert.Equal(new Vector3(1, -2.5f, 0.5f), loaded.Peds[0].Looks[1].Point);
        Assert.Equal(project.Peds[0].Looks, project.Clone().Peds[0].Looks);
        Assert.DoesNotContain("Looks", new Gta6AnimationProject().Save());

        project = Edited(project, """[{"op":"set","who":"ball","name":"globe"}]""");
        Assert.Equal(["globe", null], project.Peds[0].Looks.Select(look => look.On));
        project = Edited(project, """[{"op":"remove","who":"globe"}]""");
        Assert.Equal([(30, 50, "1,-2.5,1.5")], project.Peds[0].Looks.Select(look => (look.From, look.To, look.At)));
        Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(Passing("""{"op":"look","lookAt":"ball"}""").Save().Replace("\"On\": \"ball\"", "\"On\": \"cube\"")));
    }

    [Theory]
    [InlineData("""{"op":"look"}""", "Say what to look at")]
    [InlineData("""{"op":"look","lookAt":"ped7"}""", "The scene has no \"ped7\" to look at")]
    [InlineData("""{"op":"look","lookAt":"ped1"}""", "own head")]
    [InlineData("""{"op":"look","lookAt":"ped1/neck1"}""", "own head")]
    [InlineData("""{"op":"look","lookAt":"ped1/tail"}""", "There is no bone \"tail\"")]
    [InlineData("""{"op":"look","lookAt":"box/lid"}""", "box has no \"lid\"")]
    [InlineData("""{"op":"look","lookAt":"1,2"}""", "takes three numbers")]
    [InlineData("""{"op":"look","lookAt":"box","from":30,"to":20}""", "Frame 20 comes before frame 30")]
    [InlineData("""{"op":"look","lookAt":"box","to":99}""", "Frame 99 is not in the animation")]
    [InlineData("""{"op":"look","who":"box","lookAt":"ped1"}""", "is no ped")]
    [InlineData("""{"op":"key","bone":"Head","frame":0,"lookAt":"box"}""", "The op look has a ped look at something")]
    public void WhatCanNotBeLookedAtIsRefused(string edit, string message)
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"box","name":"box"}]""");
        Assert.Contains(message, Assert.Throws<ArgumentException>(() => Edited(project, $"[{edit}]")).Message);
    }

    [Fact]
    public void ItIsSaidInWordsAndLetGo()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"ped"}]""");
        string Said(string json) => Gta6AnimationEdit.Read($"[{json}]")[0].Apply(project, Assets).Text;
        Assert.Equal("ped1 looks at ped2/R_Hand from frame 0 to 60", Said("""{"op":"look","lookAt":"ped2/R_Hand"}"""));
        Assert.Equal("ped1 looks at 0.5,-2,1.5 from frame 10 to 20", Said("""{"op":"look","lookAt":"0.5, -2, 1.50","from":10,"to":20}"""));
        Assert.Equal([(0, 9), (10, 20), (21, 60)], project.Peds[0].Looks.Select(look => (look.From, look.To)));
        Said("""{"op":"hold","bone":"L_Hand","from":0}""");
        // A hand's hold goes without the looks, and the looks without it.
        Assert.Equal("released 0 hold(s) and 1 look(s) of ped1", Said("""{"op":"release","bones":["Head"],"from":30}"""));
        Assert.Equal("released 1 hold(s) of ped1", Said("""{"op":"release","bones":["L_Hand"]}"""));
        Assert.Equal("released 0 hold(s) and 2 look(s) of ped1", Said("""{"op":"release"}"""));
        Assert.Empty(project.Peds[0].Looks);
    }

    [Fact]
    public void InTheMirrorAPointIsOnTheOtherSide()
    {
        var was = Edited(new Gta6AnimationProject { LastFrame = 60 }, """
            [{"op":"set","who":"ped1","at":[1,2,0],"heading":90},{"op":"add","what":"ped","at":[3,2,0],"heading":270},{"op":"add","what":"box","name":"box","at":[4,4,0]},
             {"op":"look","who":"ped1","lookAt":"3,1,1.5","from":0,"to":30},{"op":"look","who":"ped1","lookAt":"box","from":31},{"op":"look","who":"ped2","lookAt":"ped1/R_Hand"}]
            """);
        var now = Edited(was, """[{"op":"mirror","who":"ped1"}]""");
        // It looks along +X from (1, 2).
        Same(new(3, 3, 0.5f), now.Peds[0].Looks[0].Point);
        Assert.Equal("box", now.Peds[0].Looks[1].On);
        Assert.Equal("ped1/L_Hand", Assert.Single(now.Peds[1].Looks).At);
        // Beside the mirrored frames it takes the time a head takes to turn.
        now = Edited(was, """[{"op":"mirror","who":"ped1","from":40,"to":45}]""");
        Assert.Equal([(0, 28, "ped1/R_Hand"), (40, 45, "ped1/L_Hand"), (57, 60, "ped1/R_Hand")], now.Peds[1].Looks.Select(look => (look.From, look.To, look.At)));
        Assert.Equal(was.Peds[0].Looks, now.Peds[0].Looks);
    }
}
