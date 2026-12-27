using System.Globalization;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>The shapes of hands: keyed, or while they hold something.</summary>
public class Gta6HandPoseTests
{
    const string Right = Gta6HandPose.RightHand, Left = Gta6HandPose.LeftHand;
    const float Degree = MathF.PI / 180;

    /// <summary>
    /// The shapes as they were drawn and looked at on the game's hands, the relaxed one as measured in the game's own clip, in degrees: how far the thumb goes down, across the palm and about itself and its
    /// two outer joints bend, then for each finger how far its three joints are bent and how far it is spread towards the thumb.
    /// </summary>
    static readonly Dictionary<string, float[][]> Table = """
        relaxed | 5 11 -14 5 14 | 27 23 14 -7 | 35 27 35 2 | 28 36 20 6 | 31 36 22 9
        flat | 0 -12 0 0 -5 | 0 2 2 0 | 0 2 2 0 | 0 2 2 0 | 0 2 2 0
        spread | -10 -28 0 -5 -10 | -8 4 4 10 | -6 4 4 2 | -6 4 4 -6 | -8 4 4 -14
        fist | 20 31 -19 23 44 | 78 98 58 0 | 82 98 60 0 | 84 96 60 0 | 84 92 60 0
        point | 20 31 -19 23 44 | 0 6 4 0 | 82 98 60 0 | 84 96 60 0 | 84 92 60 0
        grip | 52 14 -30 30 65 | 52 62 38 0 | 56 62 38 0 | 58 60 38 0 | 60 56 36 0
        clasp | 24 2 -8 14 28 | 8 40 26 -3 | 14 72 42 0 | 20 76 44 2 | 32 70 42 5
        trigger | 24 6 -10 10 20 | 26 44 18 6 | 62 78 46 0 | 64 78 46 0 | 66 74 44 0
        pinch | 25 18 -22 22 6 | 55 57 21 0 | 34 38 20 0 | 26 32 18 0 | 20 28 16 0
        thumbs-up | -18 -38 0 -8 -18 | 78 98 58 0 | 82 98 60 0 | 84 96 60 0 | 84 92 60 0
        peace | 26 40 -11 25 51 | 0 2 2 9 | 0 2 2 -9 | 84 96 60 0 | 84 92 60 0
        web | -8 -30 0 -5 -8 | 0 4 4 6 | 78 92 50 0 | 80 92 50 0 | 0 4 4 -10
        """.Split('\n', StringSplitOptions.TrimEntries).Select(line => line.Split('|', StringSplitOptions.TrimEntries))
        .ToDictionary(cells => cells[0], cells => cells[1..].Select(cell => cell.Split(' ').Select(number => float.Parse(number, CultureInfo.InvariantCulture)).ToArray()).ToArray());

    public static TheoryData<string> Shapes => new(Table.Keys);

    static string Joint(string hand, int finger, int joint) => $"{hand.Replace("Hand", "Finger")}{finger}{joint}";

    // The made-up body with whole hands: a finger's joints go on along X, and are bent about -Z at rest. The left hand's are the right hand's in a mirror.
    internal static readonly Gta6TargetSkeleton Body = WithFingers(Skeleton);

    static Gta6TargetSkeleton WithFingers(Gta6TargetSkeleton body)
    {
        var bones = body.Bones.ToList();
        var parents = body.Parents.ToList();
        var turns = body.RestRotation.ToList();
        var places = body.RestTranslation.ToList();
        foreach (string hand in Gta6HandPose.Hands)
            for (int finger = 0; finger <= 4; finger++)
                for (int joint = 0; joint < (finger == 0 ? 3 : 4); joint++)
                {
                    int side = hand == Right ? 1 : -1;
                    string bone = Joint(hand, finger, joint);
                    if (!bones.Contains(bone))
                    {
                        bones.Add(bone);
                        parents.Add(bones.IndexOf(joint == 0 ? hand : Joint(hand, finger, joint - 1)));
                        turns.Add(default);
                        places.Add(default);
                    }
                    int at = bones.IndexOf(bone);
                    var turn = joint == 0 ? Quaternion.CreateFromYawPitchRoll(0.1f * (finger - 2), 0.2f, 0.1f * finger) : Quaternion.CreateFromAxisAngle(-Vector3.UnitZ, (8 + 5 * finger + 3 * joint) * Degree);
                    turns[at] = new Quaternion(side * turn.X, side * turn.Y, turn.Z, turn.W);
                    places[at] = joint == 0 ? new Vector3(0.03f, 0, side * 0.02f * (finger - 2)) : new Vector3(0.05f - 0.01f * joint, 0, 0);
                }
        return new Gta6TargetSkeleton([.. bones], [.. parents], [.. turns], [.. places]);
    }

    static readonly Gta6SceneAssets Assets = new(_ => Body, thing => Gta6SceneModel.Box(thing.Size));

    static Gta6AnimationProject Edited(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), Assets);

    // Where the bones of a hand are in the hand's own space, in a shape or at rest.
    static Vector3[] Placed(Gta6TargetSkeleton skeleton, string hand, Gta6HandPose? shape)
    {
        var pose = Enumerable.Range(0, skeleton.Bones.Length).Select(i => (Translation: skeleton.RestTranslation[i], Rotation: skeleton.RestRotation[i], Scale: Vector3.One)).ToArray();
        shape?.Apply(skeleton, hand, 1, pose);
        var (turn, at) = Gta6AnimationRetarget.Forward(skeleton.Parents, [.. pose.Select(bone => bone.Rotation)], [.. pose.Select(bone => bone.Translation)]);
        int wrist = Array.IndexOf(skeleton.Bones, hand);
        var bones = from finger in Enumerable.Range(0, 5) from joint in Enumerable.Range(0, finger == 0 ? 3 : 4) select Array.IndexOf(skeleton.Bones, Joint(hand, finger, joint));
        return [.. bones.Select(bone => Vector3.Transform(at[bone] - at[wrist], Quaternion.Conjugate(turn[wrist])))];
    }

    // Of what Placed gives.
    static int Index(int finger, int joint) => finger == 0 ? joint : 4 * finger - 1 + joint;

    static float Angle(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) / Degree;

    // ------------------------------------------------------------------ the shapes

    [Theory, MemberData(nameof(Shapes))]
    public void AShapeTurnsEachJointAsTheTableSays(string name)
    {
        float[][] table = Table[name];
        foreach (string hand in Gta6HandPose.Hands)
        {
            var ped = new Gta6AnimationProject().Peds[0];
            Gta6HandPose.Find(name).Apply(ped, Body, hand, 7);
            int side = hand == Right ? 1 : -1;
            Quaternion Key(int finger, int joint) => ped.Keys[Joint(hand, finger, joint)][7].Rotation;
            // How far a joint is bent to the palm and turned to its side, from how it rests.
            (float Bent, float Aside) Turned(int finger, int joint)
            {
                var along = Vector3.Transform(Vector3.UnitX, Key(finger, joint));
                return (MathF.Asin(-along.Y) / Degree, MathF.Atan2(-side * along.Z, along.X) / Degree);
            }
            float AtRest(int finger, int joint) => 8 + 5 * finger + 3 * joint;

            var thumb = Turned(0, 0);
            Assert.Equal((table[0][0], table[0][1]), (MathF.Round(thumb.Aside, 2), MathF.Round(thumb.Bent, 2)));
            var way = Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * thumb.Aside * Degree) * Quaternion.CreateFromAxisAngle(-Vector3.UnitZ, thumb.Bent * Degree);
            var about = Quaternion.Conjugate(way) * Key(0, 0);
            Assert.Equal(table[0][2], 2 * side * MathF.Atan2(about.X, about.W) / Degree, 0.01f);
            Assert.Equal(table[0][3], Turned(0, 1).Bent, 0.01f);
            Assert.Equal(table[0][4], Turned(0, 2).Bent, 0.01f);
            for (int finger = 1; finger <= 4; finger++)
            {
                Assert.Equal(table[finger][3], Turned(finger, 1).Aside, 0.01f);
                for (int joint = 1; joint <= 3; joint++)
                    Assert.Equal(table[finger][joint - 1], AtRest(finger, joint) + Turned(finger, joint).Bent, 0.01f);
            }
        }
    }

    [Fact]
    public void EveryShapeIsInTheTable() => Assert.Equal(Table.Keys.Order(), Gta6HandPose.All.Select(pose => pose.Name).Order());

    [Fact]
    public void TheLeftHandIsTheRightOneInAMirror()
    {
        foreach (var shape in Gta6HandPose.All)
            Assert.All(Placed(Body, Right, shape).Zip(Placed(Body, Left, shape)), pair => Same(pair.First, pair.Second * new Vector3(1, 1, -1), 1e-5f));
    }

    [Fact]
    public void AHandIsLookedAtAsAWholeAndAFingerByItself()
    {
        Assert.Equal(("SKEL_L_Finger21", 0.13f), Gta6HandPose.CloseUp(Left));
        Assert.Equal(("SKEL_R_Finger02", 0.07f), Gta6HandPose.CloseUp("SKEL_R_Finger02"));
        Assert.Null(Gta6HandPose.CloseUp("SKEL_R_Forearm"));
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);

    // On Jason and Lucia, whose fingers rest otherwise, by where their bones come to be.
    [Gta6GameFact]
    public void TheGamesHandsTakeTheShapes()
    {
        foreach (string body in new[] { Gta6ClipMatch.DefaultMaleBody, Gta6ClipMatch.DefaultFemaleBody })
        {
            var skeleton = Gta6TargetSkeleton.From(Gta6PedAssembly.LoadBodySkeleton(Gta6GameFactAttribute.Folder, Keys.Value, body).ToSkeleton());
            var atRest = Placed(skeleton, Right, null);
            foreach (var shape in Gta6HandPose.All)
            {
                var hand = Placed(skeleton, Right, shape);
                Assert.All(hand.Zip(Placed(skeleton, Left, shape)), pair => Same(pair.First, pair.Second * new Vector3(1, 1, -1), 1e-3f));
                Vector3 Bone(int finger, int joint) => hand[Index(finger, joint + 1)] - hand[Index(finger, joint)];
                for (int finger = 1; finger <= 4; finger++)
                {
                    // The palm keeps its shape.
                    Same(atRest[Index(finger, 1)], hand[Index(finger, 1)], 1e-5f);
                    Assert.Equal(MathF.Abs(Table[shape.Name][finger][1]), Angle(Bone(finger, 1), Bone(finger, 2)), 1.5f);
                }
                if (shape.Name is not ("fist" or "flat"))
                    continue;
                for (int finger = 1; finger <= 4; finger++)
                {
                    // A knuckle also turns its finger to the side as it rests, the little finger's by 9 degrees.
                    float aside = MathF.Asin(Vector3.Transform(Vector3.UnitX, skeleton.RestRotation[Array.IndexOf(skeleton.Bones, Joint(Right, finger, 1))]).Z);
                    Assert.Equal(MathF.Acos(MathF.Cos(Table[shape.Name][finger][0] * Degree) * MathF.Cos(aside)) / Degree, Angle(Bone(finger, 0), Bone(finger, 1)), 1.5f);
                    // A flat hand's fingers are as long as their bones, a fist's folded.
                    float reach = Vector3.Distance(hand[Index(finger, 1)], hand[Index(finger, 3)]), length = Bone(finger, 1).Length() + Bone(finger, 2).Length();
                    Assert.InRange(reach / length, shape.Name == "fist" ? 0.5f : 0.99f, shape.Name == "fist" ? 0.8f : 1.001f);
                }
            }
        }
    }

    // ------------------------------------------------------------------ keys

    [Fact]
    public void AShapeIsKeyedForOneHandOrBoth()
    {
        var project = Edited(new Gta6AnimationProject(), """[{"op":"pose","pose":"Fist","bone":"R_Hand","frame":20}]""");
        var keys = project.Peds[0].Keys;
        Assert.Equal(from finger in Enumerable.Range(0, 5) from joint in Enumerable.Range(finger == 0 ? 0 : 1, 3) select Joint(Right, finger, joint), keys.Keys.Order(StringComparer.Ordinal));
        Assert.All(keys.Values, track => Assert.Equal([20], track.Keys));
        Assert.Equal(30, Edited(project, """[{"op":"pose","pose":"fist","frame":20}]""").Peds[0].Keys.Count);
        // The first bones of the fingers are in the palm: they go back to rest where they have keys, and get none otherwise.
        var bent = Edited(project, """[{"op":"key","bone":"R_Finger10","frame":0,"turn":[0,0,-10]},{"op":"pose","pose":"grip","frame":30}]""").Peds[0].Keys;
        Assert.Equal(Quaternion.Identity, bent["SKEL_R_Finger10"][30].Rotation);
        Assert.False(bent.ContainsKey("SKEL_R_Finger20") || bent.ContainsKey("SKEL_L_Finger10"));
    }

    [Fact]
    public void AnEditSaysWhatItShaped()
    {
        Gta6EditResult Result(string json) => Gta6AnimationEdit.Read(json)[0].Apply(new Gta6AnimationProject(), Assets);
        Assert.Equal(("gave ped1's R_Hand the shape fist at frame 20", Right), Result("""[{"op":"pose","pose":"fist","bone":"r hand","frame":20}]""") is var one ? (one.Text, one.Bone) : default);
        Assert.Equal(("gave ped1's hands the shape point at frame 3", null), Result("""[{"op":"pose","pose":"point","frame":3}]""") is var both ? (both.Text, both.Bone) : default);
    }

    [Theory]
    [InlineData("""{"op":"pose","pose":"sit","bone":"R_Hand","frame":0}""", "sit is a pose of the whole body")]
    [InlineData("""{"op":"pose","pose":"fist","bone":"R_Forearm","frame":0}""", "give L_Hand or R_Hand")]
    [InlineData("""{"op":"pose","pose":"fits","frame":0}""", "climb-left, climb-right, lift-low, lift-high, hold-pistol, aim-pistol, aim-pistol-2h, hold-rifle, aim-rifle, and for the hands relaxed, flat, spread, fist, grip, clasp, trigger, pinch, point, thumbs-up, peace, web.")]
    [InlineData("""{"op":"pose","pose":"fist","frame":0,"hand":"R_Hand"}""", "pose takes no hand, only who, pose, bone, frame.")]
    [InlineData("""{"op":"hold","bone":"R_Hand","from":0,"hand":"fits"}""", "A hand has no shape \"fits\". There are relaxed, flat")]
    [InlineData("""{"op":"hold","bone":"R_Foot","from":0,"hand":"grip"}""", "here no hand does")]
    [InlineData("""{"op":"add","what":"box","name":"box"},{"op":"hold","who":"box","on":"ped1","spot":"Head","from":0,"hand":"grip"}""", "here no hand does")]
    [InlineData("""{"op":"hold","bone":"R_Hand","from":10,"to":20,"hand":"grip"},{"op":"pose","pose":"fist","frame":20}""", "ped1's R_Hand has the shape grip while it holds, from frame 10 to 20")]
    [InlineData("""{"op":"hold","bone":"R_Hand","from":10,"to":20,"hand":"grip"},{"op":"key","bone":"R_Finger21","frame":10,"turnBy":[0,0,-20]}""", "ped1's R_Hand has the shape grip while it holds, from frame 10 to 20")]
    public void MistakesSayWhy(string edits, string message) =>
        Assert.Contains(message, Assert.ThrowsAny<ArgumentException>(() => Edited(new Gta6AnimationProject(), $"[{edits}]")).Message);

    // ------------------------------------------------------------------ how a hand is turned

    static Quaternion Turned(Gta6AnimationProject project, string bone, float frame, string ped = "ped1") =>
        new Gta6Scene(project, Assets).Bones(project.Ped(ped)!, frame).Rotation[Array.IndexOf(Body.Bones, bone)];

    // The way a palm faces in the scene.
    static Vector3 Palm(Gta6AnimationProject project, string hand, float frame, string ped = "ped1") =>
        Vector3.Transform(hand == Right ? -Vector3.UnitZ : Vector3.UnitZ, Turned(project, hand, frame, ped));

    [Fact]
    public void AnArmTakesItsHandAlongAndALegLeavesItsFootAsItStands()
    {
        var before = Edited(new Gta6AnimationProject(), """[{"op":"key","bone":"R_Hand","frame":0,"turnBy":[10,20,0]}]""");
        var after = Edited(before, """[{"op":"key","bone":"R_Hand","frame":0,"reach":[-0.2,-0.4,0.4]},{"op":"key","bone":"L_Foot","frame":0,"reach":[0.2,-0.4,-0.6]}]""");
        static Quaternion OnArm(Gta6AnimationProject project) => Quaternion.Conjugate(Turned(project, "SKEL_R_Forearm", 0)) * Turned(project, Right, 0);
        static float Alike(Quaternion one, Quaternion other) => MathF.Abs(Quaternion.Dot(one, other));
        Assert.True(Alike(Turned(before, Right, 0), Turned(after, Right, 0)) < MathF.Cos(15 * Degree));
        Assert.Equal(1, Alike(OnArm(before), OnArm(after)), 1e-5f);
        Assert.True(Alike(Turned(before, "SKEL_L_Thigh", 0), Turned(after, "SKEL_L_Thigh", 0)) < MathF.Cos(15 * Degree));
        Assert.Equal(1, Alike(Turned(before, "SKEL_L_Foot", 0), Turned(after, "SKEL_L_Foot", 0)), 1e-5f);
    }

    [Fact]
    public void AHandIsTurnedByItsFingersAndItsThumb()
    {
        var fingers = Vector3.Normalize(new Vector3(0, -1, -0.5f));
        var turn = Gta6Scene.HandTurn(fingers * 3, Vector3.UnitZ);
        Same(fingers, Vector3.Transform(Vector3.UnitX, turn), 1e-5f);
        // As near to up as the fingers leave it.
        Same(Vector3.Normalize(new Vector3(0, -0.5f, 1)), Vector3.Transform(Vector3.UnitY, turn), 1e-5f);
    }

    [Gta6GameFact]
    public void TheGamesHandsPointAlongXAndHaveTheThumbAtY()
    {
        foreach (string body in new[] { Gta6ClipMatch.DefaultMaleBody, Gta6ClipMatch.DefaultFemaleBody })
        {
            var skeleton = Gta6TargetSkeleton.From(Gta6PedAssembly.LoadBodySkeleton(Gta6GameFactAttribute.Folder, Keys.Value, body).ToSkeleton());
            foreach (string hand in Gta6HandPose.Hands)
            {
                Vector3[] flat = Placed(skeleton, hand, Gta6HandPose.Find("flat")), fist = Placed(skeleton, hand, Gta6HandPose.Find("fist"));
                Assert.InRange(Angle(flat[Index(2, 3)], Vector3.UnitX), 0, 10);
                Assert.InRange(Angle(flat[Index(1, 1)] - flat[Index(4, 1)], Vector3.UnitY), 0, 20);
                Assert.True(flat[Index(0, 2)].Y > flat[Index(1, 1)].Y);
                // The fingers close on the palm.
                Assert.True((hand == Right ? -1 : 1) * (fist[Index(2, 2)] - fist[Index(2, 1)]).Z > 0.02f);
            }
        }
    }

    [Theory]
    [InlineData("stand", "relaxed", 0, 0, 0)]
    [InlineData("sit", "relaxed", 0, 0, -1)]
    [InlineData("drive", "grip", -1, 0, 0)]
    [InlineData("ride", "grip", 0, 0, -1)]
    [InlineData("climb-left", "spread", 0, -1, 0)]
    [InlineData("climb-right", "spread", 0, -1, 0)]
    [InlineData("lift-low", "relaxed", 0, 0, 1)]
    [InlineData("lift-high", "flat", 0, 0, 1)]
    public void AReadyPoseHasTheHandsThatGoWithIt(string name, string shape, float x, float y, float z)
    {
        var project = Edited(new Gta6AnimationProject(), $$"""[{"op":"pose","pose":"{{name}}","frame":0}]""");
        foreach (string hand in Gta6HandPose.Hands)
        {
            Assert.Equal(Table[shape][2][1], Bent(project, hand, 0), 0.05f);
            // Where the left palm faces; the right one's way is mirrored.
            if (new Vector3(hand == Left ? x : -x, y, z) is var way && way != default)
                Assert.InRange(Angle(way, Palm(project, hand, 0)), 0, 20);
        }
    }

    [Fact]
    public void FingersWithoutKeysHangAsAHandsDoByItself()
    {
        // At rest they are stiff and spread: neither the scene nor its clip has them so, and what is keyed goes on from how they are seen.
        float Joint22(Gta6AnimationProject made)
        {
            var clip = Assert.Single(new Gta6Scene(made, Assets).ToClips()).Clip;
            var turn = Track(clip, GtaHash.Joaat("SKEL_R_Finger22"), Gta6ClipMatch.BoneRotation)[0];
            var along = Vector3.Transform(Vector3.UnitX, new Quaternion(turn.X, turn.Y, turn.Z, turn.W));
            return MathF.Atan2(-along.Y, along.X) / Degree;
        }
        float hangs = Table["relaxed"][2][1];
        var project = Edited(new Gta6AnimationProject(), """[{"op":"key","bone":"L_UpperArm","frame":0,"aim":"up"}]""");
        Assert.Equal((hangs, hangs), (MathF.Round(Bent(project, Right, 0), 1), MathF.Round(Joint22(project), 1)));
        Assert.DoesNotContain(project.Peds[0].Keys.Keys, bone => bone.Contains("Finger"));
        var more = Edited(project, """[{"op":"key","bone":"R_Finger22","frame":0,"turnBy":[0,0,-20]},{"op":"key","bone":"L_Finger22","frame":0}]""");
        Assert.Equal((hangs + 20, hangs + 20, hangs), (MathF.Round(Bent(more, Right, 0), 1), MathF.Round(Joint22(more), 1), MathF.Round(Bent(more, Left, 0), 1)));
        // Given to the other hand, a shape leaves this one hanging, too.
        var swapped = Edited(project, """[{"op":"pose","pose":"fist","bone":"R_Hand","frame":0},{"op":"mirror"}]""");
        Assert.Equal((hangs, 98), (MathF.Round(Bent(swapped, Right, 0), 1), MathF.Round(Bent(swapped, Left, 0), 1)));
    }

    [Fact]
    public void HandsThatShakeAreClosedAndPalmToPalm()
    {
        var project = Gta6SceneTemplate.Find("handshake").Create(Assets);
        foreach (string ped in new[] { "ped1", "ped2" })
        {
            Assert.Equal([Table["relaxed"][2][1], Table["clasp"][2][1], Table["clasp"][2][1]], new[] { 0, 18, 54 }.Select(frame => MathF.Round(Bent(project, Right, frame, ped), 1)));
            Assert.Equal(Table["relaxed"][2][1], Bent(project, Left, 30, ped), 0.05f);
        }
        foreach (int frame in new[] { 18, 32, 54 })
            Assert.InRange(Angle(Palm(project, Right, frame), -Palm(project, Right, frame, "ped2")), 0, 2);
    }

    // ------------------------------------------------------------------ while a hand holds

    // How far the middle joint of the middle finger is bent: 2 degrees in a flat hand, 62 in a grip.
    static float Bent(Gta6AnimationProject project, string hand, float frame, string ped = "ped1")
    {
        var (turn, _) = new Gta6Scene(project, Assets).Bones(project.Ped(ped)!, frame);
        int joint = Array.IndexOf(Body.Bones, Joint(hand, 2, 2));
        var along = Vector3.Transform(Vector3.UnitX, Quaternion.Conjugate(turn[Body.Parents[joint]]) * turn[joint]);
        return MathF.Atan2(-along.Y, along.X) / Degree;
    }

    // Both hands flat, and a box that ped1 may take.
    static Gta6AnimationProject Holding(string hold) => Edited(new Gta6AnimationProject(), """
        [{"op":"pose","pose":"flat","frame":0},{"op":"add","what":"box","name":"box","size":[0.1,0.1,0.1],"at":[0,-1,0]},HOLD]
        """.Replace("HOLD", hold));

    [Theory]
    // It closes when the box is taken and opens when it is let go.
    [InlineData("""{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":10,"to":30,"hand":"grip"}""", 10, 15, 30, 35)]
    // It has the box from the start.
    [InlineData("""{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":0,"to":30,"hand":"grip"}""", -1, 0, 30, 35)]
    // It is closed when it comes to where it holds on.
    [InlineData("""{"op":"hold","bone":"R_Hand","from":10,"to":30,"hand":"grip"}""", 5, 10, 30, 35)]
    public void TheHandIsClosedWhileItHolds(string hold, int open, int closed, int until, int openAgain)
    {
        const float Flat = 2, Grip = 62;
        var project = Holding(hold);
        if (open >= 0)
        {
            Assert.Equal(Flat, Bent(project, Right, 0), 0.05f);
            Assert.Equal(Flat, Bent(project, Right, open), 0.05f);
            Assert.InRange(Bent(project, Right, (open + closed) / 2f), 20, 44);
        }
        foreach (int frame in new[] { closed, (closed + until) / 2, until })
            Assert.Equal(Grip, Bent(project, Right, frame), 0.05f);
        Assert.InRange(Bent(project, Right, (until + openAgain) / 2f), 20, 44);
        foreach (int frame in new[] { openAgain, 60 })
            Assert.Equal(Flat, Bent(project, Right, frame), 0.05f);
        // The other hand has nothing to do with it.
        Assert.All(new[] { 0, closed, until, 60 }, frame => Assert.Equal(Flat, Bent(project, Left, frame), 0.05f));
    }

    [Fact]
    public void WithoutAShapeAHoldLeavesTheFingersAlone()
    {
        var project = Holding("""{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":10,"to":30},{"op":"hold","bone":"L_Hand","from":10,"to":30}""");
        Assert.All(new[] { 0, 10, 20, 30, 40 }, frame => Assert.Equal((2, 2), (MathF.Round(Bent(project, Right, frame), 1), MathF.Round(Bent(project, Left, frame), 1))));
        Assert.DoesNotContain("\"Hand\":", project.Save());
        // Its fingers can be keyed, as beside a hold that shapes the hand.
        project = Edited(project, """[{"op":"pose","pose":"fist","bone":"R_Hand","frame":20},{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":30,"to":40,"hand":"grip"},{"op":"pose","pose":"point","bone":"R_Hand","frame":50}]""");
        Assert.Equal([0, 20, 50], project.Peds[0].Keys["SKEL_R_Finger22"].Keys);
        Assert.Equal((98, 62, 98), (MathF.Round(Bent(project, Right, 20)), MathF.Round(Bent(project, Right, 40)), MathF.Round(Bent(project, Right, 50))));
    }

    [Fact]
    public void AHoldsShapeIsSaved()
    {
        var project = Holding("""{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":10,"to":30,"hand":"Trigger"},{"op":"hold","bone":"L_Hand","from":10,"to":30,"hand":"grip"}""");
        string saved = project.Save();
        foreach (var copy in new[] { Gta6AnimationProject.Load(saved), project.Clone() })
        {
            Assert.Equal(("trigger", "grip"), (copy.Objects[0].Holds[0].HandPose!.Name, copy.Peds[0].Holds[0].HandPose!.Name));
            Assert.Equal(saved, copy.Save());
        }
        // A hold that another one interrupts goes on as it was.
        var parted = Edited(project, """[{"op":"hold","who":"box","on":"ped1","spot":"L_Hand","from":15,"to":20}]""");
        Assert.Equal(["trigger", null, "trigger"], parted.Objects[0].Holds.Select(hold => hold.HandPose?.Name));
        Assert.Contains("trigge", Assert.Throws<InvalidDataException>(() => Gta6AnimationProject.Load(saved.Replace("\"trigger\"", "\"trigge\""))).Message);
    }

    [Fact]
    public void APedThatOnlyClosesItsHandHasAClip()
    {
        const string Box = """[{"op":"add","what":"box","name":"box"},{"op":"hold","who":"box","on":"ped1","spot":"R_Hand","from":10,"to":30""";
        var still = Edited(new Gta6AnimationProject(), Box + "}]");
        Assert.False(still.HasKeys);
        Assert.Empty(new Gta6Scene(still, Assets).ToClips());
        var project = Edited(new Gta6AnimationProject(), Box + ",\"hand\":\"grip\"}]");
        Assert.True(project.HasKeys);
        var (part, clip) = Assert.Single(new Gta6Scene(project, Assets).ToClips());
        Assert.Equal("ped1", part.Name);
        // From the start to where it holds.
        float Turned(string bone)
        {
            var track = Track(clip, GtaHash.Joaat(bone), Gta6ClipMatch.BoneRotation);
            return 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Vector4.Dot(track[0], track[20])))) / Degree;
        }
        Assert.Equal(Table["grip"][2][1] - Table["relaxed"][2][1], Turned("SKEL_R_Finger22"), 0.2f);
        Assert.Equal(0, Turned("SKEL_L_Finger22"), 0.2f);
        Assert.Contains($"\nped ped1 {project.ClipName(part)} ", Gta6SceneFile.Write(project, Assets));
    }
}
