using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Movements taken from clips as keys, and the curve that needs few of them.</summary>
public class Gta6AnimationTakeTests
{
    // Two steps ahead with a turn to the left at the end, the arms swinging.
    static readonly Gta6AnimationProject Walk = Edited(new Gta6AnimationProject { Name = "walk", LastFrame = 40 }, """
        [{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":20,"place":[0,-1,0],"ease":"linear"},{"op":"key","bone":"ROOT","frame":40,"place":[0.5,-2,0],"turn":[0,0,0]},
         {"op":"key","bone":"L_UpperArm","frame":0,"turnBy":[0,20,0]},{"op":"key","bone":"L_UpperArm","frame":20,"turnBy":[0,-40,0]},{"op":"key","bone":"L_UpperArm","frame":40,"turnBy":[0,40,0]},
         {"op":"key","bone":"R_Thigh","frame":0},{"op":"key","bone":"R_Thigh","frame":13,"turnBy":[25,0,0]},{"op":"key","bone":"R_Thigh","frame":40},
         {"op":"key","bone":"Head","frame":0,"turn":[0,10,0]}]
        """);

    static Gta6ClipDictionary Load(string name, IReadOnlyList<Gta6ClipSource> clips)
    {
        var (data, flags) = Gta6ClipDictionaryWriter.Write(name, clips);
        return Gta6ClipDictionary.Load(data, flags);
    }

    static Gta6SceneAssets From(Gta6ClipDictionary clips) => Assets with { Clips = (_, _) => clips };

    static readonly Gta6SceneAssets Walks = From(Load("walks", [.. new Gta6Scene(Walk, Assets).ToClips().Select(made => made.Clip)]));

    static Gta6AnimationProject Taken(Gta6AnimationProject project, string json, Gta6SceneAssets? assets = null) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), assets ?? Walks);

    static int Keys(Gta6AnimationProject project) => project.Peds.Sum(ped => ped.Keys.Sum(track => track.Value.Count));

    [Theory]
    [InlineData("", 0.03f)]
    [InlineData(""","accuracy":0.2""", 0.006f)]
    public void AClipComesBackAsKeys(string accuracy, float near)
    {
        var project = Taken(new Gta6AnimationProject(), """[{"op":"take","clips":"walks"ACCURACY}]""".Replace("ACCURACY", accuracy));
        // Without a key for every frame.
        Assert.InRange(Keys(project), Skeleton.Bones.Length, 160);
        var (made, wanted) = (new Gta6Scene(project, Assets), new Gta6Scene(Walk, Assets));
        for (int frame = 0; frame <= 40; frame++)
            foreach (var (is_, should) in made.Bones(project.Peds[0], frame).Position.Zip(wanted.Bones(Walk.Peds[0], frame).Position))
                Same(should, is_, near);
    }

    [Fact]
    public void AnAnimationInWhichNothingHappensYetTakesTheClipsLength()
    {
        (int, float) Length(string before, string take = """{"op":"take","clips":"walks"}""")
        {
            var project = Taken(new Gta6AnimationProject(), $"[{before}{take}]");
            return (project.LastFrame, project.FramesPerSecond);
        }
        Assert.Equal((40, 30), Length(""));
        // Who and what is there does nothing yet.
        Assert.Equal((40, 30), Length("""{"op":"add","what":"ped","ped":"lucia"},{"op":"add","what":"box"},{"op":"add","what":"camera"},"""));
        // What somebody has chosen stays, as long as the clip has room.
        Assert.Equal((90, 30), Length("""{"op":"set","lastFrame":90},"""));
        Assert.Equal((40, 30), Length("""{"op":"set","lastFrame":7},"""));
        Assert.Equal((80, 60), Length("""{"op":"set","fps":60},"""));
        // So does the length of one in which something happens, and it isn't changed for a pose.
        Assert.Equal((60, 30), Length("""{"op":"key","bone":"Head","frame":0},"""));
        Assert.Equal((60, 30), Length("""{"op":"add","what":"camera","frame":50},"""));
        Assert.Equal((60, 30), Length("", """{"op":"take","clips":"walks","from":20,"to":20}"""));
    }

    [Fact]
    public void APartIsTakenByTheClipsOwnFrames()
    {
        var project = Taken(new Gta6AnimationProject(), """[{"op":"set","fps":60,"lastFrame":10},{"op":"take","clips":"walks","from":10,"to":20,"accuracy":0.2}]""");
        // A third of a second, whatever the animation counts it in.
        Assert.Equal(20, project.LastFrame);
        foreach (int frame in new[] { 0, 5, 10 })
            Same(BoneAt(Walk, "ped1", "L_Hand", 10 + frame) - BoneAt(Walk, "ped1", "ROOT", 10), BoneAt(project, "ped1", "L_Hand", 2 * frame), 0.02f);
        Assert.Contains("has frames 0 to 40", Assert.Throws<ArgumentException>(() => Taken(project, """[{"op":"take","clips":"walks","to":41}]""")).Message);
        Assert.Equal(80, Taken(project, """[{"op":"take","clips":"walks","to":40}]""").LastFrame);
    }

    [Fact]
    public void OnePoseOrOnePartOfTheBodyIsTaken()
    {
        var started = Edited(new Gta6AnimationProject(), """[{"op":"key","bone":"R_Hand","frame":0}]""");
        var posed = Taken(started, """[{"op":"take","clips":"walks","clip":"walk","frame":5,"from":20,"to":20}]""");
        Assert.Equal(60, posed.LastFrame);
        Assert.All(posed.Peds[0].Keys, track => Assert.Contains(5, track.Value.Keys));
        var arm = BoneAt(Walk, "ped1", "L_Hand", 20) - BoneAt(Walk, "ped1", "L_UpperArm", 20);
        Same(arm, BoneAt(posed, "ped1", "L_Hand", 5) - BoneAt(posed, "ped1", "L_UpperArm", 5), 0.01f);
        // An arm with all it carries, and nothing else.
        var part = Taken(started, """[{"op":"take","clips":"walks","frame":0,"bones":["L_UpperArm"]}]""");
        Assert.Equal(["SKEL_L_Finger20", "SKEL_L_Forearm", "SKEL_L_Hand", "SKEL_L_UpperArm", "SKEL_R_Hand"], part.Peds[0].Keys.Keys);
        Same(new(0, 0, 0), BoneAt(part, "ped1", "ROOT", 40));
    }

    [Fact]
    public void ASecondClipGoesOnFromWhereThePedHasCome()
    {
        var project = Taken(new Gta6AnimationProject(), """[{"op":"take","clips":"walks"},{"op":"take","clips":"walks","frame":40}]""");
        Assert.Equal(80, project.LastFrame);
        Same(new(1, -4, 0), BoneAt(project, "ped1", "ROOT", 80), 0.02f);
        // One that has turned goes on that way.
        project = Taken(new Gta6AnimationProject(), """[{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":9,"turn":[0,0,0],"place":[0,0,0]}]""");
        var root = new Gta6KeyPlace(Gta6ScenePed.RootBone, 9);
        var rest = Skeleton.RestRotation[Skeleton.Root];
        project.Peds[0].SetKey(root, new Gta6PoseKey(Quaternion.Conjugate(rest) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2) * rest));
        Same(new(2, 0.5f, 0), BoneAt(Taken(project, """[{"op":"take","clips":"walks","frame":10}]"""), "ped1", "ROOT", 50), 0.02f);
    }

    // The walk for him, and one for her that starts 1.2 m ahead of him and comes towards him: the game's clips of a pair are in one space.
    static Gta6ClipDictionary Pair()
    {
        var clip = Assert.Single(new Gta6Scene(Walk, Assets).ToClips()).Clip;
        int place = clip.Tracks.ToList().FindIndex(track => track is { BoneId: 0 } && track.Type == Gta6ClipDictionaryWriter.MoverTranslation);
        int turn = clip.Tracks.ToList().FindIndex(track => track is { BoneId: 0 } && track.Type == Gta6ClipDictionaryWriter.MoverRotation);
        var partner = clip with
        {
            Name = "lucia_walk",
            Values = [.. clip.Values.Select((values, i) => i == place ? values.Select(value => new Vector4(-value.X, 1.2f - value.Y, value.Z, 0)).ToArray()
                : i == turn ? values.Select(value => new Quaternion(0, 0, 1, 0) * new Quaternion(value.X, value.Y, value.Z, value.W)).Select(value => new Vector4(value.X, value.Y, value.Z, value.W)).ToArray() : values)],
        };
        return Load("pair", [clip with { Name = "jason_walk" }, partner]);
    }

    const string TakePair = """{"op":"take","clips":"pair","clip":"jason_walk","with":["lucia_walk"],"frame":10}""";

    [Fact]
    public void ThePartnerStandsWhereTheClipsHaveIt()
    {
        var pair = Pair();
        var project = Taken(new Gta6AnimationProject(), """[{"op":"set","at":[2,0,0]},{"op":"take","clips":"pair","clip":"jason_walk","with":["lucia_walk"]}]""", From(pair));
        Assert.Equal([false, true], project.Peds.Select(ped => ped.Female));
        Same(new(2, -1.2f, 0), project.Peds[1].At);
        Assert.Equal(180, MathF.Abs(MathF.IEEERemainder(project.Peds[1].Heading, 360)), 1);
        // They pass each other.
        Same(new(2.5f, -2, 0), BoneAt(project, "ped1", "ROOT", 40), 0.02f);
        Same(new(1.5f, 0.8f, 0), BoneAt(project, "ped2", "ROOT", 40), 0.02f);
        Assert.Equal("lucia_walk", Assert.Single(Gta6ClipLibrary.Partners(pair.Clips.First(c => c.Name == "jason_walk"), pair.Clips)).Name);
    }

    [Gta6GameFact]
    public void ADictionarysWholeNameMeansItAlone()
    {
        var library = new Gta6ClipLibrary(Gta6GameFactAttribute.Folder, Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);
        const string Cruiser = "gameplay@vehicles@bicycle@in_seat@cruiser@default@front@normal@base";
        Assert.True(library.Find(Cruiser).Count() > 1);
        Assert.Equal([Cruiser], library.Meant(" " + Cruiser.ToUpperInvariant()));
        Assert.Equal(library.Find(Cruiser + "@"), library.Meant(Cruiser + "@"));
        Assert.Equal(library.Find("in_seat cruiser"), library.Meant("in_seat cruiser"));
    }

    [Fact]
    public void ThePartnerIsPutToWhereThePedHasCome()
    {
        // He walks 3 m to his left and turns that way before they meet: her place is ahead of him there.
        var rest = Skeleton.RestRotation[Skeleton.Root];
        var left = new Gta6PoseKey(Quaternion.Conjugate(rest) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2) * rest, new(3, 0, 0));
        Gta6AnimationProject Meet(string more)
        {
            var project = Taken(new Gta6AnimationProject(), """[{"op":"key","bone":"ROOT","frame":0}MORE]""".Replace("MORE", more));
            project.Peds[0].SetKey(new(Gta6ScenePed.RootBone, 10), left);
            return Taken(project, $"[{TakePair}]", From(Pair()));
        }
        var met = Meet("");
        Same(new(4.2f, 0, 0), met.Peds[1].At);
        Assert.Equal(-90, MathF.IEEERemainder(met.Peds[1].Heading, 360), 1);
        void PassEachOther(Gta6AnimationProject project)
        {
            Same(new(3, 0, 0), BoneAt(project, "ped1", "ROOT", 10), 0.02f);
            Same(new(4.2f, 0, 0), BoneAt(project, "ped2", "ROOT", 10), 0.02f);
            Same(new(5, 0.5f, 0), BoneAt(project, "ped1", "ROOT", 50), 0.02f);
            Same(new(2.2f, -0.5f, 0), BoneAt(project, "ped2", "ROOT", 50), 0.02f);
        }
        PassEachOther(met);
        // One who has come there by keys of their own stays where they started, and is there by then.
        met = Meet(""",{"op":"add","what":"ped","ped":"lucia","at":[1,-5,0],"heading":30},{"op":"key","who":"ped2","bone":"ROOT","frame":0},{"op":"key","who":"ped2","bone":"ROOT","frame":5,"place":[0,-1,0]}""");
        Assert.Equal((new Vector3(1, -5, 0), 30f), (met.Peds[1].At, met.Peds[1].Heading));
        Same(new(1, -5, 0), BoneAt(met, "ped2", "ROOT", 0));
        PassEachOther(met);
    }

    [Fact]
    public void AClipThatCantBeTakenSaysWhy()
    {
        string Refused(string json, Gta6SceneAssets assets) => Assert.ThrowsAny<ArgumentException>(() => Taken(new Gta6AnimationProject(), json, assets)).Message;
        Assert.Contains("no clips to take from", Refused("""[{"op":"take","clips":"walks"}]""", Assets));
        Assert.Contains("no clip \"run\": walk.", Refused("""[{"op":"take","clips":"walks","clip":"run"}]""", Walks));
        Assert.Contains("has frames 0 to 40", Refused("""[{"op":"take","clips":"walks","from":10,"to":50}]""", Walks));
        Assert.Contains("0.05 to 20 centimetres", Refused("""[{"op":"take","clips":"walks","accuracy":0}]""", Walks));
        Assert.Contains("no bone \"wing\"", Refused("""[{"op":"take","clips":"walks","bones":["wing"]}]""", Walks));
    }

    [Fact]
    public void ABuiltDictionaryIsReadFromItsFile()
    {
        string file = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.zcd");
        try
        {
            File.WriteAllBytes(file, Gta6ClipDictionaryWriter.Write("walks", [.. new Gta6Scene(Walk, Assets).ToClips().Select(made => made.Clip)]).Data);
            var library = new Gta6ClipLibrary("", null!);
            var assets = Assets with { Clips = (source, female) => library.Read(source, female, Skeleton) };
            Assert.Equal(Taken(new Gta6AnimationProject(), """[{"op":"take","clips":"walks"}]""").Save(),
                Taken(new Gta6AnimationProject(), $$"""[{"op":"take","clips":{{System.Text.Json.JsonSerializer.Serialize(file)}}}]""", assets).Save());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void AFileThatWasChangedIsReadAgain()
    {
        const string Bones = """
            HIERARCHY
            ROOT Hips
            {
              OFFSET 0 90 0
              CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
              End Site
              {
                OFFSET 0 10 0
              }
            }
            MOTION
            """;
        string file = Path.Combine(Path.GetTempPath(), $"opensix-test-{Guid.NewGuid():N}.bvh");
        void Save(int frames, int minute)
        {
            File.WriteAllText(file, $"{Bones}\nFrames: {frames}\nFrame Time: 0.0333333\n{string.Concat(Enumerable.Repeat("0 90 0 0 0 0\n", frames))}");
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 12, 24, 12, minute, 0, DateTimeKind.Utc));
        }
        try
        {
            // It asks the game for nothing but the game's own.
            var library = new Gta6ClipLibrary("", null!);
            Gta6ClipDictionary Read() => library.Read(file, false, Skeleton);
            Save(3, 0);
            var first = Read();
            Assert.Equal(3, Assert.Single(first.Clips).FrameCount);
            Assert.Same(first, Read());
            Save(5, 1);
            Assert.Equal(5, Assert.Single(Read().Clips).FrameCount);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ------------------------------------------------------------------ curve

    [Fact]
    public void AFlowingBoneGoesThroughItsKeysWithoutStopping()
    {
        var ped = new Gta6ScenePed { Name = "ped1" };
        foreach (var (frame, height) in new[] { (0, 0f), (10, 1f), (20, 2f), (30, 2f) })
            ped.SetKey(new(Gta6ScenePed.RootBone, frame), new Gta6PoseKey(Quaternion.CreateFromAxisAngle(Vector3.UnitX, height), new(0, 0, height), Gta6KeyEase.Flow));
        float At(float frame) => ped.Sample(Gta6ScenePed.RootBone, frame).Offset.Z;
        Assert.Equal([0, 1, 2, 2], new[] { 0f, 10, 20, 30 }.Select(At));
        Assert.Equal(0.1f, At(10.5f) - At(9.5f), 2);
        // It comes to rest without swinging past the key it stays at.
        Assert.All(Enumerable.Range(200, 100), tenth => Assert.InRange(At(tenth / 10f), 1.98f, 2.02f));
        for (int tenth = 0; tenth < 300; tenth++)
            Assert.True(MathF.Abs(At((tenth + 1) / 10f) - At(tenth / 10f)) < 0.016f, $"a jolt at {tenth / 10f}");
    }

    [Fact]
    public void FewKeysAreFittedToAMovement()
    {
        Gta6PoseKey[] swing = [.. Enumerable.Range(0, 121).Select(frame => new Gta6PoseKey(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f * MathF.Sin(frame / 60f * MathF.PI)), new(0, 0.3f * MathF.Cos(frame / 60f * MathF.PI), 0)))];
        var keys = Gta6KeyCurve.Fit(swing, 1, 0.01f);
        Assert.InRange(keys.Count, 4, 14);
        var ped = new Gta6ScenePed { Name = "ped1" };
        foreach (var (frame, key) in keys)
            ped.SetKey(new(Gta6ScenePed.RootBone, frame), key);
        for (int frame = 0; frame < swing.Length; frame++)
            Assert.True(Vector3.Distance(swing[frame].Offset, ped.Sample(Gta6ScenePed.RootBone, frame).Offset) <= 0.0101f, $"frame {frame}");
        Assert.Single(Gta6KeyCurve.Fit([.. Enumerable.Repeat(swing[5], 50)], 1, 0.01f));
    }
}
