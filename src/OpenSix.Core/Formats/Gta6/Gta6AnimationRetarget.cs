using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>The GTA VI skeleton an animation is retargeted onto: bone names, parents and rest pose relative to the parent.</summary>
public sealed record Gta6TargetSkeleton(string[] Bones, int[] Parents, Quaternion[] RestRotation, Vector3[] RestTranslation)
{
    /// <summary>
    /// How high a ped's origin is over what it stands on, in metres, when it has the size of the standard body: where the game plays a clip from
    /// that is given a point. What a ped is bigger or smaller than that comes on top of it.
    /// </summary>
    public const float StandardHeight = 0.973f;

    /// <summary>The index of <c>SKEL_ROOT</c>.</summary>
    public int Root { get; } = Array.IndexOf(Bones, "SKEL_ROOT");

    /// <summary>
    /// How big the ped is next to the standard body, which clips are made for. The game takes the places of a clip's bones that much farther
    /// apart for it, but not the way that the clip's mover goes.
    /// </summary>
    public float Size { get; private init; } = 1;

    /// <summary>How high the ped's origin is over what it stands on, in metres.</summary>
    public float Stands { get; private init; } = 1;

    IReadOnlyDictionary<string, Quaternion>? hanging;

    /// <summary>How the joints of the fingers are turned from rest where nothing poses them: as those of a hand that hangs by itself. At rest they are stiff and spread.</summary>
    public IReadOnlyDictionary<string, Quaternion> Hanging => hanging ??= Gta6HandPose.Find("relaxed").Turns(this);

    /// <summary>A bone's rotation relative to its parent where nothing poses it.</summary>
    public Quaternion Still(int bone) => Hanging.TryGetValue(Bones[bone], out var turn) ? Quaternion.Normalize(RestRotation[bone] * turn) : RestRotation[bone];

    /// <summary>The standard body's skeleton in the size of a ped.</summary>
    public Gta6TargetSkeleton Sized(float size) => this with { RestTranslation = [.. RestTranslation.Select(place => place * size)], Size = size, Stands = StandardHeight + size - 1 };

    /// <summary>A ped's skeleton in its size.</summary>
    public static Gta6TargetSkeleton From(Gta6Ped ped) => From(ped.ViewSkeleton).Sized(ped.Size);

    /// <summary>A ped skeleton (parents before children), such as <see cref="Gta6Ped.ViewSkeleton"/>.</summary>
    public static Gta6TargetSkeleton From(Skeleton skeleton) =>
        Of(skeleton) is { Root: >= 0 } target ? target : throw new InvalidDataException("The target skeleton has no SKEL_ROOT.");

    /// <summary>The skeleton of any model, such as a prop's with a lid or a car's with its doors.</summary>
    public static Gta6TargetSkeleton Of(Skeleton skeleton)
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
        return new Gta6TargetSkeleton(skeleton.Bones.Select(b => b.Name).ToArray(), skeleton.Bones.Select(b => b.Parent).ToArray(), rotation, translation);
    }

    /// <summary>The height of a body's lowest bone, of those that a clip can turn: a foot's as a rule.</summary>
    /// <param name="places">Where each of the skeleton's bones is.</param>
    internal float Lowest(Vector3[] places) => places.Where((_, bone) => Gta6ScenePed.IsPosable(Bones[bone])).Min(place => place.Z);

    /// <summary>Some bones and all that they carry.</summary>
    public IReadOnlySet<string> Carried(IEnumerable<string> bones)
    {
        var carried = bones.ToHashSet();
        // Parents stand before their children.
        for (int i = 0; i < Bones.Length; i++)
            if (Parents[i] is >= 0 and var parent && carried.Contains(Bones[parent]))
                carried.Add(Bones[i]);
        return carried;
    }
}

/// <summary>Retarget options: the output frame rate, root motion and the source's leading rest-pose frames.</summary>
public sealed record Gta6RetargetOptions(float FramesPerSecond = 30, bool InPlace = false, bool KeepRestFrames = false)
{
    /// <summary>What carries the clip through the world.</summary>
    public Gta6ClipTravel Travel { get; init; } = Gta6ClipTravel.Mover;

    /// <summary>Tags the clip where its feet come down (<see cref="Gta6FootSteps"/>).</summary>
    public bool FootSteps { get; init; }
}

/// <summary>
/// Retargets a source animation onto a GTA VI skeleton the way the GTA-6-Webshooters converter does (retarget.py; GPL-3.0),
/// which plays in the game: each mapped GTA bone takes the source bone's world rotation change from its rest pose, on top
/// of GTA's own rest pose, after the bone directions (limbs) and palm planes (hands, fingers) of the two rest poses are
/// aligned; the root follows the source's pelvis, its travel scaled by the ratio of the two skeletons' leg lengths. Bones
/// the source does not drive keep their rest pose. The clip gets the mover tracks the game's own clips carry
/// (<see cref="Gta6PedClip"/>), which take over the root's travel.
/// </summary>
public static class Gta6AnimationRetarget
{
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
        var g = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
            g.TryAdd(names[i], i);
        var (W, P) = Forward(par, target.RestRotation, target.RestTranslation);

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
        var rootRotation = new Quaternion[frames];
        var rootTranslation = new Vector3[frames];
        var local = new Quaternion[]?[names.Length];
        var world = new Quaternion[names.Length];
        for (int f = 0; f < frames; f++)
        {
            Quaternion D(int s) => sw[f][s] * Quaternion.Conjugate(SW[s]);
            world[root] = Quaternion.Normalize(turn * D(pel) * W[root]);
            rootRotation[f] = world[root];
            var travel = Vector3.Transform((spp[f][pel] - SP[pel]) * scale, turn);
            rootTranslation[f] = P[root] + travel;
            for (int i = 0; i < names.Length; i++)
            {
                if (i == root)
                    continue;
                int p = par[i];
                var pw = p >= 0 ? world[p] : Quaternion.Identity;
                if (srcmap.TryGetValue(i, out int s) && names[i] is not ("SKEL_Pelvis" or "SKEL_Spine_Root"))
                {
                    world[i] = Quaternion.Normalize(turn * D(s) * (align.TryGetValue(i, out var al) ? al : Quaternion.Identity) * W[i]);
                    (local[i] ??= new Quaternion[frames])[f] = Quaternion.Normalize(Quaternion.Conjugate(pw) * world[i]);
                }
                else
                    world[i] = Quaternion.Normalize(pw * target.Still(i));
            }
        }
        if (options.InPlace)
        {
            var drift = rootTranslation[^1] - rootTranslation[0];
            for (int f = 0; f < frames; f++)
                rootTranslation[f] -= new Vector3(drift.X, drift.Y, 0) * (f / (float)Math.Max(1, frames - 1));
        }

        if (!source.FacesForward)
            Gta6PedClip.FaceForward(rootRotation, rootTranslation);
        var clip = Gta6PedClip.Create(clipName, options.FramesPerSecond, target, rootRotation, rootTranslation, local, options.Travel);
        if (options.FootSteps)
            clip = clip with { Steps = Gta6FootSteps.Detect(clip, target) };
        string[] unmapped = source.Bones.Where((_, i) => !canonical.ContainsKey(i)).ToArray();
        return (clip, pairs.Select(p => p.Source).Distinct().Count(), unmapped);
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
}
