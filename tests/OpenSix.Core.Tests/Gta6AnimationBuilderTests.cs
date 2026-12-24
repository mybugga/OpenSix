using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

public class Gta6AnimationBuilderTests
{
    static readonly string[] Bones = ["SKEL_ROOT", "SKEL_Pelvis", "SKEL_Spine0", "SKEL_L_Thigh", "SKEL_L_Calf", "SKEL_L_Foot", "SKEL_R_Thigh", "SKEL_R_Calf",
        "SKEL_R_Foot", "SKEL_L_UpperArm", "MH_Helper"];

    // Rest rotations that are not the identity, as the game's: a mistake in the order of a product shows.
    static readonly Gta6TargetSkeleton Skeleton = new(Bones, [-1, 0, 0, 1, 3, 4, 1, 6, 7, 2, 9],
        [Turn(Vector3.UnitZ, 90), .. Enumerable.Repeat(Quaternion.Identity, 8), Turn(Vector3.UnitX, 40), Quaternion.Identity],
        [new(0, 0, -0.05f), default, new(0, 0, 0.1f), new(0.1f, 0, 0), new(0, 0, -0.45f), new(0, 0, -0.4f), new(-0.1f, 0, 0), new(0, 0, -0.45f), new(0, 0, -0.4f),
            new(0.2f, 0, 0.3f), new(0.1f, 0, 0)]);

    static Quaternion Turn(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);

    static void Same(Quaternion expected, Quaternion actual, float tolerance = 1e-4f) =>
        Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(expected, actual)) - 1) < tolerance, $"{expected} vs {actual}");

    static void Same(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"{expected} vs {actual}");

    static Vector4[] Track(Gta6ClipSource clip, uint bone, uint type) => clip.Values[clip.Tracks.ToList().FindIndex(t => t.BoneId == bone && t.Type == type)];

    // ------------------------------------------------------------------ mover

    /// <summary>A walk along a curve that turns a quarter, the hips swaying: the mover and root together give the same path.</summary>
    [Fact]
    public void MoverTakesOverTravelAndTurning()
    {
        const int Frames = 91;
        var rotation = new Quaternion[Frames];
        var position = new Vector3[Frames];
        for (int f = 0; f < Frames; f++)
        {
            float t = f / (Frames - 1f), sway = 0.03f * MathF.Sin(t * 40);
            rotation[f] = Turn(Vector3.UnitZ, 90 * t) * Turn(Vector3.UnitX, 10);
            position[f] = new Vector3(3 * t + sway, 2 * t * t, 0.02f * MathF.Sin(t * 30) - 0.05f);
        }
        var path = Gta6MoverTravel.Take(rotation, position, 30);
        Same(Vector3.UnitZ, path.Position[0]);
        Same(Quaternion.Identity, path.Rotation[0]);
        Assert.InRange(path.Position[^1].X, 2.9f, 3.1f);
        Assert.InRange(path.Position[^1].Y, 1.9f, 2.1f);
        Same(Turn(Vector3.UnitZ, 90), path.Rotation[^1]);
        for (int f = 0; f < Frames; f++)
        {
            Assert.Equal(1, path.Position[f].Z);
            Assert.True(new Vector2(path.RootPosition[f].X, path.RootPosition[f].Y).Length() < 0.1f);
            var travel = path.Position[f] - Vector3.UnitZ;
            Same(position[f], travel + Vector3.Transform(path.RootPosition[f], path.Rotation[f]));
            Same(rotation[f], path.Rotation[f] * path.RootRotation[f]);
        }
    }

    [Fact]
    public void ClipsPlayedInPlaceKeepAStillMover()
    {
        // A step to the side and back, and a full somersault: no travel, no turn.
        var position = Enumerable.Range(0, 61).Select(f => new Vector3(0.6f * MathF.Sin(f * MathF.PI / 60), 0, 0)).ToArray();
        var rotation = Enumerable.Range(0, 61).Select(f => Turn(Vector3.UnitX, 6 * f)).ToArray();
        var path = Gta6MoverTravel.Take(rotation, position, 30);
        Assert.All(path.Position, p => Assert.Equal(Vector3.UnitZ, p));
        Assert.All(path.Rotation, q => Assert.Equal(Quaternion.Identity, q));
        Assert.Equal(position, path.RootPosition);
    }

    [Fact]
    public void WrittenTravelComesBackThroughTheSampler()
    {
        var project = new Gta6AnimationProject { LastFrame = 60 };
        project.SetKey(new("SKEL_ROOT", 0), Gta6PoseKey.Rest with { Ease = Gta6KeyEase.Linear });
        project.SetKey(new("SKEL_ROOT", 60), new Gta6PoseKey(Turn(Vector3.UnitZ, 45), new Vector3(2, -1, 0)));
        var (data, flags, _) = Gta6AnimationImporter.Build("o6_builder_test", project, Skeleton);
        var motion = Gta6ClipDictionary.Load(data, flags).Clips.Single().DecodeMotion();
        var tracks = motion.Tracks.Select((t, i) => (t.Track, i)).Where(t => Gta6ClipMatch.IsBoneTrack(t.Track))
            .Select(t => new Gta6BoneTrack(t.i, Array.FindIndex(Bones, b => GtaHash.Joaat(b) == t.Track.BoneId),
                t.Track.Type == Gta6ClipMatch.BoneRotation ? Gta6BoneChannel.Rotation : Gta6BoneChannel.Translation)).ToArray();
        for (int f = 0; f <= 60; f += 12)
        {
            var expected = Rest();
            project.Pose(Bones, f, expected);
            var actual = Rest();
            Gta6MoverTravel.Sample(motion, tracks, f / 30f, actual);
            Same(Vector3.Transform(expected[0].Translation, HalfTurn), actual[0].Translation, 5e-3f);
            Same(HalfTurn * expected[0].Rotation, actual[0].Rotation);
        }
    }

    // The skeleton rests facing -Y, the ped faces +Y.
    static readonly Quaternion HalfTurn = Turn(Vector3.UnitZ, 180);

    /// <summary>Forward in the builder is where the ped faces in the game: +Y, for its body as for the mover that carries it.</summary>
    [Fact]
    public void ForwardIsWhereThePedFaces()
    {
        var project = new Gta6AnimationProject { LastFrame = 30 };
        project.SetKey(new("SKEL_ROOT", 0), Gta6PoseKey.Rest);
        project.SetKey(new("SKEL_ROOT", 30), Gta6PoseKey.Rest with { Offset = new Vector3(0, -3, 0) });
        var clip = project.ToClip(Skeleton);
        var mover = Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation);
        Same(new Vector3(0, 3, 0), new Vector3(mover[^1].X - mover[0].X, mover[^1].Y - mover[0].Y, mover[^1].Z - mover[0].Z));
        foreach (var root in Track(clip, GtaHash.Joaat("SKEL_ROOT"), Gta6ClipMatch.BoneRotation))
        {
            var turned = new Quaternion(root.X, root.Y, root.Z, root.W) * Quaternion.Conjugate(Skeleton.RestRotation[0]);
            Same(Vector3.UnitY, Vector3.Transform(-Vector3.UnitY, turned));
        }
    }

    static (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] Rest() =>
        [.. Skeleton.RestTranslation.Zip(Skeleton.RestRotation, (translation, rotation) => (translation, rotation, Vector3.One))];

    // ------------------------------------------------------------------ steps

    static Gta6AnimationProject Marching()
    {
        // Each leg lifted once: left down at frame 20, right down at frame 40.
        var project = new Gta6AnimationProject { Name = "March", LastFrame = 60 };
        foreach (var (side, start) in new[] { ("L", 5), ("R", 25) })
            foreach (var (frame, angle) in new[] { (start, 0f), (start + 7, 60f), (start + 15, 0f) })
            {
                project.SetKey(new($"SKEL_{side}_Thigh", frame), new Gta6PoseKey(Turn(Vector3.UnitX, angle)));
                project.SetKey(new($"SKEL_{side}_Calf", frame), new Gta6PoseKey(Turn(Vector3.UnitX, -angle)));
            }
        return project;
    }

    [Fact]
    public void FindsWhereTheFeetComeDown()
    {
        var steps = Marching().ToClip(Skeleton).Steps;
        Assert.Equal([false, true], steps.Select(step => step.Right));
        Assert.InRange(steps[0].Time * 30, 16, 20);
        Assert.InRange(steps[1].Time * 30, 36, 40);
        Assert.Empty(new Gta6AnimationProject().ToClip(Skeleton).Steps);
        var flying = Marching();
        foreach (int frame in new[] { 0, flying.LastFrame })
            flying.SetKey(new Gta6KeyPlace(Gta6AnimationProject.RootBone, frame), Gta6PoseKey.Rest with { Offset = new Vector3(0, 0, 3) });
        Assert.Empty(flying.ToClip(Skeleton).Steps);
    }

    [Fact]
    public void FootTagsReadBackAsTheGamesOwn()
    {
        var clip = Marching().ToClip(Skeleton);
        var plain = clip with { Name = "plain", Steps = [] };
        var (data, flags) = Gta6ClipDictionaryWriter.Write("o6_steps", [plain, clip]);
        var resource = new Gta6Resource(data, flags);
        var reader = new Gta6ClipDictionary.Reader(data, (long)(flags & 0xFFFFFFF0));
        var map = reader.Map(0x48).ToDictionary(entry => (uint)entry.Key, entry => entry.Value);
        Assert.Empty(Gta6ClipTagList.Read(resource, reader.Pointer(map[GtaHash.Joaat("plain")] + 0x40)).Items);
        long container = reader.Pointer(map[GtaHash.Joaat("march")] + 0x40);
        var tags = Gta6ClipTagList.Read(resource, container).Items;
        Assert.Equal(2, tags.Count);
        Assert.All(tags, tag => Assert.Equal((Gta6ClipTagList.TagKind, GtaHash.Joaat("Foot")), (tag.Kind, tag.Name)));
        // The signatures stock foot tags have with the same flags.
        Assert.Equal([0xDC113E6Au, 0x8571DE65u], tags.Select(tag => tag.Signature));
        Assert.All(tags.Zip(clip.Steps), pair => Assert.Equal(pair.Second.Time / 2, pair.First.Start, 4));
        Assert.All(tags, tag => Assert.Equal([GtaHash.Joaat("Heel"), GtaHash.Joaat("Right")], tag.Attributes.Select(a => a.Name)));
        Assert.Equal([0u, 1u], tags.Select(tag => tag.Attributes[1].Values[0]));
        // Containers, tags and attributes all lie in the root's pool.
        long pool = reader.Pointer(0xA0);
        Assert.InRange(container, pool, pool + reader.U32(0xA8) - (0x60 + 2 * 0x70));
    }

    // ------------------------------------------------------------------ project

    [Fact]
    public void SamplesKeysWithTheirEase()
    {
        var project = new Gta6AnimationProject();
        void Key(int frame, float angle, Gta6KeyEase ease) => project.SetKey(new("SKEL_Spine0", frame), new Gta6PoseKey(Turn(Vector3.UnitY, angle), Ease: ease));
        Key(10, 0, Gta6KeyEase.Linear);
        Key(20, 40, Gta6KeyEase.Smooth);
        Key(30, 0, Gta6KeyEase.Hold);
        Key(40, 80, Gta6KeyEase.Linear);
        float At(float frame) => Gta6AnimationProject.ToAngles(project.Sample("SKEL_Spine0", frame).Rotation).Y;
        Assert.Equal(0, At(0), 2);
        Assert.Equal(10, At(12.5f), 2);
        Assert.Equal(20, At(25), 2);
        Assert.True(At(22) > 35);
        Assert.Equal(0, At(39.9f), 2);
        Assert.Equal(80, At(55), 2);
        Assert.Equal(Gta6PoseKey.Rest, project.Sample("SKEL_Head", 5));
    }

    [Fact]
    public void MovesKeysTogetherAndNotBeforeTheStart()
    {
        var project = new Gta6AnimationProject();
        var a = new Gta6PoseKey(Turn(Vector3.UnitX, 10));
        var b = new Gta6PoseKey(Turn(Vector3.UnitX, 20));
        project.SetKey(new("SKEL_Head", 4), a);
        project.SetKey(new("SKEL_Head", 9), b);
        Assert.Equal([new Gta6KeyPlace("SKEL_Head", 9), new Gta6KeyPlace("SKEL_Head", 14)], project.MoveKeys([new("SKEL_Head", 4), new("SKEL_Head", 9)], 5));
        Same(a.Rotation, project.KeyAt(new("SKEL_Head", 9))!.Rotation);
        Same(b.Rotation, project.KeyAt(new("SKEL_Head", 14))!.Rotation);
        Assert.Equal([new Gta6KeyPlace("SKEL_Head", 0), new Gta6KeyPlace("SKEL_Head", 5)], project.MoveKeys([new("SKEL_Head", 9), new("SKEL_Head", 14)], -50));
        project.RemoveKeys([new("SKEL_Head", 0), new("SKEL_Head", 5)]);
        Assert.Empty(project.Keys);
    }

    [Fact]
    public void ProjectsSaveAndLoad()
    {
        var project = Marching();
        project.Female = true;
        project.FootSteps = false;
        project.SetKey(new("SKEL_ROOT", 8), new Gta6PoseKey(Turn(Vector3.UnitZ, 30), new Vector3(1, 2, 3), Gta6KeyEase.Hold));
        var loaded = Gta6AnimationProject.Load(project.Save());
        Assert.Equal(project.Save(), loaded.Save());
        Assert.Equal(project.Save(), project.Clone().Save());
        Assert.Equal(new Vector3(1, 2, 3), loaded.KeyAt(new("SKEL_ROOT", 8))!.Offset);
        Assert.True(loaded.Female && !loaded.FootSteps);
        foreach (string damaged in new[] { "", "{}", "[1]", "null", project.Save().Replace("\"LastFrame\": 60", "\"LastFrame\": -1"),
            project.Save().Replace("\"Version\": 1", "\"Version\": 99"), """{"Version":1,"Name":"x","FramesPerSecond":30,"LastFrame":9,"Bones":{"SKEL_Head":[{"Frame":1,"Rotation":[0,0]}]}}""" })
            Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(damaged));
    }

    // ------------------------------------------------------------------ edits

    static Gta6AnimationProject Edited(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), _ => Skeleton);

    [Fact]
    public void EditsPoseMoveCopyAndDelete()
    {
        var project = Edited(new Gta6AnimationProject(), """
            [{"op":"set","name":"wave","lastFrame":40,"fps":24,"ped":"lucia","footsteps":false},
             {"op":"key","bone":"l upper arm","frame":0,"turn":[0,0,0],"ease":"linear"},
             {"op":"key","bone":"SKEL_L_UpperArm","frame":10,"turn":[10,20,30]},
             {"op":"key","bone":"L_UpperArm","frame":10,"turnBy":[0,0,0]},
             {"op":"key","bone":"ROOT","frame":10,"place":[0,-1,0]},
             {"op":"copy","from":10,"to":40,"bones":["L_UpperArm"]},
             {"op":"move","by":5,"from":10,"to":10},
             {"op":"delete","bones":["ROOT"]}]
            """);
        Assert.Equal(("wave", 40, 24f, true, false), (project.Name, project.LastFrame, project.FramesPerSecond, project.Female, project.FootSteps));
        Assert.Equal(["SKEL_L_UpperArm"], project.Keys.Keys);
        Assert.Equal([0, 15, 40], project.Keys["SKEL_L_UpperArm"].Keys);
        Same(new Vector3(10, 20, 30), Gta6AnimationProject.ToAngles(project.KeyAt(new("SKEL_L_UpperArm", 40))!.Rotation), 0.05f);
    }

    [Theory]
    [InlineData("""[{"op":"key","bone":"L_Elbow","frame":1}]""", "no bone \"L_Elbow\"")]
    [InlineData("""[{"op":"key","bone":"arm","frame":1}]""", "Did you mean L_UpperArm?")]
    [InlineData("""[{"op":"key","bone":"L_UpperArm","frame":61}]""", "frames 0 to 60")]
    [InlineData("""[{"op":"key","bone":"L_UpperArm","frame":1,"place":[1,0,0]}]""", "Only ROOT")]
    [InlineData("""[{"op":"key","bone":"L_UpperArm","frame":1,"turn":[1,0,0],"aim":"up"}]""", "one of turn")]
    [InlineData("""[{"op":"key","bone":"L_UpperArm","frame":1,"aim":"sideways"}]""", "not a direction")]
    [InlineData("""[{"op":"set","name":"x"},{"op":"delete"}]""", "Edit 2 of 2 (delete)")]
    [InlineData("""[{"op":"set","lastFrame":0}]""", "2 to 18000")]
    public void MistakenEditsChangeNothingAndSayWhy(string json, string message)
    {
        var project = Marching();
        string before = project.Save();
        Assert.Contains(message, Assert.ThrowsAny<ArgumentException>(() => Edited(project, json)).Message);
        Assert.Equal(before, project.Save());
    }

    [Fact]
    public void MisspeltEditsAreRefused() =>
        Assert.Throws<System.Text.Json.JsonException>(() => Gta6AnimationEdit.Read("""[{"op":"key","bone":"ROOT","frame":1,"trun":[1,0,0]}]"""));

    [Theory]
    [InlineData("up", 0, 0, 1)]
    [InlineData("down", 0, 0, -1)]
    [InlineData("forward", 0, -1, 0)]
    [InlineData("left", 1, 0, 0)]
    [InlineData("1,1,0", 1, 1, 0)]
    public void AimPointsABoneWhateverItsParentsDo(string aim, float x, float y, float z)
    {
        var project = Edited(Marching(), $$"""
            [{"op":"key","bone":"ROOT","frame":12,"turn":[20,30,40]},{"op":"key","bone":"L_Thigh","frame":12,"aim":"{{aim}}"}]
            """);
        var (_, position) = project.Place(Skeleton, 12);
        Same(Vector3.Normalize(new Vector3(x, y, z)), Vector3.Normalize(position[4] - position[3]), 2e-3f);
    }

    [Fact]
    public async Task AWindowAnswersTheCommandLine()
    {
        var project = Marching();
        using var stop = new CancellationTokenSource();
        var listening = Gta6AnimationLive.Listen(request =>
        {
            if (request.Edits != null)
                project = Gta6AnimationEdit.ApplyAll(project, request.Edits, _ => Skeleton);
            return Task.FromResult(new Gta6LiveReply(new Gta6LiveState(project.Save(), null, true, 3, "SKEL_L_Calf", [new("SKEL_L_Calf", 5)], false, 7, "user")));
        }, stop.Token);
        var (pipe, state) = Assert.Single(await Task.Run(Gta6AnimationLive.Windows), window => window.Pipe.Contains($".{Environment.ProcessId}."));
        Assert.Equal((3, "SKEL_L_Calf", 7, "user", new Gta6KeyPlace("SKEL_L_Calf", 5)), (state.Frame, state.Bone, state.Revision, state.ChangedBy, state.SelectedKeys[0]));
        var edit = new Gta6AnimationEdit { Op = Gta6EditKind.Key, Bone = "L_UpperArm", Frame = 4, Turn = [0, 45, 0] };
        var reply = await Task.Run(() => Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.Edit) { Edits = [edit] }));
        Assert.NotNull(Gta6AnimationProject.Load(reply.State!.Project).KeyAt(new("SKEL_L_UpperArm", 4)));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() =>
            Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.Edit) { Edits = [edit with { Bone = "Tail" }] })));
        Assert.Contains("Tail", refused.Message);
        // A request no command line sends, and the window still answers the next.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.Edit) { Edits = [null!] })));
        Assert.Equal(3, (await Task.Run(() => Gta6AnimationLive.Ask(pipe, new Gta6LiveRequest(Gta6LiveCommand.State)))).State!.Frame);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listening);
    }

    [Fact]
    public void AnglesGoBothWays()
    {
        foreach (var angles in new[] { new Vector3(10, 20, 30), new Vector3(-170, 60, 5), new Vector3(0, -85, 120), Vector3.Zero })
            Same(angles, Gta6AnimationProject.ToAngles(Gta6AnimationProject.FromAngles(angles)), 0.05f);
    }

    [Fact]
    public void ClipHoldsEverySkeletonBoneOnTopOfItsRestPose()
    {
        var project = new Gta6AnimationProject { Name = "Big Wave!", LastFrame = 10 };
        project.SetKey(new("SKEL_L_UpperArm", 0), new Gta6PoseKey(Turn(Vector3.UnitY, 35)));
        var clip = project.ToClip(Skeleton);
        Assert.Equal("big_wave", clip.Name);
        Assert.Equal(11, clip.FrameCount);
        var arm = Track(clip, GtaHash.Joaat("SKEL_L_UpperArm"), Gta6ClipMatch.BoneRotation)[5];
        Same(Turn(Vector3.UnitX, 40) * Turn(Vector3.UnitY, 35), new Quaternion(arm.X, arm.Y, arm.Z, arm.W));
        Assert.Equal(10, clip.Tracks.Count(t => t.Type == Gta6ClipMatch.BoneRotation));
        Assert.DoesNotContain(clip.Tracks, t => t.BoneId == GtaHash.Joaat("MH_Helper"));
    }
}
