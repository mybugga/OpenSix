using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>How a bone moves from a key to the next one.</summary>
public enum Gta6KeyEase
{
    /// <summary>It starts gently and comes to a stop at the next key.</summary>
    Smooth,
    /// <summary>At one speed all the way.</summary>
    Linear,
    /// <summary>Not until the next key, then at once.</summary>
    Hold,
    /// <summary>Through the keys without stopping, as a body does that keeps moving.</summary>
    Flow,
}

/// <summary>A bone's or an object's pose at a frame.</summary>
/// <param name="Rotation">The turn from the rest pose, about the bone's own axes.</param>
/// <param name="Offset">The move from the rest place in metres, for a ped's root and for objects and their parts; zero for a ped's other bones.</param>
public sealed record Gta6PoseKey(Quaternion Rotation, Vector3 Offset = default, Gta6KeyEase Ease = Gta6KeyEase.Smooth)
{
    public static readonly Gta6PoseKey Rest = new(Quaternion.Identity);
}

/// <summary>A key's place: its bone (<see cref="Gta6SceneObject.Track"/> for an object as a whole) and frame.</summary>
public readonly record struct Gta6KeyPlace(string Bone, int Frame);

/// <summary>Keys by bone and frame, and the poses between them.</summary>
public abstract class Gta6KeyTracks
{
    readonly SortedDictionary<string, SortedList<int, Gta6PoseKey>> keys = new(StringComparer.Ordinal);

    /// <summary>The bones that have keys, each with its keys by frame.</summary>
    public IReadOnlyDictionary<string, SortedList<int, Gta6PoseKey>> Keys => keys;

    public Gta6PoseKey? KeyAt(Gta6KeyPlace place) => keys.TryGetValue(place.Bone, out var track) ? track.GetValueOrDefault(place.Frame) : null;

    public void SetKey(Gta6KeyPlace place, Gta6PoseKey key)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(place.Frame, nameof(place));
        if (!keys.TryGetValue(place.Bone, out var track))
            keys[place.Bone] = track = [];
        track[place.Frame] = key with { Rotation = Unit(key.Rotation) };
    }

    /// <summary>A rotation of length one. One that has it stays as it is, so that a saved project loads as the same.</summary>
    internal static Quaternion Unit(Quaternion turn) => MathF.Abs(turn.LengthSquared() - 1) < 1e-6f ? turn : Quaternion.Normalize(turn);

    public void RemoveKeys(IEnumerable<Gta6KeyPlace> places)
    {
        foreach (var place in places)
            if (keys.TryGetValue(place.Bone, out var track) && track.Remove(place.Frame) && track.Count == 0)
                keys.Remove(place.Bone);
    }

    /// <summary>
    /// Moves keys by a number of frames, together and no further than the clip's start; keys they land on are replaced.
    /// Returns where they are now.
    /// </summary>
    public IReadOnlyList<Gta6KeyPlace> MoveKeys(IEnumerable<Gta6KeyPlace> places, int by)
    {
        var moving = places.Distinct().Select(place => (Place: place, Key: KeyAt(place))).Where(item => item.Key != null).ToArray();
        if (moving.Length == 0)
            return [];
        by = Math.Max(by, -moving.Min(item => item.Place.Frame));
        RemoveKeys(moving.Select(item => item.Place));
        var moved = moving.Select(item => (Place: item.Place with { Frame = item.Place.Frame + by }, item.Key)).ToArray();
        foreach (var (place, key) in moved)
            SetKey(place, key!);
        return [.. moved.Select(item => item.Place)];
    }

    /// <summary>
    /// How far keys that are dragged by a number of frames go, all of them together: to the first or the last frame at most. Those
    /// after the last one, which an animation that was made shorter keeps, only come nearer.
    /// </summary>
    public static int MoveLimit(IReadOnlyCollection<Gta6KeyPlace> places, int by, int lastFrame) => places.Count == 0 ? 0
        : Math.Clamp(by, -places.Min(place => place.Frame), Math.Max(0, lastFrame - places.Max(place => place.Frame)));

    /// <summary>
    /// Has a bone come to a pose at an animation's end: over the last frames its keys give way to that. One that is there by then anyway,
    /// such as blades that have gone all the way round, keeps its keys.
    /// </summary>
    protected void End(string bone, int last, int frames, Gta6PoseKey pose)
    {
        const float Near = 1e-3f;
        int leaves = Math.Max(0, last - frames);
        var (first, leaving, end) = (Sample(bone, 0), Sample(bone, leaves), Sample(bone, last));
        var off = Quaternion.Conjugate(end.Rotation) * pose.Rotation;
        if (Vector3.Distance(end.Offset, pose.Offset) < Near && new Vector3(off.X, off.Y, off.Z).Length() < Near)
            return;
        Gta6KeyPlace[] given = [.. keys[bone].Keys.Where(frame => frame > leaves && frame <= last).Select(frame => new Gta6KeyPlace(bone, frame))];
        // One that has come to rest before stays so until then.
        if (given.Length == 0)
            SetKey(new Gta6KeyPlace(bone, leaves), leaving);
        SetKey(new Gta6KeyPlace(bone, 0), first);
        RemoveKeys(given);
        SetKey(new Gta6KeyPlace(bone, last), pose with { Ease = Gta6KeyEase.Flow });
    }

    /// <summary>What a bone has while it has no keys.</summary>
    public virtual Gta6PoseKey Rest(string bone) => Gta6PoseKey.Rest;

    /// <summary>A bone's pose at a frame or between two; the rest pose for a bone without keys.</summary>
    public Gta6PoseKey Sample(string bone, float frame)
    {
        if (!keys.TryGetValue(bone, out var track) || track.Count == 0)
            return Rest(bone);
        // The first key after the frame.
        int next = 0, end = track.Count;
        while (next < end)
        {
            int middle = (next + end) / 2;
            (next, end) = track.Keys[middle] <= frame ? (middle + 1, end) : (next, middle);
        }
        return next == 0 ? track.Values[0] : next == track.Count ? track.Values[next - 1] : Between(bone, track, next - 1, frame);
    }

    /// <summary>A bone's pose between the key at <paramref name="index"/> and the next one.</summary>
    protected virtual Gta6PoseKey Between(string bone, SortedList<int, Gta6PoseKey> track, int index, float frame) => Gta6KeyCurve.Between(track, index, frame);

    /// <summary>The pose of every keyed bone at a frame, to copy to another with <see cref="PastePose"/>.</summary>
    public virtual IReadOnlyDictionary<string, Gta6PoseKey> CopyPose(int frame) => keys.Keys.ToDictionary(bone => bone, bone => Sample(bone, frame));

    public void PastePose(IReadOnlyDictionary<string, Gta6PoseKey> pose, int frame)
    {
        foreach (var (bone, key) in pose)
            SetKey(new Gta6KeyPlace(bone, frame), key);
    }

    protected void CopyKeysTo(Gta6KeyTracks other)
    {
        foreach (var (bone, track) in keys)
            other.keys[bone] = new SortedList<int, Gta6PoseKey>(track);
    }
}
