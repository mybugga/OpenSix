using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Bends an arm or leg so that its hand or foot comes to a point.</summary>
public static class Gta6LimbReach
{
    /// <summary>A limb's bones from the body outwards, and the way its elbow or knee goes when it has been straight.</summary>
    sealed record Chain(string Upper, string Lower, Vector3 Bend);

    static readonly Dictionary<string, Chain> Chains = new[] { "L", "R" }.SelectMany(side => new[]
    {
        (End: $"SKEL_{side}_Hand", Chain: new Chain($"SKEL_{side}_UpperArm", $"SKEL_{side}_Forearm", new Vector3(0, 0.7f, -0.7f))),
        (End: $"SKEL_{side}_Foot", Chain: new Chain($"SKEL_{side}_Thigh", $"SKEL_{side}_Calf", new Vector3(0, -1, 0))),
    }).ToDictionary(item => item.End, item => item.Chain);

    /// <summary>The hands and feet that can be held.</summary>
    public static IReadOnlyCollection<string> Limbs => Chains.Keys;

    // A limb is never quite straight, so that its elbow or knee keeps its side.
    const float Longest = 0.999f;

    /// <summary>Whether a skeleton has all the bones of a limb.</summary>
    public static bool Has(Gta6TargetSkeleton skeleton, string limb) =>
        Chains.TryGetValue(limb, out var chain) && new[] { limb, chain.Lower, chain.Upper }.All(bone => Array.IndexOf(skeleton.Bones, bone) >= 0);

    /// <summary>Bends the limb in a pose of local transforms.</summary>
    /// <param name="point">Where the hand or foot is to be, in model space.</param>
    /// <param name="turn">How it is to be turned in model space; without it a hand goes along with its forearm, and a foot stays as it is turned there.</param>
    /// <param name="weight">How far it goes there from where the pose has it, 0 to 1.</param>
    public static void Apply(Gta6TargetSkeleton skeleton, string limb, Vector3 point, Quaternion? turn, float weight,
        Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        var chain = Chains[limb];
        int end = Array.IndexOf(skeleton.Bones, limb), lower = Array.IndexOf(skeleton.Bones, chain.Lower), upper = Array.IndexOf(skeleton.Bones, chain.Upper);
        var local = pose.ToArray();
        var (world, position) = Gta6AnimationRetarget.Forward(skeleton.Parents, [.. local.Select(bone => bone.Rotation)], [.. local.Select(bone => bone.Translation)]);
        Vector3 from = position[upper], middle = position[lower], tip = position[end];
        var target = Vector3.Lerp(tip, point, weight);
        float first = Vector3.Distance(from, middle), second = Vector3.Distance(middle, tip);
        var way = target - from;
        if (first < 1e-4f || second < 1e-4f || way.Length() < 1e-4f)
            return;
        float distance = Math.Clamp(way.Length(), MathF.Abs(first - second) + 1e-3f, (first + second) * Longest);
        way = Vector3.Normalize(way);
        // The elbow keeps to the side it is on; a straight limb bends the way the body does.
        var body = world[skeleton.Root] * Quaternion.Conjugate(skeleton.RestRotation[skeleton.Root]);
        var side = Across(middle - from, Vector3.Normalize(tip - from));
        if (side.Length() < 0.02f * first)
            side = Vector3.Transform(chain.Bend, body);
        else
            // As the limb swings to its new direction, its bend swings along.
            side = Vector3.Transform(side, Turn(Vector3.Normalize(tip - from), way));
        side = Across(side, way);
        if (side.LengthSquared() < 1e-8f)
            side = Across(MathF.Abs(way.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, way);
        side = Vector3.Normalize(side);
        float along = (first * first + distance * distance - second * second) / (2 * distance);
        var elbow = from + way * along + side * MathF.Sqrt(Math.Max(0, first * first - along * along));
        var reached = from + way * distance;

        var upperTurn = Turn(Vector3.Normalize(middle - from), Vector3.Normalize(elbow - from)) * world[upper];
        var carried = Vector3.Transform(Vector3.Transform(tip - middle, Quaternion.Conjugate(world[lower])),
            upperTurn * Quaternion.Conjugate(world[upper]) * world[lower]);
        var lowerTurn = Turn(Vector3.Normalize(carried), Vector3.Normalize(reached - elbow)) * upperTurn * Quaternion.Conjugate(world[upper]) * world[lower];
        // Between the limb's bones and beside them other bones may stand: each keeps its own pose.
        SetWorld(skeleton, pose, upper, upperTurn);
        SetWorld(skeleton, pose, lower, lowerTurn);
        // A hand that isn't told how to be turned is carried by the forearm; a foot doesn't leave the ground it stands on.
        if (turn is { } wanted)
            SetWorld(skeleton, pose, end, Quaternion.Slerp(world[end], wanted, weight));
        else if (!Gta6HandPose.IsHand(limb))
            SetWorld(skeleton, pose, end, world[end]);
    }

    /// <summary>Turns a bone of a pose of local transforms as given in model space.</summary>
    internal static void SetWorld(Gta6TargetSkeleton skeleton, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose, int bone, Quaternion world)
    {
        var parent = Quaternion.Identity;
        for (int i = skeleton.Parents[bone]; i >= 0; i = skeleton.Parents[i])
            parent = pose[i].Rotation * parent;
        pose[bone].Rotation = Quaternion.Normalize(Quaternion.Conjugate(Quaternion.Normalize(parent)) * world);
    }

    static Vector3 Across(Vector3 value, Vector3 unit) => value - unit * Vector3.Dot(value, unit);

    /// <summary>The shortest turn from one direction to another.</summary>
    internal static Quaternion Turn(Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        float sine = axis.Length();
        if (sine < 1e-5f)
            axis = Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Atan2(sine, Vector3.Dot(from, to)));
    }
}
