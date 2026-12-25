using System.Numerics;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Tests;

/// <summary>Animations of several peds, of seated and climbing ones, and with objects.</summary>
public class Gta6AnimationSceneTests
{
    // A body of both sides, standing with its hips at the origin and its arms down and a little out; it faces -Y.
    static readonly (string Bone, int Parent, Vector3 At)[] Body = MakeBody();

    static (string, int, Vector3)[] MakeBody()
    {
        var body = new List<(string, int, Vector3)>
        {
            ("SKEL_ROOT", -1, default), ("SKEL_Pelvis", 0, default), ("SKEL_Spine0", 0, new(0, 0, 0.06f)), ("SKEL_Spine2", 2, new(0, 0, 0.12f)),
            ("SKEL_Spine4", 3, new(0, 0, 0.14f)), ("SKEL_Neck1", 4, new(0, 0, 0.25f)), ("SKEL_Head", 5, new(0, 0, 0.1f)),
        };
        foreach (var (side, x) in new[] { ("L", 1f), ("R", -1f) })
        {
            int arm = body.Count;
            body.Add(($"SKEL_{side}_Clavicle", 4, new(0.02f * x, 0, 0.15f)));
            body.Add(($"SKEL_{side}_UpperArm", arm, new(0.17f * x, 0, 0)));
            body.Add(($"SKEL_{side}_Forearm", arm + 1, new(0.2f * x, 0.02f, -0.2f)));
            body.Add(($"SKEL_{side}_Hand", arm + 2, new(0.15f * x, -0.14f, -0.15f)));
            body.Add(($"SKEL_{side}_Finger20", arm + 3, new(0.02f * x, -0.03f, -0.06f)));
            int leg = body.Count;
            body.Add(($"SKEL_{side}_Thigh", 1, new(0.09f * x, 0, -0.08f)));
            body.Add(($"SKEL_{side}_Calf", leg, new(0.04f * x, 0.02f, -0.442f)));
            body.Add(($"SKEL_{side}_Foot", leg + 1, new(0.03f * x, 0.05f, -0.42f)));
            body.Add(($"SKEL_{side}_Toe0", leg + 2, new(0, -0.13f, -0.05f)));
        }
        return [.. body];
    }

    // Each bone turned some way at rest, as the game's are: its children's places are in its own space. The hands' are as in the game,
    // X along the fingers and Y to the thumb's side, which is before him.
    internal static readonly Gta6TargetSkeleton Skeleton = MakeSkeleton();

    static Gta6TargetSkeleton MakeSkeleton()
    {
        var world = Body.Select((_, i) => Quaternion.Normalize(new Quaternion(0.2f * (i % 3), 0.3f * (i % 2), 0.1f * (i % 5), 1))).ToArray();
        foreach (int finger in Enumerable.Range(0, Body.Length).Where(i => Body[i].Bone.EndsWith("Finger20", StringComparison.Ordinal)))
            world[Body[finger].Parent] = Gta6Scene.HandTurn(Body[finger].At, -Vector3.UnitY);
        return new Gta6TargetSkeleton([.. Body.Select(bone => bone.Bone)], [.. Body.Select(bone => bone.Parent)],
            [.. Body.Select((bone, i) => bone.Parent < 0 ? world[i] : Quaternion.Conjugate(world[bone.Parent]) * world[i])],
            [.. Body.Select(bone => bone.Parent < 0 ? bone.At : Vector3.Transform(bone.At, Quaternion.Conjugate(world[bone.Parent])))]);
    }

    // The measures of the game's asterope2, in a scene's space: its front at -Y, its left at +X.
    static readonly Gta6SceneModel Car = Gta6SceneModel.Box(new Vector3(2, 4.8f, 1.5f)) with
    {
        Low = new(-1.022f, -2.402f, -0.504f), High = new(1.022f, 2.423f, 0.991f),
        Spots = new Dictionary<string, Vector3>
        {
            ["seat_dside_f"] = new(0.406f, -0.187f, 0.066f), ["seat_pside_f"] = new(-0.458f, -0.174f, 0.097f), ["steeringwheel"] = new(0.406f, -0.534f, 0.424f), ["wheel_lr"] = new(0.785f, 1.327f, -0.172f),
        }.ToDictionary(spot => spot.Key, spot => new Gta6Placement(spot.Value, Quaternion.Identity)),
    };

    internal static readonly Gta6SceneAssets Assets = new(_ => Skeleton, thing => thing.Kind == Gta6ObjectKind.Box ? Gta6SceneModel.Box(thing.Size) : thing.Model switch
    {
        "bison" or "asterope2" => Car,
        "prop_am_con_chest_lockup_01a" => Gta6AnimationPartsTests.Lockup,
        _ => throw new ArgumentException($"The game has no vehicle \"{thing.Model}\"."),
    });

    internal static Gta6AnimationProject Edited(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), Assets);

    internal static Vector3 BoneAt(Gta6AnimationProject project, string ped, string bone, float frame) =>
        new Gta6Scene(project, Assets).Bones(project.Ped(ped)!, frame).Position[Array.IndexOf(Skeleton.Bones, "SKEL_" + bone)];

    internal static void Same(Vector3 expected, Vector3 actual, float tolerance = 2e-3f) => Assert.True(Vector3.Distance(expected, actual) < tolerance, $"{expected} vs {actual}");

    internal static Vector4[] Track(Gta6ClipSource clip, uint bone, uint type) => clip.Values[clip.Tracks.ToList().FindIndex(t => t.BoneId == bone && t.Type == type)];

    // ------------------------------------------------------------------ peds

    [Fact]
    public void PedsStandWhereTheyArePut()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"ped","ped":"lucia","at":[0,-1,0],"heading":180}]""");
        Assert.Equal(["ped1", "ped2"], project.Peds.Select(ped => ped.Name));
        Same(new(0.56f - 0.02f, -0.12f, 0), BoneAt(project, "ped1", "L_Hand", 0) with { Z = 0 }, 0.02f);
        // Face to face: her left is where his right is, and she faces him.
        var his = BoneAt(project, "ped1", "R_Hand", 0);
        var hers = BoneAt(project, "ped2", "L_Hand", 0);
        Same(new(his.X, -1 - his.Y, his.Z), hers);
    }

    [Fact]
    public void EachPedHasAClipOfItsOwn()
    {
        var project = Edited(new Gta6AnimationProject { Name = "High Five", LastFrame = 20 }, """
            [{"op":"add","what":"ped","ped":"lucia","at":[0,-1,0],"heading":180},
             {"op":"key","who":"ped1","bone":"R_UpperArm","frame":0,"aim":"up"},
             {"op":"key","who":"ped2","bone":"R_UpperArm","frame":0,"aim":"up"},
             {"op":"key","who":"ped2","bone":"ROOT","frame":0},
             {"op":"key","who":"ped2","bone":"ROOT","frame":20,"place":[0,-2,0]}]
            """);
        var clips = new Gta6Scene(project, Assets).ToClips();
        Assert.Equal(["high_five_ped1", "high_five_ped2"], clips.Select(made => made.Clip.Name));
        // As the game's own pairs, from one point: she starts a metre ahead of him, turned to him, and goes 2 m forward.
        var mover = Track(clips[1].Clip, 0, Gta6ClipDictionaryWriter.MoverTranslation);
        Same(new(0, 1, 1), new(mover[0].X, mover[0].Y, mover[0].Z));
        Same(new(0, -1, 1), new(mover[^1].X, mover[^1].Y, mover[^1].Z));
        Assert.All(Track(clips[1].Clip, 0, Gta6ClipDictionaryWriter.MoverRotation), turn => Assert.Equal(1, MathF.Abs(turn.Z), 3));
        Same(new(0, 0, 1), Track(clips[0].Clip, 0, Gta6ClipDictionaryWriter.MoverTranslation)[0] is var his ? new(his.X, his.Y, his.Z) : default);
        var (data, flags, built) = Gta6AnimationImporter.Build(project.DictionaryName, project, Assets);
        Assert.Equal(2, Gta6ClipDictionary.Load(data, flags).Clips.Count);
        Assert.Equal(["high_five_ped1", "high_five_ped2"], built.Select(clip => clip.Name));
    }

    // ------------------------------------------------------------------ seats

    [Fact]
    public void ASeatedPedSitsWhereTheSeatIsAndItsClipStartsThere()
    {
        var project = Edited(new Gta6AnimationProject { LastFrame = 10 }, """
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,1,0],"heading":90},
             {"op":"set","who":"ped1","seat":"car"},
             {"op":"pose","pose":"drive","frame":0}]
            """);
        var ped = project.Peds[0];
        Assert.Equal(("car", "seat_dside_f"), (ped.SeatOf, ped.Seat));
        // The seat, turned a quarter with the car; the car's tyres on the ground.
        var seat = new Vector3(3 + 0.187f, 1 + 0.406f, -1 + 0.504f + 0.066f);
        var scene = new Gta6Scene(project, Assets);
        Same(seat, scene.Place(ped, 0).Position);
        Same(seat + new Vector3(-0.15f, 0, 0.02f), BoneAt(project, "ped1", "ROOT", 0));
        // It faces as the car does, to +X: the knees are before the hips.
        Assert.True(BoneAt(project, "ped1", "L_Calf", 0).X > seat.X + 0.1f);
        var clip = Assert.Single(scene.ToClips()).Clip;
        Assert.All(Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation), value => Same(default, new(value.X, value.Y, value.Z)));
        var root = Track(clip, GtaHash.Joaat("SKEL_ROOT"), Gta6ClipMatch.BoneTranslation)[0];
        Same(new(0, -0.15f, 0.02f), new(root.X, root.Y, root.Z));
        Assert.Empty(clip.Steps);
    }

    // A van with nobody beside its driver, who sits farther to the front, but with a seat behind.
    static readonly Gta6SceneModel Van = Car with
    {
        Spots = Car.Spots.Where(spot => spot.Key is "wheel_lr" or "seat_dside_f").Append(new("seat_dside_r", new Gta6Placement(new(0.4f, 1, 0.2f), Quaternion.Identity)))
            .ToDictionary(spot => spot.Key, spot => spot.Key == "seat_dside_f" ? spot.Value with { Position = new(0.4f, -0.9f, 0.3f) } : spot.Value),
    };

    // Something to ride alone, and two things for a hand: one with a grip for it.
    static readonly Gta6SceneModel Bike = Gta6SceneModel.Box(new(0.5f, 2, 1)) with { Spots = new Dictionary<string, Gta6Placement> { ["seat_f"] = new(new(0, 0.1f, 0.8f), Quaternion.Identity) } };
    static readonly Gta6SceneModel Stick = Gta6SceneModel.Box(new(0.05f, 1, 0.05f));
    static readonly Gta6SceneModel Gun = Stick with { Spots = new Dictionary<string, Gta6Placement> { ["wpn_loc_gripprimary"] = new(new(0, 0.2f, -0.1f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f)) } };

    static readonly Gta6SceneAssets Garage = Assets with { Model = thing => thing.Model switch { "van" => Van, "bike" => Bike, "stick" => Stick, "gun" => Gun, _ => Assets.Model(thing) } };

    static (Gta6AnimationProject Project, string Says) Driven(Gta6AnimationProject project, string model) =>
        Gta6AnimationEdit.Steps(project, [new() { Op = Gta6EditKind.Set, Who = "car", Model = model }], Garage)[^1] is var (changed, result) ? (changed, result.Text) : default;

    [Fact]
    public void AnotherVehicleTakesOverWhoAndWhatIsInIt()
    {
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""
            [{"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,1,0],"heading":90},{"op":"add","what":"ped","ped":"lucia"},
             {"op":"set","who":"ped1","seat":"car"},{"op":"set","who":"ped2","seat":"car/seat_pside_f"},
             {"op":"hold","bone":"L_Hand","from":0,"on":"car","spot":"steeringwheel","point":[0.17,0.09,0]},{"op":"hold","bone":"R_Hand","from":0,"on":"car","spot":"wheel_lr"},
             {"op":"add","what":"box","name":"load"},{"op":"hold","who":"load","from":0,"on":"car","spot":"seat_pside_f","point":[0,0.1,0.2],"turn":[0,0,30]},
             {"op":"add","what":"camera","on":"car","spot":"steeringwheel","at":[0,1,2],"lookAt":"ped1"}]
            """), Garage);
        var smoke = project.AddEffect(new Gta6ParticleProject { Dictionary = "fx", Effect = "smoke" }, false, "smoke");
        (smoke.On, smoke.Spot, smoke.At, smoke.Heading) = ("car", "steeringwheel", new(0, 0, 0.1f), 40);
        // What is where, and turned how, with what is on the car as it is in the car.
        static (Gta6Placement Hand, Gta6Placement Load, Gta6Placement Smoke, Gta6Placement Seen) Places(Gta6AnimationProject project)
        {
            var scene = new Gta6Scene(project, Garage);
            var hand = project.Peds[0].Holds.First(hold => hold.Limb == "SKEL_L_Hand");
            return (scene.Spot(hand.On, hand.Spot, 0).Apply(new Gta6Placement(hand.Point, hand.Turn ?? Quaternion.Identity)), scene.Place(project.Object("load")!, 0), scene.Place(project.Effects[0], 0), scene.View(project.Cameras[0], 0).Place);
        }
        static void Stay(Gta6Placement before, Gta6Placement after)
        {
            Same(before.Position, after.Position);
            Assert.True(MathF.Abs(Quaternion.Dot(before.Turn, after.Turn)) > 0.9999f);
        }

        var (van, says) = Driven(project, "van");
        Assert.Equal([("car", "seat_dside_f"), ("car", "seat_dside_r")], van.Peds.Select(ped => (ped.SeatOf, ped.Seat)));
        Assert.Equal("changed car; it has no seat_pside_f, steeringwheel, and what was there is on the whole of it now; ped2 sits in seat_dside_r now", says);
        Assert.Equal([null, "wheel_lr"], van.Peds[0].Holds.OrderBy(hold => hold.Limb).Select(hold => hold.Spot));
        Assert.Equal(("car", null), (van.Cameras[0].On, van.Cameras[0].Spot));
        var (before, after) = (Places(project), Places(van));
        Stay(before.Hand, after.Hand);
        Stay(before.Load, after.Load);
        Stay(before.Smoke, after.Smoke);
        Stay(before.Seen, after.Seen);
        // The scene can be posed, written and saved.
        new Gta6Scene(van, Garage).ToClips();
        Assert.Equal(van.Save(), Gta6AnimationProject.Load(van.Save()).Save());

        // With one seat, who drove has it.
        var (bike, rides) = Driven(project, "bike");
        Assert.Equal([("car", "seat_f"), (null, null)], bike.Peds.Select(ped => (ped.SeatOf, ped.Seat)));
        Assert.EndsWith("; ped1 sits in seat_f now; ped2 has no seat in it and stands", rides);
        new Gta6Scene(bike, Garage).ToClips();
        // The same again, or one with the same places, changes nothing else.
        Assert.Equal("changed car", Driven(project, "bison").Says);
        Assert.Equal("changed car", Driven(project, "asterope2").Says);
        // One the game doesn't have leaves all as it was.
        Assert.Contains("no vehicle \"tank\"", Assert.Throws<ArgumentException>(() => Driven(project, "tank")).Message);
        Assert.Equal("bison", project.Object("car")!.Model);
    }

    [Fact]
    public void AnotherThingIsInTheHandByItsOwnGrip()
    {
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""
            [{"op":"add","what":"prop","model":"stick","name":"thing"},{"op":"hold","who":"thing","on":"ped1","from":0,"to":20},{"op":"hold","who":"thing","on":"ped1","from":30,"to":60,"point":[0.1,0,0]}]
            """), Garage);
        var armed = Gta6AnimationEdit.ApplyAll(project, [new() { Op = Gta6EditKind.Set, Who = "thing", Model = "gun" }], Garage);
        var scene = new Gta6Scene(armed, Garage);
        // Its grip is in the palm, turned as the hand is; how somebody else held it stays.
        var grip = scene.Spot("ped1", "SKEL_R_Hand", 10).Undo(scene.Spot("thing", "wpn_loc_gripprimary", 10));
        Same(Gta6Scene.Palm, grip.Position);
        Assert.Equal(project.Objects[0].Holds[1], armed.Objects[0].Holds[1]);
        Assert.NotEqual(project.Objects[0].Holds[0], armed.Objects[0].Holds[0]);
    }

    [Fact]
    public void HandsStayOnTheWheelWhileTheBodyMoves()
    {
        var project = Gta6SceneTemplate.Find("drive").Create(Gta6SceneFlightTests.Hangar);
        var moves = Edited(project, """[{"op":"key","bone":"Spine2","frame":40,"turnBy":[5,8,3]}]""");
        Assert.True(Vector3.Distance(BoneAt(project, "ped1", "Head", 40), BoneAt(moves, "ped1", "Head", 40)) > 0.02f);
        foreach (string hand in new[] { "L_Hand", "R_Hand" })
        {
            var hold = project.Peds[0].Holds.Single(hold => hold.Limb == "SKEL_" + hand);
            Assert.Equal(("car", "steeringwheel"), (hold.On, hold.Spot));
            foreach (int frame in new[] { 0, 20, 40, 90 })
                Same(BoneAt(project, "ped1", hand, 0), BoneAt(moves, "ped1", hand, frame), 5e-3f);
        }
    }

    // ------------------------------------------------------------------ holds

    [Fact]
    public void ReachBringsAHandToAPointOrAsNearAsItGets()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"key","bone":"R_Hand","frame":10,"reach":[-0.2,-0.4,0.3]},{"op":"key","bone":"L_Hand","frame":10,"reach":[0,-9,0]}]""");
        Same(new(-0.2f, -0.4f, 0.3f), BoneAt(project, "ped1", "R_Hand", 10));
        var shoulder = BoneAt(project, "ped1", "L_UpperArm", 10);
        var hand = BoneAt(project, "ped1", "L_Hand", 10);
        // Straight towards it.
        Same(Vector3.Normalize(new Vector3(0, -9, 0) - shoulder), Vector3.Normalize(hand - shoulder), 0.05f);
    }

    [Fact]
    public void AHoldKeepsAFootWhereItIsWhileTheBodySinks()
    {
        var project = Edited(new Gta6AnimationProject(), """
            [{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":30,"place":[0,0,-0.3]},
             {"op":"hold","bone":"L_Foot","from":0,"to":60}]
            """);
        var foot = BoneAt(project, "ped1", "L_Foot", 0);
        Same(foot, BoneAt(project, "ped1", "L_Foot", 30));
        Assert.True(BoneAt(project, "ped1", "R_Foot", 30).Z < foot.Z - 0.25f);
        Assert.Empty(Edited(project, """[{"op":"release","bones":["L_Foot"]}]""").Peds[0].Holds);
        // The clip has the held pose, with no key for the leg.
        var clip = Assert.Single(new Gta6Scene(project, Assets).ToClips()).Clip;
        var thigh = Track(clip, GtaHash.Joaat("SKEL_L_Thigh"), Gta6ClipMatch.BoneRotation);
        Assert.True(Vector4.Distance(thigh[0], thigh[30]) > 0.05f);
    }

    [Fact]
    public void AHandFollowsAnotherPedsHand()
    {
        var project = Gta6SceneTemplate.Find("handshake").Create(Assets);
        float Apart(int frame) => Vector3.Distance(BoneAt(project, "ped1", "R_Hand", frame), BoneAt(project, "ped2", "R_Hand", frame));
        float held = Apart(20);
        Assert.InRange(held, 0.05f, 0.3f);
        foreach (int frame in new[] { 25, 32, 40, 50 })
            Assert.Equal(held, Apart(frame), 2);
        Assert.True(Apart(0) > 0.5f && Apart(75) > 0.5f);
        // Hands held on each other come to an end too.
        Edited(project, """[{"op":"hold","who":"ped1","bone":"R_Hand","from":18,"to":54,"on":"ped2","spot":"R_Hand"}]""");
    }

    [Fact]
    public void AHeldHandIsntReachedWith()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"box","name":"table"},{"op":"hold","bone":"L_Hand","from":10,"to":30,"on":"table"}]""");
        const string Reach = """[{"op":"key","bone":"BONE","frame":FRAME,"reach":[0.2,-0.4,0.3]}]""";
        string Refused(string frame) => Assert.Throws<ArgumentException>(() => Edited(project, Reach.Replace("BONE", "L_Hand").Replace("FRAME", frame))).Message;
        Assert.Contains("L_Hand holds on table from frame 10 to 30", Refused("10"));
        Assert.Contains("release it there", Refused("30"));
        Edited(project, Reach.Replace("BONE", "R_Hand").Replace("FRAME", "20"));
        Same(new(0.2f, -0.4f, 0.3f), BoneAt(Edited(project, Reach.Replace("BONE", "L_Hand").Replace("FRAME", "40")), "ped1", "L_Hand", 40));
    }

    // ------------------------------------------------------------------ climbing and lifting

    [Fact]
    public void AClimbingPedIsLiftedByItsMover()
    {
        var project = Gta6SceneTemplate.Find("wall-climb").Create(Assets);
        var clip = Assert.Single(new Gta6Scene(project, Assets).ToClips()).Clip;
        var mover = Track(clip, 0, Gta6ClipDictionaryWriter.MoverTranslation);
        // A metre over his feet, the lower of which begins 10 cm up the wall and ends 2.3 m up.
        Assert.Equal(1.1f, mover[0].Z, 2);
        Assert.InRange(mover[^1].Z, 3.2f, 3.4f);
        project.Peds[0].Climbs = false;
        Assert.All(Track(Assert.Single(new Gta6Scene(project, Assets).ToClips()).Clip, 0, Gta6ClipDictionaryWriter.MoverTranslation), value => Assert.Equal(1, value.Z, 3));
    }

    [Fact]
    public void AClimbersHandsAndFeetDoNotSlideOnTheWall()
    {
        var project = Gta6SceneTemplate.Find("wall-climb").Create(Assets);
        float wall = -Gta6ReadyPose.WallAt;
        foreach (var hold in project.Peds[0].Holds.Where(hold => hold.To > hold.From))
        {
            string limb = Gta6AnimationEdit.ShortName(hold.Limb);
            var start = BoneAt(project, "ped1", limb, hold.From);
            Assert.InRange(start.Y, wall, wall + 0.25f);
            Same(start, BoneAt(project, "ped1", limb, hold.To), 0.02f);
        }
    }

    [Fact]
    public void TheHandsLiftTheCar()
    {
        var project = Gta6SceneTemplate.Find("car-lift").Create(Assets);
        var scene = new Gta6Scene(project, Assets);
        var car = project.Objects[0];
        // The bumper comes up, the rear wheels stay on the ground.
        Vector3 On(Vector3 point, int frame) => scene.Place(car, frame).Apply(point);
        var bumper = new Vector3(0, Car.Low.Y, Car.Low.Z);
        var rear = new Vector3(0, 1.327f, Car.Low.Z);
        Assert.Equal(Gta6Scene.Ground, On(bumper, 0).Z, 2);
        Assert.InRange(On(bumper, 100).Z - On(bumper, 0).Z, 1.1f, 2);
        Same(On(rear, 0), On(rear, 60), 0.01f);
        // This body's arms are 4 cm shorter than Jason's, whose hands get down to the bumper's edge.
        foreach (var (frame, off) in new[] { (20, 0.11f), (40, 0.06f), (55, 0.06f), (100, 0.06f) })
            foreach (var (hand, side) in new[] { ("L_Hand", 1), ("R_Hand", -1) })
                Assert.InRange(Vector3.Distance(BoneAt(project, "ped1", hand, frame), On(new(-side * 0.3f, Car.Low.Y + 0.02f, Car.Low.Z + 0.21f), frame)), 0, off);
    }

    // ------------------------------------------------------------------ parts

    [Fact]
    public void ObjectsMoveWithTheirKeysAndKeepTheirNames()
    {
        var project = Edited(new Gta6AnimationProject(), """
            [{"op":"add","what":"box","size":[1,1,2],"at":[0,-3,0]},{"op":"add","what":"box"},
             {"op":"key","who":"box","frame":0},{"op":"key","who":"box","frame":10,"place":[0,0,1],"turn":[0,0,90]},
             {"op":"hold","bone":"R_Hand","from":0,"to":10,"on":"box","point":[0,0.5,1]},
             {"op":"set","who":"box","name":"Crate"}]
            """);
        Assert.Equal(["crate", "box2"], project.Objects.Select(thing => thing.Name));
        Assert.Equal("crate", project.Peds[0].Holds[0].On);
        var place = new Gta6Scene(project, Assets).Place(project.Objects[0], 10);
        Same(new(0, -3, 0), place.Position);
        Same(new(0, -2, 1), new Gta6Scene(project, Assets).Place(project.Objects[0], 10).Apply(new Vector3(1, 0, 1)));
        project = Edited(project, """[{"op":"remove","who":"crate"}]""");
        Assert.Empty(project.Peds[0].Holds);
    }

    [Fact]
    public void WhatIsAddedWithoutAPlaceComesBeforeTheFirstPed()
    {
        static (Vector3, float) Put(string first, string added)
        {
            var project = Edited(new Gta6AnimationProject(), $"[{first},{added}]");
            Gta6ScenePart part = project.Peds.Count > 1 ? project.Peds[1] : project.Objects[^1];
            return (new(MathF.Round(part.At.X, 3), MathF.Round(part.At.Y, 3), MathF.Round(part.At.Z, 3)), MathF.IEEERemainder(part.Heading, 360));
        }
        const string Stands = """{"op":"set","who":"ped1","at":[4,1,0],"heading":90}""";
        // He looks to +X.
        Assert.Equal((new(5, 1, 0), -90), Put(Stands, """{"op":"add","what":"ped"}"""));
        Assert.Equal((new(5.5f, 1, 0), 90), Put(Stands, """{"op":"add","what":"box","size":[1,2,1]}"""));
        Assert.Equal((new(5.5f, 1, 0), 20), Put(Stands, """{"op":"add","what":"box","size":[1,2,1],"heading":20}"""));
        Assert.Equal((new(1, 2, 0), 0), Put(Stands, """{"op":"add","what":"box","at":[1,2,0]}"""));
        // One who sits in something has it before that.
        const string Sits = """{"op":"add","what":"vehicle","model":"bison","name":"car","at":[3,1,0],"heading":90},{"op":"set","who":"ped1","seat":"car"}""";
        Assert.Equal((new(3 + 2.402f + 1, 1, 0), -90), Put(Sits, """{"op":"add","what":"ped"}"""));
    }

    [Fact]
    public void PedsAreInTheOrderOfTheirNumbers()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"add","what":"ped"},{"op":"add","what":"ped"},{"op":"remove","who":"ped1"},{"op":"remove","who":"ped2"},{"op":"add","what":"ped","ped":"lucia"}]""");
        Assert.Equal([("ped1", true), ("ped3", false)], project.Peds.Select(ped => (ped.Name, ped.Female)));
        Assert.Equal(["ped1", "ped2", "ped3"], Edited(project, """[{"op":"add","what":"ped"}]""").Peds.Select(ped => ped.Name));
    }

    [Fact]
    public void ScenesSaveAndLoadAndOlderProjectsStillOpen()
    {
        foreach (var template in Gta6SceneTemplate.All)
        {
            var project = template.Create(Gta6SceneWeaponTests.Armed(Gta6SceneFlightTests.Hangar));
            Assert.True(project.HasKeys);
            string saved = project.Save();
            Assert.Equal(saved, Gta6AnimationProject.Load(saved).Save());
            Assert.Equal(saved, project.Clone().Save());
        }
        var old = Gta6AnimationProject.Load("""{"Version":1,"Name":"wave","Female":true,"FootSteps":false,"FramesPerSecond":24,"LastFrame":9,"Bones":{"SKEL_Head":[{"Frame":1,"Rotation":[0,0,0,1],"Offset":null,"Ease":"Hold"}]}}""");
        var ped = Assert.Single(old.Peds);
        Assert.True(ped.Female && !old.FootSteps && old.LastFrame == 9);
        Assert.Equal(Gta6KeyEase.Hold, ped.KeyAt(new("SKEL_Head", 1))!.Ease);
        string seated = Gta6SceneTemplate.Find("drive").Create(Gta6SceneFlightTests.Hangar).Save();
        Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(seated.Replace("\"SeatOf\": \"car\"", "\"SeatOf\": \"bus\"")));
    }

    [Theory]
    [InlineData("""[{"op":"key","who":"ped3","bone":"ROOT","frame":0}]""", "no \"ped3\"")]
    [InlineData("""[{"op":"add","what":"vehicle","model":"tank"}]""", "no vehicle \"tank\"")]
    [InlineData("""[{"op":"add","what":"box","name":"ped2"}]""", "a ped's name")]
    [InlineData("""[{"op":"remove","who":"ped1"}]""", "one ped at least")]
    [InlineData("""[{"op":"set","seat":"car"}]""", "no object \"car\"")]
    [InlineData("""[{"op":"add","what":"box"},{"op":"set","who":"ped1","seat":"box"}]""", "no seats")]
    [InlineData("""[{"op":"add","what":"vehicle","model":"bison","name":"car"},{"op":"set","who":"ped1","seat":"car/roof"}]""", "has the seats seat_dside_f, seat_pside_f")]
    [InlineData("""[{"op":"hold","bone":"Head","from":0}]""", "can't reach or hold")]
    [InlineData("""[{"op":"hold","bone":"L_Hand","from":0,"on":"ped1"}]""", "itself")]
    [InlineData("""[{"op":"pose","pose":"handstand","frame":0}]""", "no pose \"handstand\"")]
    [InlineData("""[{"op":"set","who":"ped1","name":"jason"}]""", "names ped1 to ped4")]
    [InlineData("""[{"op":"add","what":"box"},{"op":"release","who":"box","bones":["PLACE"]}]""", "from and to say which")]
    [InlineData("""[{"op":"set","who":"ped1","turnBy":[0,0,9]}]""", "is no camera")]
    [InlineData("""[{"op":"key","bone":"Head","frame":0,"heading":9}]""", "is no camera")]
    public void MistakenSceneEditsSayWhy(string json, string message) =>
        Assert.Contains(message, Assert.ThrowsAny<ArgumentException>(() => Edited(new Gta6AnimationProject(), json)).Message);
}
