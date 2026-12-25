using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A whole body's pose to start from, made for any ped's skeleton: which way limbs point and where hands and feet are.</summary>
/// <param name="Hips">Where the hips are, in the ped's space, when that isn't where they rest; seated, that is from the seat.</param>
/// <param name="Lean">Degrees the upper body leans forward from the hips.</param>
/// <param name="Aims">Bones and the direction each points in, from the body outwards; the right side's are the left's mirrored.</param>
/// <param name="Reaches">Hands and feet and where each is in the ped's space, the arm or leg bent from how it is aimed.</param>
/// <param name="Hands">The shape of both hands (<see cref="Gta6HandPose"/>).</param>
/// <param name="Palms">Where the left hand's fingers and thumb point where it reaches to, unless it goes on along its forearm; the right one's are mirrored.</param>
public sealed partial record Gta6ReadyPose(string Name, string Title, Vector3? Hips, float Lean, IReadOnlyList<(string Bone, Vector3 Direction)> Aims,
    IReadOnlyList<(string Limb, Vector3 Point)> Reaches, string Hands = "relaxed", (Vector3 Fingers, Vector3 Thumb)? Palms = null)
{
    static readonly (string, Vector3)[] HangingArms = [("L_UpperArm", new(0.28f, 0.02f, -1)), ("L_Forearm", new(0.1f, -0.3f, -1)), ("L_Hand", new(0, -0.2f, -1))];
    static readonly (string, Vector3)[] SeatedLegs = [("L_Thigh", new(0.14f, -1, 0.2f)), ("L_Calf", new(0.02f, -0.6f, -0.8f)), ("L_Foot", new(0, -1, -0.15f))];

    /// <summary>Where a seated ped's hips are from its seat's bone, as the game's own drivers sit.</summary>
    static readonly Vector3 SeatedHips = new(0, 0.15f, 0.02f);

    /// <summary>As the game's own people sit in the seat that a ped has, whatever it is of: read from their clips.</summary>
    public static readonly Gta6ReadyPose InSeat = new("in-seat", "In its seat, as the game does it", null, 0, [], []);

    public static readonly IReadOnlyList<Gta6ReadyPose> All =
    [
        new("stand", "Standing", null, 0, Both(HangingArms), []),
        new("sit", "Sitting", SeatedHips, -14, Both([.. SeatedLegs, ("L_UpperArm", new(0.3f, -0.35f, -1))]), Both([("L_Hand", new Vector3(0.16f, -0.2f, 0.17f))]), Palms: (new(0, -1, -0.1f), -Vector3.UnitX)),
        new("drive", "Driving", SeatedHips, -14, Both([.. SeatedLegs, ("L_UpperArm", new(0.35f, -0.6f, -0.8f))]), Both([("L_Hand", new Vector3(0.17f, -0.34f, 0.33f))]), "grip", (new(0, -1, 0.1f), Vector3.UnitZ)),
        new("ride", "Riding a motorbike", new(0, 0.1f, 0.05f), 24, Both([("L_Thigh", new(0.35f, -1, -0.25f)), ("L_Calf", new(-0.1f, 0.55f, -0.8f)), ("L_Foot", new(0, -1, -0.2f)),
            ("L_UpperArm", new(0.5f, -0.8f, -0.4f))]), Both([("L_Hand", new Vector3(0.33f, -0.6f, 0.15f))]), "grip", (new(0, -1, -0.25f), -Vector3.UnitX)),
        InSeat,
        Climb("climb-left", "Climbing, left hand up", 1),
        Climb("climb-right", "Climbing, right hand up", -1),
        new("lift-low", "Bent down to lift", new(0, 0.22f, -0.47f), 64, Both([("L_Thigh", new(0.4f, -1, -0.2f)), ("L_Calf", new(0, 0.4f, -1)), ("L_UpperArm", new(0.25f, -0.5f, -1))]),
            Both([("L_Hand", new Vector3(0.3f, -0.37f, -0.62f)), ("L_Foot", new Vector3(0.22f, 0.06f, -0.9f))]), Palms: (new(0, -1, -0.2f), Vector3.UnitX)),
        new("lift-high", "Holding up", new(0, 0.05f, 0), -4, Both([("L_UpperArm", new(0.6f, -0.3f, 0.7f))]),
            Both([("L_Hand", new Vector3(0.3f, -0.12f, 0.93f)), ("L_Foot", new Vector3(0.22f, 0.06f, -0.9f))]), "flat", (Vector3.UnitY, -Vector3.UnitX)),
        WithWeapon("hold-pistol", "Pistol, held low", "cop_*@shortarm@base@standing@hold@idle@stance_lw@rh_2h", "idle_v01"),
        // The game has it for men only.
        WithWeapon("aim-pistol", "Pistol, aiming with one hand", "cop_m@shortarm@base@standing@aim@idle@stance_lw", "idle_rh_v01"),
        WithWeapon("aim-pistol-2h", "Pistol, aiming with both hands", "cop_*@shortarm@base@standing@aim@idle@stance_lw", "idle_v01"),
        WithWeapon("hold-rifle", "Long gun, held low", "cop_*@longarm@base@standing@hold@idle@stance_lw@rh_2h", "idle_v01"),
        WithWeapon("aim-rifle", "Long gun, aiming", "cop_*@longarm@base@standing@aim@idle@stance_lw", "idle_v01"),
    ];

    // On a wall 0.45 m before the ped, one hand high and the other foot high, knees outwards.
    static Gta6ReadyPose Climb(string name, string title, int high)
    {
        string up = high > 0 ? "L" : "R", down = high > 0 ? "R" : "L";
        return new(name, title, new(0, -0.02f, 0), 4,
            [($"{up}_Thigh", new(0.45f * high, -0.35f, -1)), ($"{up}_Calf", new(0, 0.3f, -1)), ($"{down}_Thigh", new(-1 * high, -0.6f, 0.1f)), ($"{down}_Calf", new(0.3f * high, 0.2f, -1)),
             ($"{up}_UpperArm", new(0.7f * high, -0.3f, 0.7f)), ($"{down}_UpperArm", new(-1 * high, -0.2f, -0.2f))],
            [($"{up}_Hand", new(0.26f * high, -WallAt + 0.03f, 0.75f)), ($"{down}_Hand", new(-0.38f * high, -WallAt + 0.03f, 0.42f)),
             ($"{up}_Foot", new(0.2f * high, -WallAt + 0.16f, -0.82f)), ($"{down}_Foot", new(-0.27f * high, -WallAt + 0.16f, -0.42f))], "spread", (Vector3.UnitZ, -Vector3.UnitX));
    }

    /// <summary>How far before the ped a wall is that the climbing poses are for, in metres.</summary>
    public const float WallAt = 0.45f;

    // Every bone a ready pose turns, and those its arms and legs are bent by: one pose leaves nothing of another.
    static readonly string[] Turned = [.. new[] { "SKEL_Spine0", "SKEL_Spine2", "SKEL_Spine4", "SKEL_Head" },
        .. new[] { "Thigh", "Calf", "Foot", "UpperArm", "Forearm", "Hand" }.SelectMany(bone => new[] { "SKEL_L_" + bone, "SKEL_R_" + bone })];

    static (string, Vector3)[] Both((string Bone, Vector3 At)[] left) =>
        [.. left.SelectMany(item => new[] { item, ("R" + item.Bone[1..], item.At with { X = -item.At.X }) })];

    /// <summary>The body as it was when the user saved the pose (<see cref="Gta6OwnPoses"/>); null for those that come with OpenSix.</summary>
    internal Gta6BodyPose? Own { get; init; }

    public bool IsOwn => Own != null;

    /// <summary>One of these, or of the user's own.</summary>
    public static Gta6ReadyPose Find(string name) => All.FirstOrDefault(pose => pose.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Gta6OwnPoses.Find(name)
        ?? throw new ArgumentException($"There is no pose \"{name}\". There are {string.Join(", ", All.Concat(Gta6OwnPoses.All).Select(pose => pose.Name))}, and for the hands {Gta6HandPose.Names}.");

    /// <summary>Keys the whole body at a frame: a bone the pose does not turn goes to rest.</summary>
    public void Apply(Gta6AnimationProject project, Gta6ScenePed ped, int frame, Gta6SceneAssets assets)
    {
        var skeleton = assets.Skeleton(ped.Female);
        if (Own != null)
        {
            Own.KeyOn(ped, skeleton, frame);
            return;
        }
        if (Taken != null)
        {
            Take(project, ped, frame, assets);
            return;
        }
        var scene = new Gta6Scene(project, assets);
        var sits = ReferenceEquals(this, InSeat) ? ReadSitting(project, ped, assets) : null;
        foreach (string bone in Turned.Where(skeleton.Bones.Contains).Union(ped.Keys.Keys).ToArray())
            ped.SetKey(new Gta6KeyPlace(bone, frame), Gta6PoseKey.Rest);
        if (sits != null)
        {
            sits.KeyOn(ped, frame);
            HoldControls(scene, ped, frame, assets);
            return;
        }
        ped.SetKey(new Gta6KeyPlace(Gta6ScenePed.RootBone, frame), Gta6PoseKey.Rest with { Offset = Hips is { } hips ? hips * skeleton.Size - skeleton.RestTranslation[skeleton.Root] : Vector3.Zero });
        LeanBy(ped, skeleton, frame);
        foreach (var (bone, direction) in Aims)
            if (Array.IndexOf(skeleton.Bones, "SKEL_" + bone) >= 0)
                ped.SetKey(new Gta6KeyPlace("SKEL_" + bone, frame), new Gta6PoseKey(scene.Aim(ped, "SKEL_" + bone, frame, Vector3.Normalize(direction))));
        var place = scene.Place(ped, frame);
        foreach (var (limb, point) in Reaches)
            if (Gta6LimbReach.Has(skeleton, "SKEL_" + limb))
                scene.Reach(ped, "SKEL_" + limb, frame, place.Apply(point * skeleton.Size), turn: PalmTurn("SKEL_" + limb) is { } turn ? place.Turn * turn : null);
        Gta6HandPose.Find(Hands).Apply(ped, skeleton, null, frame);
    }

    // How a hand is turned in the ped's space, unless it goes on along its forearm.
    Quaternion? PalmTurn(string limb)
    {
        if (Palms is not var (fingers, thumb) || !Gta6HandPose.IsHand(limb))
            return null;
        var mirror = new Vector3(limb == Gta6HandPose.LeftHand ? 1 : -1, 1, 1);
        return Gta6Scene.HandTurn(fingers * mirror, thumb * mirror);
    }

    static Gta6ClipPoses ReadSitting(Gta6AnimationProject project, Gta6ScenePed ped, Gta6SceneAssets assets)
    {
        if (ped.SeatOf is not { } name || project.Object(name) is not { } vehicle)
            throw new ArgumentException($"{ped.Name} sits in nothing: give it a seat first.");
        if (assets.Sits == null || assets.Clips == null)
            throw new ArgumentException("There is no game here to read from how one sits.");
        var (dictionary, clip) = assets.Sits(vehicle, ped.Seat!);
        return Gta6ClipPoses.Read(Gta6ClipLibrary.Choose(assets.Clips(dictionary, ped.Female), clip), assets.Skeleton(ped.Female), project.FramesPerSecond, 0, 0);
    }

    // Brings the hands of who drives right to what they hold: a clip is for many vehicles, and the game does the same.
    static void HoldControls(Gta6Scene scene, Gta6ScenePed ped, int frame, Gta6SceneAssets assets)
    {
        // Farther away, the clip has the hand on something else, or it rests.
        const float Most = 0.25f;
        var vehicle = scene.Project.Object(ped.SeatOf!)!;
        var model = assets.Model(vehicle);
        if (!Gta6SeatControls.IsFor(model, ped.Seat!))
            return;
        var place = scene.Place(vehicle, frame);
        foreach (var (hand, side) in new[] { ("SKEL_L_Hand", 1), ("SKEL_R_Hand", -1) })
        {
            var at = scene.Spot(ped.Name, hand, frame);
            var palm = place.Undo(at.Apply(Gta6Scene.Palm));
            if (Gta6SeatControls.Near(model, ped.Seat!, side, palm) is { } control && Vector3.Distance(control, palm) <= Most)
                scene.Reach(ped, hand, frame, place.Apply(control) - Vector3.Transform(Gta6Scene.Palm, at.Turn), turn: at.Turn);
        }
    }

    // Leans the upper body about the ped's left-right axis, a part of it in each of the spine's lower bones.
    void LeanBy(Gta6ScenePed ped, Gta6TargetSkeleton skeleton, int frame)
    {
        string[] spine = [.. new[] { "SKEL_Spine0", "SKEL_Spine2", "SKEL_Spine4" }.Where(bone => Array.IndexOf(skeleton.Bones, bone) >= 0)];
        var (rest, _) = Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation);
        // About +X, up goes towards -Y, where the ped faces.
        var part = Quaternion.CreateFromAxisAngle(Vector3.UnitX, Lean * MathF.PI / 180 / Math.Max(1, spine.Length));
        foreach (string bone in spine)
        {
            var world = rest[Array.IndexOf(skeleton.Bones, bone)];
            ped.SetKey(new Gta6KeyPlace(bone, frame), new Gta6PoseKey(Quaternion.Conjugate(world) * part * world));
        }
    }
}
