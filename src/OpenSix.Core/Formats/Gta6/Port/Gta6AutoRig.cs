using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A mesh to rig: its vertices (x, y, z in the model's own space, Blender's: Z up) and triangles (three vertex indices each).</summary>
public sealed record Gta6RigMesh(string Name, float[] Positions, int[] Triangles);

/// <summary>A bone the rigger made: its GTA V name, parent (null for the root) and joint, in the model's own space.</summary>
public sealed record Gta6RigJoint(string Name, string? Parent, Vector3 Head);

/// <summary>One mesh's skin: four bones (indices into the rig's bones) and their weights for each vertex.</summary>
public sealed record Gta6RigSkin(ushort[] Bones, float[] Weights);

/// <summary>What <see cref="Gta6AutoRig.Rig"/> made: the bones, each mesh's skin, and the markers it used (model space).</summary>
public sealed record Gta6AutoRigResult(IReadOnlyList<Gta6RigJoint> Bones, IReadOnlyList<Gta6RigSkin> Skins, IReadOnlyDictionary<string, Vector3> Markers);

/// <summary>
/// Gives a model without a usable skeleton one: GTA V's main bones (pelvis, spine, neck, head, arms, legs) placed from a few
/// markers on its body (chin, shoulders, elbows, wrists, groin, knees, ankles), found from its shape unless given, and
/// skin weights from how far each bone is from each point going through the body, so a hand beside a hip doesn't pull on
/// the hip. Ported from VicePeds' importer (src/rig.js, MIT, (c) 2026 FrosttysBots).
/// </summary>
/// <remarks>
/// Everything happens in "shares": the model stood upright, facing +Z with its left side on +X, scaled so it is 1 tall,
/// with the floor at y 0 and the middle of its body at x 0. The model's own space is Blender's (Z up, facing -Y), turned
/// first into a Y-up space (x, z, -y) that the shares are then worked out from.
/// </remarks>
public static class Gta6AutoRig
{
    /// <summary>The markers, as <see cref="Rig"/> takes and gives them. The sided ones exist twice: L.elbow and R.elbow.</summary>
    public static readonly IReadOnlyList<string> MarkerNames =
        ["chin", "L.shoulder", "R.shoulder", "L.elbow", "R.elbow", "L.wrist", "R.wrist", "groin", "L.knee", "R.knee", "L.ankle", "R.ankle"];

    // The skeleton: its names as the rig is worked out (VicePeds' own), their parents, and the GTA V names they take.
    static readonly (string Name, string? Parent)[] Bones =
    [
        ("Hips", null), ("Spine", "Hips"), ("Spine1", "Spine"), ("Spine2", "Spine1"), ("Neck", "Spine2"), ("Head", "Neck"),
        .. new[] { "Left", "Right" }.SelectMany(s => new (string, string?)[]
        {
            ($"{s}Shoulder", "Spine2"), ($"{s}Arm", $"{s}Shoulder"), ($"{s}ForeArm", $"{s}Arm"), ($"{s}Hand", $"{s}ForeArm"),
            ($"{s}UpLeg", "Hips"), ($"{s}Leg", $"{s}UpLeg"), ($"{s}Foot", $"{s}Leg"), ($"{s}ToeBase", $"{s}Foot"),
        }),
    ];

    static readonly Dictionary<string, string> GtavNames = new()
    {
        ["Hips"] = "SKEL_Pelvis", ["Spine"] = "SKEL_Spine0", ["Spine1"] = "SKEL_Spine1", ["Spine2"] = "SKEL_Spine2",
        ["Neck"] = "SKEL_Neck_1", ["Head"] = "SKEL_Head",
        ["LeftShoulder"] = "SKEL_L_Clavicle", ["LeftArm"] = "SKEL_L_UpperArm", ["LeftForeArm"] = "SKEL_L_Forearm", ["LeftHand"] = "SKEL_L_Hand",
        ["LeftUpLeg"] = "SKEL_L_Thigh", ["LeftLeg"] = "SKEL_L_Calf", ["LeftFoot"] = "SKEL_L_Foot", ["LeftToeBase"] = "SKEL_L_Toe0",
        ["RightShoulder"] = "SKEL_R_Clavicle", ["RightArm"] = "SKEL_R_UpperArm", ["RightForeArm"] = "SKEL_R_Forearm", ["RightHand"] = "SKEL_R_Hand",
        ["RightUpLeg"] = "SKEL_R_Thigh", ["RightLeg"] = "SKEL_R_Calf", ["RightFoot"] = "SKEL_R_Foot", ["RightToeBase"] = "SKEL_R_Toe0",
    };

    static readonly string[] Names = [.. Bones.Select(b => b.Name)];

    // How many bones apart two bones are along the skeleton.
    static readonly int[,] Steps = MakeSteps();

    static int[,] MakeSteps()
    {
        int n = Bones.Length;
        var parent = Bones.Select(b => b.Parent == null ? -1 : Array.IndexOf(Names, b.Parent)).ToArray();
        List<int> Up(int i)
        {
            var list = new List<int>();
            for (; i >= 0; i = parent[i])
                list.Add(i);
            return list;
        }
        var steps = new int[n, n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
            {
                var up = Up(a);
                var other = Up(b);
                int join = up.First(other.Contains);
                steps[a, b] = up.IndexOf(join) + other.IndexOf(join);
            }
        return steps;
    }

    /// <summary>
    /// Rigs <paramref name="meshes"/>. <paramref name="stiff"/>: pieces that mostly follow one bone follow only that one
    /// (robots, armour). <paramref name="markers"/>: marker places (model space) to use instead of the ones it finds.
    /// </summary>
    public static Gta6AutoRigResult Rig(IReadOnlyList<Gta6RigMesh> meshes, bool stiff = false, IReadOnlyDictionary<string, Vector3>? markers = null)
    {
        var body = Prepare(meshes);
        var guessed = GuessMarkers(body);
        if (markers != null)
            foreach (var (name, place) in markers)
            {
                if (!MarkerNames.Contains(name))
                    throw new ArgumentException($"There is no marker {name}: the markers are {string.Join(", ", MarkerNames)}.");
                guessed[name] = body.ToShare(ToYUp(place));
            }
        var (joints, seeds) = JointsFrom(guessed, body);
        var weights = CubeWeights(body.Solid, seeds);

        var rigBones = Bones.Select(b => new Gta6RigJoint(GtavNames[b.Name], b.Parent == null ? null : GtavNames[b.Parent],
            ToZUp(body.ToFile(joints[b.Name])))).ToList();
        var skins = new List<Gta6RigSkin>();
        int count = Names.Length;
        foreach (var part in body.Parts)
        {
            var all = VertexWeights(body, part, weights);
            SettlePieces(body, part, all, stiff);
            int vertices = part.Positions.Length / 3;
            var bones = new ushort[vertices * 4];
            var values = new float[vertices * 4];
            var order = new List<int>();
            for (int i = 0; i < vertices; i++)
            {
                order.Clear();
                for (int b = 0; b < count; b++)
                    if (all[i * count + b] > 0.004f)
                        order.Add(b);
                order.Sort((a, b) => all[i * count + b].CompareTo(all[i * count + a]));
                int top = Math.Min(4, order.Count);
                float sum = 0;
                for (int c = 0; c < top; c++)
                    sum += all[i * count + order[c]];
                if (sum <= 0)
                    sum = 1;
                for (int c = 0; c < top; c++)
                    (bones[i * 4 + c], values[i * 4 + c]) = ((ushort)order[c], all[i * count + order[c]] / sum);
            }
            skins.Add(new Gta6RigSkin(bones, values));
        }
        var placed = guessed.ToDictionary(m => m.Key, m => ToZUp(body.ToFile(m.Value)));
        return new Gta6AutoRigResult(rigBones, skins, placed);
    }

    static Vector3 ToYUp(Vector3 v) => new(v.X, v.Z, -v.Y);

    static Vector3 ToZUp(Vector3 v) => new(v.X, -v.Z, v.Y);

    static float Clamp(float x, float lo, float hi) => MathF.Max(lo, MathF.Min(hi, x));

    // JavaScript's Math.round (halves go up).
    static int Round(float x) => (int)MathF.Floor(x + 0.5f);

    static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * t;

    static Vector3 Normalized(Vector3 v) => v.Length() is > 0 and var length ? v / length : Vector3.Zero;

    static Vector3 WithY(Vector3 v, float y) => new(v.X, y, v.Z);

    // ------------------------------------------------------------------ the model's shape

    sealed class Part(float[] positions, int[] triangles)
    {
        public readonly float[] Positions = positions;
        public readonly int[] Triangles = triangles;
    }

    sealed class Body(List<Part> parts, Quaternion turn, Vector3 at, float height, Gta6RigSolid solid)
    {
        public readonly List<Part> Parts = parts;
        public readonly Quaternion Turn = turn;
        public readonly Vector3 At = at;
        public readonly float Height = height;
        public readonly Gta6RigSolid Solid = solid;
        public float Mid;

        public Vector3 ToShare(Vector3 file) => (Vector3.Transform(file, Turn) - At) / Height - new Vector3(Mid, 0, 0);

        public Vector3 ToFile(Vector3 share) => Vector3.Transform((share + new Vector3(Mid, 0, 0)) * Height + At, Quaternion.Inverse(Turn));
    }

    static Quaternion TurnX(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180);

    static Quaternion TurnY(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180);

    // a then b: three.js's a.premultiply(b).
    static Quaternion Then(Quaternion a, Quaternion b) => Quaternion.Concatenate(a, b);

    static (Vector3 Min, Vector3 Max) BoxOf(List<Part> parts, Quaternion turn)
    {
        var lo = new Vector3(float.PositiveInfinity);
        var hi = new Vector3(float.NegativeInfinity);
        foreach (var part in parts)
            for (int i = 0; i + 2 < part.Positions.Length; i += 3)
            {
                var v = Vector3.Transform(new Vector3(part.Positions[i], part.Positions[i + 1], part.Positions[i + 2]), turn);
                lo = Vector3.Min(lo, v);
                hi = Vector3.Max(hi, v);
            }
        return (lo, hi);
    }

    // The model ready to be rigged: its vertices, how it's turned, and its solid shape.
    static Body Prepare(IReadOnlyList<Gta6RigMesh> meshes)
    {
        var parts = new List<Part>();
        foreach (var mesh in meshes)
        {
            var pos = new float[mesh.Positions.Length];
            for (int i = 0; i + 2 < pos.Length; i += 3)
                (pos[i], pos[i + 1], pos[i + 2]) = (mesh.Positions[i], mesh.Positions[i + 2], -mesh.Positions[i + 1]);
            parts.Add(new Part(pos, mesh.Triangles));
        }
        if (!parts.Any(p => p.Positions.Length > 0))
            throw new InvalidDataException("The model has no vertices.");
        Body Settle(Quaternion q)
        {
            var body = Shape(parts, q);
            return FacesBack(body.Solid) ? Shape(parts, Then(q, TurnY(180))) : body;
        }
        var turn = Quaternion.Identity;
        var (lo, hi) = BoxOf(parts, turn);
        var size = hi - lo;
        // A standing person is thinnest from front to back. Thinnest from top to bottom: it lies on its back.
        if (size.Y < 0.6f * MathF.Min(size.X, size.Z))
        {
            turn = TurnX(-90);
            (lo, hi) = BoxOf(parts, turn);
            size = hi - lo;
        }
        if (size.Z > size.X * 1.15f)
            turn = Then(turn, TurnY(-90));
        return Settle(turn);
    }

    static Body Shape(List<Part> parts, Quaternion turn)
    {
        var (lo, hi) = BoxOf(parts, turn);
        float height = hi.Y - lo.Y;
        if (!(height > 0))
            throw new InvalidDataException("The model is flat.");
        var at = new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2);
        var shares = parts.Select(part =>
        {
            var output = new float[part.Positions.Length];
            for (int i = 0; i + 2 < output.Length; i += 3)
            {
                var v = (Vector3.Transform(new Vector3(part.Positions[i], part.Positions[i + 1], part.Positions[i + 2]), turn) - at) / height;
                (output[i], output[i + 1], output[i + 2]) = (v.X, v.Y, v.Z);
            }
            return (output, part.Triangles);
        }).ToList();
        var solid = new Gta6RigSolid(shares);
        var body = new Body(parts, turn, at, height, solid) { Mid = solid.MiddleX() };
        solid.Shift(-body.Mid);
        return body;
    }

    // The toes stick out to the front further than the heels do to the back.
    static bool FacesBack(Gta6RigSolid solid)
    {
        int n = 0;
        float sum = 0, lo = float.PositiveInfinity, hi = float.NegativeInfinity;
        for (int k = 0; k < solid.Count; k++)
        {
            var p = solid.Place(k);
            if (p.Y > 0.07f && p.Y < 0.11f && MathF.Abs(p.X) < 0.25f)
                (sum, n) = (sum + p.Z, n + 1);
            if (p.Y < 0.03f && MathF.Abs(p.X) < 0.25f)
                (lo, hi) = (MathF.Min(lo, p.Z), MathF.Max(hi, p.Z));
        }
        if (n == 0 || float.IsPositiveInfinity(lo))
            return false;
        float ankle = sum / n;
        return ankle - lo > (hi - ankle) * 1.25f;
    }

    // ------------------------------------------------------------------ where the markers probably go

    // Marker places read off the model's shape, for arms and legs that stand clear of the body. Where the shape doesn't say
    // (a long coat, arms against the sides), the GTA VI character's proportions.
    static Dictionary<string, Vector3> GuessMarkers(Body body)
    {
        var solid = body.Solid;
        float h = solid.H;
        var result = new Dictionary<string, Vector3>();

        // The groin: the top of the gap between the legs, seen from the front.
        int rows = (int)MathF.Ceiling(1 / h) + 3;
        var front = new Dictionary<int, HashSet<int>>();   // row -> the columns that have something in them
        for (int k = 0; k < solid.Count; k++)
        {
            var p = solid.Place(k);
            int j = (int)MathF.Floor(p.Y / h);
            if (!front.TryGetValue(j, out var row))
                front[j] = row = [];
            row.Add(Round(p.X / h));
        }
        int gap = 0, closed = 0;
        for (int j = Round(0.08f / h); j < rows * 0.62f; j++)
        {
            var row = front.GetValueOrDefault(j) ?? [];
            bool open = false;
            for (int c = -4; c <= 4 && !open; c++)
                if (!row.Contains(c))
                    open = new[] { 1, -1 }.All(s =>
                    {
                        for (int k = 1; k < 0.2f / h; k++)
                            if (row.Contains(c + s * k))
                                return true;
                        return false;
                    });
            if (open)
                (gap, closed) = (j, 0);
            else if (++closed > 4)
                break;
        }
        float seen = (gap + 1) * h;
        // Thighs and trousers touch below the groin, so on legs of the usual length it's a little over the gap.
        float groin = seen < 0.22f ? 0.465f : seen > 0.34f && seen < 0.465f ? seen + 0.75f * (0.465f - seen) : seen;
        float longLegs = groin / 0.475f;
        result["groin"] = new Vector3(0, groin, solid.Depth(0, groin + 0.02f));

        // The legs: what stands on the floor, up to the groin.
        var leg = new bool[solid.Count];
        var stack = new Stack<int>();
        for (int k = 0; k < solid.Count; k++)
        {
            var p = solid.Place(k);
            if (p.Y < 0.02f && MathF.Abs(p.X) < 0.3f)
            {
                leg[k] = true;
                stack.Push(k);
            }
        }
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            foreach (var (offset, _) in solid.Around)
            {
                int j = solid.Id[solid.Cell[i] + offset];
                if (j >= 0 && !leg[j] && solid.Place(j).Y < groin - 0.01f)
                {
                    leg[j] = true;
                    stack.Push(j);
                }
            }
        }
        Vector3? Slice(int s, float y0, float y1)
        {
            var c = Vector3.Zero;
            int n = 0;
            for (int k = 0; k < solid.Count; k++)
            {
                if (!leg[k])
                    continue;
                var p = solid.Place(k);
                if (p.X * s > 0 && p.Y > y0 && p.Y < y1)
                    (c, n) = (c + p, n + 1);
            }
            return n > 0 ? c / n : null;
        }
        float ankleY = 0.06f * Clamp(longLegs, 0.7f, 1.2f), hipY = groin + 0.055f * Clamp(longLegs, 0.7f, 1.2f);
        float kneeY = ankleY + 0.485f * (hipY - ankleY);
        foreach (var (side, s) in new[] { ("L", 1), ("R", -1) })
            foreach (var (id, y, x) in new[] { ("knee", kneeY, 0.07f), ("ankle", ankleY, 0.087f) })
                result[$"{side}.{id}"] = Slice(s, y - 0.015f, y + 0.015f) is { } c ? WithY(c, y) : new Vector3(s * x, y, solid.Depth(s * x, y));

        // The arms: their tip is the part of each side that's furthest from the chest, and they end where the body gets thick.
        float chest = groin + (1 - groin) * 0.47f;
        var reach = solid.Distances([new Vector3(0, chest, solid.Depth(0, chest))]);
        foreach (var (side, s) in new[] { ("L", 1), ("R", -1) })
        {
            var no = new bool[solid.Count];
            Arm? arm = null;
            // What's furthest may be a sword or the hem of a coat: then the next furthest, and so on.
            for (int tries = 0; tries < 7; tries++)
            {
                int tip = -1;
                for (int k = 0; k < solid.Count; k++)
                {
                    var p = solid.Place(k);
                    if (!leg[k] && !no[k] && p.X * s > 0.1f && p.Y > groin * 0.55f && float.IsFinite(reach[k]) && (tip < 0 || reach[k] > reach[tip]))
                        tip = k;
                }
                if (tip < 0)
                    break;
                var found = ArmFrom(solid, tip, s, chest);
                if (found != null && (arm == null || found.Off < arm.Off))
                    arm = found;
                if (arm != null && arm.Off < 0.07f)
                    break;
                var near = solid.Distances([solid.Place(tip)], 0.1f);
                for (int i = 0; i < near.Length; i++)
                    if (float.IsFinite(near[i]))
                        no[i] = true;
            }
            if (arm != null)
                (result[$"{side}.shoulder"], result[$"{side}.elbow"], result[$"{side}.wrist"]) = (arm.Shoulder, arm.Elbow, arm.Wrist);
            else
                foreach (var (id, x, y) in new[] { ("shoulder", 0.102f, 0.801f), ("elbow", 0.224f, 0.694f), ("wrist", 0.307f, 0.612f) })
                    result[$"{side}.{id}"] = new Vector3(s * x, groin + (y - 0.475f) * (1 - groin) / 0.525f, 0);
        }
        // Arms are equally long: when one side's guess is off, it follows the other.
        float Length(string side) => Vector3.Distance(result[$"{side}.shoulder"], result[$"{side}.elbow"]) + Vector3.Distance(result[$"{side}.elbow"], result[$"{side}.wrist"]);
        float l = Length("L"), r = Length("R");
        if (MathF.Abs(l - r) > 0.06f)
        {
            var (good, bad) = MathF.Abs(l - 0.3f) < MathF.Abs(r - 0.3f) ? ("L", "R") : ("R", "L");
            foreach (string id in new[] { "shoulder", "elbow", "wrist" })
            {
                var p = result[$"{good}.{id}"];
                result[$"{bad}.{id}"] = new Vector3(-p.X, p.Y, solid.Depth(-p.X, p.Y, p.Z));
            }
        }

        // The chin: above the neck, which is the narrowest part over the shoulders, where the face comes forward.
        float shoulder = (result["L.shoulder"].Y + result["R.shoulder"].Y) / 2;
        var width = new Dictionary<int, float>();
        var face = new Dictionary<int, float>();
        for (int k = 0; k < solid.Count; k++)
        {
            var p = solid.Place(k);
            int j = (int)MathF.Floor(p.Y / h);
            if (MathF.Abs(p.Z) < 1 && MathF.Abs(p.X) < 0.16f)
                width[j] = MathF.Max(width.GetValueOrDefault(j), MathF.Abs(p.X));
            if (MathF.Abs(p.X) < 0.02f)
                face[j] = MathF.Max(face.TryGetValue(j, out var f) ? f : float.NegativeInfinity, p.Z);
        }
        float Width(int j) => width.TryGetValue(j, out var w) ? w : 9;
        float Face(int j) => face.TryGetValue(j, out var f) ? f : float.NegativeInfinity;
        int from = (int)MathF.Ceiling((shoulder + 0.025f) / h), to = (int)MathF.Floor((shoulder + (1 - shoulder) * 0.62f) / h);
        int neck = from;
        for (int j = from; j <= to; j++)
            if (Width(j) < Width(neck) - 1e-6f)
                neck = j;
        float most = float.NegativeInfinity;
        for (int j = neck; j <= neck + 0.08f / h; j++)
            most = MathF.Max(most, Face(j));
        // No face at the neck's height: the chin stays there (a missing value compares false, as in the original).
        float faceAtNeck = face.TryGetValue(neck, out var atNeck) ? atNeck : float.NaN;
        int chin = neck;
        while (chin < neck + 0.08f / h && Face(chin) < faceAtNeck + 0.5f * (most - faceAtNeck))
            chin++;
        float usual = shoulder + (1 - shoulder) * 0.37f;
        float chinY = Clamp(chin * h, usual - 0.05f, usual + 0.05f);
        result["chin"] = new Vector3(0, chinY, solid.Depth(0, chinY));
        return result;
    }

    sealed record Arm(Vector3 Shoulder, Vector3 Elbow, Vector3 Wrist, float Off);

    sealed class Band
    {
        public int N;
        public Vector3 P;
    }

    // Follows an arm from the tip of its hand back to the shoulder.
    static Arm? ArmFrom(Gta6RigSolid solid, int tip, int s, float chest)
    {
        var back = solid.Distances([solid.Place(tip)], 0.62f);
        const float Wide = 0.012f;
        var bands = new List<Band?>();
        for (int k = 0; k < solid.Count; k++)
        {
            var p = solid.Place(k);
            if (!float.IsFinite(back[k]) || p.X * s < 0)
                continue;
            int index = (int)MathF.Floor(back[k] / Wide);
            while (bands.Count <= index)
                bands.Add(null);
            var band = bands[index] ??= new Band();
            band.N++;
            band.P += p;
        }
        foreach (var band in bands)
            if (band != null)
                band.P /= band.N;
        // The forearm's thickness, and the first place past the elbow that's much thicker: the armpit.
        var sizes = bands.Skip(Round(0.11f / Wide)).Take(Round(0.25f / Wide) - Round(0.11f / Wide)).OfType<Band>().Select(b => b.N).Order().ToList();
        if (sizes.Count < 4)
            return null;
        int usual = sizes[sizes.Count >> 1];
        int end = -1;
        for (int i = Round(0.24f / Wide); i < bands.Count - 1 && end < 0; i++)
            if (bands[i] is { } a && bands[i + 1] is { } b && a.N > 2.6f * usual && b.N > 2.6f * usual)
                end = i;
        Vector3? Along(float d)
        {
            float f = d / Wide - 0.5f;
            int i = (int)Clamp(MathF.Floor(f), 0, bands.Count - 2);
            var a = i < bands.Count ? bands[i] : null;
            var b = (i + 1 < bands.Count ? bands[i + 1] : null) ?? a;
            return a == null ? null : Lerp(a.P, b!.P, Clamp(f - i, 0, 1));
        }
        // The joint is past the armpit, on in the direction of the upper arm.
        float armpit = end < 0 ? 0.34f : end * Wide;
        if (Along(armpit - 0.1f) is not { } p1 || Along(armpit - 0.025f) is not { } p2)
            return null;
        var dir = Normalized(p2 - p1);
        float more = 0.075f;
        while (more > 0 && (p2.X + dir.X * more) * s < 0.095f)
            more -= 0.005f;
        var shoulder = p2 + dir * more;
        float length = armpit - 0.025f + more;
        if (Along(length * 0.6f) is not { } elbow || Along(length * 0.255f) is not { } wrist)
            return null;
        if (MathF.Abs(shoulder.X) > MathF.Abs(wrist.X) + 0.05f || MathF.Abs(shoulder.X) > 0.26f || shoulder.Y < chest || shoulder.Y > chest + 0.22f)
            return null;
        return new Arm(shoulder, elbow, wrist, MathF.Abs(length - 0.4f) + (end < 0 ? 0.1f : 0));
    }

    // ------------------------------------------------------------------ bones

    // Every bone's joint, and seeds: points inside the part of the body it moves.
    static (Dictionary<string, Vector3> Joints, Dictionary<string, List<Vector3>> Seeds) JointsFrom(Dictionary<string, Vector3> markers, Body body)
    {
        var solid = body.Solid;
        var joints = new Dictionary<string, Vector3>();
        var seeds = new Dictionary<string, List<Vector3>>();
        var groin = markers["groin"];
        var chin = markers["chin"];
        float up = (markers["L.shoulder"].Y + markers["R.shoulder"].Y) / 2;
        float longLegs = Clamp(groin.Y / 0.475f, 0.5f, 1.3f);
        static List<Vector3> Line(Vector3 a, Vector3 b, int n = 12) => [.. Enumerable.Range(0, n + 1).Select(i => Lerp(a, b, (float)i / n))];

        float thighY = groin.Y + 0.055f * longLegs;
        var sides = new[] { ("Left", "L", 1), ("Right", "R", -1) };
        foreach (var (side, sh, s) in sides)
        {
            var knee = markers[$"{sh}.knee"];
            var ankle = markers[$"{sh}.ankle"];
            // The thigh goes up from the knee towards the middle, to over the thickest of the leg.
            float x = Clamp(0.73f * MathF.Abs(knee.X - groin.X), 0.035f, 0.1f) * s + groin.X;
            joints[$"{side}UpLeg"] = new Vector3(x, thighY, solid.Depth(x, thighY, groin.Z));
            joints[$"{side}Leg"] = knee;
            joints[$"{side}Foot"] = ankle;
            // The foot: its toes are what reaches furthest to the front, near the floor.
            float tip = ankle.Z + 0.1f * longLegs, heel = ankle.Z - 0.03f;
            bool toes = false, backs = false;
            float toeMost = float.NegativeInfinity, heelMost = float.PositiveInfinity;
            for (int k = 0; k < solid.Count; k++)
            {
                var p = solid.Place(k);
                if (p.Y < ankle.Y && MathF.Abs(p.X - ankle.X) < 0.06f && MathF.Abs(p.Z - ankle.Z) < 0.22f)
                {
                    if (p.Z > ankle.Z)
                        (toes, toeMost) = (true, MathF.Max(toeMost, p.Z));
                    else
                        (backs, heelMost) = (true, MathF.Min(heelMost, p.Z));
                }
            }
            if (toes)
                tip = toeMost;
            if (backs)
                heel = heelMost;
            float tx = 0;
            int tn = 0;
            for (int k = 0; k < solid.Count; k++)
            {
                var p = solid.Place(k);
                if (p.Y < ankle.Y && MathF.Abs(p.X - ankle.X) < 0.08f && p.Z > ankle.Z + 0.6f * (tip - ankle.Z) && p.Z <= tip)
                    (tx, tn) = (tx + p.X, tn + 1);
            }
            float low = MathF.Min(0.022f, ankle.Y * 0.5f);
            var end = new Vector3(tn > 0 ? tx / tn : ankle.X, low, tip);
            var ball = WithY(Lerp(ankle, end, 0.64f), low);
            joints[$"{side}ToeBase"] = ball;
            seeds[$"{side}UpLeg"] = Line(joints[$"{side}UpLeg"], knee);
            seeds[$"{side}Leg"] = Line(knee, ankle);
            seeds[$"{side}Foot"] = [.. Line(ankle, ball), .. Line(ankle, new Vector3(ankle.X, low, (heel + ankle.Z) / 2))];
            seeds[$"{side}ToeBase"] = Line(ball, Lerp(ball, end, 0.85f));
        }

        var hips = Lerp(joints["LeftUpLeg"], joints["RightUpLeg"], 0.5f);
        hips.Y = thighY + 0.035f * longLegs;
        hips.X = groin.X;
        hips.Z = solid.Depth(hips.X, hips.Y, groin.Z);
        float neckY = up + 0.5f * (chin.Y - up);
        var neck = new Vector3(chin.X * 0.6f + groin.X * 0.4f, neckY, solid.Depth(chin.X, neckY, chin.Z) - 0.005f);
        // The head turns about a point a little over the chin and behind the face.
        float headY = chin.Y + 0.035f * Clamp((1 - chin.Y) / 0.125f, 0.8f, 2);
        var head = new Vector3(chin.X, headY, solid.Depth(chin.X, headY, chin.Z) - 0.01f);
        joints["Hips"] = hips;
        joints["Neck"] = neck;
        joints["Head"] = head;
        Vector3 Spine(float f)
        {
            var p = Lerp(hips, neck, f);
            p.Z = p.Z + (solid.Depth(p.X, p.Y, p.Z) - p.Z) * 0.5f - 0.012f;
            return p;
        }
        joints["Spine"] = Spine(0.2f);
        joints["Spine1"] = Spine(0.45f);
        joints["Spine2"] = Spine(0.7f);

        float shoulderX = (MathF.Abs(markers["L.shoulder"].X - groin.X) + MathF.Abs(markers["R.shoulder"].X - groin.X)) / 2;
        // The body is a slab and not a stick: without this, the arms would pull on the ribs.
        List<Vector3> Slab(Vector3 a, Vector3 b, float half) => [.. Line(a, b, 6).SelectMany(p => new[] { -1f, -0.75f, -0.5f, -0.25f, 0, 0.25f, 0.5f, 0.75f, 1 }.Select(f =>
        {
            float x = p.X + f * half, z = solid.Depth(x, p.Y, p.Z);
            return new Vector3(x, p.Y, MathF.Abs(z - p.Z) < 0.08f ? z : p.Z);
        }))];
        float hipX = MathF.Abs(joints["LeftUpLeg"].X - joints["RightUpLeg"].X) / 2;
        seeds["Hips"] = Slab(new Vector3(hips.X, thighY + 0.012f, hips.Z), joints["Spine"], hipX * 1.1f);
        float waist = MathF.Max(hipX, shoulderX * 0.6f);
        seeds["Spine"] = Slab(joints["Spine"], joints["Spine1"], waist);
        seeds["Spine1"] = Slab(joints["Spine1"], joints["Spine2"], shoulderX * 0.68f);
        float top = MathF.Max(joints["Spine2"].Y + 0.01f, up - 0.035f);
        var topPoint = new Vector3(neck.X, top, neck.Z);
        seeds["Spine2"] = [.. Slab(joints["Spine2"], topPoint, shoulderX * 0.66f), .. Line(topPoint, neck, 4)];
        seeds["Neck"] = Line(neck, head)[..^2];
        var crown = new Vector3(head.X, head.Y + (1 - head.Y) * 0.75f, head.Z);
        var jaw = new Vector3(chin.X, chin.Y + 0.018f, solid.Depth(chin.X, chin.Y + 0.018f, chin.Z) + 0.03f);
        seeds["Head"] = [.. Line(head, crown), .. Line(head, jaw, 5)];

        foreach (var (side, sh, s) in sides)
        {
            var shoulder = markers[$"{sh}.shoulder"];
            var elbow = markers[$"{sh}.elbow"];
            var wrist = markers[$"{sh}.wrist"];
            var collar = new Vector3(neck.X + s * 0.13f * shoulderX, shoulder.Y + 0.004f, neck.Z + (shoulder.Z - neck.Z) * 0.3f);
            joints[$"{side}Shoulder"] = collar;
            joints[$"{side}Arm"] = shoulder;
            joints[$"{side}ForeArm"] = elbow;
            joints[$"{side}Hand"] = wrist;
            // The hand goes on from the forearm, as far as there is something.
            var dir = Normalized(wrist - elbow);
            float far = 0.04f;
            for (int k = 0; k < solid.Count; k++)
            {
                var q = solid.Place(k) - wrist;
                float t = Vector3.Dot(q, dir);
                if (t > far && t < 0.17f && (q - dir * t).Length() < 0.05f)
                    far = t;
            }
            seeds[$"{side}Shoulder"] = Line(Lerp(collar, shoulder, 0.25f), Lerp(collar, shoulder, 0.85f), 6);
            seeds[$"{side}Arm"] = Line(shoulder, elbow);
            seeds[$"{side}ForeArm"] = Line(elbow, wrist);
            seeds[$"{side}Hand"] = Line(wrist, wrist + dir * (far * 0.85f));
        }
        return (joints, seeds);
    }

    // ------------------------------------------------------------------ skin weights

    // Which bones move each cube, and how much.
    static float[][] CubeWeights(Gta6RigSolid solid, Dictionary<string, List<Vector3>> seeds)
    {
        int n = solid.Count, count = Names.Length;
        var fields = Names.AsParallel().AsOrdered().Select(b => solid.Distances(seeds[b])).ToArray();
        var weights = Names.Select(_ => new float[n]).ToArray();
        var lost = new List<int>();
        float least = solid.H;
        for (int k = 0; k < n; k++)
        {
            int near = -1;
            for (int b = 0; b < count; b++)
                if (fields[b][k] < (near < 0 ? float.PositiveInfinity : fields[near][k]))
                    near = b;
            if (near < 0)
            {
                lost.Add(k);
                continue;
            }
            // Twice as far, a sixteenth of the pull. Bones far along the skeleton have none, however close they are.
            float sum = 0, d0 = fields[near][k] + least;
            for (int b = 0; b < count; b++)
            {
                if (Steps[near, b] > 2 || !float.IsFinite(fields[b][k]))
                    continue;
                float w = MathF.Pow(d0 / (fields[b][k] + least), 4);
                if (w > 0.01f)
                    sum += weights[b][k] = w;
            }
            for (int b = 0; b < count; b++)
                weights[b][k] /= sum;
        }
        // Loose pieces that touch nothing (a hat, glasses, armour plates) follow the body nearest to them.
        if (lost.Count > 0)
            Adopt(solid, weights, lost);
        // Smooth out what's left of edges.
        int[] six = [solid.Step[0], -solid.Step[0], solid.Step[1], -solid.Step[1], solid.Step[2], -solid.Step[2]];
        for (int round = 0; round < 5; round++)
            weights = weights.AsParallel().AsOrdered().Select(w =>
            {
                var output = new float[n];
                for (int k = 0; k < n; k++)
                {
                    float sum = 2 * w[k];
                    int c = 2;
                    foreach (int o in six)
                    {
                        int j = solid.Id[solid.Cell[k] + o];
                        if (j >= 0)
                            (sum, c) = (sum + w[j], c + 1);
                    }
                    output[k] = sum / c;
                }
                return output;
            }).ToArray();
        return weights;
    }

    static void Adopt(Gta6RigSolid solid, float[][] weights, List<int> lost)
    {
        var isLost = new bool[solid.Count];
        foreach (int k in lost)
            isLost[k] = true;
        // Grow outwards from the body through the empty space, remembering where from.
        var from = new int[solid.Id.Length];
        Array.Fill(from, -1);
        var ring = new List<int>();
        for (int k = 0; k < solid.Count; k++)
            if (!isLost[k])
            {
                from[solid.Cell[k]] = k;
                ring.Add(solid.Cell[k]);
            }
        if (ring.Count == 0)
            throw new InvalidDataException("No part of the model is near the markers.");
        while (ring.Count > 0)
        {
            var next = new List<int>();
            foreach (int i in ring)
                foreach (var (offset, _) in solid.Around)
                {
                    int j = i + offset;
                    if (j < 0 || j >= from.Length || from[j] >= 0)
                        continue;
                    from[j] = from[i];
                    next.Add(j);
                }
            ring = next;
        }
        var done = new bool[solid.Count];
        foreach (int first in lost)
        {
            if (done[first])
                continue;
            var piece = new List<int> { first };
            done[first] = true;
            for (int q = 0; q < piece.Count; q++)
                foreach (var (offset, _) in solid.Around)
                {
                    int j = solid.Id[solid.Cell[piece[q]] + offset];
                    if (j >= 0 && !done[j])
                    {
                        done[j] = true;
                        piece.Add(j);
                    }
                }
            bool small = piece.Count < solid.Count * 0.04f;
            foreach (var w in weights)
            {
                // A small piece moves as one; a big one (a robe around everything) bends with what it covers.
                if (small)
                {
                    float sum = 0;
                    foreach (int k in piece)
                        sum += w[from[solid.Cell[k]]];
                    foreach (int k in piece)
                        w[k] = sum / piece.Count;
                }
                else
                {
                    var got = piece.Select(k => w[from[solid.Cell[k]]]).ToArray();
                    for (int i = 0; i < piece.Count; i++)
                        w[piece[i]] = got[i];
                }
            }
        }
    }

    // The weights of each vertex, read from the cubes around it. The same place gives the same weights, so seams stay shut.
    static float[] VertexWeights(Body body, Part part, float[][] weights)
    {
        var solid = body.Solid;
        float h = solid.H;
        var o = solid.Origin;
        int count = part.Positions.Length / 3, bones = Names.Length;
        var all = new float[count * bones];
        for (int i = 0; i < count; i++)
        {
            var v = body.ToShare(new Vector3(part.Positions[i * 3], part.Positions[i * 3 + 1], part.Positions[i * 3 + 2]));
            float fx = (v.X - o.X) / h - 0.5f, fy = (v.Y - o.Y) / h - 0.5f, fz = (v.Z - o.Z) / h - 0.5f;
            int x = (int)MathF.Floor(fx), y = (int)MathF.Floor(fy), z = (int)MathF.Floor(fz);
            float sum = 0;
            int at = i * bones;
            for (int c = 0; c < 8; c++)
            {
                int a = x + (c & 1), b = y + ((c >> 1) & 1), d = z + (c >> 2);
                if (a < 0 || b < 0 || d < 0 || a >= solid.Nx || b >= solid.Ny || d >= solid.Nz)
                    continue;
                int k = solid.Id[a + solid.Nx * (b + solid.Ny * d)];
                if (k < 0)
                    continue;
                float w = ((c & 1) != 0 ? fx - x : 1 - fx + x) * ((c & 2) != 0 ? fy - y : 1 - fy + y) * ((c & 4) != 0 ? fz - z : 1 - fz + z) + 1e-6f;
                sum += w;
                for (int m = 0; m < bones; m++)
                    all[at + m] += w * weights[m][k];
            }
            if (sum == 0)
            {
                int k = solid.Nearest(v, 0.5f);
                sum = 1;
                if (k >= 0)
                    for (int m = 0; m < bones; m++)
                        all[at + m] = weights[m][k];
            }
            for (int m = 0; m < bones; m++)
                all[at + m] /= sum;
        }
        return all;
    }

    // Pieces of the mesh that hang together, for parts that mustn't bend: each vertex's piece.
    static int[] PiecesOf(Part part)
    {
        var pos = part.Positions;
        int count = pos.Length / 3;
        var up = Enumerable.Range(0, count).ToArray();
        int Root(int i)
        {
            while (up[i] != i)
                i = up[i] = up[up[i]];
            return i;
        }
        var same = new Dictionary<(float, float, float), int>();
        for (int i = 0; i < count; i++)
        {
            var key = (pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
            if (same.TryGetValue(key, out int other))
                up[Root(i)] = Root(other);
            else
                same[key] = i;
        }
        var index = part.Triangles;
        for (int t = 0; t + 2 < index.Length; t += 3)
        {
            up[Root(index[t])] = Root(index[t + 1]);
            up[Root(index[t + 1])] = Root(index[t + 2]);
        }
        return [.. Enumerable.Range(0, count).Select(Root)];
    }

    sealed class Piece(int bones)
    {
        public readonly float[] Sum = new float[bones];
        public int N;
        public Vector3 Min = new(float.PositiveInfinity), Max = new(float.NegativeInfinity);
        public int Main;
        public bool Small, Stiff;
    }

    // Corrects the weights of the mesh's separate pieces. A small one never hangs between two limbs (a plate on the hip that
    // touches the forearm), and when stiff, small ones and those that mostly follow one bone don't bend at all.
    static void SettlePieces(Body body, Part part, float[] all, bool stiff)
    {
        int bones = Names.Length, count = part.Positions.Length / 3;
        var piece = PiecesOf(part);
        var pieces = new Dictionary<int, Piece>();
        for (int i = 0; i < count; i++)
        {
            if (!pieces.TryGetValue(piece[i], out var p))
                pieces[piece[i]] = p = new Piece(bones);
            p.N++;
            var v = new Vector3(part.Positions[i * 3], part.Positions[i * 3 + 1], part.Positions[i * 3 + 2]);
            (p.Min, p.Max) = (Vector3.Min(p.Min, v), Vector3.Max(p.Max, v));
            for (int b = 0; b < bones; b++)
                p.Sum[b] += all[i * bones + b];
        }
        foreach (var p in pieces.Values)
        {
            p.Main = 0;
            for (int b = 1; b < bones; b++)
                if (p.Sum[b] > p.Sum[p.Main])
                    p.Main = b;
            var size = p.Max - p.Min;
            p.Small = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < 0.28f * body.Height;
            p.Stiff = stiff && (p.Small || p.Sum[p.Main] > 0.5f * p.N);
        }
        for (int i = 0; i < count; i++)
        {
            var p = pieces[piece[i]];
            int at = i * bones;
            if (!p.Small && !p.Stiff)
                continue;
            float sum = 0;
            for (int b = 0; b < bones; b++)
            {
                if (p.Stiff ? b != p.Main : Steps[p.Main, b] > 2)
                    all[at + b] = 0;
                sum += all[at + b];
            }
            if (sum < 0.1f)
                all[at + p.Main] = 1;   // what's left is made to add up to 1 later
        }
    }
}
