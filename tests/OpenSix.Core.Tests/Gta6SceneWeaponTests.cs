using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Hashing;
using static OpenSix.Core.Tests.Gta6AnimationSceneTests;

namespace OpenSix.Core.Tests;

/// <summary>Weapons in scenes: in the hands by their grips, their shots, the poses with them, and what the in-game console is told.</summary>
public class Gta6SceneWeaponTests
{
    const string Grip = "wpn_loc_gripprimary", OtherGrip = "wpn_loc_gripsecondary", Muzzle = "wpn_vfx_muzzle";

    // A gun whose barrel goes along the model's +X, which is -X in a scene, with a place for each hand, both turned some way; and something to hit with.
    static Gta6SceneModel MakeGun() => Gta6SceneModel.Box(new(0.8f, 0.04f, 0.2f)) with
    {
        Spots = new Dictionary<string, Gta6Placement>
        {
            [Grip] = new(new(0.1f, 0.01f, -0.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f)), [OtherGrip] = new(new(0.08f, 0.01f, -0.03f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f)),
            [Muzzle] = new(new(-0.4f, 0.01f, 0.1f), Quaternion.Identity),
        },
        Weapon = new Gta6SceneWeapon(0x1234ABCD, true, true, 0.1f, 27.6f, new(-0.4f, 0.01f, 0.1f), "flash", new(0.05f, 0.02f, 10), "grips@first@*", "grips@second@*"),
    };
    // One that is held as the police hold theirs.
    static Gta6SceneModel MakeRifle() => MakeGun() is var gun ? gun with { Weapon = gun.Weapon! with { FirstGrip = Gta6WeaponGrip.LongGun, SecondGrip = Gta6WeaponGrip.LongGun } } : gun;
    static Gta6SceneModel MakeBat() => Gta6SceneModel.Box(new(0.05f, 0.05f, 0.9f)) with { Weapon = new Gta6SceneWeapon(0x99, false, false, null, null, null, null, default, "grips@bat@*", null) };

    static readonly Gta6SceneModel Gun = MakeGun(), Rifle = MakeRifle(), Bat = MakeBat();

    // Where a hand has a weapon by its bone there: with the fingers round its grip, which is elsewhere in Lucia's hand, and as the police stand.
    static readonly Gta6Placement InRight = new(new(0.09f, 0.02f, -0.03f), Turned(0.2f, 0.1f)), InLeft = new(new(0.09f, 0.02f, 0.03f), Turned(-0.2f, -0.1f)), HerRight = new(new(0.07f, 0.02f, -0.03f), Turned(0.2f, 0.1f)),
        PoliceRight = new(new(0.08f, 0.025f, -0.025f), Turned(0.2f, 0.02f)), PoliceLeft = new(new(0.08f, 0.025f, 0.03f), Turned(-0.2f, -0.02f));

    static Quaternion Turned(float x, float y) => Quaternion.Normalize(new(x, y, -0.05f, 0.97f));

    static Gta6ClipDictionary Clips(string name, (string Bone, Gta6Placement Place)[] weapons, params (string Clip, string Edits)[] clips)
    {
        var (data, flags) = Gta6ClipDictionaryWriter.Write(name, [.. clips.Select(clip =>
            With(weapons, Assert.Single(new Gta6Scene(Edited(new Gta6AnimationProject { LastFrame = 2 }, clip.Edits), Assets).ToClips()).Clip with { Name = clip.Clip }))]);
        return Gta6ClipDictionary.Load(data, flags);
    }

    // The bones for a weapon are not a ped's: only the game's clips have them.
    static Gta6ClipSource With((string Bone, Gta6Placement Place)[] weapons, Gta6ClipSource clip)
    {
        Vector4[] Always(Vector4 value) => [.. Enumerable.Repeat(value, clip.FrameCount)];
        return clip with
        {
            Tracks = [.. clip.Tracks, .. weapons.SelectMany(weapon => new Gta6AnimationTrack[]
            {
                new(GtaHash.Joaat(weapon.Bone), Gta6ClipMatch.BoneTranslation, Gta6AnimationTrack.Vector3Format), new(GtaHash.Joaat(weapon.Bone), Gta6ClipMatch.BoneRotation, Gta6AnimationTrack.QuaternionFormat),
            })],
            Values = [.. clip.Values, .. weapons.SelectMany(weapon => new[] { Always(new(weapon.Place.Position, 0)), Always(new(weapon.Place.Turn.X, weapon.Place.Turn.Y, weapon.Place.Turn.Z, weapon.Place.Turn.W)) })],
        };
    }

    // Fingers round a grip, the right ones more than the left ones. The game has them nearer to the body too, and for Lucia only those of the hand that holds the weapon.
    const string Round = """[{"op":"key","bone":"R_Finger20","frame":0,"turn":[40,0,0]},{"op":"key","bone":"L_Finger20","frame":0,"turn":[-30,0,0]}]""",
        Nearer = """[{"op":"key","bone":"R_Finger20","frame":0,"turn":[5,0,0]},{"op":"key","bone":"L_Finger20","frame":0,"turn":[-5,0,0]}]""";
    static readonly Gta6ClipDictionary Closed = Clips("grips", [("WH_R_Hand", InRight), ("WH_L_Hand", InLeft)], ("grip_near", Nearer), ("grip_far", Round), ("grip_far_out", Nearer)),
        Hers = Clips("hers", [("WH_R_Hand", HerRight)], ("grip", Round));

    // Two ways to stand with a gun: to aim, the hips are turned.
    const string LowPose = """[{"op":"key","bone":"ROOT","frame":0,"place":[0.02,0.03,-0.04]},{"op":"key","bone":"R_UpperArm","frame":0,"aim":"down"}]""",
        AimPose = """[{"op":"key","bone":"ROOT","frame":0,"turn":[0,0,40],"place":[0.05,-0.01,-0.03]},{"op":"key","bone":"R_UpperArm","frame":0,"aim":"forward"}]""";
    static readonly (string, Gta6Placement)[] OfPolice = [("WH_R_Hand", PoliceRight), ("IK_L_Hand", PoliceLeft)];
    static readonly Gta6ClipDictionary Low = Clips("low", OfPolice, ("idle_v01", LowPose), ("idle_rh_v01", LowPose)), Aimed = Clips("aimed", OfPolice, ("idle_v01", AimPose), ("idle_rh_v01", AimPose));

    static readonly Gta6ParticleEffects Flashes = MakeFlashes();

    static Gta6ParticleEffects MakeFlashes()
    {
        static Gta6KeyframeProperty Property(string name, float x, float y, float z = 0) => new(GtaHash.Joaat(name), [new Gta6Keyframe(0, new Vector4(x, y, z, 0))]);
        return new Gta6ParticleEffects(Gta6SceneWeapon.Flashes, [new("flash", [new("puff", "puff")], [], []) { Loops = false, Duration = (0.2f, 0.2f) }],
            [new("puff", [], [Property("ptxEmitterRule:m_spawnRateOverTimeKFP", 60, 60), Property("ptxEmitterRule:m_particleLifeKFP", 0.1f, 0.1f)])],
            [new("puff", [new("ptxu_Size", null, [Property("ptxu_Size:m_whdMinKFP", 0.1f, 0.1f, 0.1f), Property("ptxu_Size:m_whdMaxKFP", 0.1f, 0.1f, 0.1f)])], [], [], [])], [], [], []);
    }

    /// <summary>A game that also has weapons, and all that goes with them.</summary>
    internal static Gta6SceneAssets Armed(Gta6SceneAssets assets) => assets with
    {
        Model = thing => thing.Kind != Gta6ObjectKind.Weapon ? assets.Model(thing) : thing.Model switch
        {
            "weapon_gun" or "weapon_pistol_service" or "weapon_autorifle_carbine" => Gun,
            "weapon_rifle" => Rifle,
            "weapon_bat" => Bat,
            _ => throw new ArgumentException($"The game has no weapon \"{thing.Model}\"."),
        },
        Clips = (name, female) => name == "grips@first@female_172" ? Hers : name.StartsWith("grips@") && name.EndsWith("@default") ? Closed
            : name.StartsWith("gameplay@ai_combat@cop_") ? name.Contains("@hold@") ? Low : Aimed : (assets.Clips ?? throw new ArgumentException($"The game has no clips \"{name}\"."))(name, female),
        Effects = name => name == Gta6SceneWeapon.Flashes ? Flashes : (assets.Effects ?? throw new ArgumentException($"The game has no particle dictionary \"{name}\"."))(name),
    };

    static readonly Gta6SceneAssets Game = Armed(Assets);

    static Gta6AnimationProject Made(Gta6AnimationProject project, string json) => Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read(json), Game);

    // The right hand is before the chest and has the gun, and the left one is on it too.
    static Gta6AnimationProject Held(string model = "gun") => Made(new Gta6AnimationProject { Name = "range", LastFrame = 60 }, $$"""
        [{"op":"key","bone":"R_Hand","frame":0,"reach":[0,-0.2,0.35]},{"op":"add","what":"weapon","model":"{{model}}","name":"gun","on":"ped1"},{"op":"hold","bone":"L_Hand","from":0,"on":"gun"}]
        """);

    static void Same(Gta6Placement expected, Gta6Placement actual)
    {
        Gta6AnimationSceneTests.Same(expected.Position, actual.Position);
        SameTurn(expected.Turn, actual.Turn);
    }

    static void SameTurn(Quaternion expected, Quaternion actual) => Assert.True(MathF.Abs(Quaternion.Dot(expected, actual)) > 0.9999f, $"{expected} vs {actual}");

    // How a weapon's bone is turned in a scene when a hand has it as in the game's clip: its models are the other way round there.
    static Gta6Placement InScene(Gta6Placement place) => place with { Turn = place.Turn * Gta6SceneModel.Facing };

    // Where a spot of the gun is in a hand.
    static Gta6Placement InHand(Gta6AnimationProject project, string hand, string spot, float frame = 20)
    {
        var scene = new Gta6Scene(project, Game);
        return scene.Spot("ped1", hand, frame).Undo(scene.Spot("gun", spot, frame));
    }

    // ------------------------------------------------------------------ in the hands

    [Fact]
    public void AWeaponIsInTheHandByItsGrip()
    {
        var project = Held();
        var gun = Assert.Single(project.Objects);
        Assert.Equal(("gun", "weapon_gun", Gta6ObjectKind.Weapon), (gun.Name, gun.Model, gun.Kind));
        var hold = Assert.Single(gun.Holds);
        Assert.Equal((0, 60, "ped1", "SKEL_R_Hand"), (hold.From, hold.To, hold.On, hold.Spot));
        Same(InScene(InRight), InHand(project, "SKEL_R_Hand", Grip));
        // The other hand is on the place that is made for it.
        Same(InScene(InLeft), InHand(project, "SKEL_L_Hand", OtherGrip));

        // The other way about, the hands are as a mirror along the barrel shows them. A left hand has its thumb on the other side of its bone.
        var left = Made(new Gta6AnimationProject { LastFrame = 60 }, """
            [{"op":"key","bone":"L_Hand","frame":0,"reach":[0,-0.2,0.35]},{"op":"add","what":"weapon","model":"WEAPON_GUN","on":"ped1","spot":"L_Hand"},{"op":"hold","bone":"R_Hand","from":0,"on":"gun"}]
            """);
        foreach (var (hand, other) in new[] { ("SKEL_R_Hand", "SKEL_L_Hand"), ("SKEL_L_Hand", "SKEL_R_Hand") })
        {
            static Gta6Placement OnGun(Gta6AnimationProject project, string hand) => new Gta6Scene(project, Game) is var scene ? scene.Spot("gun", null, 20).Undo(scene.Spot("ped1", hand, 20)) : default;
            static Vector3 Over(Vector3 way) => way with { Y = -way.Y };
            var (one, mirrored) = (OnGun(project, hand), OnGun(left, other));
            Gta6AnimationSceneTests.Same(Over(one.Position), mirrored.Position);
            foreach (var (axis, side) in new[] { (Vector3.UnitX, 1), (Vector3.UnitY, 1), (Vector3.UnitZ, -1) })
                Gta6AnimationSceneTests.Same(Over(Vector3.Transform(axis, one.Turn)) * side, Vector3.Transform(axis, mirrored.Turn));
        }

        // The second one a ped is given is in the hand that is free.
        Assert.Equal(["SKEL_R_Hand", "SKEL_L_Hand"], Made(new Gta6AnimationProject(), """[{"op":"add","what":"weapon","model":"gun","on":"ped1"},{"op":"add","what":"weapon","model":"gun","on":"ped1"}]""")
            .Objects.Select(thing => Assert.Single(thing.Holds).Spot));

        // One that nobody has lies before the ped, and what is said of the hand of another thing stays as it is.
        Assert.Empty(Made(new Gta6AnimationProject(), """[{"op":"add","what":"weapon","model":"gun","name":"spare"}]""").Object("spare")!.Holds);
        var elsewhere = Assert.Single(Made(project, """[{"op":"hold","bone":"L_Hand","from":0,"on":"gun","spot":"wpn_vfx_muzzle"}]""").Peds[0].Holds);
        Assert.Equal((Muzzle, Vector3.Zero, null), (elsewhere.Spot, elsewhere.Point, elsewhere.Turn));
    }

    [Fact]
    public void WhoeverHasAWeaponHasItTheirOwnWay()
    {
        const string BecomesLucia = """{"op":"set","who":"ped1","ped":"lucia"}""";
        var hers = Made(Held(), $"[{BecomesLucia}]");
        Same(InScene(HerRight), InHand(hers, "SKEL_R_Hand", Grip));
        Same(InScene(InLeft), InHand(hers, "SKEL_L_Hand", OtherGrip));
        Same(InScene(InRight), InHand(Made(hers, """[{"op":"set","who":"ped1","ped":"jason"}]"""), "SKEL_R_Hand", Grip));
        // What is held otherwise than by its grip stays so.
        var loose = Made(Held(), $$"""[{"op":"hold","who":"gun","on":"ped1","from":0,"to":60,"point":[0.3,0,0]},{{BecomesLucia}}]""");
        Assert.Equal(new Vector3(0.3f, 0, 0), Assert.Single(loose.Object("gun")!.Holds).Point);

        // In a bigger hand its grip is that much farther from the wrist, and it is no bigger itself. A weapon keeps what it has read of hands, so this is one of its own.
        var (gun, big) = (MakeGun(), Skeleton.Sized(1.1f));
        var game = Game with { Skeleton = _ => big, Model = _ => gun };
        var scene = new Gta6Scene(Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""[{"op":"add","what":"weapon","model":"gun","on":"ped1"}]"""), game), game);
        Same(InScene(InRight with { Position = InRight.Position * 1.1f }), scene.Spot("ped1", "SKEL_R_Hand", 0).Undo(scene.Spot("gun", Grip, 0)));
        Assert.Equal(Vector3.Distance(gun.Spots[Grip].Position, gun.Spots[Muzzle].Position), Vector3.Distance(scene.Spot("gun", Grip, 0).Position, scene.Spot("gun", Muzzle, 0).Position), 4);
    }

    // How a finger is turned from how it rests.
    static Quaternion Finger(Gta6AnimationProject project, string finger, float frame)
    {
        var (rotation, _) = new Gta6Scene(project, Game).Bones(project.Peds[0], frame);
        int bone = Array.IndexOf(Skeleton.Bones, finger);
        return Quaternion.Normalize(Quaternion.Conjugate(Skeleton.RestRotation[bone]) * Quaternion.Conjugate(rotation[Skeleton.Parents[bone]]) * rotation[bone]);
    }

    [Theory]
    [InlineData("jason")]
    [InlineData("lucia")]
    public void FingersCloseRoundAGripAsTheGameHasThem(string who)
    {
        Quaternion right = Gta6AnimationProject.FromAngles(new(40, 0, 0)), left = Gta6AnimationProject.FromAngles(new(-30, 0, 0));
        var project = Made(Held(), $$"""[{"op":"set","who":"ped1","ped":"{{who}}"},{"op":"hold","who":"gun","on":"ped1","from":10,"to":40},{"op":"release","who":"gun","from":0,"to":9},{"op":"release","who":"gun","from":41}]""");
        // They close as the hand takes it, and open as it lets go.
        SameTurn(Quaternion.Identity, Finger(project, "SKEL_R_Finger20", 10));
        SameTurn(Quaternion.Slerp(Quaternion.Identity, right, 0.352f), Finger(project, "SKEL_R_Finger20", 12));
        foreach (int frame in new[] { 15, 30, 40 })
            SameTurn(right, Finger(project, "SKEL_R_Finger20", frame));
        SameTurn(Quaternion.Identity, Finger(project, "SKEL_R_Finger20", 45));
        SameTurn(left, Finger(project, "SKEL_L_Finger20", 30));

        // The game's clip has them too, whatever keys the ped has.
        var clip = Assert.Single(new Gta6Scene(project, Game).ToClips()).Clip;
        Assert.All(new[] { "SKEL_L_Finger20", "SKEL_R_Finger20" }, finger => Assert.Contains(clip.Tracks, track => track.BoneId == GtaHash.Joaat(finger)));
        var turned = Track(clip, GtaHash.Joaat("SKEL_R_Finger20"), Gta6ClipMatch.BoneRotation)[30];
        SameTurn(Skeleton.RestRotation[Array.IndexOf(Skeleton.Bones, "SKEL_R_Finger20")] * right, new(turned.X, turned.Y, turned.Z, turned.W));
    }

    [Fact]
    public void FingersRoundAGripTakeNoKeys()
    {
        const string Key = """[{"op":"key","bone":"R_Finger20","frame":20,"turn":[0,0,9]}]""";
        foreach (string edit in new[] { Key, """[{"op":"pose","pose":"fist","bone":"R_Hand","frame":20}]""" })
            Assert.Contains("R_Hand is round gun until frame 60", Assert.Throws<ArgumentException>(() => Made(Held(), edit)).Message);
        // Held some other way than by the grip they are free.
        var loose = Made(Held(), """[{"op":"hold","who":"gun","on":"ped1","from":0,"to":60,"point":[0.3,0,0]}]""");
        SameTurn(Quaternion.Identity, Finger(loose, "SKEL_R_Finger20", 20));
        SameTurn(Gta6AnimationProject.FromAngles(new(0, 0, 9)), Finger(Made(loose, Key), "SKEL_R_Finger20", 20));
    }

    [Fact]
    public void ALoopKeepsTheShots()
    {
        var project = Made(Held(), """
            [{"op":"shoot","who":"gun","frame":10,"recoil":false},{"op":"shoot","who":"gun","frame":55,"real":true,"recoil":false},{"op":"loop"},{"op":"loop","who":"gun"}]
            """);
        Assert.Equal([new Gta6Shot(10, false), new(55, true)], project.Object("gun")!.Shots);
    }

    [Fact]
    public void WithoutAClipOfItsGripAHandHasAShapeForIt()
    {
        // A weapon keeps what it has read of the game's hands on it, so these are none that another test has used.
        var (gun, bat) = (MakeGun(), MakeBat());
        var game = Game with { Skeleton = _ => Gta6HandPoseTests.Body, Clips = null, Model = thing => thing.Model == "weapon_bat" ? bat : gun };
        var body = Gta6HandPoseTests.Body;
        (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] Resting() => [.. body.RestRotation.Zip(body.RestTranslation, (rotation, translation) => (translation, rotation, Vector3.One))];
        void Has(Gta6AnimationProject project, string hand, string shape)
        {
            var (posed, wanted) = (Resting(), Resting());
            new Gta6Scene(project, game).Pose(project.Peds[0], 20, posed);
            Gta6HandPose.Find(shape).Apply(body, hand, 1, wanted);
            Assert.All(Enumerable.Range(0, posed.Length).Where(bone => Gta6HandPose.HandOf(body.Bones[bone]) == hand), bone => SameTurn(wanted[bone].Rotation, posed[bone].Rotation));
        }
        // Whoever only has a weapon closes the hand round it, and has a clip for that in the game.
        var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read("""[{"op":"add","what":"weapon","model":"gun","on":"ped1"}]"""), game);
        Has(project, "SKEL_R_Hand", "trigger");
        Assert.True(project.HasKeys);
        var (clip, closed) = (Assert.Single(new Gta6Scene(project, game).ToClips()).Clip, Resting());
        Gta6HandPose.Find("trigger").Apply(body, "SKEL_R_Hand", 1, closed);
        Gta6HandPose.Find("relaxed").Apply(body, "SKEL_L_Hand", 1, closed);
        foreach (string finger in new[] { "SKEL_R_Finger21", "SKEL_L_Finger21" })
        {
            var turned = Track(clip, GtaHash.Joaat(finger), Gta6ClipMatch.BoneRotation)[20];
            SameTurn(closed[Array.IndexOf(body.Bones, finger)].Rotation, new(turned.X, turned.Y, turned.Z, turned.W));
        }

        project = Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read("""[{"op":"hold","bone":"L_Hand","from":0,"on":"gun"},{"op":"add","what":"weapon","model":"bat"}]"""), game);
        Has(project, "SKEL_R_Hand", "trigger");
        Has(project, "SKEL_L_Hand", "grip");
        project = Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read("""[{"op":"hold","who":"bat","from":0,"on":"ped1"},{"op":"release","who":"gun"}]"""), game);
        Has(project, "SKEL_R_Hand", "grip");
        // One that is chosen for the hand comes before it, and before the game's.
        project = Gta6AnimationEdit.ApplyAll(project, Gta6AnimationEdit.Read("""[{"op":"hold","who":"bat","from":0,"on":"ped1","hand":"fist"}]"""), game);
        Has(project, "SKEL_R_Hand", "fist");
    }

    [Fact]
    public void AnotherWeaponIsInTheHandsAsTheOneBefore()
    {
        var project = Made(Held(), """[{"op":"shoot","who":"gun","frame":10,"recoil":false},{"op":"set","who":"gun","model":"pistol_service"}]""");
        Assert.Equal([10], Shots(project));
        Same(InScene(InLeft), InHand(project, "SKEL_L_Hand", OtherGrip));
        // A bat has no place for the other hand, and doesn't shoot.
        var result = new Gta6AnimationEdit { Op = Gta6EditKind.Set, Who = "gun", Model = "bat" }.Apply(project, Game);
        Assert.Contains("it has no wpn_loc_gripsecondary", result.Text);
        Assert.Empty(Shots(project));
        var hold = Assert.Single(project.Object("gun")!.Holds);
        Same(new Gta6Scene(project, Game).Grip(project.Object("gun")!, "ped1", "SKEL_R_Hand"), new(hold.Point, hold.Turn));
    }

    // ------------------------------------------------------------------ shots

    static IEnumerable<int> Shots(Gta6AnimationProject project) => project.Object("gun")!.Shots.Select(shot => shot.Frame);

    [Fact]
    public void AShotPushesTheArmAndItComesBack()
    {
        var before = Held();
        var project = Made(before, """[{"op":"shoot","who":"ped1","frame":10,"times":3}]""");
        // A tenth of a second apart, as the gun shoots by itself.
        Assert.Equal([10, 13, 16], Shots(project));
        Assert.DoesNotContain(project.Object("gun")!.Shots, shot => shot.IsReal);
        static Gta6Placement Hand(Gta6AnimationProject project, int frame) => new Gta6Scene(project, Game).Spot("ped1", "SKEL_R_Hand", frame);
        static Vector3 Barrel(Gta6AnimationProject project, int frame) => Vector3.Transform(-Vector3.UnitX, new Gta6Scene(project, Game).Place(project.Object("gun")!, frame).Turn);
        foreach (int still in new[] { 0, 10, 13, 16, 24, 60 })
            Same(Hand(before, still), Hand(project, still));
        foreach (int pushed in new[] { 11, 14, 17 })
        {
            Gta6AnimationSceneTests.Same(Hand(before, pushed).Position - Barrel(before, pushed) * 0.05f + new Vector3(0, 0, 0.02f), Hand(project, pushed).Position);
            Assert.Equal(10, MathF.Acos(Vector3.Dot(Barrel(before, pushed), Barrel(project, pushed))) * 180 / MathF.PI, 0.1f);
            Assert.True(Barrel(project, pushed).Z > Barrel(before, pushed).Z);
            // The second hand goes along.
            Same(InScene(InLeft), InHand(project, "SKEL_L_Hand", OtherGrip, pushed));
        }
        Same(Hand(before, 11), Hand(Made(before, """[{"op":"shoot","who":"gun","frame":10,"recoil":false}]"""), 11));
    }

    [Fact]
    public void ShotsAreKeysToo()
    {
        var project = Made(Held(), """[{"op":"shoot","who":"gun","frame":10,"times":3,"every":5,"recoil":false},{"op":"shoot","who":"gun","frame":30,"real":true,"recoil":false}]""");
        Assert.Equal([(10, false), (15, false), (20, false), (30, true)], project.Object("gun")!.Shots.Select(shot => (shot.Frame, shot.IsReal)));
        Assert.Equal([12, 17, 22, 32], Shots(Made(project, """[{"op":"move","who":"gun","bones":["SHOT"],"by":2}]""")));
        Assert.Equal([10, 30], Shots(Made(project, """[{"op":"delete","who":"gun","bones":["shot"],"from":11,"to":20}]""")));
        // Only the very frame of a shot has it to copy.
        Assert.Equal([10, 15, 20, 30, 40], Shots(Made(project, """[{"op":"copy","who":"gun","from":15,"to":40},{"op":"copy","who":"gun","from":16,"to":50}]""")));
        string saved = project.Save();
        Assert.Equal(saved, Gta6AnimationProject.Load(saved).Save());
        Assert.Equal(project.Object("gun")!.Shots, Gta6AnimationProject.Load(saved).Object("gun")!.Shots);
    }

    [Fact]
    public void AShotIsAFlashAtTheMuzzle()
    {
        var project = Made(Held(), """[{"op":"shoot","who":"gun","frame":10,"times":2,"every":20,"recoil":false}]""");
        var scene = new Gta6Scene(project, Game);
        var flashes = scene.Flashes().ToArray();
        Assert.Equal([(10, "gun"), (30, "gun")], flashes.Select(flash => (flash.From, flash.On!)));
        foreach (var flash in flashes)
            Same(scene.Spot("gun", Muzzle, flash.From), scene.Place(flash, flash.From));

        const int Side = 200;
        var camera = new Gta6PictureCamera(new(0, -10, 0), Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, 50, new(Side / 2, Side / 2), true);
        int[] Shown(int frame, Gta6SceneAssets assets)
        {
            var particles = new Gta6SceneParticles(new Gta6Scene(project, assets), assets);
            var pixels = new uint[Side * Side];
            particles.Draw(pixels, Side, Side, camera, frame);
            return [.. Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != 0)];
        }
        Assert.Empty(Shown(9, Game));
        Assert.Empty(Shown(25, Game));
        // Where the muzzle is on the picture: 50 pixels a metre, the scene's left to the right.
        var muzzle = scene.Spot("gun", Muzzle, 12).Position;
        int[] lit = Shown(12, Game);
        Assert.InRange(lit.Average(i => i % Side), Side / 2 + 50 * muzzle.X - 3, Side / 2 + 50 * muzzle.X + 3);
        Assert.InRange(lit.Average(i => i / Side), Side / 2 - 50 * muzzle.Z - 3, Side / 2 - 50 * muzzle.Z + 3);
        // Without the game's effects the scene is shown all the same.
        Assert.Empty(Shown(12, Game with { Effects = null }));
    }

    [Theory]
    [InlineData("""{"op":"shoot","who":"ped2","frame":0}""", "ped2 has nothing to shoot with at frame 0")]
    [InlineData("""{"op":"shoot","who":"ped1","frame":50}""", "ped1 has nothing to shoot with at frame 50")]
    [InlineData("""{"op":"shoot","who":"wall","frame":0}""", "wall is no weapon")]
    [InlineData("""{"op":"shoot","who":"bat","frame":0}""", "bat doesn't shoot")]
    [InlineData("""{"op":"shoot","who":"gun","frame":50,"times":5}""", "last shot would be at frame 62")]
    [InlineData("""{"op":"shoot","who":"gun","frame":0,"times":0}""", "one shot at least")]
    [InlineData("""{"op":"shoot","who":"gun","frame":0,"times":2,"every":0}""", "a frame between two")]
    [InlineData("""{"op":"key","who":"gun","bone":"SHOT","frame":0}""", "are made with shoot")]
    [InlineData("""{"op":"spin","who":"gun","bone":"SHOT","axis":"x"}""", "shots can't turn")]
    [InlineData("""{"op":"key","who":"bat","bone":"SHOT","frame":0}""", "no part \"SHOT\"")]
    [InlineData("""{"op":"set","who":"gun","inWorld":true}""", "brings its weapons itself")]
    [InlineData("""{"op":"set","who":"gun","model":"lamp"}""", "no weapon \"weapon_lamp\"")]
    [InlineData("""{"op":"add","what":"weapon"}""", "Say which weapon")]
    [InlineData("""{"op":"add","what":"weapon","model":"gun","on":"ped3"}""", "no \"ped3\"")]
    public void WhatCantBeIsRefused(string edit, string why)
    {
        var project = Made(Held(), """[{"op":"release","who":"gun"},{"op":"hold","who":"gun","on":"ped1","from":0,"to":40},{"op":"add","what":"ped"},{"op":"add","what":"box","name":"wall"},{"op":"add","what":"weapon","model":"bat","on":"ped2"}]""");
        string before = project.Save();
        Assert.Contains(why, Assert.ThrowsAny<ArgumentException>(() => Made(project, $"[{edit}]")).Message);
        Assert.Equal(before, project.Save());
    }

    // ------------------------------------------------------------------ poses and scenes to start from

    [Fact]
    public void ThePosesWithAWeaponAreTheGames()
    {
        Gta6PoseKey Root(Gta6AnimationProject project, int frame) => project.Peds[0].KeyAt(new(Gta6ScenePed.RootBone, frame))!;
        void Stands(Gta6PoseKey root, Vector3 place, float heading)
        {
            Gta6AnimationSceneTests.Same(place, root.Offset);
            SameTurn(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading * MathF.PI / 180), root.Rotation);
        }
        const string Poses = """{"op":"pose","pose":"hold-rifle","frame":20},{"op":"pose","pose":"aim-rifle","frame":30},{"op":"pose","pose":"hold-rifle","frame":40},{"op":"pose","pose":"aim-rifle","frame":50}""";
        // The hips are turned to aim, which is no turn of the ped: each pose is the same each time.
        var project = Made(new Gta6AnimationProject { LastFrame = 60 }, $"[{Poses}]");
        foreach (int low in new[] { 20, 40 })
            Stands(Root(project, low), new(0.02f, 0.03f, -0.04f), 0);
        foreach (int aims in new[] { 30, 50 })
            Stands(Root(project, aims), new(0.05f, -0.01f, -0.03f), 40);
        Gta6AnimationSceneTests.Same(BoneAt(project, "ped1", "R_Hand", 30), BoneAt(project, "ped1", "R_Hand", 50));

        // Who has walked on takes them where they came to, and who has turned round turned that way.
        var walked = Made(new Gta6AnimationProject { LastFrame = 60 }, $$"""[{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":10,"place":[0,-2,0]},{{Poses}}]""");
        foreach (var (frame, heading) in new[] { (20, 0), (30, 40), (40, 0), (50, 40) })
            Stands(Root(walked, frame), new(0, -2, heading == 0 ? -0.04f : -0.03f), heading);
        var turned = Made(new Gta6AnimationProject { LastFrame = 60 }, $$"""[{"op":"key","bone":"ROOT","frame":0},{"op":"key","bone":"ROOT","frame":10,"turn":[0,0,170]},{{Poses}}]""");
        foreach (var (frame, heading) in new[] { (20, 170), (30, 210), (40, 170), (50, 210) })
            SameTurn(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading * MathF.PI / 180), Root(turned, frame).Rotation);

        Assert.Contains("no clips to take it from", Assert.Throws<ArgumentException>(() => Edited(new Gta6AnimationProject(), """[{"op":"pose","pose":"aim-pistol","frame":0}]""")).Message);
    }

    [Theory]
    [InlineData("rifle", true)]
    [InlineData("rifle", false)]
    [InlineData("gun", false)]
    public void AWeaponPointsWhereTheGamesPoseHasIt(string model, bool poseFirst)
    {
        // One that is held in another way than the police's is where they have theirs all the same, when it is in the hand already: the hand gives way.
        string takes = """{"op":"pose","pose":"aim-rifle","frame":0}""", has = $$"""{"op":"add","what":"weapon","model":"{{model}}","on":"ped1"}""";
        var scene = new Gta6Scene(Made(new Gta6AnimationProject(), poseFirst ? $"[{takes},{has}]" : $"[{has},{takes}]"), Game);
        var police = new Gta6Scene(Edited(new Gta6AnimationProject(), AimPose), Assets);
        Same(InScene(police.Spot("ped1", "SKEL_R_Hand", 0).Apply(PoliceRight)), scene.Spot(model, Grip, 0));
        Same(police.Spot("ped1", "SKEL_L_Hand", 0), scene.Spot("ped1", "SKEL_L_Hand", 0));
    }

    [Fact]
    public void ThePoliceHaveBothHandsOnTheirWeapons()
    {
        var project = Held("rifle");
        Same(InScene(PoliceRight), InHand(project, "SKEL_R_Hand", Grip));
        Same(InScene(PoliceLeft), InHand(project, "SKEL_L_Hand", OtherGrip));
    }

    [Theory]
    [InlineData("shoot-pistol", new[] { 30, 44, 58 })]
    [InlineData("shoot-rifle", new[] { 30, 33, 36, 52, 55, 58, 61 })]
    public void ThereAreScenesThatShoot(string template, int[] shots)
    {
        var project = Gta6SceneTemplate.Find(template).Create(Game);
        var gun = Assert.Single(project.Objects);
        Assert.Equal(shots, gun.Shots.Select(shot => shot.Frame));
        Assert.DoesNotContain(gun.Shots, shot => shot.IsReal);
        Assert.Equal(("ped1", "SKEL_R_Hand", 0, project.LastFrame), Assert.Single(gun.Holds) is var hold ? (hold.On, hold.Spot, hold.From, hold.To) : default);
        Assert.Equal(("SKEL_L_Hand", gun.Name, OtherGrip), Assert.Single(project.Peds[0].Holds) is var other ? (other.Limb, other.On, other.Spot) : default);
    }

    // ------------------------------------------------------------------ in the game

    [Fact]
    public void TheGameIsToldOfTheWeaponAndItsShots()
    {
        static string[] Lines(Gta6AnimationProject project) => [.. Gta6SceneFile.Write(project, Game).Split('\n').Where(line => line.Split(' ')[0] is "prop" or "weapon" or "shot")];
        var project = Made(Held(), """
            [{"op":"add","what":"weapon","model":"bat"},{"op":"shoot","who":"gun","frame":10,"times":2,"every":10},{"op":"shoot","who":"gun","frame":30,"real":true}]
            """);
        // The muzzle is given in the game's axes, ahead of the barrel's end at +X. Weapons have no clip.
        Assert.Equal(["prop gun - weapon_gun", "weapon 0x1234ABCD weap_core flash 0.4 -0.01 0.1", "shot 10", "shot 20", "shot 30 28", "prop bat - weapon_bat", "weapon 0x00000099"], Lines(project));
        project.LastFrame = 15;
        Assert.Equal(["prop gun - weapon_gun", "weapon 0x1234ABCD weap_core flash 0.4 -0.01 0.1", "shot 10", "prop bat - weapon_bat", "weapon 0x00000099"], Lines(project));
        project.LastFrame = 5;
        Assert.Equal(["prop gun - weapon_gun", "weapon 0x1234ABCD", "prop bat - weapon_bat", "weapon 0x00000099"], Lines(project));
        Assert.Equal("range", Assert.Single(new Gta6Scene(project, Game).ToClips()).Clip.Name);
    }

    static readonly Lazy<Rpf9Keys> Keys = new(() => Rpf9Keys.FindInExecutable(Path.Combine(Gta6GameFactAttribute.Folder, Rpf9Keys.ExecutableName))!);
    static readonly Lazy<Gta6SceneModels> Models = new(() => new Gta6SceneModels(Gta6GameFactAttribute.Folder, Keys.Value));

    static Gta6SceneModel Stock(string name) => Models.Value.Load(new Gta6SceneObject { Name = "thing", Kind = Gta6ObjectKind.Weapon, Model = name });

    [Gta6GameFact]
    public void TheGamesWeaponsAreFoundByWhatPeopleCallThem()
    {
        string[] Found(string words) => [.. Models.Value.Find(Gta6ObjectKind.Weapon, words).Select(weapon => weapon.Name)];
        Assert.Contains("weapon_pistol_service", Found("duke 1922"));
        Assert.Equal(["weapon_autorifle_carbine"], Found("AUTORIFLE carbine"));
        Assert.Contains("weapon_melee_bat", Found("melee"));
        Assert.Contains("no weapon \"lamp\"", Assert.Throws<ArgumentException>(() => Stock("lamp")).Message);
        Assert.Same(Stock("pistol_service"), Stock("pistol_service"));
    }

    // Some are put together from parts, and some are props that lie about too.
    [Gta6GameFact]
    public void EveryWeaponThatIsListedCanBeShown()
    {
        var listed = Models.Value.Find(Gta6ObjectKind.Weapon, "");
        Assert.InRange(listed.Count, 50, 200);
        Assert.All(listed, weapon => Assert.NotEmpty(Stock(weapon.Name).Drawables));
        Assert.All(listed, weapon => Assert.True(Stock(weapon.Name).Spots.ContainsKey(Grip), $"{weapon.Name} has no grip"));
        Assert.Contains("Crowbar", listed.Select(weapon => weapon.Title));
    }

    static readonly Lazy<Gta6ClipLibrary> Library = new(() => new Gta6ClipLibrary(Gta6GameFactAttribute.Folder, Keys.Value));

    [Gta6GameFact]
    public void TheGameHasTheGripsOfItsWeapons()
    {
        static bool Has(string? kind) => kind == null || new[] { "default", "m", "female_172", "f" }.Any(whose => Library.Value.Has(kind.Replace("*", whose)));
        foreach (var weapon in Models.Value.Find(Gta6ObjectKind.Weapon, "").Select(listed => Stock(listed.Name).Weapon!))
        {
            Assert.All(new[] { weapon.FirstGrip, weapon.SecondGrip }, kind => Assert.True(Has(kind), kind));
            Assert.True(weapon.FirstGrip != null || !weapon.Shoots);
        }
    }

    static Gta6TargetSkeleton BodyOf(bool female) => Gta6PedAssembly.LoadPlayerSkeleton(Gta6GameFactAttribute.Folder, Keys.Value, female);

    // The game's police aim straight ahead, and so does whoever takes a pose of theirs with a weapon in the hand.
    [Gta6GameFact]
    public void WhoAimsAsThePolicePointsAhead()
    {
        foreach (bool female in new[] { false, true })
        {
            var skeleton = BodyOf(female);
            var game = new Gta6SceneAssets(_ => skeleton, Models.Value.Load, (name, _) => Library.Value.Read(name, female, skeleton));
            foreach (var (pose, name) in new[] { ("aim-pistol", "pistol_service"), ("aim-pistol-2h", "revolver_heavy"), ("aim-pistol-2h", "smg_micro"), ("aim-rifle", "autorifle_carbine"), ("aim-rifle", "shotgun_pumpaction") })
            {
                var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read($$"""
                    [{"op":"set","who":"ped1","ped":"{{(female ? "lucia" : "jason")}}"},{"op":"add","what":"weapon","model":"{{name}}","on":"ped1"},{"op":"pose","pose":"{{pose}}","frame":0}]
                    """), game);
                var barrel = Vector3.Transform(-Vector3.UnitX, new Gta6Scene(project, game).Place(project.Objects[0], 0).Turn);
                Assert.True(Vector3.Dot(barrel, -Vector3.UnitY) > MathF.Cos(2 * MathF.PI / 180), $"{(female ? "Lucia" : "Jason")} {pose} {name}: {barrel}");
            }
        }
    }

    // Jason's and Lucia's hands are each other's in a mirror, so that what is mirrored is held as when it is put there.
    [Gta6GameFact]
    public void AMirroredWeaponIsInTheOtherHandByItsGrip()
    {
        foreach (bool female in new[] { false, true })
        {
            var skeleton = BodyOf(female);
            var game = new Gta6SceneAssets(_ => skeleton, Models.Value.Load);
            foreach (string name in new[] { "pistol_service", "autorifle_carbine", "shotgun_pumpaction" })
            {
                var project = Gta6AnimationEdit.ApplyAll(new Gta6AnimationProject(), Gta6AnimationEdit.Read($$"""
                    [{"op":"add","what":"weapon","model":"{{name}}","name":"gun","on":"ped1"},{"op":"hold","bone":"L_Hand","from":0,"on":"gun"},{"op":"mirror"}]
                    """), game);
                var (scene, gun, ped) = (new Gta6Scene(project, game), project.Objects[0], project.Peds[0]);
                var (first, second) = (Assert.Single(gun.Holds), Assert.Single(ped.Holds));
                Assert.Equal(("SKEL_L_Hand", "SKEL_R_Hand"), (first.Spot, second.Limb));
                Same(scene.Grip(gun, "ped1", "SKEL_L_Hand"), new(first.Point, first.Turn));
                var wanted = scene.HoldSecond(ped, "SKEL_R_Hand", 0, 60, gun, null)!;
                Same(new(wanted.Point, wanted.Turn!.Value), new(second.Point, second.Turn!.Value));
            }
        }
    }

    [Gta6GameFact]
    public void TheGamesWeaponsAreWhole()
    {
        foreach (var (name, twoHanded, automatic, flash, shortest, longest) in new[]
                 {
                     ("weapon_pistol_service", false, false, "weap_muz_handgun", 0.15f, 0.3f), ("weapon_autorifle_carbine", true, true, "weap_muz_rifle", 0.6f, 1),
                     ("weapon_shotgun_pumpaction", true, false, "weap_muz_shotgun", 0.6f, 1.2f), ("weapon_launched_rpg", true, false, "weap_muz_rpg", 0.6f, 1.6f), ("weapon_melee_bat", false, false, null, 0.5f, 1.1f),
                 })
        {
            var model = Stock(name);
            var weapon = model.Weapon!;
            Assert.Equal((name, twoHanded, automatic, flash), (name, weapon.TwoHanded, weapon.Automatic, weapon.Flash));
            var size = model.High - model.Low;
            Assert.InRange(Math.Max(size.X, Math.Max(size.Y, size.Z)), shortest, longest);
            if (flash == null)
                continue;
            // The barrel goes to -X, and the muzzle is at the end of it.
            Assert.InRange(weapon.Muzzle!.Value.X, model.Low.X - 0.05f, model.Low.X + 0.12f);
            Assert.InRange(weapon.ShotInterval!.Value, 0.03f, 5);
        }
        // The rough shape of the whole weapon isn't drawn with its parts: the heavy revolver's is as wide as the revolver is high.
        var revolver = Stock("weapon_revolver_heavy");
        Assert.InRange(revolver.High.Y - revolver.Low.Y, 0.03f, 0.06f);
        // No part of a sniper rifle has the bone that its scope hangs from: it is on the rail, over the barrel.
        foreach (string name in new[] { "sniper_country", "sniper_hunter", "sniper_service" })
        {
            var scope = Assert.Single(Stock(name).Drawables, part => part.Name.Contains("scope", StringComparison.OrdinalIgnoreCase));
            Assert.InRange((scope.BoundsMin.Z + scope.BoundsMax.Z) / 2, Stock(name).Weapon!.Muzzle!.Value.Z + 0.02f, Stock(name).Weapon!.Muzzle!.Value.Z + 0.12f);
        }
    }

    // A crowbar has no bone for the hand: the hand is round its lower end, and the shaft across the palm as the hammer's is.
    [Gta6GameFact]
    public void WhatHasNoPlaceForAHandIsHeldAsItsLikeAre()
    {
        var (crowbar, hammer) = (Stock("melee_crowbar"), Stock("melee_hammer"));
        SameTurn(hammer.Spots[Grip].Turn, crowbar.Spots[Grip].Turn);
        Assert.InRange(crowbar.Spots[Grip].Position.Z, crowbar.Low.Z + 0.05f, crowbar.Low.Z + 0.12f);
        var ball = Stock("sports_volleyball");
        Assert.Equal(ball.High.Y, ball.Spots[Grip].Position.Y, 3);
    }
}
