using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What carries a written clip through the world.</summary>
public enum Gta6ClipTravel
{
    /// <summary>The mover, as in the game's own clips: the ped itself goes where the clip goes.</summary>
    Mover,
    /// <summary>The root bone: the body leaves the ped's place and returns to it when the clip ends.</summary>
    Root,
    /// <summary>The mover, which also rises and falls with the clip, as in the game's climbing clips.</summary>
    Climb,
    /// <summary>Nothing: the ped sits, and the clip's origin is its seat's bone, as in the game's clips for occupants.</summary>
    Seat,
}

/// <summary>A clip's mover and the root relative to it, one of each per frame.</summary>
public sealed record Gta6MoverPath(Vector3[] Position, Quaternion[] Rotation, Vector3[] RootPosition, Quaternion[] RootRotation);

/// <summary>
/// Moves a clip's travel from the root bone to the mover. In the game's clips the mover goes where the ped goes (3.2 m on
/// average over its locomotion clips that travel) and the root only sways about it (4 cm): the mover starts at (0, 0, 1), the
/// ped's height over the ground, travels level and turns about the vertical, and the root's pose is relative to it.
/// </summary>
public static class Gta6MoverTravel
{
    /// <summary>A clip that ends nearer to its start than this (metres), or turns less (radians), is played in place.</summary>
    internal const float LeastTravel = 0.3f, LeastTurn = 20 * MathF.PI / 180;

    /// <summary>Half the span the path is averaged over (seconds), which leaves the hips' sway in the root.</summary>
    const float Smoothing = 0.25f;

    static readonly uint RootId = GtaHash.Joaat("SKEL_ROOT");

    /// <summary>A mover that stays where it is: a metre over the ground, or on the seat.</summary>
    public static Gta6MoverPath StillPath(Quaternion[] rootRotation, Vector3[] rootPosition, bool seated = false) =>
        new([.. rootPosition.Select(_ => seated ? Vector3.Zero : Vector3.UnitZ)], [.. rootRotation.Select(_ => Quaternion.Identity)], rootPosition, rootRotation);

    /// <summary>The mover that takes over the travel and turning of a root given in model space, and what is left to the root.</summary>
    /// <param name="heights">How high the ped's feet are, for a mover that is to rise and fall with them. Without them it stays level.</param>
    public static Gta6MoverPath Take(Quaternion[] rootRotation, Vector3[] rootPosition, float framesPerSecond, float[]? heights = null)
    {
        int frames = rootRotation.Length;
        var heading = Headings(rootRotation);
        bool turns = MathF.Abs(heading[^1]) >= LeastTurn;
        if (!turns)
            Array.Clear(heading);
        // The place the root's start keeps relative to the mover, so that turning on the spot does not travel.
        var path = new Vector2[frames];
        var start = Flat(rootPosition[0]);
        for (int f = 0; f < frames; f++)
            path[f] = Flat(rootPosition[f]) - Turn(start, heading[f]);
        var height = heights?.Select(high => high - heights[0]).ToArray() ?? new float[frames];
        bool travels = Travels(new Vector3(path[^1], height[^1]));
        if (!turns && !travels)
            return StillPath(rootRotation, rootPosition);
        if (!travels)
        {
            Array.Clear(path);
            Array.Clear(height);
        }

        int half = Math.Max(1, (int)MathF.Round(Smoothing * framesPerSecond));
        path = Smooth(path, half, (a, b) => a + b, (a, s) => a * s);
        heading = Smooth(heading, half, (a, b) => a + b, (a, s) => a * s);
        height = Smooth(height, half, (a, b) => a + b, (a, s) => a * s);
        var position = new Vector3[frames];
        var rotation = new Quaternion[frames];
        var restPosition = new Vector3[frames];
        var restRotation = new Quaternion[frames];
        for (int f = 0; f < frames; f++)
        {
            position[f] = new Vector3(path[f], 1 + height[f]);
            rotation[f] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading[f]);
            restPosition[f] = new Vector3(Turn(Flat(rootPosition[f]) - path[f], -heading[f]), rootPosition[f].Z - height[f]);
            restRotation[f] = Quaternion.Normalize(Quaternion.Conjugate(rotation[f]) * rootRotation[f]);
        }
        return new Gta6MoverPath(position, rotation, restPosition, restRotation);
    }

    /// <summary>
    /// A clip's sampler with the mover applied: poses the bound tracks, then carries the root where the mover has taken the ped
    /// since the clip's start, as the game does.
    /// </summary>
    /// <param name="size">How big the ped is (<see cref="Gta6TargetSkeleton.Size"/>), for its root's place. The pose to begin with is the standard body's.</param>
    public static void Sample(Gta6ClipMotion motion, IReadOnlyList<Gta6BoneTrack> tracks, float time,
        Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose, float size = 1)
    {
        Gta6ClipMatch.Sample(motion, tracks, time, pose);
        int position = Find(motion, 0, Gta6ClipDictionaryWriter.MoverTranslation), rotation = Find(motion, 0, Gta6ClipDictionaryWriter.MoverRotation);
        int rootTrack = Find(motion, RootId, Gta6ClipMatch.BoneRotation);
        int root = tracks.Where(track => track.Track == rootTrack).Select(track => track.Bone).DefaultIfEmpty(-1).First();
        if (root < 0)
            return;
        pose[root].Translation *= size;
        if (position < 0 || rotation < 0)
            return;
        var back = Quaternion.Conjugate(ToRotation(motion.Sample(rotation, 0)));
        var turn = Quaternion.Normalize(back * ToRotation(motion.Sample(rotation, time)));
        var travel = Vector3.Transform(ToPosition(motion.Sample(position, time)) - ToPosition(motion.Sample(position, 0)), back);
        ref var placed = ref pose[root];
        placed.Translation = travel + Vector3.Transform(placed.Translation, turn);
        placed.Rotation = Quaternion.Normalize(turn * placed.Rotation);
    }

    static int Find(Gta6ClipMotion motion, uint bone, uint type)
    {
        for (int i = 0; i < motion.Tracks.Count; i++)
            if (motion.Tracks[i].Track is var track && track.BoneId == bone && track.Type == type)
                return i;
        return -1;
    }

    // The turn about the vertical since the first frame, without jumps. A body turned over has none: it keeps the last one.
    static float[] Headings(Quaternion[] rotation)
    {
        var result = new float[rotation.Length];
        var back = Quaternion.Conjugate(rotation[0]);
        for (int f = 1; f < result.Length; f++)
        {
            result[f] = result[f - 1];
            if (Heading(rotation[f] * back) is { } angle)
                result[f] += MathF.IEEERemainder(angle - result[f - 1], 2 * MathF.PI);
        }
        return result;
    }

    /// <summary>How far a turn goes about the vertical, in radians; null for one that turns a body over.</summary>
    internal static float? Heading(Quaternion turned) => turned.Z * turned.Z + turned.W * turned.W < 0.1f ? null : 2 * MathF.Atan2(turned.Z, turned.W);

    /// <summary>Whether the ped itself goes a way with its clip. One that is shorter is the sway of its hips, and played in place.</summary>
    internal static bool Travels(Vector3 way) => Flat(way).Length() >= LeastTravel || MathF.Abs(way.Z) >= LeastTravel;

    /// <summary>What a body's turn does about the vertical. Less than <see cref="LeastTurn"/> is the sway of its hips.</summary>
    internal static Quaternion Turned(Quaternion turn)
    {
        float heading = MathF.IEEERemainder(Heading(turn) ?? 0, 2 * MathF.PI);
        return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Abs(heading) < LeastTurn ? 0 : heading);
    }

    /// <summary>
    /// The mover's place at a time, where the ped faces +Y: a metre over the ground for one that stands, none over a seat. The clips
    /// of peds that do something together give it from one point. A clip without a mover is played on the ground.
    /// </summary>
    internal static Gta6Placement Place(Gta6ClipMotion motion, float time) => new(
        Find(motion, 0, Gta6ClipDictionaryWriter.MoverTranslation) is >= 0 and var position ? ToPosition(motion.Sample(position, time)) : Vector3.UnitZ,
        Find(motion, 0, Gta6ClipDictionaryWriter.MoverRotation) is >= 0 and var rotation ? ToRotation(motion.Sample(rotation, time)) : Quaternion.Identity);

    // A moving average that keeps the first and last values.
    static T[] Smooth<T>(T[] values, int half, Func<T, T, T> add, Func<T, float, T> scale)
    {
        var result = new T[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            int reach = Math.Min(half, Math.Min(i, values.Length - 1 - i));
            var sum = values[i];
            for (int k = 1; k <= reach; k++)
                sum = add(sum, add(values[i - k], values[i + k]));
            result[i] = scale(sum, 1f / (2 * reach + 1));
        }
        return result;
    }

    static Vector2 Flat(Vector3 v) => new(v.X, v.Y);

    static Vector2 Turn(Vector2 v, float angle)
    {
        var (sin, cos) = MathF.SinCos(angle);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    static Vector3 ToPosition(Vector4 v) => new(v.X, v.Y, v.Z);
    static Quaternion ToRotation(Vector4 v) => Quaternion.Normalize(new Quaternion(v.X, v.Y, v.Z, v.W));
}
