using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>The poses between a bone's keys, and the keys for poses that are given.</summary>
static class Gta6KeyCurve
{
    /// <summary>The pose at a frame between the key at <paramref name="index"/> and the next one.</summary>
    public static Gta6PoseKey Between(SortedList<int, Gta6PoseKey> track, int index, float frame)
    {
        var (from, to) = (track.Values[index], track.Values[index + 1]);
        float t = (frame - track.Keys[index]) / (track.Keys[index + 1] - track.Keys[index]);
        switch (from.Ease)
        {
            case Gta6KeyEase.Hold:
                return from;
            case Gta6KeyEase.Flow:
                return Flow(track, index, t);
            case Gta6KeyEase.Smooth:
                t = t * t * (3 - 2 * t);
                break;
        }
        return new Gta6PoseKey(Quaternion.Slerp(from.Rotation, to.Rotation, t), Vector3.Lerp(from.Offset, to.Offset, t), from.Ease);
    }

    // ------------------------------------------------------------------ flow

    // How fast a bone goes, per frame: its turn as axis times angle about its own axes, and its move.
    readonly record struct Speed(Vector3 Turn, Vector3 Move);

    // A Bézier curve that leaves and reaches the two keys at the speeds the bone goes through them.
    static Gta6PoseKey Flow(SortedList<int, Gta6PoseKey> track, int index, float t)
    {
        var (from, to) = (track.Values[index], track.Values[index + 1]);
        var (leaving, reaching) = (Through(track, index), Through(track, index + 1));
        float third = (track.Keys[index + 1] - track.Keys[index]) / 3f;
        return new Gta6PoseKey(
            Quaternion.Normalize(Curve(Quaternion.Slerp, from.Rotation, from.Rotation * Turn(leaving.Turn * third), to.Rotation * Turn(-reaching.Turn * third), to.Rotation, t)),
            Curve(Vector3.Lerp, from.Offset, from.Offset + leaving.Move * third, to.Offset - reaching.Move * third, to.Offset, t), Gta6KeyEase.Flow);
    }

    static T Curve<T>(Func<T, T, float, T> mix, T a, T b, T c, T d, float t)
    {
        var middle = mix(b, c, t);
        return mix(mix(mix(a, b, t), middle, t), mix(middle, mix(c, d, t), t), t);
    }

    // The speed at a key that a flowing part starts or ends at: that of what is on its other side, so that there is no jolt.
    static Speed Through(SortedList<int, Gta6PoseKey> track, int index)
    {
        if (index == 0)
            return Mean(track, 0);
        var before = Mean(track, index - 1);
        if (index == track.Count - 1)
            return before;
        var after = Mean(track, index);
        switch (track.Values[index - 1].Ease, track.Values[index].Ease)
        {
            case (Gta6KeyEase.Flow, Gta6KeyEase.Flow):
                float left = track.Keys[index] - track.Keys[index - 1], right = track.Keys[index + 1] - track.Keys[index];
                return new Speed(Mixed(before.Turn, after.Turn, left, right), Mixed(before.Move, after.Move, left, right));
            case (Gta6KeyEase.Linear, _):
                return before;
            case (_, Gta6KeyEase.Linear):
                return after;
            default:
                return default;
        }
    }

    // The nearer key counts more. What stays still before or after a key does not swing past it.
    static Vector3 Mixed(Vector3 before, Vector3 after, float left, float right)
    {
        var speed = (before * right + after * left) / (left + right);
        float most = 3 * Math.Min(before.Length(), after.Length()), length = speed.Length();
        return length > most ? speed * (most / length) : speed;
    }

    // The mean speed from a key to the next.
    static Speed Mean(SortedList<int, Gta6PoseKey> track, int index)
    {
        var (from, to) = (track.Values[index], track.Values[index + 1]);
        float frames = track.Keys[index + 1] - track.Keys[index];
        return new Speed(AxisAngle(Quaternion.Conjugate(from.Rotation) * to.Rotation) / frames, (to.Offset - from.Offset) / frames);
    }

    // A turn as its axis times its angle, the short way round.
    static Vector3 AxisAngle(Quaternion turn)
    {
        var axis = new Vector3(turn.X, turn.Y, turn.Z) * (turn.W < 0 ? -1 : 1);
        float sine = axis.Length();
        return sine < 1e-6f ? axis * 2 : axis * (2 * MathF.Atan2(sine, MathF.Abs(turn.W)) / sine);
    }

    static Quaternion Turn(Vector3 axisAngle)
    {
        float angle = axisAngle.Length();
        return angle < 1e-6f ? Quaternion.Normalize(new Quaternion(axisAngle / 2, 1)) : Quaternion.CreateFromAxisAngle(axisAngle / angle, angle);
    }

    // ------------------------------------------------------------------ keys for a movement

    /// <summary>
    /// Keys for a movement given frame by frame, from 0 on, no more than it takes to stay near it: one where the movement is
    /// farthest from what the keys so far give, until it is nowhere farther than asked for. A single key when nothing moves.
    /// </summary>
    /// <param name="degrees">How far a turn may be off, in degrees.</param>
    /// <param name="metres">How far a place may be off.</param>
    public static SortedList<int, Gta6PoseKey> Fit(IReadOnlyList<Gta6PoseKey> frames, float degrees, float metres)
    {
        var track = new SortedList<int, Gta6PoseKey>();
        void Key(int frame) => track.Add(frame, frames[frame] with { Ease = Gta6KeyEase.Flow });
        float Off(Gta6PoseKey pose, int frame) => Math.Max(Degrees(pose.Rotation, frames[frame].Rotation) / degrees, Vector3.Distance(pose.Offset, frames[frame].Offset) / metres);
        Key(0);
        if (Enumerable.Range(1, frames.Count - 1).All(frame => Off(frames[0], frame) <= 1))
            return track;
        Key(frames.Count - 1);
        // For each key but the last, the frame up to the next one that is farthest off.
        var worst = new List<(int Frame, float Off)> { Worst(0) };
        while (true)
        {
            int part = Enumerable.Range(0, worst.Count).MaxBy(i => worst[i].Off);
            if (worst[part].Off <= 1)
                return track;
            Key(worst[part].Frame);
            worst.Insert(part, default);
            // The speed at the keys beside the new one has changed, and so has the way to the ones after them.
            for (int i = Math.Max(0, part - 1); i <= Math.Min(worst.Count - 1, part + 2); i++)
                worst[i] = Worst(i);
        }

        (int, float) Worst(int index)
        {
            var farthest = (Frame: 0, Off: 0f);
            for (int frame = track.Keys[index] + 1; frame < track.Keys[index + 1]; frame++)
                if (Off(Between(track, index, frame), frame) is var off && off > farthest.Off)
                    farthest = (frame, off);
            return farthest;
        }
    }

    // The angle between two poses.
    static float Degrees(Quaternion a, Quaternion b) => AxisAngle(Quaternion.Conjugate(a) * b).Length() * (180 / MathF.PI);
}
