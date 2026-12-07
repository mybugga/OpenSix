using System.Numerics;
using System.Text.RegularExpressions;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Moves a GTA V ped part onto a GTA VI body: its vertices from the GTA V skeleton's bind pose into the GTA VI body's, and
/// its skin weights from GTA V bones to the body's bones. Both games name the main bones alike (<c>SKEL_Pelvis</c>,
/// <c>SKEL_L_UpperArm</c> ...), but the bodies differ: GTA VI's spine has seven bones and three neck bones where GTA V has
/// four and one, its fingers one more joint (GTA V's first finger joint is GTA VI's second), its torso is shorter, its
/// hips higher and its arms held further forward. So each GTA V bone gets a transform from its bind pose to the matching
/// place on the GTA VI body (a move, a turn along the limb, a stretch along it), spine and neck weights are shared out over
/// GTA VI's spine and neck bones by height, and a bone GTA VI lacks hands its weight to its nearest ancestor that it has.
/// </summary>
public sealed class Gta6PedRetarget
{
    readonly struct Transform(Vector3 from, Vector3 to, Quaternion rotation, Vector3 axis, float stretch)
    {
        public Vector3 From { get; } = from;
        public Vector3 To { get; } = to;
        public Quaternion Rotation { get; } = rotation;
        public Vector3 Axis { get; } = axis;
        public float Stretch { get; } = stretch;

        public Vector3 Apply(Vector3 position)
        {
            var offset = position - From;
            offset += (Stretch - 1) * Vector3.Dot(offset, Axis) * Axis;
            return To + Vector3.Transform(offset, Rotation);
        }

        public static readonly Transform Identity = new(Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector3.UnitZ, 1);
    }

    // Where a GTA V bone's weight goes: one body bone, or shared over a chain of body bones by height.
    readonly record struct Binding(int Bone, int[]? Chain);

    readonly Skeleton source;
    readonly Gta6Skeleton body;
    readonly Transform[] transforms;
    readonly Binding[] bindings;
    readonly float[] heights;

    static readonly Regex Finger = new(@"^SKEL_([LR])_Finger([1-4])([0-2])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] Followers = ["RB_", "MH_", "IK_", "PH_", "FB_", "FACIAL_"];

    /// <param name="source">The GTA V skeleton the part is skinned to (its bind pose).</param>
    /// <param name="body">The GTA VI body skeleton the part will be worn on (e.g. <c>ambient_malebody</c>'s).</param>
    /// <param name="moveVertices">False keeps the vertices where they are and only maps the bones.</param>
    public Gta6PedRetarget(Skeleton source, Gta6Skeleton body, bool moveVertices = true)
    {
        this.source = source;
        this.body = body;
        var view = body.ToSkeleton();
        heights = [.. view.Bones.Select(bone => bone.Global.Translation.Z)];
        var bodyIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < body.Bones.Count; i++)
            if (body.Bones[i].Name.Length > 0)
                bodyIndex.TryAdd(body.Bones[i].Name, i);
        int BodyBone(string name) => bodyIndex.GetValueOrDefault(name, -1);
        Vector3 BodyPosition(int bone) => view.Bones[bone].Global.Translation;
        int SourceBone(string name) => source.Bones.FindIndex(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase));
        Vector3 SourcePosition(int bone) => source.Bones[bone].Global.Translation;

        // The body bone a GTA V bone stands for: the same name, or the next finger joint.
        int Counterpart(string name)
        {
            if (Finger.Match(name) is { Success: true } finger)
                return BodyBone($"SKEL_{finger.Groups[1].Value}_Finger{finger.Groups[2].Value}{int.Parse(finger.Groups[3].Value) + 1}");
            return BodyBone(name);
        }

        // GTA V's spine (root, Spine0-3, Neck_1) maps onto GTA VI's (root, Spine0-6, Neck0) by the fraction of its length.
        var sourceSpine = new List<int> { SourceBone("SKEL_Spine_Root") };
        for (int i = 0; SourceBone($"SKEL_Spine{i}") is >= 0 and var spine; i++)
            sourceSpine.Add(spine);
        sourceSpine.Add(SourceBone("SKEL_Neck_1"));
        var bodySpine = new List<int> { BodyBone("SKEL_Spine_Root") };
        for (int i = 0; BodyBone($"SKEL_Spine{i}") is >= 0 and var spine; i++)
            bodySpine.Add(spine);
        bodySpine.Add(BodyBone("SKEL_Neck0"));
        bool spineMaps = sourceSpine.Count > 2 && bodySpine.Count > 2 && !sourceSpine.Contains(-1) && !bodySpine.Contains(-1);
        var spineTarget = new Dictionary<int, Vector3>();
        if (spineMaps)
        {
            var from = sourceSpine.Select(SourcePosition).ToArray();
            var to = bodySpine.Select(BodyPosition).ToArray();
            float total = Length(from);
            float along = 0;
            for (int i = 0; i < from.Length; i++)
            {
                if (i > 0)
                    along += Vector3.Distance(from[i - 1], from[i]);
                spineTarget[sourceSpine[i]] = PointAlong(to, total > 0 ? along / total : 0);
            }
        }

        // Each bone's place on the body: the spine's by its fraction, others their counterpart's.
        Vector3? Target(int bone) => spineTarget.TryGetValue(bone, out var spine) ? spine
            : Counterpart(source.Bones[bone].Name) is >= 0 and var counterpart ? BodyPosition(counterpart) : null;

        // The bone each transform is measured along, and whether it turns to follow the limb (the trunk only moves and
        // stretches, so its shape stays upright).
        transforms = new Transform[source.Bones.Count];
        for (int bone = 0; bone < source.Bones.Count; bone++)
        {
            string name = source.Bones[bone].Name;
            int parent = source.Bones[bone].Parent;
            var inherited = parent >= 0 && parent < bone ? transforms[parent] : Transform.Identity;
            if (!moveVertices)
            {
                transforms[bone] = Transform.Identity;
                continue;
            }
            if (Followers.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) || Target(bone) is not { } target)
            {
                transforms[bone] = inherited;
                continue;
            }
            var origin = SourcePosition(bone);
            var (child, secondary, turns) = MainChild(name, candidate => SourceBone(candidate) >= 0);
            int childBone = child == null ? -1 : SourceBone(child);
            if (childBone < 0 || Target(childBone) is not { } childTarget)
            {
                // An end bone (toe, fingertip, head) moves with its parent's turn.
                transforms[bone] = new Transform(origin, target, turns || name.Contains("_Toe", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Finger", StringComparison.OrdinalIgnoreCase) ? inherited.Rotation : Quaternion.Identity, Vector3.UnitZ, 1);
                continue;
            }
            var fromDirection = SourcePosition(childBone) - origin;
            var toDirection = childTarget - target;
            float stretch = fromDirection.Length() > 1e-4f ? Math.Clamp(toDirection.Length() / fromDirection.Length(), 0.6f, 1.6f) : 1;
            var rotation = Quaternion.Identity;
            if (turns)
            {
                rotation = Align(fromDirection, toDirection);
                if (secondary is var (a, b) && SourceBone(a) is >= 0 and var aBone && SourceBone(b) is >= 0 and var bBone &&
                    Target(aBone) is { } aTarget && Target(bBone) is { } bTarget)
                    rotation = AlignFrames(fromDirection, SourcePosition(bBone) - SourcePosition(aBone), toDirection, bTarget - aTarget) ?? rotation;
            }
            transforms[bone] = new Transform(origin, target, rotation, Normalize(fromDirection), stretch);
        }

        // Skin weights: spine and neck shared over the body's chains by height; the rest by counterpart, else ancestor.
        int[] spineChain = [.. Enumerable.Range(0, 7).Select(i => BodyBone($"SKEL_Spine{i}")).Where(index => index >= 0)];
        int[] neckChain = [.. new[] { "SKEL_Neck0", "SKEL_Neck1", "SKEL_Neck2" }.Select(BodyBone).Where(index => index >= 0)];
        bindings = new Binding[source.Bones.Count];
        int root = BodyBone("SKEL_ROOT") is >= 0 and var found ? found : 0;
        for (int bone = 0; bone < source.Bones.Count; bone++)
        {
            string name = source.Bones[bone].Name;
            if (Regex.IsMatch(name, @"^SKEL_Spine\d$", RegexOptions.IgnoreCase) && spineChain.Length > 1)
                bindings[bone] = new Binding(spineChain[0], spineChain);
            else if ((name.Equals("SKEL_Neck_1", StringComparison.OrdinalIgnoreCase) || name.Equals("RB_Neck_1", StringComparison.OrdinalIgnoreCase))
                && neckChain.Length > 1)
                bindings[bone] = new Binding(neckChain[0], neckChain);
            else if (Counterpart(name) is >= 0 and var counterpart)
                bindings[bone] = new Binding(counterpart, null);
            else
            {
                int parent = source.Bones[bone].Parent;
                bindings[bone] = parent >= 0 && parent < bone ? bindings[parent] : new Binding(root, null);
            }
        }
    }

    /// <summary>The GTA V skeleton's bones.</summary>
    public Skeleton Source => source;

    /// <summary>The GTA VI body skeleton.</summary>
    public Gta6Skeleton Body => body;

    /// <summary>A GTA V vertex's position on the GTA VI body, from its GTA V skin weights (source bone indices).</summary>
    public Vector3 MapPosition(Vector3 position, ReadOnlySpan<(int Bone, float Weight)> influences)
    {
        var result = Vector3.Zero;
        float total = 0;
        foreach (var (bone, weight) in influences)
        {
            if (weight <= 0 || (uint)bone >= (uint)transforms.Length)
                continue;
            result += weight * transforms[bone].Apply(position);
            total += weight;
        }
        return total > 0 ? result / total : position;
    }

    /// <summary>A GTA V vertex's normal turned as <see cref="MapPosition"/> moves it.</summary>
    public Vector3 MapNormal(Vector3 normal, ReadOnlySpan<(int Bone, float Weight)> influences)
    {
        var result = Vector3.Zero;
        foreach (var (bone, weight) in influences)
            if (weight > 0 && (uint)bone < (uint)transforms.Length)
                result += weight * Vector3.Transform(normal, transforms[bone].Rotation);
        return result.LengthSquared() > 1e-12f ? Vector3.Normalize(result) : normal;
    }

    /// <summary>
    /// A vertex's skin weights on the body's bones (body bone index to weight), from its GTA V weights and its position on
    /// the body (<see cref="MapPosition"/>), which shares spine and neck weights by height.
    /// </summary>
    public void MapWeights(Vector3 mappedPosition, ReadOnlySpan<(int Bone, float Weight)> influences, Dictionary<int, float> output)
    {
        output.Clear();
        foreach (var (bone, weight) in influences)
        {
            if (weight <= 0 || (uint)bone >= (uint)bindings.Length)
                continue;
            var binding = bindings[bone];
            if (binding.Chain is not { } chain)
            {
                output[binding.Bone] = output.GetValueOrDefault(binding.Bone) + weight;
                continue;
            }
            float z = mappedPosition.Z;
            int last = chain.Length - 1;
            if (z <= heights[chain[0]] || z >= heights[chain[last]])
            {
                int end = z <= heights[chain[0]] ? chain[0] : chain[last];
                output[end] = output.GetValueOrDefault(end) + weight;
                continue;
            }
            for (int i = 0; i < last; i++)
            {
                float low = heights[chain[i]], high = heights[chain[i + 1]];
                if (z < low || z > high)
                    continue;
                float t = high > low ? (z - low) / (high - low) : 0;
                output[chain[i]] = output.GetValueOrDefault(chain[i]) + weight * (1 - t);
                output[chain[i + 1]] = output.GetValueOrDefault(chain[i + 1]) + weight * t;
                break;
            }
        }
    }

    // The child a bone's direction is measured to; for the hand also a second direction across the knuckles, so its turn
    // about the forearm follows too. Trunk bones (spine, neck, pelvis) do not turn.
    static (string? Child, (string, string)? Secondary, bool Turns) MainChild(string name, Func<string, bool> exists)
    {
        // The top spine bone measures to the neck.
        if (Regex.Match(name, @"^SKEL_Spine(\d)$", RegexOptions.IgnoreCase) is { Success: true } spine)
            return (exists($"SKEL_Spine{int.Parse(spine.Groups[1].Value) + 1}") ? $"SKEL_Spine{int.Parse(spine.Groups[1].Value) + 1}" : "SKEL_Neck_1", null, false);
        if (name.Equals("SKEL_Spine_Root", StringComparison.OrdinalIgnoreCase))
            return ("SKEL_Spine0", null, false);
        if (name.Equals("SKEL_Neck_1", StringComparison.OrdinalIgnoreCase))
            return ("SKEL_Head", null, false);
        if (Regex.Match(name, @"^SKEL_([LR])_(\w+)$", RegexOptions.IgnoreCase) is not { Success: true } limb)
            return (null, null, false);
        string side = limb.Groups[1].Value, part = limb.Groups[2].Value;
        string? child = part.ToLowerInvariant() switch
        {
            "thigh" => "Calf",
            "calf" => "Foot",
            "foot" => "Toe0",
            "clavicle" => "UpperArm",
            "upperarm" => "Forearm",
            "forearm" => "Hand",
            "hand" => "Finger20",
            _ => Regex.Match(part, @"^Finger(\d)([01])$") is { Success: true } finger ? $"Finger{finger.Groups[1].Value}{int.Parse(finger.Groups[2].Value) + 1}" : null,
        };
        var secondary = part.Equals("Hand", StringComparison.OrdinalIgnoreCase) ? ($"SKEL_{side}_Finger10", $"SKEL_{side}_Finger40") : ((string, string)?)null;
        return (child == null ? null : $"SKEL_{side}_{child}", secondary, true);
    }

    static Vector3 Normalize(Vector3 value) => value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : Vector3.UnitZ;

    static float Length(Vector3[] line)
    {
        float total = 0;
        for (int i = 1; i < line.Length; i++)
            total += Vector3.Distance(line[i - 1], line[i]);
        return total;
    }

    static Vector3 PointAlong(Vector3[] line, float fraction)
    {
        float target = Math.Clamp(fraction, 0, 1) * Length(line);
        for (int i = 1; i < line.Length; i++)
        {
            float segment = Vector3.Distance(line[i - 1], line[i]);
            if (target <= segment || i == line.Length - 1)
                return segment > 0 ? Vector3.Lerp(line[i - 1], line[i], Math.Min(1, target / segment)) : line[i];
            target -= segment;
        }
        return line[0];
    }

    // The shortest turn taking one direction to another.
    static Quaternion Align(Vector3 from, Vector3 to)
    {
        from = Normalize(from);
        to = Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1, 1);
        if (dot > 0.99999f)
            return Quaternion.Identity;
        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-10f)
            axis = MathF.Abs(from.X) < 0.9f ? Vector3.Cross(from, Vector3.UnitX) : Vector3.Cross(from, Vector3.UnitY);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }

    // The turn taking one frame (a main direction and a second one) to another; null when a frame is degenerate.
    static Quaternion? AlignFrames(Vector3 fromMain, Vector3 fromSecond, Vector3 toMain, Vector3 toSecond)
    {
        static Matrix4x4? Frame(Vector3 main, Vector3 second)
        {
            var x = Normalize(main);
            var z = Vector3.Cross(x, second);
            if (z.LengthSquared() < 1e-10f)
                return null;
            z = Vector3.Normalize(z);
            var y = Vector3.Cross(z, x);
            return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        }
        if (Frame(fromMain, fromSecond) is not { } from || Frame(toMain, toSecond) is not { } to)
            return null;
        // Row vectors: v * from^T gives frame coordinates, then * to gives the body's.
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(from) * to));
    }
}
