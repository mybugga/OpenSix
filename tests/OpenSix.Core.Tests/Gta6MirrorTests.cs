using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>A ped's left and right swapped: a pose, some frames or all it does, with what it holds.</summary>
public class Gta6MirrorTests
{
    static readonly Quaternion RootAtRest = Skeleton.RestRotation[Skeleton.Root];

    static Vector3 Flipped(Vector3 point) => point with { X = -point.X };

    // A place in the scene as a mirror in the ped's middle shows it; that is where the ped has come to and turned since it stood at its place.
    static Gta6Placement Flipped(Gta6Placement place, Gta6Placement middle)
    {
        var (position, turn) = middle.Undo(place);
        return middle.Apply(new Gta6Placement(Flipped(position), turn with { Y = -turn.Y, Z = -turn.Z }));
    }

    static void Same(Gta6Placement expected, Gta6Placement actual)
    {
        Gta6AnimationSceneTests.Same(expected.Position, actual.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(expected.Turn, actual.Turn)) > 0.9999f, $"{expected.Turn} vs {actual.Turn}");
    }

    // Each of a ped's bones is where the one on the other side was in the mirror.
    static void IsMirrored(Gta6AnimationProject was, Gta6AnimationProject now, string ped, float frame, Gta6Placement? middle = null)
    {
        var (before, after) = (new Gta6Scene(was, Assets), new Gta6Scene(now, Assets));
        var plane = middle ?? before.Place(was.Ped(ped)!, frame);
        var (old, made) = (before.Bones(was.Ped(ped)!, frame).Position, after.Bones(now.Ped(ped)!, frame).Position);
        for (int bone = 0; bone < Skeleton.Bones.Length; bone++)
        {
            int other = Array.IndexOf(Skeleton.Bones, Gta6Mirror.Opposite(Skeleton.Bones[bone]));
            Gta6AnimationSceneTests.Same(Flipped(new Gta6Placement(old[bone], Quaternion.Identity), plane).Position, made[other]);
        }
    }

    static void IsAsItWas(Gta6AnimationProject was, Gta6AnimationProject now, string ped, float frame)
    {
        var (old, made) = (new Gta6Scene(was, Assets).Bones(was.Ped(ped)!, frame), new Gta6Scene(now, Assets).Bones(now.Ped(ped)!, frame));
        Assert.All(old.Position.Zip(made.Position), bone => Gta6AnimationSceneTests.Same(bone.First, bone.Second));
        Assert.All(old.Rotation.Zip(made.Rotation), bone => Assert.True(MathF.Abs(Quaternion.Dot(bone.First, bone.Second)) > 0.9999f));
    }

    static int[] FramesOf(Gta6AnimationProject project, string bone) => [.. project.Peds[0].Keys.TryGetValue("SKEL_" + bone, out var track) ? track.Keys : []];

    // Turned away from the scene's axes, doing something different with every limb.
    static Gta6AnimationProject Dance() => Edited(new Gta6AnimationProject { LastFrame = 40 }, """
        [{"op":"set","who":"ped1","at":[1,2,0],"heading":40},
         {"op":"key","bone":"ROOT","frame":0,"turnBy":[5,3,8],"place":[0.1,0.02,-0.05]},
         {"op":"key","bone":"ROOT","frame":40,"turnBy":[-9,3,-12],"place":[-0.04,-0.1,0]},
         {"op":"key","bone":"Spine2","frame":0,"turnBy":[10,20,5],"ease":"linear"},
         {"op":"key","bone":"Spine2","frame":25,"turnBy":[-30,5,15]},
         {"op":"key","bone":"R_UpperArm","frame":0,"aim":"up","ease":"linear"},
         {"op":"key","bone":"R_UpperArm","frame":40,"aim":"0.2,-1,0.3"},
         {"op":"key","bone":"R_Hand","frame":10,"turnBy":[40,20,-30]},
         {"op":"key","bone":"L_Thigh","frame":0,"aim":"0.1,-1,-0.4","ease":"flow"},
         {"op":"key","bone":"L_Thigh","frame":12,"aim":"0.3,0.5,-1"}]
        """);

    [Fact]
    public void AllAPedDoesIsSeenInTheMirror()
    {
        var was = Dance();
        var now = Edited(was, """[{"op":"mirror","who":"ped1"}]""");
        foreach (float frame in new[] { 0, 7, 12.5f, 25, 33, 40 })
            IsMirrored(was, now, "ped1", frame);
        // The keys went over as they are.
        Assert.Equal([0, 40], FramesOf(now, "L_UpperArm"));
        Assert.Equal([0, 12], FramesOf(now, "R_Thigh"));
        Assert.Equal(Gta6KeyEase.Flow, now.Peds[0].Keys["SKEL_R_Thigh"][0].Ease);
        Assert.Empty(FramesOf(now, "R_UpperArm"));
        Assert.Empty(FramesOf(now, "L_Thigh"));

        var again = Edited(now, """[{"op":"mirror"}]""");
        foreach (float frame in new[] { 0, 20, 40 })
            IsAsItWas(was, again, "ped1", frame);
        Assert.Equal(was.Peds[0].Keys.Select(track => (track.Key, track.Value.Count)), again.Peds[0].Keys.Select(track => (track.Key, track.Value.Count)));
    }

    [Fact]
    public void AReadyPoseBecomesThatOfTheOtherSide()
    {
        static Gta6AnimationProject Climbs(string pose) => Edited(new Gta6AnimationProject { LastFrame = 20 }, $$"""[{"op":"pose","pose":"{{pose}}","frame":10}]""");
        // Its only pose is the ped's all the time, as with a key.
        var left = Edited(Climbs("climb-left"), """[{"op":"mirror","frame":10}]""");
        foreach (int frame in new[] { 0, 10, 20 })
            IsAsItWas(Climbs("climb-right"), left, "ped1", frame);
        Assert.All(left.Peds[0].Keys.Values, track => Assert.Equal([10], track.Keys.ToArray()));
    }

    [Fact]
    public void WhatIsBesideTheFramesStays()
    {
        var was = Edited(new Gta6AnimationProject { LastFrame = 60 }, """
            [{"op":"key","bone":"R_UpperArm","frame":0,"aim":"down","ease":"linear"},{"op":"key","bone":"R_UpperArm","frame":60,"aim":"up"},
             {"op":"key","bone":"L_Calf","frame":0,"turnBy":[30,0,0]}]
            """);
        var result = new Gta6AnimationEdit { Op = Gta6EditKind.Mirror, From = 20, To = 30 };
        var now = was.Clone();
        Assert.Equal("swapped ped1's left and right from frame 20 to 30", result.Apply(now, Assets).Text);
        for (int frame = 0; frame <= 60; frame += 5)
            if (frame is >= 20 and <= 30)
                IsMirrored(was, now, "ped1", frame);
            else
                // It goes over in five frames.
                IsAsItWas(was, now, "ped1", frame);
        // What looks the same from both sides has no keys for it.
        Assert.Empty(FramesOf(now, "Spine2"));
        Assert.Empty(FramesOf(now, "ROOT"));
    }

    [Fact]
    public void ABlowGoesToTheOtherHandFromKeyToKey()
    {
        var was = Edited(new Gta6AnimationProject { LastFrame = 40 }, """
            [{"op":"key","bone":"R_UpperArm","frame":0,"aim":"0,-0.3,-1"},{"op":"key","bone":"R_UpperArm","frame":10,"aim":"forward"},{"op":"key","bone":"R_UpperArm","frame":20,"aim":"0,-0.3,-1"}]
            """);
        var now = Edited(was, """[{"op":"mirror","frame":10}]""");
        IsMirrored(was, now, "ped1", 10);
        IsAsItWas(was, now, "ped1", 0);
        IsAsItWas(was, now, "ped1", 20);
        Assert.Equal([0, 10, 20], FramesOf(now, "R_UpperArm"));
        Assert.Equal([0, 10, 20], FramesOf(now, "L_UpperArm"));
        // The last pose is the ped's to the end.
        var end = Edited(was, """[{"op":"mirror","frame":20}]""");
        foreach (int frame in new[] { 20, 30, 40 })
            IsMirrored(was, end, "ped1", frame);
        IsAsItWas(was, end, "ped1", 10);
        // Between two keys it goes there from the one and on to the other.
        var between = Edited(was, """[{"op":"mirror","frame":15}]""");
        IsMirrored(was, between, "ped1", 15);
        Assert.Equal([0, 10, 15, 20], FramesOf(between, "R_UpperArm"));
        Assert.Equal([10, 15, 20], FramesOf(between, "L_UpperArm"));
    }

    [Fact]
    public void AMovementWithManyKeysTakesItsTimeToGoOver()
    {
        var was = new Gta6AnimationProject { LastFrame = 40 };
        for (int frame = 0; frame <= 40; frame += 2)
            was = Edited(was, $$"""[{"op":"key","bone":"R_UpperArm","frame":{{frame}},"turn":[{{frame}},0,{{frame * 2}}],"ease":"flow"}]""");
        var now = Edited(was, """[{"op":"mirror","from":20,"to":30}]""");
        // The keys beside the mirrored frames give way, for no arm to leap to the other side.
        Assert.Equal([0, 2, 4, 6, 8, 10, 12, 14, 15, 20, 30, 35, 36, 38, 40], FramesOf(now, "R_UpperArm"));
        Assert.Equal([15, 20, 22, 24, 26, 28, 30, 35], FramesOf(now, "L_UpperArm"));
        foreach (int frame in new[] { 0, 10, 15, 35, 40 })
            IsAsItWas(was, now, "ped1", frame);
        foreach (int frame in new[] { 20, 24, 30 })
            IsMirrored(was, now, "ped1", frame);
    }

    [Fact]
    public void OneWhoHasWalkedIsMirroredWhereTheyAre()
    {
        var was = Edited(new Gta6AnimationProject { LastFrame = 60 }, """
            [{"op":"set","who":"ped1","at":[1,0,0],"heading":90},{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"R_UpperArm","frame":30,"aim":"forward"},{"op":"key","bone":"R_UpperArm","frame":0,"aim":"down"}]
            """);
        // By frame 20 two metres ahead, turned a quarter to the left; then on that way.
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var key = new Gta6PoseKey(Quaternion.Conjugate(RootAtRest) * turned * RootAtRest, new(0, -2, 0));
        was.Peds[0].SetKey(new Gta6KeyPlace("SKEL_ROOT", 20), key);
        was.Peds[0].SetKey(new Gta6KeyPlace("SKEL_ROOT", 60), key with { Offset = new(1.5f, -2, 0) });
        var now = Edited(was, """[{"op":"mirror","from":20,"to":40}]""");
        var stood = new Gta6Scene(was, Assets).Place(was.Peds[0], 0).Apply(new Gta6Placement(new(0, -2, 0), turned));
        foreach (int frame in new[] { 20, 30, 40 })
        {
            IsMirrored(was, now, "ped1", frame, stood);
            Gta6AnimationSceneTests.Same(BoneAt(was, "ped1", "ROOT", frame), BoneAt(now, "ped1", "ROOT", frame));
        }
        IsAsItWas(was, now, "ped1", 60);
    }

    [Fact]
    public void TheOtherHandHoldsOnInItsPlace()
    {
        var was = Edited(new Gta6AnimationProject { LastFrame = 60 }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,1,0],"heading":90},
             {"op":"set","who":"ped1","seat":"car"},{"op":"pose","pose":"drive","frame":0},
             {"op":"hold","bone":"L_Hand","on":"car","spot":"steeringwheel","point":[0.17,0.09,0.02],"from":0,"to":60}]
            """);
        var all = Edited(was, """[{"op":"mirror"}]""");
        // The wheel is right before the seat.
        var hold = Assert.Single(all.Peds[0].Holds);
        Assert.Equal(("SKEL_R_Hand", 0, 60, "car", "steeringwheel"), (hold.Limb, hold.From, hold.To, hold.On, hold.Spot));
        Gta6AnimationSceneTests.Same(new(-0.17f, 0.09f, 0.02f), hold.Point);
        IsMirrored(was, all, "ped1", 30);

        var some = Edited(was, """[{"op":"mirror","from":20,"to":40}]""");
        Assert.Equal([("SKEL_L_Hand", 0, 15), ("SKEL_R_Hand", 20, 40), ("SKEL_L_Hand", 45, 60)], some.Peds[0].Holds.Select(part => (part.Limb, part.From, part.To)));
        foreach (int frame in new[] { 0, 15, 20, 30, 40, 45, 60 })
            if (frame is >= 20 and <= 40)
                IsMirrored(was, some, "ped1", frame);
            else
                IsAsItWas(was, some, "ped1", frame);
    }

    [Fact]
    public void WhatIsInAHandChangesHands()
    {
        var was = Edited(Dance(), """
            [{"op":"add","what":"box","name":"box","size":[0.2,0.3,0.4]},
             {"op":"hold","who":"box","on":"ped1","spot":"R_Hand","point":[0.1,0.05,0.03],"turn":[20,40,60],"from":0,"to":40,"falls":true}]
            """);
        static Gta6Placement Box(Gta6AnimationProject project, float frame) => new Gta6Scene(project, Assets).Place(project.Object("box")!, frame);
        var place = new Gta6Scene(was, Assets).Place(was.Peds[0], 0);
        var all = Edited(was, """[{"op":"mirror"}]""");
        var hold = Assert.Single(all.Object("box")!.Holds);
        Assert.Equal(("SKEL_L_Hand", 0, 40, true), (hold.Spot, hold.From, hold.To, hold.Falls));
        foreach (float frame in new[] { 0, 11.5f, 40 })
            Same(Flipped(Box(was, frame), place), Box(all, frame));

        var some = Edited(was, """[{"op":"mirror","from":15,"to":25}]""");
        Assert.Equal([("SKEL_R_Hand", 0, 9, false), ("SKEL_L_Hand", 10, 25, false), ("SKEL_R_Hand", 26, 40, true)], some.Object("box")!.Holds.Select(part => (part.Spot, part.From, part.To, part.Falls)));
        foreach (int frame in new[] { 0, 40 })
            Same(Box(was, frame), Box(some, frame));
        foreach (int frame in new[] { 15, 25 })
            Same(Flipped(Box(was, frame), place), Box(some, frame));
    }

    [Fact]
    public void AGunPointsTheMirroredWayAndIsHeldWithBothHands()
    {
        // As the game's weapons: the barrel along X, thin across.
        var assets = Assets with { Model = _ => Gta6SceneModel.Box(new Vector3(0.8f, 0.07f, 0.25f)) };
        var was = Gta6AnimationEdit.ApplyAll(Dance(), Gta6AnimationEdit.Read("""
            [{"op":"add","what":"prop","model":"w_ar_test","name":"gun"},
             {"op":"hold","who":"gun","on":"ped1","spot":"R_Hand","point":[0.08,0.02,0.01],"turn":[10,20,30],"from":0,"to":40},
             {"op":"hold","bone":"L_Hand","on":"gun","spot":null,"point":[0.3,0.04,-0.05],"from":0,"to":40}]
            """), assets);
        var now = Gta6AnimationEdit.ApplyAll(was, Gta6AnimationEdit.Read("""[{"op":"mirror"}]"""), assets);
        var (before, after) = (new Gta6Scene(was, assets), new Gta6Scene(now, assets));
        var place = before.Place(was.Peds[0], 0);
        foreach (int frame in new[] { 0, 20, 40 })
        {
            var (had, has) = (before.Place(was.Object("gun")!, frame), after.Place(now.Object("gun")!, frame));
            foreach (var way in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitZ })
                Gta6AnimationSceneTests.Same(Flipped(new Gta6Placement(had.Apply(way), Quaternion.Identity), place).Position, has.Apply(way));
        }
        var hold = Assert.Single(now.Peds[0].Holds);
        Assert.Equal("SKEL_R_Hand", hold.Limb);
        // On the gun's other side.
        Gta6AnimationSceneTests.Same(new(0.3f, -0.04f, -0.05f), hold.Point);
    }

    [Fact]
    public void TwoWhoAreMirroredShakeTheOtherHands()
    {
        var was = Gta6SceneTemplate.Find("handshake").Create(Assets);
        var one = Edited(was, """[{"op":"mirror","who":"ped1"}]""");
        // Her hand stays where it was and goes with his other one.
        var hold = Assert.Single(one.Peds[1].Holds);
        Assert.Equal(("SKEL_R_Hand", "ped1", "SKEL_L_Hand"), (hold.Limb, hold.On, hold.Spot));
        Gta6AnimationSceneTests.Same(BoneAt(was, "ped2", "R_Hand", hold.From), BoneAt(one, "ped2", "R_Hand", hold.From));

        var both = Edited(one, """[{"op":"mirror","who":"ped2"}]""");
        Assert.Equal(("SKEL_L_Hand", "SKEL_L_Hand"), (both.Peds[1].Holds[0].Limb, both.Peds[1].Holds[0].Spot));
        foreach (int frame in new[] { 0, 18, 30, 54, 75 })
        {
            IsMirrored(was, both, "ped1", frame, Gta6Placement.None);
            IsMirrored(was, both, "ped2", frame, Gta6Placement.None);
        }
    }

    [Fact]
    public void AnEffectComesFromTheOtherHand()
    {
        var was = Dance();
        var effect = was.AddEffect(new Gta6ParticleProject { Dictionary = "scr", Effect = "sparks" }, false, "sparks");
        (effect.On, effect.Spot, effect.At, effect.Heading, effect.Turn, effect.From) = ("ped1", "SKEL_R_Hand", new(0.1f, 0.03f, 0.05f), 30, Gta6AnimationProject.FromAngles(new(20, 10, 5)), 12);
        static Gta6Placement Sparks(Gta6AnimationProject project) => new Gta6Scene(project, Assets).Place(project.Effects[0], 12);
        var now = Edited(was, """[{"op":"mirror","from":12,"to":40}]""");
        Assert.Equal("SKEL_L_Hand", now.Effects[0].Spot);
        Same(Flipped(Sparks(was), new Gta6Scene(was, Assets).Place(was.Peds[0], 0)), Sparks(now));
        // One that has started before stays on its hand.
        Assert.Equal("SKEL_R_Hand", Edited(was, """[{"op":"mirror","from":13,"to":40}]""").Effects[0].Spot);
    }

    [Theory]
    [InlineData("""{"op":"mirror","who":"box"}""", "is no ped")]
    [InlineData("""{"op":"mirror","frame":3,"to":5}""", "Give frame for one pose")]
    [InlineData("""{"op":"mirror","from":30,"to":5}""", "comes before")]
    [InlineData("""{"op":"mirror","frame":99}""", "not in the animation")]
    public void SaysWhatCannotBeMirrored(string edit, string says)
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"box","name":"box"}]""");
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => Edited(project, $"[{edit}]")).Message, StringComparison.Ordinal);
    }
}
