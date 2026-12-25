using System.Globalization;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a ped looks at from one frame to another, while the rest of it moves: its neck and head turn there, as far as they can.</summary>
/// <param name="On">The ped, object, effect or camera it looks at, wherever that goes; null for a point of the scene.</param>
/// <param name="Spot">A bone or part of it; null for a ped's eyes and for the middle of a thing.</param>
/// <param name="Point">The point of the scene.</param>
public sealed record Gta6Look(int From, int To, string? On, string? Spot, Vector3 Point) : Gta6Hold(From, To)
{
    /// <summary>The frames the head takes to turn there and back again.</summary>
    public const int Ease = 12;

    /// <summary>What it looks at as people write it: a name, a bone or part after a stroke, or a point whose height counts from the ground.</summary>
    public string At => On != null ? Spot == null ? On : $"{On}/{Gta6AnimationEdit.ShortName(Spot)}"
        : string.Create(CultureInfo.InvariantCulture, $"{Point.X:0.###},{Point.Y:0.###},{Point.Z - Gta6Scene.Ground:0.###}");

    /// <summary>How much it looks there at a frame, 0 to 1.</summary>
    public float Weight(float frame) => Smooth(1 - Math.Max(From - frame, frame - To) / Ease);

    public override string? Holding => null;

    public override float Closed(float frame) => 0;
}

/// <summary>Turns a ped's neck and head so that it looks at a point.</summary>
public static class Gta6HeadLook
{
    public const string Head = "SKEL_Head";

    /// <summary>The bones that turn, from the body outwards.</summary>
    public static readonly IReadOnlyList<string> Bones = ["SKEL_Neck0", "SKEL_Neck1", "SKEL_Neck2", Head];

    // How far the head turns from the body, in degrees. What is farther round than Behind it follows less, and what is at its back not at all.
    const float MostAside = 80, MostUp = 50, MostDown = 55, Behind = 110, Back = 150;

    const float Degree = MathF.PI / 180;

    // Between the eyes, from the head's bone, of the standard body at rest: Jason's are 3 mm higher and Lucia's 3 mm lower.
    static readonly Vector3 Eyes = new(0, -0.083f, 0.051f);

    /// <summary>Where a ped's eyes are when its head's bone is somewhere.</summary>
    public static Vector3 EyesOf(Gta6TargetSkeleton skeleton, Gta6Placement head) =>
        head.Position + Vector3.Transform(Eyes * skeleton.Size, head.Turn * Quaternion.Conjugate(Rest(skeleton)[Array.IndexOf(skeleton.Bones, Head)]));

    static Quaternion[] Rest(Gta6TargetSkeleton skeleton) => Gta6AnimationRetarget.Forward(skeleton.Parents, skeleton.RestRotation, skeleton.RestTranslation).World;

    /// <summary>Turns them in a pose of local transforms.</summary>
    /// <param name="point">What is looked at, in model space.</param>
    /// <param name="weight">How far they turn there from where the pose has them, 0 to 1.</param>
    public static void Apply(Gta6TargetSkeleton skeleton, Vector3 point, float weight, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        // The eyes go along as the neck turns. After a few times, more for what is near, they are where they look from.
        const int Times = 12;
        const float Settled = 0.05f;
        int[] bones = [.. Bones.Select(bone => Array.IndexOf(skeleton.Bones, bone)).Where(bone => bone >= 0)];
        int head = Array.IndexOf(skeleton.Bones, Head), chest = head < 0 ? -1 : skeleton.Parents[bones[0]];
        if (chest < 0)
            return;
        var rest = Rest(skeleton);
        var (world, position) = Placed(skeleton, pose);
        // How the chest and the head are turned from how they are at rest.
        var body = Straightened(world[chest] * Quaternion.Conjugate(rest[chest]));
        var was = world[head] * Quaternion.Conjugate(rest[head]);
        // How far the head is tilted down, leans and is turned to the left, from the body. How it leans is left to its keys.
        var angles = Gta6CameraView.ToAngles(Quaternion.Normalize(Quaternion.Conjugate(body) * was));
        var eyes = position[head] + Vector3.Transform(Eyes * skeleton.Size, was);
        var before = angles;
        for (int time = 0; time < Times; time++)
        {
            var (wanted, share) = Towards(Vector3.Transform(point - eyes, Quaternion.Conjugate(body)), angles);
            var now = Vector3.Lerp(angles, wanted, weight * share);
            var turn = Quaternion.Normalize(body * Gta6CameraView.FromAngles(now) * Quaternion.Conjugate(was));
            for (int i = 0; i < bones.Length; i++)
                Gta6LimbReach.SetWorld(skeleton, pose, bones[i], Quaternion.Slerp(Quaternion.Identity, turn, (i + 1f) / bones.Length) * world[bones[i]]);
            if (Vector3.Distance(now, before) < Settled)
                return;
            before = now;
            eyes = Placed(skeleton, pose).Position[head] + Vector3.Transform(Eyes * skeleton.Size, turn * was);
        }
    }

    // The neck makes up for some of the chest's lean: a driver who sits back and a rider who bends forward turn their heads with level eyes.
    static Quaternion Straightened(Quaternion chest)
    {
        const float Most = 25, Over = 100, UpsideDown = 160, Least = 1e-4f;
        var up = Vector3.Transform(Vector3.UnitZ, chest);
        var axis = Vector3.Cross(up, Vector3.UnitZ);
        if (axis.Length() < Least)
            return chest;
        float lean = MathF.Acos(Math.Clamp(up.Z, -1, 1)) / Degree;
        float back = Math.Min(lean, Most) * (1 - Gta6Hold.Smooth((lean - Over) / (UpsideDown - Over)));
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), back * Degree) * chest;
    }

    static (Quaternion[] World, Vector3[] Position) Placed(Gta6TargetSkeleton skeleton, ReadOnlySpan<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        var local = pose.ToArray();
        return Gta6AnimationRetarget.Forward(skeleton.Parents, [.. local.Select(bone => bone.Rotation)], [.. local.Select(bone => bone.Translation)]);
    }

    // The angles that have the head look along a way from the body, as far as it can, and how much it does so.
    static (Vector3 Angles, float Share) Towards(Vector3 way, Vector3 now)
    {
        const float Least = 1e-3f, Level = 0.35f;
        float far = way.Length(), flat = new Vector2(way.X, way.Y).Length();
        if (far < Least)
            return (now, 0);
        // For what is nearly above or below, a step to a side is all the way round: the head turns less then.
        float left = MathF.Atan2(way.X, -way.Y) / Degree * Math.Min(1, flat / (far * Level));
        return (new Vector3(Math.Clamp(MathF.Atan2(-way.Z, flat) / Degree, -MostUp, MostDown), now.Y, Math.Clamp(left, -MostAside, MostAside)),
            1 - Gta6Hold.Smooth((MathF.Abs(left) - Behind) / (Back - Behind)));
    }
}
