using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>The GTA VI skeleton an animation is retargeted onto: bone names, parents and rest pose relative to the parent.</summary>
public sealed record Gta6TargetSkeleton(string[] Bones, int[] Parents, Quaternion[] RestRotation, Vector3[] RestTranslation)
{
    /// <summary>A ped skeleton (parents before children), such as <see cref="Gta6Ped.ViewSkeleton"/>.</summary>
    public static Gta6TargetSkeleton From(Skeleton skeleton)
    {
        int count = skeleton.Bones.Count;
        var rotation = new Quaternion[count];
        var translation = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            if (!Matrix4x4.Decompose(skeleton.Bones[i].Local, out _, out rotation[i], out translation[i]))
                throw new InvalidDataException($"The skeleton bone {skeleton.Bones[i].Name} has no usable rest transform.");
            rotation[i] = Quaternion.Normalize(rotation[i]);
        }
        var target = new Gta6TargetSkeleton(skeleton.Bones.Select(b => b.Name).ToArray(), skeleton.Bones.Select(b => b.Parent).ToArray(), rotation, translation);
        if (Array.IndexOf(target.Bones, "SKEL_ROOT") < 0)
            throw new InvalidDataException("The target skeleton has no SKEL_ROOT.");
        return target;
    }
}

/// <summary>Retarget options: the output frame rate, root motion and the source's leading rest-pose frames.</summary>
public sealed record Gta6RetargetOptions(float FramesPerSecond = 30, bool InPlace = false, bool KeepRestFrames = false);

/// <summary>
/// Retargets a source animation onto a GTA VI skeleton the way the GTA-6-Webshooters converter does (retarget.py; GPL-3.0),
/// which plays in the game: each mapped GTA bone takes the source bone's world rotation change from its rest pose, on top
/// of GTA's own rest pose, after the bone directions (limbs) and palm planes (hands, fingers) of the two rest poses are
/// aligned; the root follows the source's pelvis, its travel scaled by the ratio of the two skeletons' leg lengths. Bones
/// the source does not drive keep their rest pose. The clip also gets the mover tracks the game's own clips carry.
/// </summary>
public static class Gta6AnimationRetarget
{
    static readonly uint Rotation = GtaHash.Joaat("boneRotation"), Translation = GtaHash.Joaat("boneTranslation");
    static readonly (uint Type, int Format, Vector4 Value)[] MoverTracks =
    [
        (Gta6ClipDictionaryWriter.MoverTranslation, Gta6AnimationTrack.Vector3Format, new Vector4(0, 0, 1, 0)),
        (Gta6ClipDictionaryWriter.MoverRotation, Gta6AnimationTrack.QuaternionFormat, new Vector4(0, 0, 0, 1)),
        (0xBD8D191D, Gta6AnimationTrack.QuaternionFormat, new Vector4(0, 0, 0, 1)),
        (0x60D0644C, Gta6AnimationTrack.FloatFormat, Vector4.Zero),
    ];

    /// <summary>The retargeted clip, and how many source bones were matched.</summary>
    public static (Gta6ClipSource Clip, int Mapped, string[] Unmapped) Run(Gta6AnimationSource source, Gta6TargetSkeleton target, string clipName,
        Gta6RetargetOptions? options = null)
    {
        options ??= new Gta6RetargetOptions();
        var canonical = Gta6AnimationBoneMap.Map(source.Bones, source.Parents);
        var sn = new Dictionary<string, int>();
        foreach (var (bone, name) in canonical.OrderBy(pair => pair.Key))
            sn.TryAdd(name, bone);
        if (!sn.ContainsKey("pelvis"))
            throw new InvalidDataException($"No pelvis / hips bone was recognised in '{source.Name}' (bones: {string.Join(", ", source.Bones.Take(12))}...).");
        var (SW, SP, sw, spp) = source.World(options.FramesPerSecond);
        if (!options.KeepRestFrames)
            (sw, spp) = TrimRest(sn, SW, sw, spp);
        int frames = sw.Length;

        var names = target.Bones;
        var par = target.Parents;
        var lr = target.RestRotation;
        var g = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
            g.TryAdd(names[i], i);
        var (W, P) = Forward(par, lr, target.RestTranslation);

        var pairs = Gta6AnimationBoneMap.Pairs.Where(p => sn.ContainsKey(p.Source) && g.ContainsKey(p.Target)).ToList();
        var srcmap = new Dictionary<int, int>();
        var dst = new Dictionary<string, string>();
        foreach (var (s, d) in pairs)
        {
            srcmap[g[d]] = sn[s];
            dst.TryAdd(s, d);
        }
        Vector3 Gp(string n) => P[g[dst[n]]];
        Vector3 Sp(string n) => SP[sn[n]];
        bool HasPalm(string side) => new[] { $"index_01_{side}", $"pinky_01_{side}", $"middle_01_{side}", $"hand_{side}" }.All(dst.ContainsKey);
        Vector3 Palm(Func<string, Vector3> at, string side) =>
            Normalize(Vector3.Cross(at($"index_01_{side}") - at($"pinky_01_{side}"), at($"middle_01_{side}") - at($"hand_{side}")));
        var align = new Dictionary<int, Quaternion>();
        void Align(string b, string c, bool hand)
        {
            if (!dst.ContainsKey(b) || !dst.ContainsKey(c))
                return;
            var a = Normalize(Gp(c) - Gp(b));
            var t = Normalize(Sp(c) - Sp(b));
            string side = b[^1..];
            align[g[dst[b]]] = hand && HasPalm(side) ? Two(a, Palm(Gp, side), t, Palm(Sp, side)) : FromTo(a, t);
        }
        foreach (string s in (string[])["l", "r"])
        {
            foreach (var (b, c) in new[] { ("clavicle", "upperarm"), ("upperarm", "lowerarm"), ("lowerarm", "hand"), ("thigh", "calf"), ("calf", "foot"), ("foot", "ball") })
                Align($"{b}_{s}", $"{c}_{s}", false);
            Align($"hand_{s}", $"middle_01_{s}", true);
            foreach (string f in (string[])["thumb", "index", "middle", "ring", "pinky"])
            {
                if (f != "thumb")
                    Align($"{f}_metacarpal_{s}", $"{f}_01_{s}", true);
                Align($"{f}_01_{s}", $"{f}_02_{s}", true);
                Align($"{f}_02_{s}", $"{f}_03_{s}", true);
                if (dst.TryGetValue($"{f}_02_{s}", out var k) && dst.TryGetValue($"{f}_03_{s}", out var e) && align.TryGetValue(g[k], out var q))
                    align[g[e]] = q;
            }
        }

        // The facing turn: both rest poses' forward (up × their left-to-right hip axis) brought together about Z.
        var turn = Quaternion.Identity;
        if (sn.ContainsKey("thigh_l") && sn.ContainsKey("thigh_r") && g.ContainsKey("SKEL_L_Thigh") && g.ContainsKey("SKEL_R_Thigh"))
        {
            var a = Forward2D(SP[sn["thigh_r"]] - SP[sn["thigh_l"]]);
            var b = Forward2D(P[g["SKEL_R_Thigh"]] - P[g["SKEL_L_Thigh"]]);
            float angle = MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));
            turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        }
        float scale = 1;
        string[] leg = ["thigh_l", "calf_l", "foot_l"];
        if (leg.All(dst.ContainsKey))
        {
            float LegLength(Func<string, Vector3> at) => Vector3.Distance(at(leg[1]), at(leg[0])) + Vector3.Distance(at(leg[2]), at(leg[1]));
            float sourceLeg = LegLength(Sp);
            if (sourceLeg > 1e-6f)
                scale = LegLength(Gp) / sourceLeg;
        }

        int pel = sn["pelvis"];
        int root = g["SKEL_ROOT"];
        var tracks = new List<Gta6AnimationTrack>();
        var values = new List<Vector4[]>();
        var rootRotation = new Vector4[frames];
        var rootTranslation = new Vector4[frames];
        var local = new Vector4[names.Length][];
        var world = new Quaternion[names.Length];
        for (int f = 0; f < frames; f++)
        {
            Quaternion D(int s) => sw[f][s] * Quaternion.Conjugate(SW[s]);
            world[root] = Quaternion.Normalize(turn * D(pel) * W[root]);
            rootRotation[f] = ToVector(world[root]);
            var travel = Vector3.Transform((spp[f][pel] - SP[pel]) * scale, turn);
            rootTranslation[f] = new Vector4(P[root] + travel, 0);
            for (int i = 0; i < names.Length; i++)
            {
                if (i == root)
                    continue;
                int p = par[i];
                var pw = p >= 0 ? world[p] : Quaternion.Identity;
                if (srcmap.TryGetValue(i, out int s) && names[i] is not ("SKEL_Pelvis" or "SKEL_Spine_Root"))
                {
                    world[i] = Quaternion.Normalize(turn * D(s) * (align.TryGetValue(i, out var al) ? al : Quaternion.Identity) * W[i]);
                    (local[i] ??= new Vector4[frames])[f] = ToVector(Quaternion.Normalize(Quaternion.Conjugate(pw) * world[i]));
                }
                else
                    world[i] = Quaternion.Normalize(pw * lr[i]);
            }
        }
        if (options.InPlace)
        {
            var drift = rootTranslation[^1] - rootTranslation[0];
            for (int f = 0; f < frames; f++)
                rootTranslation[f] -= new Vector4(drift.X, drift.Y, 0, 0) * (f / (float)Math.Max(1, frames - 1));
        }

        tracks.Add(new Gta6AnimationTrack(GtaHash.Joaat(names[root]), Rotation, Gta6AnimationTrack.QuaternionFormat));
        values.Add(Continuous(rootRotation));
        tracks.Add(new Gta6AnimationTrack(GtaHash.Joaat(names[root]), Translation, Gta6AnimationTrack.Vector3Format));
        values.Add(rootTranslation);
        for (int i = 0; i < names.Length; i++)
        {
            if (i == root || !names[i].StartsWith("SKEL_", StringComparison.Ordinal))
                continue;
            tracks.Add(new Gta6AnimationTrack(GtaHash.Joaat(names[i]), Rotation, Gta6AnimationTrack.QuaternionFormat));
            values.Add(local[i] is { } v ? Continuous(v) : Enumerable.Repeat(ToVector(lr[i]), frames).ToArray());
        }
        foreach (var (type, format, value) in MoverTracks)
        {
            tracks.Add(new Gta6AnimationTrack(0, type, format));
            values.Add(Enumerable.Repeat(value, frames).ToArray());
        }
        string[] unmapped = source.Bones.Where((_, i) => !canonical.ContainsKey(i)).ToArray();
        return (new Gta6ClipSource(clipName, options.FramesPerSecond, tracks, values), pairs.Select(p => p.Source).Distinct().Count(), unmapped);
    }

    /// <summary>Drops the leading frames still in the rest pose (motion capture takes start with a calibration T pose).</summary>
    static (Quaternion[][], Vector3[][]) TrimRest(Dictionary<string, int> sn, Quaternion[] rest, Quaternion[][] rotation, Vector3[][] position)
    {
        var watch = new[] { "upperarm_l", "upperarm_r", "lowerarm_l" }.Where(sn.ContainsKey).Select(n => sn[n]).ToArray();
        if (watch.Length == 0)
            return (rotation, position);
        int skip = 0;
        while (skip < rotation.Length - 2 && watch.All(b => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(rotation[skip][b], rest[b])))) < 5 * MathF.PI / 180))
            skip++;
        return skip == 0 ? (rotation, position) : (rotation[skip..], position[skip..]);
    }

    internal static (Quaternion[] World, Vector3[] Position) Forward(int[] parents, Quaternion[] rotation, Vector3[] translation)
    {
        var world = new Quaternion[parents.Length];
        var position = new Vector3[parents.Length];
        for (int i = 0; i < parents.Length; i++)
        {
            int p = parents[i];
            world[i] = p < 0 ? rotation[i] : Quaternion.Normalize(world[p] * rotation[i]);
            position[i] = p < 0 ? translation[i] : position[p] + Vector3.Transform(translation[i], world[p]);
        }
        return (world, position);
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        var c = Vector3.Cross(a, b);
        float w = 1 + Vector3.Dot(a, b);
        return w > 1e-6f ? Quaternion.Normalize(new Quaternion(c, w)) : new Quaternion(1, 0, 0, 0);
    }

    // Brings direction a onto b, then turns about b so that a's side direction lands on b's.
    static Quaternion Two(Vector3 a, Vector3 aSide, Vector3 b, Vector3 bSide)
    {
        var q = FromTo(a, b);
        var n = Vector3.Transform(aSide, q);
        var p = Normalize(n - b * Vector3.Dot(n, b));
        var r = Normalize(bSide - b * Vector3.Dot(bSide, b));
        float t = MathF.Atan2(Vector3.Dot(Vector3.Cross(p, r), b), Vector3.Dot(p, r));
        return Quaternion.Normalize(new Quaternion(b * MathF.Sin(t / 2), MathF.Cos(t / 2)) * q);
    }

    static Vector2 Forward2D(Vector3 leftToRight)
    {
        var forward = Vector3.Cross(Vector3.UnitZ, leftToRight);
        var flat = new Vector2(forward.X, forward.Y);
        return flat.LengthSquared() > 1e-12f ? Vector2.Normalize(flat) : new Vector2(0, -1);
    }

    static Vector3 Normalize(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitZ;

    static Vector4 ToVector(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    static Vector4[] Continuous(Vector4[] quaternions)
    {
        for (int f = 1; f < quaternions.Length; f++)
            if (Vector4.Dot(quaternions[f], quaternions[f - 1]) < 0)
                quaternions[f] = -quaternions[f];
        return quaternions;
    }
}
