using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A bone's pose in the source file's own terms: rotation, translation and scale relative to its parent.</summary>
public readonly record struct Gta6SourcePose(Quaternion Rotation, Vector3 Translation, Vector3 Scale)
{
    public static readonly Gta6SourcePose Identity = new(Quaternion.Identity, Vector3.Zero, Vector3.One);

    public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
}

/// <summary>
/// A skeletal animation read from an outside file (glTF, BVH, PSA, or anything Blender converts): its bone hierarchy, the
/// rest pose and the pose of every frame, all relative to the parent bone, at the file's own frame rate.
/// </summary>
/// <param name="YUp">The file's world is Y up (glTF, BVH); otherwise Z up as GTA's.</param>
public sealed record Gta6AnimationSource(string Name, string[] Bones, int[] Parents, Gta6SourcePose[] Rest, Gta6SourcePose[][] Frames,
    float FramesPerSecond, bool YUp)
{
    public int FrameCount => Frames.Length;

    /// <summary>
    /// The root is already half a turn from the rest pose, as in the game's clips. GTA V's are; other files' characters
    /// move the way they rest.
    /// </summary>
    public bool FacesForward { get; init; }

    /// <summary>
    /// The rest pose and every frame as world rotations and positions in GTA's frame (Z up), resampled to
    /// <paramref name="rate"/> frames per second. Parents come before their children.
    /// </summary>
    internal (Quaternion[] RestRotation, Vector3[] RestPosition, Quaternion[][] Rotation, Vector3[][] Position) World(float rate)
    {
        if (Frames.Length == 0)
            throw new InvalidDataException($"The animation '{Name}' has no frames.");
        var up = YUp ? new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1) : Matrix4x4.Identity;
        int bones = Bones.Length;
        var (restRotation, restPosition) = Pose(Rest, up);
        float duration = (Frames.Length - 1) / FramesPerSecond;
        int frames = Math.Max(2, (int)MathF.Round(duration * rate) + 1);
        var rotation = new Quaternion[frames][];
        var position = new Vector3[frames][];
        for (int f = 0; f < frames; f++)
        {
            float at = Math.Min(f / rate * FramesPerSecond, Frames.Length - 1);
            int a = (int)MathF.Floor(at), b = Math.Min(a + 1, Frames.Length - 1);
            float t = at - a;
            var blended = new Gta6SourcePose[bones];
            for (int i = 0; i < bones; i++)
            {
                var p = Frames[a][i];
                var q = Frames[b][i];
                blended[i] = new Gta6SourcePose(Quaternion.Slerp(p.Rotation, q.Rotation, t), Vector3.Lerp(p.Translation, q.Translation, t),
                    Vector3.Lerp(p.Scale, q.Scale, t));
            }
            (rotation[f], position[f]) = Pose(blended, up);
        }
        return (restRotation, restPosition, rotation, position);
    }

    (Quaternion[], Vector3[]) Pose(Gta6SourcePose[] local, Matrix4x4 up)
    {
        var world = new Matrix4x4[Bones.Length];
        var rotation = new Quaternion[Bones.Length];
        var position = new Vector3[Bones.Length];
        for (int i = 0; i < Bones.Length; i++)
        {
            world[i] = Parents[i] >= 0 ? local[i].Matrix * world[Parents[i]] : local[i].Matrix;
            var converted = world[i] * up;
            position[i] = converted.Translation;
            rotation[i] = Rotation(converted);
        }
        return (rotation, position);
    }

    // The rotation of a matrix that may carry scale (an armature at 0.01): its axes normalized.
    static Quaternion Rotation(Matrix4x4 m)
    {
        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = new Vector3(m.M21, m.M22, m.M23);
        y = Vector3.Normalize(y - Vector3.Dot(y, x) * x);
        var z = Vector3.Cross(x, y);
        var r = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
    }
}

/// <summary>
/// Maps a source skeleton's bones onto one set of names (the Unreal mannequin's, which the retarget's GTA VI pairing uses):
/// Mixamo, HumanIK / MotionBuilder (Rokoko), Unreal, 3ds Max Biped, CMU-style BVH, Blender rigs and GTA's own SKEL_ bones.
/// Torso and neck chains are spread over the five spine and two neck slots by their place in the hierarchy.
/// </summary>
public static class Gta6AnimationBoneMap
{
    /// <summary>The canonical names the retarget pairs with GTA VI bones (Unreal mannequin style), and those GTA bones.</summary>
    internal static IReadOnlyList<(string Source, string Target)> Pairs { get; } = BuildPairs();

    static List<(string, string)> BuildPairs()
    {
        var pairs = new List<(string, string)>
        {
            ("spine_01", "SKEL_Spine1"), ("spine_02", "SKEL_Spine2"), ("spine_03", "SKEL_Spine3"), ("spine_04", "SKEL_Spine4"),
            ("spine_05", "SKEL_Spine5"), ("spine_05", "SKEL_Spine6"), ("neck_01", "SKEL_Neck0"), ("neck_02", "SKEL_Neck2"),
            ("head", "SKEL_Head"), ("pelvis", "SKEL_Spine0"),
        };
        foreach (var (s, side) in new[] { ("l", "L"), ("r", "R") })
        {
            foreach (var (a, b) in new[] { ("clavicle_", "Clavicle"), ("upperarm_", "UpperArm"), ("lowerarm_", "Forearm"), ("hand_", "Hand"),
                ("thigh_", "Thigh"), ("calf_", "Calf"), ("foot_", "Foot"), ("ball_", "Toe0") })
                pairs.Add((a + s, $"SKEL_{side}_{b}"));
            for (int j = 1; j <= 3; j++)
                pairs.Add(($"thumb_0{j}_{s}", $"SKEL_{side}_Finger0{j - 1}"));
            foreach (var (f, n) in new[] { (1, "index"), (2, "middle"), (3, "ring"), (4, "pinky") })
            {
                pairs.Add(($"{n}_metacarpal_{s}", $"SKEL_{side}_Finger{f}0"));
                for (int j = 1; j <= 3; j++)
                    pairs.Add(($"{n}_0{j}_{s}", $"SKEL_{side}_Finger{f}{j}"));
            }
        }
        return pairs;
    }

    static readonly string[] Prefixes = ["mixamorig", "character1_", "character_", "bip001", "bip01", "def-", "org-", "mch-", "cc_base_", "rig_", "skel_", "jnt_", "b_"];
    static readonly string[] Limbs = ["clavicle", "upperarm", "lowerarm", "hand", "thigh", "calf", "foot", "ball"];

    /// <summary>The canonical name of every source bone it recognises, by bone index.</summary>
    public static Dictionary<int, string> Map(IReadOnlyList<string> names, IReadOnlyList<int> parents)
    {
        var map = new Dictionary<int, string>();
        var fingers = new Dictionary<(string Finger, string Side), List<(int Bone, int Order)>>();
        // GTA VI hands have metacarpals (SKEL_L_Finger10 .. Finger13); GTA V's start at the first knuckle (Finger10 .. 12).
        bool metacarpals = names.Any(n => n.EndsWith("3", StringComparison.Ordinal) && n.Contains("_Finger", StringComparison.OrdinalIgnoreCase)
            && n.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase) && !n.EndsWith("Finger03", StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < names.Count; i++)
        {
            if (Gta6Name(names[i], metacarpals) is { } gta)
            {
                map[i] = gta;
                continue;
            }
            var (core, side) = Split(names[i]);
            if (core.Length == 0)
                continue;
            if (side == null)
            {
                if (core is "hips" or "pelvis" or "hip" or "cog")
                    map.TryAdd(i, "pelvis");
                else if (core == "head")
                    map.TryAdd(i, "head");
                continue;
            }
            if (FingerOf(core) is { } finger)
            {
                if (!fingers.TryGetValue((finger.Name, side), out var list))
                    fingers[(finger.Name, side)] = list = [];
                list.Add((i, finger.Order));
                continue;
            }
            string? limb = core switch
            {
                "shoulder" or "clavicle" or "collar" or "collarbone" => "clavicle",
                "arm" or "upperarm" or "uparm" or "armupper" or "humerus" => "upperarm",
                "forearm" or "lowerarm" or "elbow" or "armlower" or "radius" => "lowerarm",
                "hand" or "wrist" or "palm" => "hand",
                "upleg" or "thigh" or "upperleg" or "legupper" or "hip" or "femur" => "thigh",
                "leg" or "calf" or "shin" or "lowerleg" or "knee" or "leglower" or "tibia" => "calf",
                "foot" or "ankle" => "foot",
                "toebase" or "toe" or "toes" or "ball" or "toe0" => "ball",
                _ => null,
            };
            if (limb != null && !map.ContainsValue($"{limb}_{side}"))
                map[i] = $"{limb}_{side}";
        }
        foreach (var ((finger, side), joints) in fingers)
        {
            // Leaf joints past the third (Mixamo's "...4" end sites) carry no rotation the game uses.
            var ordered = joints.OrderBy(j => j.Order).ThenBy(j => Depth(parents, j.Bone)).ToList();
            if (ordered.Count > 3 && !parents.Contains(ordered[^1].Bone))
                ordered.RemoveAt(ordered.Count - 1);
            bool metacarpal = finger != "thumb" && ordered.Count > 3;
            for (int k = 0; k < ordered.Count; k++)
            {
                int joint = metacarpal ? k : k + 1;
                if (joint == 0)
                    map[ordered[k].Bone] = $"{finger}_metacarpal_{side}";
                else if (joint <= 3)
                    map[ordered[k].Bone] = $"{finger}_0{joint}_{side}";
            }
        }
        MapChain(names, parents, map, "pelvis", IsSpine, ["spine_01", "spine_02", "spine_03", "spine_04", "spine_05"]);
        MapChain(names, parents, map, null, core => core.StartsWith("neck", StringComparison.Ordinal), ["neck_01", "neck_02"]);
        return map;
    }

    static bool IsSpine(string core) => core.StartsWith("spine", StringComparison.Ordinal) && core != "spineroot" || core is "chest" or "upperchest" or "lowerback"
        or "torso" or "abdomen" or "waist" or "ribcage";

    // The unsided bones of one chain (spine, neck), ordered root to tip, spread over the slots: three spine bones take slots
    // 1, 3 and 5, as the HumanIK-to-Unreal mapping does.
    static void MapChain(IReadOnlyList<string> names, IReadOnlyList<int> parents, Dictionary<int, string> map, string? below,
        Func<string, bool> member, string[] slots)
    {
        var chain = Enumerable.Range(0, names.Count).Where(i => !map.ContainsKey(i))
            .Where(i => Split(names[i]) is var (core, side) && side == null && member(core)).OrderBy(i => Depth(parents, i)).ToList();
        if (chain.Count == 0)
            return;
        int[] picks = chain.Count switch
        {
            1 => [slots.Length > 2 ? slots.Length / 2 : 0],
            _ when chain.Count >= slots.Length => Enumerable.Range(0, slots.Length).Select(j => j).ToArray(),
            _ => Enumerable.Range(0, chain.Count).Select(j => (int)MathF.Round(j * (slots.Length - 1) / (float)(chain.Count - 1))).ToArray(),
        };
        var used = chain.Count >= slots.Length
            ? Enumerable.Range(0, slots.Length).Select(j => chain[(int)MathF.Round(j * (chain.Count - 1) / (float)(slots.Length - 1))]).ToList()
            : chain;
        for (int k = 0; k < used.Count; k++)
            map[used[k]] = slots[picks[k]];
    }

    static int Depth(IReadOnlyList<int> parents, int bone)
    {
        int depth = 0;
        for (int p = parents[bone]; p >= 0 && depth < 1000; p = parents[p])
            depth++;
        return depth;
    }

    // A GTA skeleton's own limb, hand or head bone (SKEL_L_UpperArm, SKEL_R_Finger12, ...): its canonical name through the
    // pairs. Spine and neck bones are left to the chains, since GTA V has four spine bones and GTA VI seven. GTA V's fingers
    // (no metacarpal) shift by one joint.
    static string? Gta6Name(string name, bool metacarpals)
    {
        string bare = name.Contains(':') ? name[(name.LastIndexOf(':') + 1)..] : name;
        if (!bare.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase) || bare.StartsWith("SKEL_Spine", StringComparison.OrdinalIgnoreCase)
            || bare.StartsWith("SKEL_Neck", StringComparison.OrdinalIgnoreCase))
            return null;
        if (bare.Equals("SKEL_Pelvis", StringComparison.OrdinalIgnoreCase))
            return "pelvis";
        if (!metacarpals && bare.Length == "SKEL_L_Finger10".Length && bare[^2] is >= '1' and <= '4' && bare[^1] is >= '0' and <= '2'
            && bare.Contains("_Finger", StringComparison.OrdinalIgnoreCase))
            bare = bare[..^1] + (char)(bare[^1] + 1);
        var pair = Pairs.FirstOrDefault(p => p.Target.Equals(bare, StringComparison.OrdinalIgnoreCase) && p.Source != "pelvis");
        return pair.Source;
    }

    /// <summary>A name's core (prefixes, separators and the side removed, lower case) and its side ("l", "r" or none).</summary>
    internal static (string Core, string? Side) Split(string name)
    {
        string n = name.Contains(':') ? name[(name.LastIndexOf(':') + 1)..] : name;
        n = n.Trim().ToLowerInvariant().Replace('.', '_').Replace(' ', '_').Replace('-', '_');
        foreach (string prefix in Prefixes)
            if (n.StartsWith(prefix.Replace('-', '_'), StringComparison.Ordinal))
                n = n[prefix.Length..].TrimStart('_');
        string? side = null;
        foreach (var (token, s) in new[] { ("left", "l"), ("right", "r") })
            if (n.Contains(token, StringComparison.Ordinal))
            {
                side = s;
                n = n.Replace(token, "_", StringComparison.Ordinal);
            }
        if (side == null)
        {
            var parts = n.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
            int at = parts.FindIndex(p => p is "l" or "r");
            if (at >= 0)
            {
                side = parts[at];
                parts.RemoveAt(at);
            }
            else if (parts.Count > 0 && parts[0].Length > 1 && parts[0][0] is 'l' or 'r' && char.IsUpper(name.TrimStart().FirstOrDefault()) &&
                Limbs.Any(limb => parts[0][1..].StartsWith(limb[..3], StringComparison.Ordinal)))
            {
                side = parts[0][..1];
                parts[0] = parts[0][1..];
            }
            n = string.Join('_', parts);
        }
        return (new string(n.Where(char.IsLetterOrDigit).ToArray()), side);
    }

    static (string Name, int Order)? FingerOf(string core)
    {
        foreach (var (key, finger) in new[] { ("thumb", "thumb"), ("index", "index"), ("middle", "middle"), ("ring", "ring"), ("pinky", "pinky"), ("little", "pinky") })
        {
            int at = core.IndexOf(key, StringComparison.Ordinal);
            if (at < 0)
                continue;
            string rest = core[(at + key.Length)..].Replace("finger", "", StringComparison.Ordinal);
            if (rest.Contains("metacarpal", StringComparison.Ordinal))
                return (finger, 0);
            return int.TryParse(new string(rest.Where(char.IsDigit).ToArray()), out int number) ? (finger, number) : (finger, 1);
        }
        // 3ds Max Biped: Finger0 thumb, Finger1 index ... Finger4 pinky; Finger01 / Finger02 its next joints.
        if (core.StartsWith("finger", StringComparison.Ordinal) && core.Length > 6 && char.IsDigit(core[6]))
        {
            string[] names = ["thumb", "index", "middle", "ring", "pinky"];
            int finger = core[6] - '0';
            int joint = core.Length > 7 && char.IsDigit(core[7]) ? core[7] - '0' + 1 : 1;
            return finger < names.Length ? (names[finger], joint) : null;
        }
        return null;
    }
}
