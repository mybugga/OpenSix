using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>How a bone moves from a key to the next one.</summary>
public enum Gta6KeyEase { Smooth, Linear, Hold }

/// <summary>A bone's pose at a frame.</summary>
/// <param name="Rotation">The turn from the rest pose, about the bone's own axes.</param>
/// <param name="Offset">The root's move from its rest place in metres; zero for other bones.</param>
public sealed record Gta6PoseKey(Quaternion Rotation, Vector3 Offset = default, Gta6KeyEase Ease = Gta6KeyEase.Smooth)
{
    public static readonly Gta6PoseKey Rest = new(Quaternion.Identity);
}

/// <summary>A key's place: its bone and frame.</summary>
public readonly record struct Gta6KeyPlace(string Bone, int Frame);

/// <summary>
/// An animation made in the animation builder: keys for a ped's <c>SKEL_</c> bones, kept relative to the rest pose so that
/// the same project plays on Jason and on Lucia. It is saved as JSON (<c>.o6anim</c>) and made into a clip with
/// <see cref="ToClip"/>.
/// </summary>
public sealed class Gta6AnimationProject
{
    public const string Extension = ".o6anim";
    public const string RootBone = "SKEL_ROOT";
    public const int MostFrames = 18000;
    const int Version = 1;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly SortedDictionary<string, SortedList<int, Gta6PoseKey>> keys = new(StringComparer.Ordinal);
    int lastFrame = 60;
    float framesPerSecond = 30;

    public string Name { get; set; } = "my_animation";
    public bool Female { get; set; }
    public bool FootSteps { get; set; } = true;

    /// <summary>The clip dictionary the animation is installed as: one of its own, so that installing it leaves the others.</summary>
    public string DictionaryName => "builder_" + Gta6AnimationImporter.ClipName(Name);

    /// <summary>The last frame shown. Keys after it are kept, so that a clip made longer again has them.</summary>
    public int LastFrame
    {
        get => lastFrame;
        set => lastFrame = value is >= 1 and < MostFrames ? value : throw new ArgumentOutOfRangeException(nameof(value), $"A clip has 2 to {MostFrames} frames.");
    }

    public float FramesPerSecond
    {
        get => framesPerSecond;
        set => framesPerSecond = value is > 0 and <= 240 ? value : throw new ArgumentOutOfRangeException(nameof(value), "Frames per second must be between 1 and 240.");
    }

    public float Duration => LastFrame / FramesPerSecond;

    /// <summary>The bones that have keys, each with its keys by frame.</summary>
    public IReadOnlyDictionary<string, SortedList<int, Gta6PoseKey>> Keys => keys;

    public Gta6PoseKey? KeyAt(Gta6KeyPlace place) => keys.TryGetValue(place.Bone, out var track) ? track.GetValueOrDefault(place.Frame) : null;

    public void SetKey(Gta6KeyPlace place, Gta6PoseKey key)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(place.Frame, nameof(place));
        if (!keys.TryGetValue(place.Bone, out var track))
            keys[place.Bone] = track = [];
        track[place.Frame] = key with { Rotation = Quaternion.Normalize(key.Rotation) };
    }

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

    /// <summary>A bone's pose at a frame or between two; the rest pose for a bone without keys.</summary>
    public Gta6PoseKey Sample(string bone, float frame)
    {
        if (!keys.TryGetValue(bone, out var track) || track.Count == 0)
            return Gta6PoseKey.Rest;
        var frames = track.Keys;
        int next = 0;
        while (next < frames.Count && frames[next] <= frame)
            next++;
        if (next == 0)
            return track.Values[0];
        var from = track.Values[next - 1];
        if (next == frames.Count || from.Ease == Gta6KeyEase.Hold)
            return from;
        var to = track.Values[next];
        float t = (frame - frames[next - 1]) / (frames[next] - frames[next - 1]);
        if (from.Ease == Gta6KeyEase.Smooth)
            t = t * t * (3 - 2 * t);
        return new Gta6PoseKey(Quaternion.Slerp(from.Rotation, to.Rotation, t), Vector3.Lerp(from.Offset, to.Offset, t), from.Ease);
    }

    /// <summary>The pose of every keyed bone at a frame, to copy to another with <see cref="PastePose"/>.</summary>
    public IReadOnlyDictionary<string, Gta6PoseKey> CopyPose(int frame) => keys.Keys.ToDictionary(bone => bone, bone => Sample(bone, frame));

    public void PastePose(IReadOnlyDictionary<string, Gta6PoseKey> pose, int frame)
    {
        foreach (var (bone, key) in pose)
            SetKey(new Gta6KeyPlace(bone, frame), key);
    }

    /// <summary>The bones of a skeleton that a clip can turn.</summary>
    public static bool IsPosable(string bone) => bone.StartsWith("SKEL_", StringComparison.Ordinal);

    /// <summary>Writes the pose at a frame over a rest pose in local transforms, such as a viewer's.</summary>
    /// <param name="bones">The names of the pose's bones.</param>
    public void Pose(IReadOnlyList<string> bones, float frame, Span<(Vector3 Translation, Quaternion Rotation, Vector3 Scale)> pose)
    {
        for (int i = 0; i < bones.Count; i++)
        {
            if (!keys.ContainsKey(bones[i]) || !IsPosable(bones[i]))
                continue;
            var key = Sample(bones[i], frame);
            pose[i].Rotation = Quaternion.Normalize(pose[i].Rotation * key.Rotation);
            if (bones[i] == RootBone)
                pose[i].Translation += key.Offset;
        }
    }

    /// <summary>Every bone's rotation and position in model space at a frame.</summary>
    public (Quaternion[] Rotation, Vector3[] Position) Place(Gta6TargetSkeleton skeleton, float frame)
    {
        var pose = RestPose(skeleton);
        Pose(skeleton.Bones, frame, pose);
        return Gta6AnimationRetarget.Forward(skeleton.Parents, [.. pose.Select(bone => bone.Rotation)], [.. pose.Select(bone => bone.Translation)]);
    }

    /// <summary>
    /// The turn from rest that points a bone in a direction of model space, the shortest way from where it points at the
    /// frame. A bone points to the bones it carries.
    /// </summary>
    public Quaternion Aim(Gta6TargetSkeleton skeleton, string bone, int frame, Vector3 direction)
    {
        int index = Array.IndexOf(skeleton.Bones, bone);
        var (rotation, position) = Place(skeleton, frame);
        var carried = Enumerable.Range(0, position.Length).Where(i => skeleton.Parents[i] == index && IsPosable(skeleton.Bones[i])).Select(i => position[i] - position[index]).ToArray();
        var points = carried.Aggregate(Vector3.Zero, (sum, offset) => sum + offset);
        if (points.Length() < 0.01f * Math.Max(1, carried.Length))
            throw new ArgumentException($"{Gta6AnimationEdit.ShortName(bone)} points nowhere in particular: turn it instead.");
        points = Vector3.Normalize(points);
        var axis = Vector3.Cross(points, direction);
        float sine = axis.Length(), cosine = Vector3.Dot(points, direction);
        if (sine < 1e-5f)
            axis = Vector3.Cross(points, MathF.Abs(points.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Atan2(sine, cosine));
        // The turn is made in model space; the key's is made after the bone's rest rotation, in the bone's own.
        var world = rotation[index];
        return Quaternion.Normalize(Sample(bone, frame).Rotation * Quaternion.Conjugate(world) * turn * world);
    }

    static (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[] RestPose(Gta6TargetSkeleton skeleton) =>
        [.. skeleton.RestRotation.Zip(skeleton.RestTranslation, (rotation, translation) => (translation, rotation, Vector3.One))];

    /// <summary>The clip for a ped's skeleton: every frame posed, the root's travel given to the mover.</summary>
    public Gta6ClipSource ToClip(Gta6TargetSkeleton skeleton)
    {
        int frames = LastFrame + 1, root = skeleton.Root;
        var rootRotation = new Quaternion[frames];
        var rootPosition = new Vector3[frames];
        var local = new Quaternion[]?[skeleton.Bones.Length];
        for (int i = 0; i < local.Length; i++)
            if (i != root && keys.ContainsKey(skeleton.Bones[i]))
                local[i] = new Quaternion[frames];
        var rest = RestPose(skeleton);
        var pose = new (Vector3 Translation, Quaternion Rotation, Vector3 Scale)[rest.Length];
        for (int f = 0; f < frames; f++)
        {
            rest.CopyTo(pose, 0);
            Pose(skeleton.Bones, f, pose);
            rootRotation[f] = pose[root].Rotation;
            rootPosition[f] = pose[root].Translation;
            for (int i = 0; i < local.Length; i++)
                if (local[i] is { } track)
                    track[f] = pose[i].Rotation;
        }
        Gta6PedClip.FaceForward(rootRotation, rootPosition);
        var clip = Gta6PedClip.Create(Gta6AnimationImporter.ClipName(Name), FramesPerSecond, skeleton, rootRotation, rootPosition, local);
        return FootSteps ? clip with { Steps = Gta6FootSteps.Detect(clip, skeleton) } : clip;
    }

    public Gta6AnimationProject Clone()
    {
        var copy = new Gta6AnimationProject { Name = Name, Female = Female, FootSteps = FootSteps, LastFrame = LastFrame, FramesPerSecond = FramesPerSecond };
        foreach (var (bone, track) in keys)
            copy.keys[bone] = new SortedList<int, Gta6PoseKey>(track);
        return copy;
    }

    // ------------------------------------------------------------------ file

    sealed record SavedKey(int Frame, float[] Rotation, float[]? Offset, Gta6KeyEase Ease);
    sealed record SavedProject(int Version, string Name, bool Female, bool FootSteps, float FramesPerSecond, int LastFrame, Dictionary<string, SavedKey[]> Bones);

    public string Save() => JsonSerializer.Serialize(new SavedProject(Version, Name, Female, FootSteps, FramesPerSecond, LastFrame,
        keys.ToDictionary(item => item.Key, item => item.Value.Select(key => new SavedKey(key.Key,
            [key.Value.Rotation.X, key.Value.Rotation.Y, key.Value.Rotation.Z, key.Value.Rotation.W],
            key.Value.Offset == Vector3.Zero ? null : [key.Value.Offset.X, key.Value.Offset.Y, key.Value.Offset.Z], key.Value.Ease)).ToArray())), Json);

    public static Gta6AnimationProject Load(string text)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedProject>(text, Json);
            if (saved is not { Version: > 0, Name: not null, Bones: not null })
                throw new InvalidDataException("This is not an animation project.");
            if (saved.Version > Version)
                throw new InvalidDataException("This animation project was made with a newer OpenSix.");
            var project = new Gta6AnimationProject
            {
                Name = saved.Name, Female = saved.Female, FootSteps = saved.FootSteps, FramesPerSecond = saved.FramesPerSecond, LastFrame = saved.LastFrame,
            };
            foreach (var (bone, track) in saved.Bones)
                foreach (var key in track)
                    project.SetKey(new Gta6KeyPlace(bone, key.Frame), ReadKey(bone, key));
            return project;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NullReferenceException)
        {
            throw new InvalidDataException($"The animation project can't be read. {error.Message}", error);
        }
    }

    static Gta6PoseKey ReadKey(string bone, SavedKey key)
    {
        if (key.Rotation is not { Length: 4 } r || key.Offset is not (null or { Length: 3 }) || r.Concat(key.Offset ?? []).Any(v => !float.IsFinite(v)) ||
            new Vector4(r[0], r[1], r[2], r[3]).LengthSquared() < 1e-6f)
            throw new InvalidDataException($"The animation project's key for {bone} at frame {key.Frame} is damaged.");
        return new Gta6PoseKey(new Quaternion(r[0], r[1], r[2], r[3]), key.Offset is { } o ? new Vector3(o[0], o[1], o[2]) : default, key.Ease);
    }

    // ------------------------------------------------------------------ angles

    /// <summary>A rotation as degrees about X, then Y, then Z.</summary>
    public static Vector3 ToAngles(Quaternion q) => new Vector3(
        MathF.Atan2(2 * (q.W * q.X + q.Y * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y)),
        MathF.Asin(Math.Clamp(2 * (q.W * q.Y - q.Z * q.X), -1, 1)),
        MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z))) * (180 / MathF.PI);

    public static Quaternion FromAngles(Vector3 degrees)
    {
        var angles = degrees * (MathF.PI / 180);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X));
    }
}
