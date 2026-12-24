using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>What a <see cref="Gta6AnimationEdit"/> does.</summary>
public enum Gta6EditKind { Set, Key, Delete, Move, Copy }

/// <summary>The peds an animation is made on.</summary>
public enum Gta6PlayerPed { Jason, Lucia }

/// <summary>What an edit did, in words, and the key it is best seen at.</summary>
public sealed record Gta6EditResult(string Text, string? Bone = null, int? Frame = null);

/// <summary>
/// One change of an animation project as the command line gives it, alone or as JSON in a list: <c>set</c> changes the
/// settings, <c>key</c> poses a bone at a frame, <c>delete</c>, <c>move</c> and <c>copy</c> work on keys that exist.
/// </summary>
public sealed record Gta6AnimationEdit
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public required Gta6EditKind Op { get; init; }

    // set
    public string? Name { get; init; }
    public Gta6PlayerPed? Ped { get; init; }
    public int? LastFrame { get; init; }
    public float? Fps { get; init; }
    public bool? Footsteps { get; init; }

    // key
    public string? Bone { get; init; }
    public int? Frame { get; init; }

    /// <summary>The bone's turn from its rest pose: degrees about its own X, Y and Z axes.</summary>
    public float[]? Turn { get; init; }

    /// <summary>Degrees to turn the bone further about its own axes, from the pose it has at the frame.</summary>
    public float[]? TurnBy { get; init; }

    /// <summary>Where the bone is to point: up, down, left, right, forward, back (the ped's own), or a direction "x,y,z".</summary>
    public string? Aim { get; init; }

    /// <summary>The root's place from its rest place, in metres.</summary>
    public float[]? Place { get; init; }

    public Gta6KeyEase? Ease { get; init; }

    // delete, move, copy: the bones (all when none are given) and frames they take
    public string[]? Bones { get; init; }
    public int? From { get; init; }
    public int? To { get; init; }

    /// <summary>The frames to move keys by.</summary>
    public int? By { get; init; }

    public static IReadOnlyList<Gta6AnimationEdit> Read(string json)
    {
        var edits = JsonSerializer.Deserialize<Gta6AnimationEdit[]>(json, Json);
        return edits is { Length: > 0 } && !edits.Contains(null!) ? edits : throw new InvalidDataException("Give the edits as a JSON list: [{\"op\":\"key\",...}, ...].");
    }

    /// <summary>The project with every edit made. One that can't be made stops it, and says which it is.</summary>
    /// <param name="skeletons">The skeleton of Lucia (true) or Jason.</param>
    public static Gta6AnimationProject ApplyAll(Gta6AnimationProject project, IReadOnlyList<Gta6AnimationEdit> edits, Func<bool, Gta6TargetSkeleton> skeletons)
    {
        var edited = project.Clone();
        for (int i = 0; i < edits.Count; i++)
        {
            try
            {
                edits[i].Apply(edited, skeletons);
            }
            catch (ArgumentException error) when (edits.Count > 1)
            {
                throw new ArgumentException($"Edit {i + 1} of {edits.Count} ({JsonSerializer.Serialize(edits[i].Op, Json).Trim('"')}): {error.Message} Nothing was changed.", error);
            }
        }
        return edited;
    }

    public Gta6EditResult Apply(Gta6AnimationProject project, Func<bool, Gta6TargetSkeleton> skeletons)
    {
        switch (Op)
        {
            case Gta6EditKind.Set:
                return ApplySettings(project);
            case Gta6EditKind.Key:
                return ApplyKey(project, skeletons(project.Female));
            case Gta6EditKind.Copy:
            {
                int from = FrameOf(project, From, "from"), to = FrameOf(project, To, "to");
                var wanted = WantedBones(skeletons(project.Female));
                var pose = project.CopyPose(from).Where(item => wanted == null || wanted.Contains(item.Key)).ToDictionary();
                project.PastePose(pose, to);
                return new Gta6EditResult($"copied the pose of {pose.Count} bone(s) from frame {from} to {to}", null, to);
            }
        }
        var places = Places(project, skeletons(project.Female));
        if (Op == Gta6EditKind.Delete)
        {
            if (Bones == null && From == null && To == null)
                throw new ArgumentException("Say which keys to delete: bones, from and to.");
            project.RemoveKeys(places);
            return new Gta6EditResult($"deleted {places.Length} key(s)");
        }
        var moved = project.MoveKeys(places, By ?? throw new ArgumentException("Say how many frames to move the keys by."));
        return new Gta6EditResult($"moved {moved.Count} key(s)", moved.Count > 0 ? moved[0].Bone : null, moved.Count > 0 ? Math.Min(moved[0].Frame, project.LastFrame) : null);
    }

    Gta6EditResult ApplySettings(Gta6AnimationProject project)
    {
        if (Name != null)
            project.Name = Name.Trim() is { Length: > 0 } name ? name : throw new ArgumentException("The name is empty.");
        project.Female = Ped is { } ped ? ped == Gta6PlayerPed.Lucia : project.Female;
        project.LastFrame = LastFrame ?? project.LastFrame;
        project.FramesPerSecond = Fps ?? project.FramesPerSecond;
        project.FootSteps = Footsteps ?? project.FootSteps;
        return new Gta6EditResult("changed the settings");
    }

    Gta6EditResult ApplyKey(Gta6AnimationProject project, Gta6TargetSkeleton skeleton)
    {
        if (new object?[] { Turn, TurnBy, Aim }.Count(given => given != null) > 1)
            throw new ArgumentException("Give one of turn, turnBy and aim.");
        string bone = FindBone(skeleton, Bone ?? throw new ArgumentException("Say which bone to key."));
        int frame = FrameOf(project, Frame, "frame");
        var key = project.Sample(bone, frame);
        if (Turn != null)
            key = key with { Rotation = Gta6AnimationProject.FromAngles(ReadVector(Turn, "turn")) };
        else if (TurnBy != null)
            key = key with { Rotation = key.Rotation * Gta6AnimationProject.FromAngles(ReadVector(TurnBy, "turnBy")) };
        else if (Aim != null)
            key = key with { Rotation = project.Aim(skeleton, bone, frame, ReadDirection(Aim)) };
        if (Place != null)
            key = key with { Offset = bone == Gta6AnimationProject.RootBone ? ReadVector(Place, "place") : throw new ArgumentException("Only ROOT can be moved: other bones turn.") };
        project.SetKey(new Gta6KeyPlace(bone, frame), key with { Ease = Ease ?? key.Ease });
        return new Gta6EditResult($"posed {ShortName(bone)} at frame {frame}", bone, frame);
    }

    static int FrameOf(Gta6AnimationProject project, int? frame, string name) =>
        frame is not { } value ? throw new ArgumentException($"Give the frame ({name}).")
        : value >= 0 && value <= project.LastFrame ? value
        : throw new ArgumentException($"Frame {value} is not in the animation, which has frames 0 to {project.LastFrame}. Set a later last frame first.");

    HashSet<string>? WantedBones(Gta6TargetSkeleton skeleton) => Bones?.Select(name => FindBone(skeleton, name)).ToHashSet();

    Gta6KeyPlace[] Places(Gta6AnimationProject project, Gta6TargetSkeleton skeleton)
    {
        var wanted = WantedBones(skeleton);
        return [.. project.Keys.Where(track => wanted == null || wanted.Contains(track.Key)).SelectMany(track => track.Value.Keys
            .Where(frame => frame >= (From ?? 0) && frame <= (To ?? int.MaxValue)).Select(frame => new Gta6KeyPlace(track.Key, frame)))];
    }

    // ------------------------------------------------------------------ names and values

    /// <summary>A bone's name as people write it: without the prefix every one has.</summary>
    public static string ShortName(string bone) => bone.StartsWith("SKEL_", StringComparison.Ordinal) ? bone[5..] : bone;

    /// <summary>The bone meant by a name such as <c>SKEL_L_UpperArm</c>, <c>L_UpperArm</c> or <c>l upper arm</c>.</summary>
    public static string FindBone(Gta6TargetSkeleton skeleton, string name)
    {
        string wanted = Plain(name);
        var bones = skeleton.Bones.Where(Gta6AnimationProject.IsPosable).ToArray();
        if (bones.FirstOrDefault(bone => Plain(bone) == wanted) is { } found)
            return found;
        var near = bones.Where(bone => wanted.Length > 0 && Plain(bone).Contains(wanted, StringComparison.Ordinal)).Select(ShortName).ToArray();
        throw new ArgumentException($"There is no bone \"{name}\"." + (near.Length > 0 ? $" Did you mean {string.Join(", ", near.Take(8))}?" : " anim-bones lists them."));
    }

    static string Plain(string name)
    {
        string plain = name.Trim().Replace("_", "").Replace(" ", "").ToLowerInvariant();
        return plain.StartsWith("skel", StringComparison.Ordinal) ? plain[4..] : plain;
    }

    static Vector3 ReadVector(float[] values, string name) => values is { Length: 3 } && values.All(float.IsFinite)
        ? new Vector3(values[0], values[1], values[2]) : throw new ArgumentException($"{name} takes three numbers: x, y, z.");

    static Vector3 ReadDirection(string text)
    {
        // A ped faces -Y with Z up, so its left is +X.
        switch (text.Trim().ToLowerInvariant())
        {
            case "up": return Vector3.UnitZ;
            case "down": return -Vector3.UnitZ;
            case "left": return Vector3.UnitX;
            case "right": return -Vector3.UnitX;
            case "forward": return -Vector3.UnitY;
            case "back": return Vector3.UnitY;
        }
        var parts = text.Split(',');
        var direction = parts.Length == 3 && parts.All(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            ? ReadVector([.. parts.Select(part => float.Parse(part, NumberStyles.Float, CultureInfo.InvariantCulture))], "aim") : default;
        return direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction)
            : throw new ArgumentException($"\"{text}\" is not a direction: use up, down, left, right, forward, back, or x,y,z.");
    }
}
