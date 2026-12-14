using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A part of a GTA V vehicle as <c>Tools/Blender/export_vehicle.py</c> writes it: one mesh object's triangles of one
/// material, in the vehicle's space, moving with one bone.
/// </summary>
public sealed record Gta6VehiclePart(string Bone, string Object, string Material, string Shader, string Layer,
    Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int[] Indices, string? Kind = null)
{
    public const string Paint = "paint", Glass = "glass", Light = "light", Trim = "trim", Textured = "textured", Lens = "lens";

    /// <summary>
    /// What the part is drawn as: body paint, glass, lights, or anything else (trim); "textured" when the export baked its
    /// look into the model's colour map (its texture coordinates are the map's).
    /// </summary>
    public string Category
    {
        get
        {
            if (Kind is { Length: > 0 })
                return Kind;
            string shader = Shader.ToLowerInvariant();
            if (shader.StartsWith("vehicle_paint", StringComparison.Ordinal) || Layer is "PRIMARY" or "SECONDARY")
                return Paint;
            if (shader.Contains("glass", StringComparison.Ordinal))
                return Glass;
            if (shader.Contains("lightsemissive", StringComparison.Ordinal))
                return Light;
            return Trim;
        }
    }

    /// <summary>Reads the parts export_vehicle.py wrote to <paramref name="stem"/>.json and .bin.</summary>
    public static IReadOnlyList<Gta6VehiclePart> Load(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var blob = File.ReadAllBytes(stem + ".bin");
        var parts = new List<Gta6VehiclePart>();
        foreach (var part in json.RootElement.GetProperty("parts").EnumerateArray())
        {
            int vertices = part.GetProperty("vertices").GetInt32(), indices = part.GetProperty("indices").GetInt32();
            int at = part.GetProperty("at").GetInt32();
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var uvs = new Vector2[vertices];
            for (int v = 0; v < vertices; v++)
            {
                int vertexAt = at + v * 32;
                float F(int i) => BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(vertexAt + i * 4));
                positions[v] = new Vector3(F(0), F(1), F(2));
                normals[v] = new Vector3(F(3), F(4), F(5));
                uvs[v] = new Vector2(F(6), F(7));
            }
            var triangles = new int[indices];
            for (int i = 0; i < indices; i++)
                triangles[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(at + vertices * 32 + i * 4));
            parts.Add(new Gta6VehiclePart(part.GetProperty("bone").GetString()!, part.GetProperty("object").GetString()!,
                part.GetProperty("material").GetString()!, part.GetProperty("shader").GetString()!, part.GetProperty("layer").GetString()!,
                positions, normals, uvs, triangles, part.TryGetProperty("category", out var kind) ? kind.GetString() : null));
        }
        return parts;
    }

    /// <summary>The colour map export_vehicle.py baked (<c>&lt;stem&gt;_atlas.bgra</c>: u32 width, u32 height, BGRA rows), if any.</summary>
    public static (byte[] Bgra, int Width, int Height)? LoadAtlas(string stem)
    {
        string path = stem + "_atlas.bgra";
        if (!File.Exists(path))
            return null;
        var data = File.ReadAllBytes(path);
        int width = BinaryPrimitives.ReadInt32LittleEndian(data), height = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        return (data[8..], width, height);
    }
}

/// <summary>
/// The model's own textures for its "textured" parts: the baked colour map, embedded in the body with a flat normal map and
/// a plain specular map, under names of the model's own (<paramref name="Name"/>_atlas ...).
/// </summary>
public sealed record Gta6VehicleTextures(string Name, byte[] Bgra, int Width, int Height, int Skip = 0)
{
    // One box for this and its copies (made with a different Skip), so the map is encoded once.
    readonly Texture?[] atlas = new Texture?[1];

    /// <summary>
    /// The colour map, block compressed with its mips (encoded once for every body it goes into), without its
    /// <see cref="Skip"/> largest levels (the far bodies take a smaller one).
    /// </summary>
    internal Texture Atlas()
    {
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(Width, Height)) - 1);
        var full = atlas[0] ??= Imaging.TextureEncoder.Encode(Name.ToLowerInvariant() + "_atlas", Width, Height, Bgra, TextureFormat.DXT1, levels);
        int skip = Math.Clamp(Skip, 0, full.Levels - 1);
        if (skip == 0)
            return full;
        int width = Math.Max(1, Width >> skip), height = Math.Max(1, Height >> skip);
        return new Texture
        {
            Name = full.Name, Width = width, Height = height, Levels = full.Levels - skip, Format = full.Format,
            Stride = Texture.ComputeStride(full.Format, width), Data = full.Data[full.GetLevelOffset(skip)..],
        };
    }
}

public sealed record Gta6VehicleBodyResult(byte[] Data, ulong Flags, int Vertices, int Triangles, IReadOnlyList<string> Notes);

/// <summary>
/// Puts a GTA V vehicle's body into a GTA VI vehicle body resource (a donor's <c>&lt;name&gt;.zft</c>, <c>_hi</c> or
/// <c>_mid</c>): every level of detail of the donor gets the parts, each vertex moving with the donor's bone of the same
/// name (GTA VI vehicles keep GTA V's bone names), drawn with the donor's shader for its kind (paint, glass, lights,
/// trim). The donor's skeleton, shaders, textures and everything but its geometry stay.
/// </summary>
/// <remarks>
/// A vehicle body's models address the skeleton directly: a model whose bone count is the skeleton's has blend indices that
/// are bone indices, and a bit mask of the bones it uses at +28. Geometries are given another shader only when they share
/// that shader's vertex layout (the stream header lists the streams in the shader's input order).
/// </remarks>
public static class Gta6VehicleBody
{
    const int MaxVertices = 60000;
    // A meshlet keeps its first triangle in 16 bits: a geometry of more triangles drew wrong ones past it.
    const int MaxTriangles = 65535;
    const float NoLimit = 9998;
    const bool OwnRims = false;
    const long ChunkSize = 0x10000;

    /// <summary>
    /// The shader the donor draws each kind of part with, found from the bones its geometries move with. Body paint and trim
    /// only take shaders of the opaque pass (<paramref name="opaque"/>, when given).
    /// </summary>
    public static IReadOnlyDictionary<string, int> ShaderRoles(Gta6Drawable template, List<string>? notes = null, Func<int, bool>? opaque = null)
    {
        opaque ??= _ => true;
        var skeleton = template.Skeleton ?? throw new InvalidDataException("The donor body has no skeleton.");
        var lod = template.Model.Lods.First(geometries => geometries.Count > 0);
        var scores = new Dictionary<(string Role, int Shader), long>();
        foreach (var geometry in lod)
        {
            var bones = VertexBones(geometry);
            int triangles = geometry.Indices.Length / 3;
            foreach (var group in bones.GroupBy(bone => bone))
            {
                string name = group.Key >= 0 && group.Key < skeleton.Bones.Count ? skeleton.Bones[group.Key].Name.ToLowerInvariant() : "";
                string role = BoneRole(name);
                long share = (long)triangles * group.Count() / Math.Max(1, bones.Length);
                scores[(role, geometry.ShaderIndex)] = scores.GetValueOrDefault((role, geometry.ShaderIndex)) + share;
            }
        }
        int Best(string role, bool solid, params int[] except) => scores.Where(s => s.Key.Role == role && !except.Contains(s.Key.Shader) && (!solid || opaque(s.Key.Shader)))
            .OrderByDescending(s => s.Value).Select(s => s.Key.Shader).DefaultIfEmpty(-1).First();
        int paint = Best("panel", true);
        int glass = Best("glass", false, paint);
        int trim = Best("body", true, paint, glass);
        int light = Best("light", false, paint, glass, trim);
        int lens = Best("lens", false, paint, glass, trim);
        if (trim < 0)
            trim = Best("interior", true, paint, glass);
        var roles = new Dictionary<string, int>();
        if (paint >= 0) roles[Gta6VehiclePart.Paint] = paint;
        if (glass >= 0) roles[Gta6VehiclePart.Glass] = glass;
        if (trim >= 0) roles[Gta6VehiclePart.Trim] = trim;
        roles[Gta6VehiclePart.Light] = light >= 0 ? light : trim;
        if (lens >= 0) roles[Gta6VehiclePart.Lens] = lens;
        if (!roles.ContainsKey(Gta6VehiclePart.Paint) && trim >= 0) roles[Gta6VehiclePart.Paint] = trim;
        if (!roles.ContainsKey(Gta6VehiclePart.Glass) && trim >= 0) roles[Gta6VehiclePart.Glass] = trim;
        if (!roles.ContainsKey(Gta6VehiclePart.Lens) && roles.TryGetValue(Gta6VehiclePart.Glass, out int windows)) roles[Gta6VehiclePart.Lens] = windows;
        notes?.Add("Donor shaders: " + string.Join(", ", roles.Select(r => $"{r.Key} {r.Value} ({template.Shaders[r.Value].NameHash:X8})")));
        return roles;
    }

    static string BoneRole(string name)
    {
        if (IsWindowBone(name))
            return "glass";
        if (name.Contains("glass", StringComparison.Ordinal))
            return "lens";
        if (name.StartsWith("headlight", StringComparison.Ordinal) || name.StartsWith("taillight", StringComparison.Ordinal) || name.StartsWith("indicator", StringComparison.Ordinal)
            || name.StartsWith("brakelight", StringComparison.Ordinal) || name.StartsWith("reversinglight", StringComparison.Ordinal))
            return "light";
        if (name.StartsWith("door_", StringComparison.Ordinal) || name is "bonnet" or "boot")
            return "panel";
        if (name.StartsWith("seat_", StringComparison.Ordinal) || name is "steeringwheel" or "dials")
            return "interior";
        return "body";
    }

    // Glass off the window bones holds every pane of the model (sierra25's "glassy": the windows' clear panes, the
    // window_* parts being only their tint, with every lamp's lens front to back) and the mirrors' glass. Drawn with the
    // window shader (refraction, its own late pass) a few mm over the lamps' chrome, the lamps flickered; drawn all with
    // the lens shader, the windows and mirrors looked gone (2026-12-13). So each connected piece goes by where it is: inside
    // a window's outline it stays window glass, within 15 cm of a lamp it is a lens (the donor's lens shader), anything
    // else (a mirror's glass) is drawn solid as trim.
    static List<Gta6VehiclePart> SortGlass(List<Gta6VehiclePart> parts, List<string> notes)
    {
        static bool IsLamp(Gta6VehiclePart part)
        {
            string bone = part.Bone.Split('.')[0].ToLowerInvariant();
            return part.Category == Gta6VehiclePart.Light || part.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase)
                || new[] { "headlight", "taillight", "indicator", "brakelight", "reversinglight", "extralight" }.Any(prefix => bone.StartsWith(prefix, StringComparison.Ordinal));
        }
        var windows = parts.Where(p => p.Category == Gta6VehiclePart.Glass && IsWindowBone(p.Bone.Split('.')[0].ToLowerInvariant()) && p.Positions.Length > 0)
            .Select(p => (Low: p.Positions.Aggregate(Vector3.Min) - new Vector3(0.05f), High: p.Positions.Aggregate(Vector3.Max) + new Vector3(0.05f))).ToList();
        const float Near = 0.15f;
        var lamps = new HashSet<(int, int, int)>();
        foreach (var part in parts.Where(IsLamp))
            foreach (var v in part.Positions)
                lamps.Add(((int)MathF.Floor(v.X / Near), (int)MathF.Floor(v.Y / Near), (int)MathF.Floor(v.Z / Near)));
        bool NearLamp(Vector3 v)
        {
            var (x, y, z) = ((int)MathF.Floor(v.X / Near), (int)MathF.Floor(v.Y / Near), (int)MathF.Floor(v.Z / Near));
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (lamps.Contains((x + dx, y + dy, z + dz)))
                            return true;
            return false;
        }

        var result = new List<Gta6VehiclePart>();
        int windowPieces = 0, lensPieces = 0, solidPieces = 0;
        foreach (var part in parts)
        {
            if (part.Category != Gta6VehiclePart.Glass || IsWindowBone(part.Bone.Split('.')[0].ToLowerInvariant()))
            {
                result.Add(part);
                continue;
            }
            // Connected pieces (faces joined by corners, seams welded at 0.1 mm).
            var root = Enumerable.Range(0, part.Positions.Length).ToArray();
            int Find(int v)
            {
                while (root[v] != v)
                    v = root[v] = root[root[v]];
                return v;
            }
            void Join(int a, int b)
            {
                a = Find(a);
                b = Find(b);
                if (a != b)
                    root[Math.Max(a, b)] = Math.Min(a, b);
            }
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Join(part.Indices[t], part.Indices[t + 1]);
                Join(part.Indices[t], part.Indices[t + 2]);
            }
            var welded = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < part.Positions.Length; v++)
            {
                var at = part.Positions[v] * 10000;
                var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
                if (welded.TryGetValue(key, out int other))
                    Join(v, other);
                else
                    welded[key] = v;
            }
            var kinds = new Dictionary<int, string>();
            foreach (var group in Enumerable.Range(0, part.Positions.Length).GroupBy(Find))
            {
                var centre = group.Aggregate(Vector3.Zero, (sum, v) => sum + part.Positions[v]) / group.Count();
                kinds[group.Key] = windows.Any(w => centre.X >= w.Low.X && centre.X <= w.High.X && centre.Y >= w.Low.Y && centre.Y <= w.High.Y && centre.Z >= w.Low.Z && centre.Z <= w.High.Z)
                    ? Gta6VehiclePart.Glass : group.Any(v => NearLamp(part.Positions[v])) ? Gta6VehiclePart.Lens : Gta6VehiclePart.Trim;
            }
            windowPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Glass);
            lensPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Lens);
            solidPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Trim);
            foreach (string kind in kinds.Values.Distinct())
            {
                var map = new Dictionary<int, int>();
                var indices = new List<int>();
                for (int t = 0; t + 2 < part.Indices.Length; t += 3)
                {
                    if (kinds[Find(part.Indices[t])] != kind)
                        continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = part.Indices[t + k];
                        if (!map.TryGetValue(v, out int n))
                            map[v] = n = map.Count;
                        indices.Add(n);
                    }
                }
                if (indices.Count == 0)
                    continue;
                var order = map.OrderBy(e => e.Value).Select(e => e.Key).ToArray();
                result.Add(part with
                {
                    Kind = kind,
                    Positions = [.. order.Select(v => part.Positions[v])],
                    Normals = [.. order.Select(v => part.Normals[v])],
                    TexCoords = [.. order.Select(v => part.TexCoords[v])],
                    Indices = [.. indices],
                });
            }
        }
        if (windowPieces + lensPieces + solidPieces > 0)
            notes.Add($"Glass off the window bones: {windowPieces} pieces kept as window glass, {lensPieces} drawn as lamp lenses, {solidPieces} (mirror glass) as solid trim.");
        return result;
    }

    // GTA V and GTA VI share only a few bone names (doors, windows, the main lamps); a GTA V model keeps its mirrors,
    // wipers, seats and extra lamps inside generic parts (sierra25: misc_a, misc_b, int, chassis), which all moved with the
    // body: mirrors that never fold or break, wipers that never sweep, lenses that stay when their lamp breaks, extra lamps
    // that never light (audit of 2026-12-13: the model filled 18 of the donor's ~150 bones with geometry). Each connected
    // piece of a part on the body goes to the donor bone whose own geometry encloses it (most of its corners within 4 cm
    // of that bone's vertices; the bone with the least geometry wins a tie), among the bones of a function: mirrors,
    // wipers, seats, sun visors, the steering column and shifter, bumpers, grille, wings, exhaust tips, lamp housings and
    // (for lenses) the lamps' glass, and (for emissive pieces) the lamps, which then draw with the light shader.
    // Not the mirrors' and grille's bones: pieces put on them (mirror_l, mirror_r, grill) didn't draw at all on the
    // Contender, which hides those bones by something other than its part recipes (2026-12-13; still open).
    static readonly string[] FunctionalBones = ["wiper_arm_", "wiper_blade_", "seat_back_", "seat_base_", "sunvisor_", "steeringcolumn", "shifter_head",
        "bumper_f", "bumper_r", "wing_lf", "wing_rf", "exhaust_tip_", "headlightcase_"];
    static readonly string[] LampBones = ["headlight_", "taillight_", "indicator_", "brakelight_", "reversinglight_", "drlight_", "auxlight_",
        "marker_", "bootlight", "interiorlight", "doorlight_", "int_fixlight", "foglight_"];

    static List<Gta6VehiclePart> AssignByPosition(List<Gta6VehiclePart> parts, Gta6Drawable template, Gta6Skeleton skeleton, List<string> notes)
    {
        const float Cell = 0.04f;
        static (int, int, int) Key(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell), (int)MathF.Floor(v.Z / Cell));
        // Each donor bone's geometry (most detailed level), as occupied cells.
        var cells = new Dictionary<int, HashSet<(int, int, int)>>();
        var counts = new Dictionary<int, int>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
            {
                int bone = bones[v];
                if (bone < 0 || bone >= skeleton.Bones.Count)
                    continue;
                if (!cells.TryGetValue(bone, out var set))
                    cells[bone] = set = [];
                set.Add(Key(positions[v]));
                counts[bone] = counts.GetValueOrDefault(bone) + 1;
            }
        }
        string NameOf(int bone) => skeleton.Bones[bone].Name.ToLowerInvariant();
        bool Is(int bone, string[] families) => families.Any(f => f.EndsWith('_') ? NameOf(bone).StartsWith(f, StringComparison.Ordinal) : NameOf(bone) == f
            || NameOf(bone).StartsWith(f, StringComparison.Ordinal) && !NameOf(bone).EndsWith("_glass", StringComparison.Ordinal));
        var functional = cells.Keys.Where(b => Is(b, FunctionalBones)).ToList();
        // A lamp: a name of the list (a family ending in "_" as its prefix, any other as the whole name or followed by a
        // digit or "_": headlightcase_lf is no lamp).
        bool IsLamp(string name) => LampBones.Any(l => l.EndsWith('_') ? name.StartsWith(l, StringComparison.Ordinal)
            : name == l || name.StartsWith(l, StringComparison.Ordinal) && name.Length > l.Length && (char.IsDigit(name[l.Length]) || name[l.Length] == '_'));
        List<int> lampGlass = [.. cells.Keys.Where(b => NameOf(b).EndsWith("_glass", StringComparison.Ordinal) && IsLamp(NameOf(b)[..^6]))];
        var lamps = cells.Keys.Where(b => !NameOf(b).EndsWith("_glass", StringComparison.Ordinal) && IsLamp(NameOf(b))).ToList();
        // Mirrors and wipers differ most between models: a piece inside the donor's (grown by Grow) goes to it too.
        const float Grow = 0.2f;
        var boxes = new Dictionary<int, (Vector3 Low, Vector3 High)>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
                if (bones[v] >= 0 && bones[v] < skeleton.Bones.Count)
                    boxes[bones[v]] = boxes.TryGetValue(bones[v], out var box) ? (Vector3.Min(box.Low, positions[v]), Vector3.Max(box.High, positions[v])) : (positions[v], positions[v]);
        }
        var loose = cells.Keys.Where(b => NameOf(b).StartsWith("wiper_", StringComparison.Ordinal)).ToList();
        int Around(Vector3[] corners)
        {
            var low = corners.Aggregate(Vector3.Min);
            var high = corners.Aggregate(Vector3.Max);
            return loose.Where(b => Vector3.Min(low, boxes[b].Low - new Vector3(Grow)) == boxes[b].Low - new Vector3(Grow)
                    && Vector3.Max(high, boxes[b].High + new Vector3(Grow)) == boxes[b].High + new Vector3(Grow))
                .OrderBy(b => (boxes[b].High - boxes[b].Low).LengthSquared()).DefaultIfEmpty(-1).First();
        }

        int Best(Vector3[] corners, List<int> candidates)
        {
            int best = -1;
            float bestShare = 0.6f;
            foreach (int bone in candidates)
            {
                var set = cells[bone];
                int near = 0;
                foreach (var corner in corners)
                {
                    var (x, y, z) = Key(corner);
                    bool hit = false;
                    for (int dx = -1; dx <= 1 && !hit; dx++)
                        for (int dy = -1; dy <= 1 && !hit; dy++)
                            for (int dz = -1; dz <= 1 && !hit; dz++)
                                hit = set.Contains((x + dx, y + dy, z + dz));
                    if (hit)
                        near++;
                }
                float share = (float)near / corners.Length;
                if (share > bestShare || share == bestShare && best >= 0 && counts[bone] < counts[best])
                    (best, bestShare) = (bone, share);
            }
            return best;
        }

        var bodyBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bodyshell", "chassis" };
        var result = new List<Gta6VehiclePart>();
        var moved = new Dictionary<string, int>();
        foreach (var part in parts)
        {
            string bone = part.Bone.Split('.')[0];
            bool onBody = bodyBones.Contains(bone) || !skeleton.Bones.Any(b => string.Equals(b.Name, bone, StringComparison.OrdinalIgnoreCase));
            if (!onBody || part.Category is Gta6VehiclePart.Glass or Gta6VehiclePart.Light or Gta6VehiclePart.Paint || part.Indices.Length < 3)
            {
                result.Add(part);
                continue;
            }
            bool emissive = part.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase);
            var candidates = part.Category == Gta6VehiclePart.Lens ? lampGlass : emissive ? [.. lamps, .. functional] : functional;
            var component = Connected(part);
            var target = new Dictionary<int, int>();
            foreach (var group in Enumerable.Range(0, part.Positions.Length).GroupBy(v => component[v]))
            {
                Vector3[] corners = [.. group.Select(v => part.Positions[v])];
                int found = Best(corners, candidates);
                target[group.Key] = found >= 0 || part.Category == Gta6VehiclePart.Lens ? found : Around(corners);
            }
            foreach (var group in target.GroupBy(t => t.Value))
            {
                var members = group.Select(g => g.Key).ToHashSet();
                var piece = Subset(part, v => members.Contains(component[v]));
                if (piece == null)
                    continue;
                if (group.Key < 0)
                {
                    result.Add(piece);
                    continue;
                }
                string name = skeleton.Bones[group.Key].Name;
                bool lamp = lamps.Contains(group.Key);
                result.Add(piece with { Bone = name, Kind = lamp ? Gta6VehiclePart.Light : piece.Kind });
                moved[name] = moved.GetValueOrDefault(name) + 1;
            }
        }
        if (moved.Count > 0)
            notes.Add($"Pieces put on the donor's bones by position: {string.Join(", ", moved.OrderBy(m => m.Key).Select(m => $"{m.Key} {m.Value}"))}.");
        return result;
    }

    // Connected pieces of a part: faces joined by corners, seams welded at 0.1 mm. Each vertex's piece number.
    static int[] Connected(Gta6VehiclePart part)
    {
        var root = Enumerable.Range(0, part.Positions.Length).ToArray();
        int Find(int v)
        {
            while (root[v] != v)
                v = root[v] = root[root[v]];
            return v;
        }
        void Join(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                root[Math.Max(a, b)] = Math.Min(a, b);
        }
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            Join(part.Indices[t], part.Indices[t + 1]);
            Join(part.Indices[t], part.Indices[t + 2]);
        }
        var welded = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < part.Positions.Length; v++)
        {
            var at = part.Positions[v] * 10000;
            var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
            if (welded.TryGetValue(key, out int other))
                Join(v, other);
            else
                welded[key] = v;
        }
        return [.. Enumerable.Range(0, part.Positions.Length).Select(Find)];
    }

    // The faces of a part whose first corner passes, as a part of their own (null when none does).
    static Gta6VehiclePart? Subset(Gta6VehiclePart part, Func<int, bool> keep)
    {
        var map = new Dictionary<int, int>();
        var indices = new List<int>();
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            if (!keep(part.Indices[t]))
                continue;
            for (int k = 0; k < 3; k++)
            {
                int v = part.Indices[t + k];
                if (!map.TryGetValue(v, out int n))
                    map[v] = n = map.Count;
                indices.Add(n);
            }
        }
        if (indices.Count == 0)
            return null;
        var order = map.OrderBy(e => e.Value).Select(e => e.Key).ToArray();
        return part with
        {
            Positions = [.. order.Select(v => part.Positions[v])],
            Normals = [.. order.Select(v => part.Normals[v])],
            TexCoords = [.. order.Select(v => part.TexCoords[v])],
            Indices = [.. indices],
        };
    }

    static bool IsWindowBone(string name) => name.StartsWith("window_", StringComparison.Ordinal) || name.StartsWith("windscreen", StringComparison.Ordinal);

    // Bones of the cab's inside (the donor's own interior material sits on them).
    static bool IsInteriorBone(string name) => name.StartsWith("interior", StringComparison.Ordinal) || name.StartsWith("seat_", StringComparison.Ordinal)
        || name.StartsWith("doorcard", StringComparison.Ordinal) || name.StartsWith("steering", StringComparison.Ordinal) || name.StartsWith("dash", StringComparison.Ordinal)
        || name.StartsWith("shifter", StringComparison.Ordinal) || name == "dials";

    /// <summary>
    /// A shader's render bucket (+39; +3C holds 1 &lt;&lt; it): 0 is the opaque pass. Glass and lenses (1) and decal-like
    /// shaders (2, 3) draw later without writing depth, so solid parts given one show the cab through themselves. -1 when
    /// the two bytes disagree (a record this doesn't read).
    /// </summary>
    static int Bucket(Gta6Resource resource, long shader)
    {
        int bucket = resource.U8(shader + 0x39);
        return bucket < 8 && resource.U8(shader + 0x3C) == 1 << bucket ? bucket : -1;
    }

    // Puts a shader in the opaque pass (bucket 0, mask 1). The game's own records of one program differ in nothing else
    // between passes (contender_hi: 5A693BBE as shaders 10 and 11 in bucket 0, as 17 in bucket 3).
    static void MakeOpaque(byte[] patch, long shader)
    {
        patch[shader + 0x39] = 0;
        patch[shader + 0x3C] = 1;
    }

    static long[] ShaderRecords(Gta6Resource resource, long drawable)
    {
        long group = resource.PointerAt(drawable + 0x10);
        return group < 0 ? [] : resource.PointerArray(group + 0x10);
    }

    // The heaviest bone of each vertex (skeleton index), -1 when the geometry has no blend data.
    static int[] VertexBones(DrawableGeometry geometry)
    {
        var result = new int[geometry.VertexCount];
        int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
        var palette = geometry.BonePalette.Span;
        for (int v = 0; v < result.Length; v++)
        {
            if (weights < 0 || slots < 0 || palette.Length == 0)
            {
                result[v] = geometry.RigidBoneIndex ?? -1;
                continue;
            }
            var vertex = geometry.Vertices.AsSpan(v * geometry.Stride, geometry.Stride);
            int best = 0;
            for (int k = 1; k < 4; k++)
                if (vertex[weights + k] > vertex[weights + best])
                    best = k;
            int slot = vertex[slots + best];
            result[v] = slot < palette.Length ? palette[slot] : -1;
        }
        return result;
    }

    // A GTA V lamp's GTA VI light bone. A vehicle's light shader (03B27476 on the Contender) colours each vertex from a
    // material ID (lens 0x0B, reflector 0x17, bulb 0x07) and holds no lamp ID: a lamp lights up with its bone (headlight_l,
    // indicator_lf, bootlight...), as the archetype's light table names them. So a GTA V lamp goes on the donor's bone of the
    // same function: rear indicators blink with the front ones of their side, brake lights light with its (third) brake
    // light. Lamps the donor's body has no light for stay as they are: the Contender's tail lights come with its tailgate
    // part (its bootlight and brakelight_m sit on the cab roof).
    static string? LampOf(Gta6VehiclePart part, Gta6Skeleton skeleton)
    {
        string[] candidates = part.Bone.Split('.')[0].ToLowerInvariant() switch
        {
            "headlight_l" => ["headlight_l"],
            "headlight_r" => ["headlight_r"],
            "indicator_lf" => ["indicator_lf"],
            "indicator_rf" => ["indicator_rf"],
            "indicator_lr" => ["indicator_lr", "indicator_lf"],
            "indicator_rr" => ["indicator_rr", "indicator_rf"],
            "taillight_l" => ["taillight_l"],
            "taillight_r" => ["taillight_r"],
            "brakelight_l" => ["brakelight_l", "brakelight_m"],
            "brakelight_r" => ["brakelight_r", "brakelight_m"],
            "reversinglight_l" => ["reversinglight_l"],
            "reversinglight_r" => ["reversinglight_r"],
            _ => [],
        };
        return candidates.FirstOrDefault(name => skeleton.Bones.Any(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    // The model's door, bonnet and boot hinges, written into the donor's skeleton: a door turns about its bone, whose
    // place comes from its parent (door_droop_dside_f at the hinge, door_dside_f at its origin), and the model's panels
    // were made to turn about its own hinges (13 to 18 cm from the Contender's on the Sierra: its doors swung out of their
    // openings). The hinge bone (the parent when the panel's bone sits at its origin) moves to the model's (bone +10 and
    // its local matrix, translation at elements 12-14), and it and everything under it keep their bind pose (inverse bind
    // matrices, translation at elements 12-14), so nothing moves until a door opens. A hinge whose parent is turned is left.
    static void MoveHinges(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton, IReadOnlyDictionary<string, Vector3>? modelBones,
        Gta6VehicleFit? fit, List<string> notes)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (modelBones == null || header < 0)
            return;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        var global = skeleton.ToSkeleton();
        var moved = new List<string>();
        ReadOnlySpan<byte> templateBytes(long at) => resource.Slice(at, 4);
        foreach (string panel in new[] { "door_dside_f", "door_dside_r", "door_pside_f", "door_pside_r", "bonnet", "boot" })
        {
            var bone = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, panel, StringComparison.OrdinalIgnoreCase));
            if (bone == null || !modelBones.TryGetValue(panel, out var wanted))
                continue;
            var hinge = bone.Translation == Vector3.Zero && bone.Parent > 0 ? skeleton.Bones[bone.Parent] : bone;
            var delta = (fit?.Apply(wanted) ?? wanted) - global.Bones[bone.Index].Global.Translation;
            if (delta.Length() < 0.01f || delta.Length() > 0.5f || hinge.Parent >= 0 && global.Bones[hinge.Parent].Global.GetRotationIdentityError() > 1e-4f)
                continue;
            void Add(long at, Vector3 v)
            {
                for (int k = 0; k < 3; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)(at + k * 4)), BinaryPrimitives.ReadSingleLittleEndian(patch.AsSpan((int)(at + k * 4))) + v[k]);
            }
            // With it its lock on the body (bonnet_lock, a child of the chassis): the bonnet's latch closes on it, and left
            // behind it let the bonnet spring open at the first knock.
            var roots = skeleton.Bones.Where(b => b.Index == hinge.Index || b.Parent == hinge.Parent && b.Name.StartsWith(panel + "_", StringComparison.OrdinalIgnoreCase)
                && !IsUnder(skeleton, b.Index, hinge.Index)).ToList();
            bool Moved(int index) => roots.Any(r => IsUnder(skeleton, index, r.Index));
            foreach (var root in roots)
            {
                Add(bones + root.Index * 0x50L + 0x10, delta);
                Add(locals + root.Index * 64L + 48, delta);
            }
            // Each moved bone's inverse bind: the inverse of its global bind pose with the hinge moved.
            foreach (var under in skeleton.Bones.Where(b => Moved(b.Index)))
            {
                var pose = global.Bones[under.Index].Global;
                pose.Translation += delta;
                if (!Matrix4x4.Invert(pose, out var inverted))
                    continue;
                long at = inverse + under.Index * 64L + 48;
                BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at), inverted.M41);
                BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at + 4), inverted.M42);
                BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at + 8), inverted.M43);
            }
            // The fragment keeps each bone's global position in more tables than the skeleton (a second bone list of
            // {position, rotation, indices} records and global matrix arrays, contender: 0x1C620, 0x49350; contender_hi:
            // 0x1F120, 0x1F9A0): the door's physics hangs from those. Left at the donor's they disagreed with the moved
            // skeleton, and the doors sprang open at the first knock (sierra25, 2026-12-13). Every copy of a moved bone's
            // global position outside the skeleton's own arrays moves with it.
            long skeletonEnd = Math.Max(bones + skeleton.Bones.Count * 0x50L, Math.Max(inverse, locals) + skeleton.Bones.Count * 64L);
            var copies = new HashSet<long>();
            foreach (var under in skeleton.Bones.Where(b => Moved(b.Index)))
            {
                var old = global.Bones[under.Index].Global.Translation;
                for (long at = 0; at + 12 <= resource.SystemSize; at += 4)
                {
                    if (at >= Math.Min(bones, Math.Min(inverse, locals)) && at < skeletonEnd)
                        continue;
                    var value = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at)), BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at + 4)),
                        BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at + 8)));
                    if (Vector3.DistanceSquared(value, old) < 1e-9f && old.LengthSquared() > 1e-6f)
                        copies.Add(at);
                }
            }
            foreach (long at in copies)
                Add(at, delta);
            moved.Add($"{panel} {delta.Length() * 100:0} cm ({string.Join("+", roots.Select(r => r.Name))}, {copies.Count} copies)");
        }
        if (moved.Count > 0)
            notes.Add($"Hinges moved to the model's: {string.Join(", ", moved)}.");
    }

    static float GetRotationIdentityError(this Matrix4x4 m) => Math.Abs(m.M11 - 1) + Math.Abs(m.M22 - 1) + Math.Abs(m.M33 - 1) + Math.Abs(m.M12) + Math.Abs(m.M13) + Math.Abs(m.M21) + Math.Abs(m.M23) + Math.Abs(m.M31) + Math.Abs(m.M32);

    // Whether bone index is the bone ancestor or one of its descendants.
    static bool IsUnder(Gta6Skeleton skeleton, int index, int ancestor)
    {
        for (int i = index; i >= 0; i = skeleton.Bones[i].Parent)
            if (i == ancestor)
                return true;
        return false;
    }

    // Glass parts lying on another glass part of the same bone (a model's tint or shade layer on its pane): both drawn in
    // the glass pass, which writes no depth, swap places from frame to frame (sierra25's rear window, blk_glass and
    // blk_glass.001: 1,237 cm2 on one plane, flickered). The one mostly on the other (more than half its area within 4 mm
    // of its plane) is left out.
    static List<Gta6VehiclePart> DropStackedGlass(List<Gta6VehiclePart> parts, List<string> notes)
    {
        var glass = parts.Where(p => p.Category == Gta6VehiclePart.Glass && p.Indices.Length >= 3).ToList();
        var dropped = new HashSet<Gta6VehiclePart>();
        static (Vector3 Centre, Vector3 Normal, float Area)[] Faces(Gta6VehiclePart part) =>
            [.. Enumerable.Range(0, part.Indices.Length / 3).Select(t =>
            {
                Vector3 a = part.Positions[part.Indices[t * 3]], b = part.Positions[part.Indices[t * 3 + 1]], c = part.Positions[part.Indices[t * 3 + 2]];
                var n = Vector3.Cross(b - a, c - a);
                float length = n.Length();
                return ((a + b + c) / 3, length > 0 ? n / length : Vector3.Zero, length / 2);
            })];
        static (int, int, int) Cell(Vector3 v) => ((int)MathF.Floor(v.X / 0.05f), (int)MathF.Floor(v.Y / 0.05f), (int)MathF.Floor(v.Z / 0.05f));
        foreach (var group in glass.GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant()))
        {
            var members = group.OrderByDescending(p => Faces(p).Sum(f => f.Area)).ToList();
            for (int i = 0; i < members.Count; i++)
            {
                if (dropped.Contains(members[i]))
                    continue;
                var grid = new Dictionary<(int, int, int), List<(Vector3 Centre, Vector3 Normal)>>();
                foreach (var f in Faces(members[i]))
                {
                    if (!grid.TryGetValue(Cell(f.Centre), out var list))
                        grid[Cell(f.Centre)] = list = [];
                    list.Add((f.Centre, f.Normal));
                }
                for (int k = i + 1; k < members.Count; k++)
                {
                    var faces = Faces(members[k]);
                    float total = faces.Sum(f => f.Area), on = 0;
                    foreach (var f in faces)
                    {
                        var (x, y, z) = Cell(f.Centre);
                        bool covered = false;
                        for (int dx = -1; dx <= 1 && !covered; dx++)
                            for (int dy = -1; dy <= 1 && !covered; dy++)
                                for (int dz = -1; dz <= 1 && !covered; dz++)
                                    if (grid.TryGetValue((x + dx, y + dy, z + dz), out var near))
                                        covered = near.Any(g => MathF.Abs(Vector3.Dot(g.Normal, f.Normal)) > 0.98f && MathF.Abs(Vector3.Dot(f.Centre - g.Centre, g.Normal)) < 0.004f);
                        if (covered)
                            on += f.Area;
                    }
                    if (total > 0 && on > total / 2)
                        dropped.Add(members[k]);
                }
            }
        }
        if (dropped.Count > 0)
            notes.Add($"Glass layers left out (they lie on another pane of their bone and would flicker): {string.Join(", ", dropped.Select(p => $"{p.Bone}/{p.Material}"))}.");
        return [.. parts.Where(p => !dropped.Contains(p))];
    }

    // Surfaces lying on another surface (trim, badges, a chrome strip over black plastic, a reflector's chrome over its
    // housing, a duplicate face): GTA V drew such layers in their own order; here they share one depth and fight for it, so
    // they flicker as the camera moves (sierra25's rear bumper and grille, 2026-12-13). Each connected surface (a part's
    // faces joined by shared corners, seams welded) lying on another one facing the same way (a face's centre or a corner
    // within 3 mm above one of its faces) is the upper layer when it is the smaller (paint is always below), and sits one
    // layer above the highest it lies on: its corners move out along their normals by Lift per layer. Lifting every
    // overlay by the same Lift (as it once was) left a stack's second and third layers on one depth: the tail lights'
    // reflectors and the mirrors still flickered (2026-12-13).
    const float Lift = 0.002f, VertexReach = 0.002f, Reach = 0.003f, Margin = 0.0005f, Back = 0.001f, BackReach = 0.001f;
    const int MaxLayers = 6;

    static List<Gta6VehiclePart> LiftOverlays(List<Gta6VehiclePart> parts, List<string> notes)
    {
        // Connected surfaces: per part, vertices joined by faces and by position (0.1 mm).
        var surfaceOf = new int[parts.Count][];
        var surfaceArea = new List<float>();
        var surfacePart = new List<int>();
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            var root = Enumerable.Range(0, part.Positions.Length).ToArray();
            int Find(int v)
            {
                while (root[v] != v)
                    v = root[v] = root[root[v]];
                return v;
            }
            void Join(int a, int b)
            {
                a = Find(a);
                b = Find(b);
                if (a != b)
                    root[Math.Max(a, b)] = Math.Min(a, b);
            }
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Join(part.Indices[t], part.Indices[t + 1]);
                Join(part.Indices[t], part.Indices[t + 2]);
            }
            var welded = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < part.Positions.Length; v++)
            {
                var at = part.Positions[v] * 10000;
                var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
                if (welded.TryGetValue(key, out int other))
                    Join(v, other);
                else
                    welded[key] = v;
            }
            var numbers = new Dictionary<int, int>();
            surfaceOf[p] = new int[part.Positions.Length];
            for (int v = 0; v < part.Positions.Length; v++)
            {
                int r = Find(v);
                if (!numbers.TryGetValue(r, out int n))
                {
                    numbers[r] = n = surfaceArea.Count;
                    surfaceArea.Add(0);
                    surfacePart.Add(p);
                }
                surfaceOf[p][v] = n;
            }
        }

        var faces = new List<(int Surface, Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, Vector3 Centre)>();
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 a = part.Positions[part.Indices[t]], b = part.Positions[part.Indices[t + 1]], c = part.Positions[part.Indices[t + 2]];
                var n = Vector3.Cross(b - a, c - a);
                float length = n.Length();
                if (length < 1e-9f)
                    continue;
                int surface = surfaceOf[p][part.Indices[t]];
                surfaceArea[surface] += length / 2;
                faces.Add((surface, a, b, c, n / length, (a + b + c) / 3));
            }
        }
        const float Cell = 0.03f;
        static (int, int, int) Key(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell), (int)MathF.Floor(v.Z / Cell));
        var grid = new Dictionary<(int, int, int), List<int>>();
        for (int f = 0; f < faces.Count; f++)
        {
            var (_, a, b, c, _, _) = faces[f];
            var (x0, y0, z0) = Key(Vector3.Min(a, Vector3.Min(b, c)));
            var (x1, y1, z1) = Key(Vector3.Max(a, Vector3.Max(b, c)));
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 64)
                continue;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = z0; z <= z1; z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var list))
                            grid[(x, y, z)] = list = [];
                        list.Add(f);
                    }
        }
        static bool Inside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n) =>
            Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= -1e-7f && Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= -1e-7f
            && Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= -1e-7f;
        // Inside by at least Margin from every edge (a corner on a neighbouring tile's edge doesn't lie on it).
        static bool WellInside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n)
        {
            static bool Side(Vector3 p, Vector3 from, Vector3 to, Vector3 n)
            {
                var edge = to - from;
                float length = edge.Length();
                return length > 0 && Vector3.Dot(Vector3.Cross(edge, p - from), n) / length >= Margin;
            }
            return Side(p, a, b, n) && Side(p, b, c, n) && Side(p, c, a, n);
        }
        int Rank(int surface) => parts[surfacePart[surface]].Category == Gta6VehiclePart.Paint ? 1 : 0;
        // Whether surface s sits above surface o (the base is paint, else the larger, else the earlier).
        bool Above(int s, int o) => Rank(s) != Rank(o) ? Rank(o) > Rank(s)
            : surfaceArea[s] != surfaceArea[o] ? surfaceArea[s] < surfaceArea[o] : s > o;

        var below = new Dictionary<int, HashSet<int>>();
        bool Known(int s, int o) => below.TryGetValue(s, out var set) && set.Contains(o);
        void Lies(int s, int o)
        {
            if (!below.TryGetValue(s, out var set))
                below[s] = set = [];
            set.Add(o);
        }
        // Face centres on another surface's face.
        foreach (var (s, _, _, _, n, centre) in faces)
        {
            if (!grid.TryGetValue(Key(centre), out var near))
                continue;
            foreach (int g in near)
            {
                var (o, a2, b2, c2, n2, _) = faces[g];
                if (o == s || Known(s, o) || !Above(s, o) || Vector3.Dot(n, n2) < 0.97f)
                    continue;
                float height = Vector3.Dot(centre - a2, n2);
                if (MathF.Abs(height) <= Reach && Inside(centre - n2 * height, a2, b2, c2, n2))
                    Lies(s, o);
            }
        }
        // Corners on another surface's face (two layers' meshes are rarely triangulated alike, so a face's centre can miss
        // the other layer's faces while its corners lie on them: sierra25's chrome rear bumper over its black plastic).
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int v = 0; v < part.Positions.Length; v++)
            {
                int s = surfaceOf[p][v];
                var position = part.Positions[v];
                if (!grid.TryGetValue(Key(position), out var near))
                    continue;
                foreach (int g in near)
                {
                    var (o, a2, b2, c2, n2, _) = faces[g];
                    if (o == s || Known(s, o) || !Above(s, o) || Vector3.Dot(part.Normals[v], n2) < 0.9f)
                        continue;
                    float height = Vector3.Dot(position - a2, n2);
                    if (height >= -0.001f && height <= VertexReach && WellInside(position - n2 * height, a2, b2, c2, n2))
                        Lies(s, o);
                }
            }
        }

        // Back-to-back faces: a face with one facing the other way under it (a thin part modelled as two sheets on one
        // surface, 43,405 such pairs on sierra25: mirror chrome, tail light reflectors, the cab, the hubs). The game draws
        // both, so the sheets fought for one depth and showed one side's colour, then the other's. Each moves out along its
        // own normal by Back, so the side facing the camera is always the nearer.
        var backed = parts.Select(part => new bool[part.Positions.Length]).ToArray();
        int backFaces = 0;
        for (int p = 0, f = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 a = part.Positions[part.Indices[t]], b = part.Positions[part.Indices[t + 1]], c = part.Positions[part.Indices[t + 2]];
                if (Vector3.Cross(b - a, c - a).Length() < 1e-9f)
                    continue;
                var (_, _, _, _, n, centre) = faces[f++];
                if (!grid.TryGetValue(Key(centre), out var near))
                    continue;
                foreach (int g in near)
                {
                    var (_, a2, b2, c2, n2, _) = faces[g];
                    if (Vector3.Dot(n, n2) > -0.97f)
                        continue;
                    float height = Vector3.Dot(centre - a2, n2);
                    if (MathF.Abs(height) > BackReach || !Inside(centre - n2 * height, a2, b2, c2, n2))
                        continue;
                    for (int k = 0; k < 3; k++)
                        backed[p][part.Indices[t + k]] = true;
                    backFaces++;
                    break;
                }
            }
        }

        // Layers: one above the highest surface it lies on (Above orders every pair, so nothing lies on itself in a loop).
        var layer = new int[surfaceArea.Count];
        var done = new bool[surfaceArea.Count];
        int LayerOf(int s)
        {
            if (done[s])
                return layer[s];
            done[s] = true;
            int top = 0;
            if (below.TryGetValue(s, out var set))
                foreach (int o in set)
                    top = Math.Max(top, LayerOf(o) + 1);
            return layer[s] = Math.Min(top, MaxLayers);
        }
        var moved = new List<string>();
        var result = new List<Gta6VehiclePart>(parts.Count);
        int deepest = 0;
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            var layers = Enumerable.Range(0, part.Positions.Length).Select(v => LayerOf(surfaceOf[p][v])).ToArray();
            int count = layers.Count(l => l > 0) + backed[p].Count(b => b);
            if (count == 0)
            {
                result.Add(part);
                continue;
            }
            deepest = Math.Max(deepest, layers.Max());
            var positions = new Vector3[part.Positions.Length];
            for (int v = 0; v < positions.Length; v++)
            {
                var normal = part.Normals[v].LengthSquared() > 0 ? Vector3.Normalize(part.Normals[v]) : Vector3.Zero;
                positions[v] = part.Positions[v] + normal * (Lift * layers[v] + (backed[p][v] ? Back : 0));
            }
            result.Add(part with { Positions = positions });
            moved.Add($"{part.Bone}/{part.Material} {count}");
        }
        if (backFaces > 0)
            notes.Add($"Back-to-back faces moved apart ({Back * 2000:0} mm): {backFaces:N0}.");
        if (moved.Count > 0)
            notes.Add($"Layered surfaces lifted {Lift * 1000:0} mm per layer (surfaces per layer: {string.Join(" ", Enumerable.Range(1, MaxLayers).Select(l => layer.Count(x => x == l)))}) off the surfaces they lie on (they flickered): {string.Join(", ", moved)}.");
        return result;
    }

    /// <summary>
    /// The opaque-pass programs of a vehicle body that take a colour, a normal and a specular map but that the body only
    /// draws on geometry without bone indices: <see cref="FindSkinnedLayouts"/> finds layouts of them with bone indices.
    /// </summary>
    public static HashSet<uint> UnskinnedTexturePrograms(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var records = ShaderRecords(resource, drawable);
        var file = Gta6DrawableFile.Load(data, flags, kind);
        var template = file.Drawables[0];
        var skinned = new HashSet<int>();
        var used = new HashSet<int>();
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            if (models < 0)
                continue;
            int index = 0;
            foreach (long model in resource.PointerArray(models))
                foreach (long geometry in resource.PointerArray(model + 0x08))
                {
                    int shader = template.Model.Lods[lod][index++].ShaderIndex;
                    used.Add(shader);
                    if (Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometry + 0x08), resource.PointerAt(geometry + 0x40)).Find(Gta6GeometryWriter.IndexSlot) != null)
                        skinned.Add(shader);
                }
        }
        var programs = new HashSet<uint>();
        foreach (int i in used.Where(i => i < records.Length && !skinned.Contains(i) && Bucket(resource, records[i]) == 0))
        {
            var parameters = TextureSlots(resource, records[i]).Select(slot => slot.Parameter).ToHashSet();
            if (parameters.Contains(DiffuseParameter) && parameters.Contains(BumpParameter) && parameters.Contains(SpecularParameter))
                programs.Add(template.Shaders[i].NameHash);
        }
        return programs;
    }

    /// <summary>
    /// A layout with bone indices for each of <paramref name="programs"/>, from the first vehicle bodies (fragments) of
    /// levels.rpf's vehicle classes that draw the program, in the opaque pass, on geometry with 8- or 16-bit bone indices.
    /// </summary>
    public static Dictionary<uint, Gta6GeometryWriter.Layout> FindSkinnedLayouts(Archives.Rpf9.Rpf9Archive levels, IReadOnlyCollection<uint> programs,
        Action<string>? progress = null)
    {
        var found = new Dictionary<uint, Gta6GeometryWriter.Layout>();
        if (programs.Count == 0)
            return found;
        foreach (string vehicleClass in Gta6VehicleDonors.Classes(levels))
        {
            progress?.Invoke(vehicleClass);
            ulong hash = Archives.Rpf9.Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass));
            var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash);
            if (nested == null)
                continue;
            using var archive = levels.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && !e.IsEncrypted && e.Size > 1_000_000))
            {
                try
                {
                    var data = archive.Extract(entry);
                    var resource = new Gta6Resource(data, entry.ResourceFlags!.Value);
                    long drawable = resource.PointerAt(0x18);
                    var records = ShaderRecords(resource, drawable);
                    var file = Gta6DrawableFile.Load(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                    var shaders = file.Drawables[0].Shaders;
                    long models = resource.PointerAt(drawable + 0x50);
                    if (models < 0)
                        continue;
                    int index = 0;
                    foreach (long model in resource.PointerArray(models))
                        foreach (long geometry in resource.PointerArray(model + 0x08))
                        {
                            int shader = file.Drawables[0].Model.Lods[0][index++].ShaderIndex;
                            uint program = shaders[shader].NameHash;
                            if (!programs.Contains(program) || found.ContainsKey(program) || Bucket(resource, records[shader]) != 0)
                                continue;
                            var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometry + 0x08), resource.PointerAt(geometry + 0x40));
                            if (layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R8Uint or Gta6GeometryWriter.R16Uint })
                                found[program] = layout;
                        }
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException or ArgumentException)
                {
                }
                if (found.Count == programs.Count)
                    return found;
            }
        }
        return found;
    }

    static float Median(float[] values)
    {
        Array.Sort(values);
        return values.Length == 0 ? 0 : values[values.Length / 2];
    }

    static bool IsWheelPart(Gta6VehiclePart part) => part.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase) || part.Bone.StartsWith("hub_", StringComparison.OrdinalIgnoreCase);

    // The model's own wheels, on every wheel bone of the donor (wheel_lf, wheel_rf, wheel_lr, wheel_rr, wheel_lm1 ...): the
    // game turns and steers those bones, and a body's geometry on them turns with them (the donor's far body draws its
    // wheels so). Wheels and hubs (hub_lf ...: GTA V's brake discs and hub caps) are placed apart, as models often have
    // hubs on every corner and the wheel only on the left: each takes the model's of the same corner, else of the same
    // axle, else the front left one, moved from its own bone onto the donor's wheel bone (not stretched with the body),
    // turned half round when it comes from the other side (GTA V draws its right wheels so: the rim's face stays outside).
    static IEnumerable<Gta6VehiclePart> PlaceWheels(List<Gta6VehiclePart> wheels, IReadOnlyDictionary<string, Vector3>? modelBones,
        Skeleton skeleton, List<string> notes)
    {
        if (wheels.Count == 0 || modelBones == null)
            return [];
        var bySource = wheels.GroupBy(part => part.Bone.Split('.')[0].ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList());
        // The model's tyres stay out: GTA VI fits a tyre of its own on every wheel (sized by the class registry's vehicle
        // record; it steers, turns and deforms with the wheel), and a model's tyre drawn as well stood crosswise in it as the
        // wheel steered (sierra25, 2026-12-13). A tyre is the part in the wheel's outer ring: its median distance from the
        // axle more than 3/4 of the wheel's radius (GTA V draws rim and tyre with one shader, so only the shape tells).
        int tyres = 0;
        foreach (var (source, list) in bySource.ToList())
        {
            if (!source.StartsWith("wheel_", StringComparison.Ordinal) || !modelBones.TryGetValue(source, out var axle))
                continue;
            float Radial(Vector3 p) => MathF.Sqrt((p.Y - axle.Y) * (p.Y - axle.Y) + (p.Z - axle.Z) * (p.Z - axle.Z));
            float outer = list.SelectMany(p => p.Positions).Select(Radial).DefaultIfEmpty(0).Max();
            var kept = list.Where(p => p.Positions.Length == 0 || Median([.. p.Positions.Select(Radial)]) <= 0.75f * outer).ToList();
            tyres += list.Count - kept.Count;
            bySource[source] = kept;
        }
        if (tyres > 0)
            notes.Add($"Wheels: the model's tyres ({tyres} parts) left out; the game fits its own around the model's rims.");
        // GTA VI draws every wheel as a part of its own (rim and tyre) that it spins itself; the skeleton's wheel bones only
        // steer (wheel_lf under camber_lf). The model's rims on them stood still inside the game's turning rim: two rims
        // on every wheel (sierra25, 2026-12-13). Until the model's rim is built as the wheel part, the game's wheel is drawn.
        if (!OwnRims)
        {
            notes.Add("Wheels: the model's rims left out; GTA VI draws and spins a wheel of its own (rim and tyre).");
            return [];
        }
        var placed = new List<Gta6VehiclePart>();
        var targets = skeleton.Bones.Select(bone => bone.Name.ToLowerInvariant())
            .Where(name => name.Length >= 8 && name.StartsWith("wheel_", StringComparison.Ordinal) && name[6] is 'l' or 'r' && !name[6..].Contains('_')).ToList();
        int hubs = 0;
        foreach (string target in targets)
        {
            if (skeleton.FindByName(target) is not { } bone)
                continue;
            string corner = target[6..], axle = target[7..];
            bool rim = false;
            foreach (string family in new[] { "wheel_", "hub_" })
            {
                string? source = new[] { corner, "l" + axle, "r" + axle, "lf", "rf" }.Select(c => family + c)
                    .FirstOrDefault(name => bySource.ContainsKey(name) && modelBones.ContainsKey(name) && bySource[name].Count > 0);
                if (source == null)
                    continue;
                // A model's hub holds what stays on the axle when its wheel comes off (sierra25's: a second rim, 11 cm
                // inside the wheel's): drawn with the wheel's rim as well, its spokes showed through the rim's (two rims on
                // every wheel, 2026-12-13). The hub is used only when the wheel has no rim of its own.
                if (family == "hub_" && rim)
                {
                    hubs++;
                    continue;
                }
                rim = true;
                var from = modelBones[source];
                var to = bone.Global.Translation;
                bool turn = source[family.Length] != corner[0];
                Vector3 Turn(Vector3 v) => turn ? new Vector3(-v.X, -v.Y, v.Z) : v;
                foreach (var part in bySource[source])
                    placed.Add(part with
                    {
                        Bone = target,
                        Positions = [.. part.Positions.Select(p => Turn(p - from) + to)],
                        Normals = [.. part.Normals.Select(Turn)],
                    });
            }
        }
        if (placed.Count > 0)
            notes.Add($"Wheels: the model's own, on {string.Join(", ", placed.Select(p => p.Bone).Distinct())}" +
                (hubs > 0 ? $" (its hubs left out on {hubs}: the wheels have rims of their own)." : "."));
        return placed;
    }

    /// <summary>The donor bone a GTA V part moves with: the same name, else the body.</summary>
    static int BoneIndex(Gta6Skeleton skeleton, string bone)
    {
        string name = bone.Split('.')[0];
        int found = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
        if (found >= 0)
            return found;
        return skeleton.Bones.FirstOrDefault(b => b.Name == "bodyshell")?.Index ?? skeleton.Bones.FirstOrDefault(b => b.Name == "chassis")?.Index ?? 0;
    }

    sealed record Piece(int[] Indices, Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int Bone);

    // A part split into pieces of at most MaxVertices vertices (by triangles, in order).
    static IEnumerable<Piece> Pieces(Gta6VehiclePart part, int bone)
    {
        for (int first = 0; first < part.Indices.Length;)
        {
            var map = new Dictionary<int, int>();
            var indices = new List<int>();
            int t = first;
            for (; t < part.Indices.Length; t += 3)
            {
                int fresh = 0;
                for (int k = 0; k < 3; k++)
                    if (!map.ContainsKey(part.Indices[t + k]))
                        fresh++;
                if (map.Count + fresh > MaxVertices || indices.Count / 3 >= MaxTriangles)
                    break;
                for (int k = 0; k < 3; k++)
                {
                    if (!map.TryGetValue(part.Indices[t + k], out int local))
                        map[part.Indices[t + k]] = local = map.Count;
                    indices.Add(local);
                }
            }
            var used = map.OrderBy(entry => entry.Value).Select(entry => entry.Key).ToArray();
            yield return new Piece([.. indices], [.. used.Select(v => part.Positions[v])], [.. used.Select(v => part.Normals[v])],
                [.. used.Select(v => part.TexCoords[v])], bone);
            first = t;
        }
    }

    // A part with its vertices merged on a grid of cells of the given size (positions averaged, normals summed; vertices on
    // either side of a sharp edge kept apart); triangles that collapse are dropped.
    static Gta6VehiclePart Simplify(Gta6VehiclePart part, float cell)
    {
        var cells = new Dictionary<(int, int, int), int>();
        var remap = new int[part.Positions.Length];
        var sums = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var counts = new List<int>();
        for (int v = 0; v < part.Positions.Length; v++)
        {
            var p = part.Positions[v] / cell;
            var n = part.Normals[v];
            var key = ((int)MathF.Floor(p.X) * 2 + (n.X > 0 ? 1 : 0), (int)MathF.Floor(p.Y) * 2 + (n.Y > 0 ? 1 : 0), (int)MathF.Floor(p.Z) * 2 + (n.Z > 0 ? 1 : 0));
            if (!cells.TryGetValue(key, out int at))
            {
                cells[key] = at = sums.Count;
                sums.Add(Vector3.Zero);
                normals.Add(Vector3.Zero);
                uvs.Add(part.TexCoords[v]);
                counts.Add(0);
            }
            sums[at] += part.Positions[v];
            normals[at] += n;
            counts[at]++;
            remap[v] = at;
        }
        var indices = new List<int>();
        var seen = new HashSet<(int, int, int)>();
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            int a = remap[part.Indices[t]], b = remap[part.Indices[t + 1]], c = remap[part.Indices[t + 2]];
            if (a == b || b == c || a == c)
                continue;
            // The same triangle once (merged cells give many copies).
            int low = Math.Min(a, Math.Min(b, c)), high = Math.Max(a, Math.Max(b, c));
            if (seen.Add((low, a + b + c - low - high, high)))
                indices.AddRange([a, b, c]);
        }
        return part with
        {
            Positions = [.. sums.Select((sum, i) => sum / counts[i])],
            Normals = [.. normals.Select(n => n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitZ)],
            TexCoords = [.. uvs],
            Indices = [.. indices],
        };
    }

    // Pieces packed into geometries of at most MaxVertices vertices, those moving with bones past 255 apart (many of the
    // donor's geometries have 8-bit blend indices).
    static List<List<Piece>> Pack(IEnumerable<Piece> pieces)
    {
        var bins = new List<List<Piece>>();
        foreach (var piece in pieces.OrderBy(p => p.Bone > 255).ThenByDescending(p => p.Positions.Length))
        {
            var bin = bins.FirstOrDefault(b => (b[0].Bone > 255) == (piece.Bone > 255) && b.Sum(p => p.Positions.Length) + piece.Positions.Length <= MaxVertices
                && b.Sum(p => p.Indices.Length / 3) + piece.Indices.Length / 3 <= MaxTriangles);
            if (bin == null)
                bins.Add(bin = []);
            bin.Add(piece);
        }
        return bins;
    }

    // A geometry's vertex layout, as far as a shader cares: the declared elements and the stream header's input codes.
    static string Signature(Gta6GeometryWriter.Layout layout)
    {
        var codes = new List<byte>();
        for (int entry = 0; entry < 0x5C / 4; entry++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(layout.StreamHeader.AsSpan(entry * 4)) is var value and not 0)
                codes.Add((byte)value);
        return Convert.ToHexString(layout.Declaration.AsSpan(Gta6GeometryWriter.DeclarationStrides, Gta6GeometryWriter.DeclarationCount - Gta6GeometryWriter.DeclarationStrides))
            + ":" + Convert.ToHexString([.. codes]);
    }

    // Whether a geometry's blend indices can address a bone: 8-bit ones reach bone 255 only.
    static bool Fits(Gta6GeometryWriter.Layout layout, int bone) => layout.Find(Gta6GeometryWriter.IndexSlot) switch
    {
        null => false,
        { Format: Gta6GeometryWriter.R8Uint } or { Format: Gta6GeometryWriter.Rgba8Uint } => bone <= 255,
        _ => true,
    };

    sealed record Slot(int Lod, long Model, int InModel, long Offset, DrawableGeometry Template, Gta6GeometryWriter.Layout Layout, string Signature);

    // Vertex slot 33 places each vertex on the vehicle's damage patches: u16 patch (each patch belongs to one bone:
    // contender_hi bodyshell 19-44, door_dside_f 220-225, door_pside_f 250-254 ...), two u16 that run with the position
    // (wrapping), then a half. One value for every vertex put a whole geometry on one spot of one patch: once the car was
    // dented, or a door moved, its paint panels vanished and the rest went dark (sierra25 on contender, 2026-12-13). Each
    // vertex takes the value of the donor's nearest vertex on its bone (on any bone when the donor has none there).
    const int DamageSlot = 33;

    static void TransferDamage(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Vector3[] positions, ushort[] bones,
        IEnumerable<Slot> donors, Dictionary<int, byte[]> raw)
    {
        var element = layout.Find(DamageSlot)!.Value;
        var points = new List<Vector3>();
        var values = new List<byte[]>();
        var pointBones = new List<int>();
        foreach (var donor in donors.Where(s => s.Layout.Find(DamageSlot) == element))
        {
            long vertexBuffer = resource.PointerAt(donor.Offset + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
            int offset = elements.First(e => e.Slot == DamageSlot).Offset;
            var donorPositions = donor.Template.Positions();
            var donorBones = VertexBones(donor.Template);
            for (int v = 0; v < donorPositions.Length; v++)
            {
                points.Add(donorPositions[v]);
                values.Add(data.Slice(offset + v * element.Stride, element.Stride).ToArray());
                pointBones.Add(donorBones[v]);
            }
        }
        if (points.Count == 0)
            return;
        var all = new Gta6PedPartConverter.NearestGrid([.. points]);
        var byBone = new Dictionary<int, (Gta6PedPartConverter.NearestGrid Grid, int[] Index)>();
        foreach (var group in Enumerable.Range(0, points.Count).GroupBy(i => pointBones[i]))
        {
            int[] index = [.. group];
            byBone[group.Key] = (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
        }
        var bytes = raw[DamageSlot];
        for (int v = 0; v < positions.Length; v++)
        {
            int nearest = byBone.TryGetValue(bones[v * 8], out var own) ? own.Index[own.Grid.Nearest(positions[v])] : all.Nearest(positions[v]);
            values[nearest].CopyTo(bytes, v * element.Stride);
        }
    }

    public static Gta6VehicleBodyResult Build(byte[] templateData, ulong templateFlags, uint templateKind, IReadOnlyList<Gta6VehiclePart> parts,
        Gta6VehicleFit? fit = null, Gta6VehicleTextures? textures = null, IReadOnlyDictionary<string, Vector3>? modelBones = null,
        IReadOnlyDictionary<uint, Gta6GeometryWriter.Layout>? skinnedLayouts = null, List<string>? audit = null)
    {
        var wheels = parts.Where(IsWheelPart).ToList();
        parts = [.. parts.Where(part => !IsWheelPart(part)).Select(part => fit?.Apply(part) ?? part)];
        var notes = new List<string>();
        var resource = new Gta6Resource(templateData, templateFlags);
        long drawable = templateKind switch
        {
            Gta6DrawableFile.FragmentKind => resource.PointerAt(0x18),
            Gta6DrawableFile.DrawableKind => 0,
            _ => throw new InvalidDataException($"GTA VI resource type {templateKind} is not a vehicle body."),
        };
        var file = Gta6DrawableFile.Load(templateData, templateFlags, templateKind);
        var template = file.Drawables[0];
        if (template.StreamedClusters.Count > 0)
            throw new NotSupportedException("Donor bodies with streamed geometry are not supported.");
        var skeleton = template.Skeleton ?? throw new InvalidDataException("The donor body has no skeleton.");
        parts = [.. parts, .. PlaceWheels(wheels, modelBones, skeleton.ToSkeleton(), notes)];
        parts = [.. parts.Select(part => LampOf(part, skeleton) is { } lamp ? part with { Bone = lamp, Kind = Gta6VehiclePart.Light } : part)];
        parts = DropStackedGlass([.. parts], notes);
        parts = SortGlass([.. parts], notes);
        parts = LiftOverlays([.. parts], notes);
        parts = AssignByPosition([.. parts], template, skeleton, notes);
        if (Gta6PedPartConverter.HasEmbeddedTextures(resource, drawable))
            notes.Add("The donor body embeds textures; they stay.");
        var records = ShaderRecords(resource, drawable);
        bool Opaque(int shader) => shader < records.Length && Bucket(resource, records[shader]) is 0 or -1;
        var roles = new Dictionary<string, int>(ShaderRoles(template, notes, Opaque));
        if (audit != null)
        {
            foreach (var part in parts)
            {
                string bone = part.Bone.Split('.')[0];
                bool known = skeleton.Bones.Any(b => string.Equals(b.Name, bone, StringComparison.OrdinalIgnoreCase));
                audit.Add($"PART	{part.Bone}	{part.Object}	{part.Material}	{part.Shader}	{part.Layer}	{part.Category}	{part.Indices.Length / 3}	{(known ? bone : "BODY")}");
            }
            // The donor's own geometry by bone (most detailed level): what each bone carries, with which shader.
            foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
                foreach (var group in VertexBones(geometry).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b))
                {
                    string name = skeleton.Bones[group.Key].Name;
                    bool ours = parts.Any(part => string.Equals(part.Bone.Split('.')[0], name, StringComparison.OrdinalIgnoreCase));
                    audit.Add($"DONOR	{name}	{geometry.ShaderIndex}	{template.Shaders[geometry.ShaderIndex].NameHash:X8}	{Bucket(resource, records[geometry.ShaderIndex])}	{group.Count()}	{(ours ? "ours" : "-")}");
                }
            foreach (var (role, shader) in roles)
                audit.Add($"ROLE	{role}	{shader}	{template.Shaders[shader].NameHash:X8}	{Bucket(resource, records[shader])}");
        }

        var unmatched = parts.Select(p => p.Bone.Split('.')[0]).Distinct()
            .Where(b => !skeleton.Bones.Any(s => string.Equals(s.Name, b, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unmatched.Count > 0)
            notes.Add($"Moving with the body (no donor bone of that name): {string.Join(", ", unmatched)}.");

        var patch = templateData.AsSpan(0, (int)resource.SystemSize).ToArray();
        MoveHinges(resource, patch, drawable, skeleton, modelBones, fit, notes);
        var appended = new List<(byte[] Bytes, Action<long> Placed)>();
        var graphics = new List<(byte[] Bytes, Action<long> Placed)>();
        var replacedPointers = new HashSet<long>();
        var declarationUses = new Dictionary<long, int>();
        var lodModels = new long[4][];
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            lodModels[lod] = models < 0 ? [] : resource.PointerArray(models);
            foreach (long model in lodModels[lod])
                foreach (long geometry in resource.PointerArray(model + 0x08))
                {
                    long vertexBuffer = resource.PointerAt(geometry + 0x08);
                    long declaration = resource.PointerAt(vertexBuffer + 0x40);
                    declarationUses[declaration] = declarationUses.GetValueOrDefault(declaration) + 1;
                    replacedPointers.Add(vertexBuffer + 0x18);
                    replacedPointers.Add(resource.PointerAt(resource.PointerAt(geometry + 0x40)) + 0x18);
                }
        }

        // Each shader's layouts (from every level that has it).
        var partBones = parts.Select(part => BoneIndex(skeleton, part.Bone)).ToArray();
        int modelTriangles = parts.Sum(part => part.Indices.Length / 3);
        var slotsByLod = new List<Slot>[4];
        var shaderSignatures = new Dictionary<int, HashSet<string>>();
        for (int lod = 0; lod < 4; lod++)
        {
            slotsByLod[lod] = [];
            var templateGeometries = template.Model.Lods[lod];
            int index = 0;
            foreach (long model in lodModels[lod])
            {
                var geometryOffsets = resource.PointerArray(model + 0x08);
                for (int i = 0; i < geometryOffsets.Length; i++, index++)
                {
                    if (index >= templateGeometries.Count)
                        throw new InvalidDataException($"LOD {lod} of the donor body does not read completely.");
                    var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometryOffsets[i] + 0x08), resource.PointerAt(geometryOffsets[i] + 0x40));
                    var slot = new Slot(lod, model, i, geometryOffsets[i], templateGeometries[index], layout, Signature(layout));
                    slotsByLod[lod].Add(slot);
                    shaderSignatures.TryAdd(slot.Template.ShaderIndex, []);
                    shaderSignatures[slot.Template.ShaderIndex].Add(slot.Signature);
                }
            }
        }

        // The textured parts' shader (it gets the model's colour map): one that draws its colour map as it is, i.e. takes a
        // colour, a normal and a specular map. (The body material, with its long slot list, colours each vertex from a
        // material table by the ID in its s24 value and leaves the map aside: chrome and badges came out as brown leather.)
        // Of those: one whose geometries carry bone indices (doors, steering wheel move), not on glass or lamp bones, in the
        // opaque pass already, then the most of it on the cab's inside, then on the body. One drawn in a later pass is moved
        // to the opaque one (see MakeOpaque): solid parts must write depth or the cab shows through them.
        // A shader of the opaque pass always wins: a program made for a later pass (412DA645, the decal-like one) still
        // drew without holding its depth once moved, and overlapping parts (a chrome strip over black plastic, 0.2 to 6 mm
        // apart) flickered in turn (sierra25's rear bumper, grille, bed and cab, 2026-12-13). When the donor draws that
        // opaque program only on geometry without bone indices, a layout of it with bone indices comes from another vehicle
        // (skinnedLayouts, by program: GTA VI's own textured vehicle program 5A693BBE takes 8-bit indices, e.g. devanity).
        int texturedShader = -1;
        if (textures != null && parts.Any(part => part.Category == Gta6VehiclePart.Textured))
        {
            var detailed = slotsByLod.First(slots => slots.Count > 0);
            // Never the paint or glass shader: those parts keep their own texture coordinates, not the colour map's.
            var taken = new[] { Gta6VehiclePart.Paint, Gta6VehiclePart.Glass }.Where(roles.ContainsKey).Select(role => roles[role]).ToHashSet();
            string BoneName(int bone) => bone >= 0 && bone < skeleton.Bones.Count ? skeleton.Bones[bone].Name.ToLowerInvariant() : "";
            var candidates = Enumerable.Range(0, records.Length)
                .Where(i => shaderSignatures.ContainsKey(i) && !taken.Contains(i))
                .Select(i =>
                {
                    var mine = slotsByLod.SelectMany(l => l).Where(slot => slot.Template.ShaderIndex == i).ToList();
                    var bones = detailed.Where(slot => slot.Template.ShaderIndex == i).SelectMany(slot => VertexBones(slot.Template)).Select(BoneName).ToList();
                    var parameters = TextureSlots(resource, records[i]).Select(slot => slot.Parameter).ToHashSet();
                    return (Shader: i,
                        Maps: parameters.Contains(DiffuseParameter) && parameters.Contains(BumpParameter) && parameters.Contains(SpecularParameter),
                        Skinned: mine.Any(slot => slot.Layout.Find(Gta6GeometryWriter.IndexSlot) != null),
                        Opaque: Opaque(i),
                        Lens: bones.Count(name => name.Length > 0 && (BoneRole(name) is "glass" or "light" || name.Contains("light", StringComparison.Ordinal))),
                        Inside: bones.Count(IsInteriorBone),
                        Body: bones.Count(name => name.Length > 0 && BoneRole(name) is "body" or "interior" or "panel" && !name.Contains("light", StringComparison.Ordinal)));
                })
                .Where(c => c.Maps && (c.Skinned || skinnedLayouts?.ContainsKey(template.Shaders[c.Shader].NameHash) == true)
                    && (c.Body > c.Lens || !c.Skinned && c.Opaque && c.Lens == 0))
                .OrderByDescending(c => c.Opaque).ThenByDescending(c => c.Inside).ThenByDescending(c => c.Body).ToList();
            texturedShader = candidates.Select(c => c.Shader).DefaultIfEmpty(-1).First();
            if (texturedShader >= 0)
            {
                roles[Gta6VehiclePart.Textured] = texturedShader;
                int bucket = Bucket(resource, records[texturedShader]);
                notes.Add($"Textured parts: the donor's shader {texturedShader} ({template.Shaders[texturedShader].NameHash:X8}) with the model's own textures" +
                    (bucket > 0 ? $", moved from render bucket {bucket} to the opaque pass." : "."));
            }
            else
                notes.Add("The donor has no shader drawing a colour map as it is (colour, normal and specular maps) on bone-indexed geometry: textured parts are drawn as trim.");
        }
        if (texturedShader < 0)
            parts = [.. parts.Select(part => part.Category == Gta6VehiclePart.Textured ? part with { Kind = Gta6VehiclePart.Trim } : part)];
        // The geometry new textured geometries are made like: the shader's, one with 16-bit bone indices first (any bone),
        // then 8-bit ones, then one without (everything moves with the body).
        int IndexWidth(Gta6GeometryWriter.Layout layout) => layout.Find(Gta6GeometryWriter.IndexSlot) switch
        {
            null => 0,
            { Format: Gta6GeometryWriter.R8Uint } or { Format: Gta6GeometryWriter.Rgba8Uint } => 1,
            _ => 2,
        };
        var texturedBase = texturedShader < 0 ? null : slotsByLod.SelectMany(l => l).Where(s => s.Template.ShaderIndex == texturedShader)
            .OrderByDescending(s => IndexWidth(s.Layout)).FirstOrDefault();
        if (texturedBase != null && IndexWidth(texturedBase.Layout) == 0
            && skinnedLayouts?.TryGetValue(template.Shaders[texturedShader].NameHash, out var skinned) == true)
        {
            texturedBase = texturedBase with { Layout = skinned, Signature = Signature(skinned) };
            notes.Add($"Textured parts: bone indices through a layout of program {template.Shaders[texturedShader].NameHash:X8} from another vehicle.");
        }

        int totalVertices = 0, totalTriangles = 0;
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (int lod = 0; lod < 4; lod++)
        {
            var slots = slotsByLod[lod];
            if (slots.Count == 0)
                continue;
            // As detailed as the donor's own level, give or take: a model with many more triangles is simplified (its
            // vertices merged on a grid, finer first) to at most twice the donor's count for the level.
            int budget = Math.Max(2000, 2 * slots.Sum(slot => slot.Template.Indices.Length / 3));
            float cell = 0;
            var levelParts = parts;
            for (float size = 0.005f; size < 0.12f && levelParts.Sum(part => part.Indices.Length / 3) > budget; size *= 1.5f)
                (cell, levelParts) = (size, [.. parts.Select(part => Simplify(part, size))]);
            if (cell > 0)
                notes.Add($"LOD {lod}: simplified ({cell * 100:0.#} cm grid) from {modelTriangles:N0} to {levelParts.Sum(part => part.Indices.Length / 3):N0} triangles " +
                    $"(the donor's has {budget / 2:N0}).");
            var byRole = levelParts.Select((part, i) => (part, bone: partBones[i])).Where(x => x.part.Indices.Length > 0).GroupBy(x => x.part.Category)
                .ToDictionary(g => g.Key, g => Pack(g.SelectMany(x => Pieces(x.part, x.bone))));

            var free = new List<Slot>(slots);
            var filled = new List<(Slot Slot, List<Piece> Pieces, int Shader)>();
            int shell = BoneIndex(skeleton, "bodyshell");
            foreach (var (role, bins) in byRole.OrderBy(r => r.Key == Gta6VehiclePart.Trim ? 1 : 0))
            {
                int shader = roles.GetValueOrDefault(role, roles[Gta6VehiclePart.Trim]);
                uint program = template.Shaders[shader].NameHash;
                foreach (var packed in bins)
                {
                    var bin = packed;
                    int Size(List<Piece> pieces) => pieces.Sum(piece => piece.Positions.Length);
                    int Triangles(List<Piece> pieces) => pieces.Sum(piece => piece.Indices.Length / 3);
                    // The model's own textures need their shader: a free geometry of it, else any free geometry rewritten in
                    // that shader's vertex layout (a geometry's declaration and stream header describe its layout; the
                    // shader reads its inputs through them).
                    if (role == Gta6VehiclePart.Textured && texturedBase != null)
                    {
                        if (!Fits(texturedBase.Layout, bin.Max(piece => piece.Bone)))
                            bin = [.. bin.Select(piece => piece.Bone > 255 ? piece with { Bone = shell } : piece)];
                        var own = free.FirstOrDefault(s => s.Template.ShaderIndex == shader)
                            ?? free.Where(s => s.Template.Indices.Length > 3).OrderByDescending(s => s.Template.VertexCount).FirstOrDefault()
                            ?? free.FirstOrDefault();
                        if (own == null)
                        {
                            notes.Add($"LOD {lod}: {Size(bin):N0} vertices of textured parts left out (no geometry left).");
                            continue;
                        }
                        free.Remove(own);
                        if (own.Template.ShaderIndex != shader)
                            own = own with { Layout = texturedBase.Layout, Signature = texturedBase.Signature };
                        filled.Add((own, bin, shader));
                        continue;
                    }
                    // In order: a free geometry the shader is used with (its own first), or of the same program (keeping its
                    // own shader: its own colours and textures); one of this kind already filled, with room; any free
                    // geometry (its own shader); any filled one with room. Bones past 255 move with the body where only
                    // 8-bit blend indices are left. Solid parts never take a shader of a later pass (see-through), and none
                    // takes the textured parts' shader (it samples the model's colour map with their coordinates).
                    bool solid = role is not (Gta6VehiclePart.Glass or Gta6VehiclePart.Light or Gta6VehiclePart.Lens);
                    bool Allowed(int other) => (!solid || Opaque(other)) && other != texturedShader;
                    (Slot? Slot, int Shader, int Merge) Pick(List<Piece> pieces, bool anyShader)
                    {
                        int top = pieces.Max(piece => piece.Bone);
                        var fitting = free.Where(s => Fits(s.Layout, top)).ToList();
                        if ((fitting.FirstOrDefault(s => s.Template.ShaderIndex == shader)
                             ?? fitting.FirstOrDefault(s => shaderSignatures[shader].Contains(s.Signature))) is { } own)
                            return (own, shader, -1);
                        if (fitting.FirstOrDefault(s => template.Shaders[s.Template.ShaderIndex].NameHash == program && Allowed(s.Template.ShaderIndex)) is { } same)
                            return (same, same.Template.ShaderIndex, -1);
                        int merge = filled.FindIndex(f => f.Shader == shader && Fits(f.Slot.Layout, top) && Size(f.Pieces) + Size(pieces) <= MaxVertices && Triangles(f.Pieces) + Triangles(pieces) <= MaxTriangles);
                        if (merge >= 0 || !anyShader)
                            return (null, shader, merge);
                        if (fitting.FirstOrDefault(s => Allowed(s.Template.ShaderIndex)) is { } any)
                            return (any, any.Template.ShaderIndex, -1);
                        return (null, shader, filled.FindIndex(f => Allowed(f.Shader) && Fits(f.Slot.Layout, top) && Size(f.Pieces) + Size(pieces) <= MaxVertices && Triangles(f.Pieces) + Triangles(pieces) <= MaxTriangles));
                    }
                    var pick = Pick(bin, anyShader: false);
                    if (pick.Slot == null && pick.Merge < 0 && bin.Any(piece => piece.Bone > 255))
                    {
                        bin = [.. bin.Select(piece => piece.Bone > 255 ? piece with { Bone = shell } : piece)];
                        notes.Add($"LOD {lod}: {role} parts on bones past 255 move with the body (the {role} geometries have 8-bit blend indices).");
                        pick = Pick(bin, anyShader: false);
                    }
                    if (pick.Slot == null && pick.Merge < 0)
                        pick = Pick(bin, anyShader: true);
                    if (role == Gta6VehiclePart.Textured && pick.Shader != shader)
                        notes.Add($"LOD {lod}: {bin.Sum(piece => piece.Positions.Length):N0} vertices of textured parts without the model's textures (too few geometries of its layout).");
                    if (pick.Slot != null)
                    {
                        if (pick.Shader != shader)
                            notes.Add($"LOD {lod}: some {role} parts are drawn with the donor's shader {pick.Shader} (its own for {role}: {shader}).");
                        free.Remove(pick.Slot);
                        filled.Add((pick.Slot, bin, pick.Shader));
                    }
                    else if (pick.Merge >= 0)
                        filled[pick.Merge] = (filled[pick.Merge].Slot, [.. filled[pick.Merge].Pieces, .. bin], filled[pick.Merge].Shader);
                    else
                        notes.Add($"LOD {lod}: {Size(bin):N0} vertices of {role} parts left out (the level has too few geometries).");
                }
            }
            // Geometries left over keep one empty triangle.
            foreach (var slot in free)
                filled.Add((slot, [new Piece([0, 1, 2], [Vector3.Zero, Vector3.Zero, Vector3.Zero], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                    [Vector2.Zero, Vector2.Zero, Vector2.Zero], shell)], slot.Template.ShaderIndex));

            if (audit != null)
                foreach (var (slot, pieces, shader) in filled)
                {
                    string role = roles.FirstOrDefault(r => r.Value == shader).Key ?? "?";
                    var boneNames = pieces.Select(piece => piece.Bone).Distinct().Select(b => b >= 0 && b < skeleton.Bones.Count ? skeleton.Bones[b].Name : $"#{b}");
                    audit.Add($"SLOT	{lod}	{Array.IndexOf(lodModels[lod], slot.Model)}.{slot.InModel}	{slot.Template.ShaderIndex}	{shader}	{template.Shaders[shader].NameHash:X8}	{Bucket(resource, records[shader])}	{role}	" +
                        $"{pieces.Sum(piece => piece.Positions.Length)}	{pieces.Sum(piece => piece.Indices.Length / 3)}	{string.Join(",", boneNames)}");
                }
            var flatOffsets = slots.Select(s => s.Offset).ToArray();
            var flatLayouts = slots.Select(s => s.Layout).ToArray();
            var flatGeometries = slots.Select(s => s.Template).ToList();
            var boxes = new Dictionary<long, (Vector3, Vector3)>();
            var usedBones = new Dictionary<long, HashSet<int>>();
            foreach (var (slot, pieces, shader) in filled)
            {
                var positions = pieces.SelectMany(p => p.Positions).ToArray();
                var normals = pieces.SelectMany(p => p.Normals).ToArray();
                var uvs = pieces.SelectMany(p => p.TexCoords).ToArray();
                var indices = new List<ushort>();
                var bones = new ushort[positions.Length * 8];
                var weights = new byte[positions.Length * 8];
                int at = 0;
                foreach (var piece in pieces)
                {
                    indices.AddRange(piece.Indices.Select(i => checked((ushort)(i + at))));
                    for (int v = 0; v < piece.Positions.Length; v++)
                    {
                        bones[(at + v) * 8] = (ushort)piece.Bone;
                        weights[(at + v) * 8] = 255;
                    }
                    usedBones.TryAdd(slot.Model, []);
                    usedBones[slot.Model].Add(piece.Bone);
                    at += piece.Positions.Length;
                }
                if (slot.Layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R8Uint } && bones.Any(b => b > 255))
                    throw new NotSupportedException("A donor geometry addresses bones with 8-bit indices; a part's bone is past 255.");
                // The other vertex values (colours, further texture coordinates) as the donor's geometries of the same shader
                // have them: the body material keeps a material ID in them (paint, leather, plastic). Not for glass: the donor
                // glass's own values (window IDs, 5D/5E/61/62 FF FF FF ...) tinted the model's panes red, copied once, per
                // vertex or with the donor's texture coordinates alike (contender, 2026-12-11); the level's common value keeps
                // them clear (still so with the addon's own vehicleinfo, 2026-12-13).
                bool isGlass = roles.TryGetValue(Gta6VehiclePart.Glass, out int glassShader) && shader == glassShader;
                var sameShader = isGlass ? new List<Slot>() : slotsByLod.SelectMany(l => l).Where(s => s.Template.ShaderIndex == shader).ToList();
                var tangents = Tangents(positions, normals, uvs, [.. indices]);
                Dictionary<int, byte[]> raw;
                try
                {
                    raw = sameShader.Count == 0 ? throw new InvalidDataException()
                        : Gta6PedPartConverter.TransferFromTemplate(resource, slot.Layout, positions, [.. sameShader.Select(s => s.Offset)],
                            [.. sameShader.Select(s => s.Layout)], [.. sameShader.Select(s => s.Template)], uniform: true);
                }
                catch (InvalidDataException)
                {
                    raw = Gta6PedPartConverter.TransferFromTemplate(resource, slot.Layout, positions, flatOffsets, flatLayouts, flatGeometries, uniform: true);
                }
                if (raw.ContainsKey(DamageSlot))
                    TransferDamage(resource, slot.Layout, positions, bones, slotsByLod.SelectMany(l => l), raw);
                var gLow = positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
                var gHigh = positions.Aggregate(new Vector3(float.MinValue), Vector3.Max);
                var encoded = Gta6GeometryWriter.Encode(slot.Layout, new Gta6GeometryWriter.Mesh
                {
                    Positions = positions,
                    Normals = normals,
                    Tangents = tangents,
                    TexCoords = uvs,
                    Bones = bones,
                    Weights = weights,
                    Raw = raw,
                    Indices = [.. indices],
                }, gLow, gHigh);
                int boneCount = resource.U16(slot.Offset + 0x2C);
                Gta6PedPartConverter.PatchGeometry(resource, patch, appended, graphics, declarationUses, slot.Offset, encoded, boneCount);
                long shaders = resource.PointerAt(slot.Model + 0x20);
                if (shaders >= 0)
                    BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)(shaders + slot.InModel * 2)), (ushort)shader);
                boxes[slot.Offset] = (encoded.Minimum, encoded.Maximum);
                if (pieces.Count > 1 || pieces[0].Indices.Length > 3 || pieces[0].Positions[0] != Vector3.Zero)
                {
                    totalVertices += positions.Length;
                    totalTriangles += encoded.Triangles;
                    if (lod == 0)
                        (low, high) = (Vector3.Min(low, encoded.Minimum), Vector3.Max(high, encoded.Maximum));
                }
            }

            // Models: +18 bounds (the union first when there are several geometries; w repeats x), +28 the bit mask of the
            // bones used (when the model's bone count is the skeleton's).
            foreach (long model in lodModels[lod])
            {
                var mine = slots.Where(s => s.Model == model).OrderBy(s => s.InModel).ToList();
                var list = mine.Select(s => boxes[s.Offset]).ToList();
                var union = (list.Select(b => b.Item1).Aggregate(Vector3.Min), list.Select(b => b.Item2).Aggregate(Vector3.Max));
                long boundsAt = resource.PointerAt(model + 0x18);
                var all = mine.Count > 1 ? [union, .. list] : list;
                if (boundsAt >= 0)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        Gta6PedPartConverter.WriteBox(patch.AsSpan((int)boundsAt + i * 0x20), all[i].Item1);
                        Gta6PedPartConverter.WriteBox(patch.AsSpan((int)boundsAt + i * 0x20 + 0x10), all[i].Item2);
                    }
                }
                long mask = resource.PointerAt(model + 0x28);
                if (mask >= 0 && resource.U16(model + 0x14) == skeleton.Bones.Count && usedBones.TryGetValue(model, out var used))
                    foreach (int bone in used)
                        patch[mask + bone / 8] |= (byte)(1 << (bone % 8));
            }
        }
        if (low.X == float.MaxValue)
            throw new InvalidDataException("No geometry was written.");

        // The drawable's bounds: +20 sphere centre, +2C radius, +30 minimum, +40 maximum.
        var root = patch.AsSpan((int)drawable);
        Gta6PedPartConverter.WriteVector(root[0x20..], (low + high) / 2);
        BinaryPrimitives.WriteSingleLittleEndian(root[0x2C..], Vector3.Distance(low, high) / 2);
        Gta6PedPartConverter.WriteVector(root[0x30..], low);
        Gta6PedPartConverter.WriteVector(root[0x40..], high);
        // Its levels' distances (+70 .. +7C; 9998 = no limit): the donor switches its close bodies away at 15 m (_hi) and
        // 30 m (_mid), scaled by a level-of-detail factor that follows the frame rate and the camera's zoom. The model's far
        // levels are much simpler than its close one (simplified, and textured parts drawn black where the donor's far body
        // has no shader for a colour map), so every switch showed as flicker: parts blinking black, a bumper's shadow of a
        // shape in the bed (sierra25, 2026-12-13; 4x farther still switched for a zoomed or overhead camera). Each body
        // keeps its most detailed level at every distance: none switches away.
        for (int level = 0; level < 4; level++)
        {
            float distance = BinaryPrimitives.ReadSingleLittleEndian(root[(0x70 + level * 4)..]);
            if (distance > 0 && distance < 9000)
                BinaryPrimitives.WriteSingleLittleEndian(root[(0x70 + level * 4)..], NoLimit);
        }

        var pixels = new List<(byte[] Bytes, Action<long> Placed)>();
        if (texturedShader >= 0)
        {
            EmbedTextures(resource, patch, drawable, texturedShader, textures!, appended, pixels, notes);
            MakeOpaque(patch, records[texturedShader]);
        }

        // The graphics section holds the geometry's vertex and index data. When nothing else points into it, it is rebuilt
        // from the new data alone; otherwise (embedded textures, a fragment's other drawables) the new data goes after it.
        bool keepGraphics = false;
        for (long at = 0; at + 8 <= resource.SystemSize; at += 8)
            if (BinaryPrimitives.ReadUInt64LittleEndian(templateData.AsSpan((int)at)) >> 28 == 6 && !replacedPointers.Contains(at))
            {
                keepGraphics = true;
                break;
            }
        if (keepGraphics)
            notes.Add("Other data lives in the donor's graphics section; it is kept and the new geometry added after it.");
        var graphicsData = new List<byte>(keepGraphics ? templateData.AsSpan((int)resource.SystemSize).ToArray() : []);
        // Texture pixels on 4 KB boundaries (their tiles' size), first.
        foreach (var (bytes, placed) in pixels)
        {
            Gta6PedPartConverter.Pad(graphicsData, 0x1000);
            placed(graphicsData.Count);
            graphicsData.AddRange(bytes);
        }
        foreach (var (bytes, placed) in graphics.OrderByDescending(item => item.Bytes.Length))
        {
            Gta6PedPartConverter.Pad(graphicsData, 16);
            placed(graphicsData.Count);
            graphicsData.AddRange(bytes);
        }
        Gta6PedPartConverter.Pad(graphicsData, 16);
        if (graphicsData.Count > ChunkSize)
            Gta6PedPartConverter.Pad(graphicsData, (int)ChunkSize);

        // New system data (declaration copies) after the old, none of it across the boundary between the section's two
        // memory chunks (a multiple of 64 KB, then the rest).
        var systemData = new List<byte>(patch);
        var placements = PlaceAppended(patch.Length, appended.Select(a => a.Bytes.Length).ToList());
        for (int i = 0; i < appended.Count; i++)
        {
            while (systemData.Count < placements[i])
                systemData.Add(0);
            appended[i].Placed(placements[i]);
            systemData.AddRange(appended[i].Bytes);
        }
        Gta6PedPartConverter.Pad(systemData, 16);
        var systemBytes = systemData.ToArray();
        patch.CopyTo(systemBytes, 0);

        long pageMap = resource.PointerAt(0x08);
        if (pageMap >= 0)
        {
            systemBytes[pageMap + 8] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(systemBytes.Length).Count;
            systemBytes[pageMap + 9] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(graphicsData.Count).Count;
        }
        ulong flags = ((ulong)(uint)graphicsData.Count | (templateFlags >> 32 & 0xF)) << 32 | (ulong)(uint)systemBytes.Length | (templateFlags & 0xF);
        var data = new byte[systemBytes.Length + graphicsData.Count];
        systemBytes.CopyTo(data, 0);
        graphicsData.CopyTo(data, systemBytes.Length);
        notes.Insert(0, $"{totalVertices:N0} vertices and {totalTriangles:N0} triangles over {lodModels.Count(m => m.Length > 0)} levels of detail; " +
            $"system {systemBytes.Length:N0} bytes (was {resource.SystemSize:N0}), graphics {graphicsData.Count:N0}.");
        return new Gta6VehicleBodyResult(data, flags, totalVertices, totalTriangles, notes);
    }

    /// <summary>A preview of a built body's most detailed level as a Wavefront OBJ: one object per geometry, named after its shader.</summary>
    public static void WriteObj(byte[] data, ulong flags, uint kind, string path)
    {
        var drawable = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        using var writer = new StreamWriter(path);
        int based = 1, n = 0;
        foreach (var geometry in drawable.Model.Lods.First(lod => lod.Count > 0))
        {
            writer.WriteLine($"o g{n++}_shader{geometry.ShaderIndex}");
            var positions = geometry.Positions();
            foreach (var p in positions)
                writer.WriteLine(FormattableString.Invariant($"v {p.X} {p.Y} {p.Z}"));
            for (int i = 0; i + 2 < geometry.Indices.Length; i += 3)
                writer.WriteLine($"f {geometry.Indices[i] + based} {geometry.Indices[i + 1] + based} {geometry.Indices[i + 2] + based}");
            based += positions.Length;
        }
    }

    /// <summary>A fragment drawable's shader's texture references (each slot's reference and name record), as hex.</summary>
    public static IEnumerable<string> DescribeShader(byte[] data, ulong flags, int shaderIndex)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = resource.PointerAt(0x18);
        long shader = resource.PointerArray(resource.PointerAt(drawable + 0x10) + 0x10)[shaderIndex];
        yield return $"shader at 0x{shader:X}: {Convert.ToHexString(resource.Slice(shader, 0x40))}";
        foreach (var (parameter, slot) in TextureSlots(resource, shader))
        {
            long reference = resource.PointerAt(slot);
            if (reference < 0)
                continue;
            long record = resource.PointerAt(reference + 0x30);
            yield return $" {parameter:X8} ref 0x{reference:X}: {Convert.ToHexString(resource.Slice(reference, 0x80))}";
            if (record >= 0)
                yield return $"    record 0x{record:X}: {Convert.ToHexString(resource.Slice(record - 0x10, 0x30))}";
        }
    }

    /// <summary>
    /// Each geometry of a body's most detailed level: how many of its meshlets' bounding spheres (decoded the way
    /// <see cref="Gta6GeometryWriter.MeshletSphere"/> writes them) hold all their vertices, and what the meshlets keep in
    /// the bits the writer leaves zero (word 2 bits 24-31, word 3 bits 12-31).
    /// </summary>
    public static IEnumerable<string> DescribeMeshlets(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        int lod = Enumerable.Range(0, 4).First(l => template.Model.Lods[l].Count > 0);
        int index = 0;
        foreach (long model in resource.PointerArray(resource.PointerAt(drawable + 0x50 + lod * 8)))
            foreach (long geometry in resource.PointerArray(model + 0x08))
            {
                var g = template.Model.Lods[lod][index++];
                var positions = g.Positions();
                long descriptor = resource.PointerAt(geometry + 0x40);
                long indexData = resource.PointerAt(resource.PointerAt(descriptor) + 0x18);
                int count = Gta6Resource.U16(resource.Slice(indexData, 2));
                int triangles = (int)Gta6Resource.U32(resource.Slice(indexData + 4, 4));
                long referenceStart = indexData + 12 + 16L * count + 4L * triangles;
                int contained = 0;
                float worst = 0, radiusSum = 0, reachSum = 0;
                var high2 = new Dictionary<uint, int>();
                var high3 = new Dictionary<uint, int>();
                for (int m = 0; m < count; m++)
                {
                    var meshlet = resource.Slice(indexData + 12 + 16L * m, 16);
                    uint w0 = Gta6Resource.U32(meshlet), w1 = Gta6Resource.U32(meshlet[4..]), w2 = Gta6Resource.U32(meshlet[8..]), w3 = Gta6Resource.U32(meshlet[12..]);
                    int vertices = (int)(w0 & 0x7F) + 1;
                    int reference = (int)(w1 & 0xFFFF) | (int)((w0 >> 14) & 1) << 16;
                    float radius = (float)BitConverter.UInt16BitsToHalf((ushort)(w0 >> 16));
                    var centre = new Vector3((int)(w2 & 0xFFF) - 0x800 + 0.5f, (int)((w2 >> 12) & 0xFFF) - 0x800 + 0.5f, (int)(w3 & 0xFFF) - 0x800 + 0.5f) / 16;
                    float reach = 0;
                    for (int i = 0; i < vertices; i++)
                    {
                        int v = Gta6Resource.U16(resource.Slice(referenceStart + 2L * (reference + i), 2));
                        if (v < positions.Length)
                            reach = Math.Max(reach, Vector3.Distance(centre, positions[v]));
                    }
                    if (reach <= radius + 0.002f)
                        contained++;
                    worst = Math.Max(worst, reach - radius);
                    radiusSum += radius;
                    reachSum += reach;
                    high2[w2 >> 24] = high2.GetValueOrDefault(w2 >> 24) + 1;
                    high3[w3 >> 12] = high3.GetValueOrDefault(w3 >> 12) + 1;
                }
                string Top(Dictionary<uint, int> d) => string.Join(" ", d.OrderByDescending(e => e.Value).Take(4).Select(e => $"{e.Key:X}x{e.Value}"));
                yield return $"shader {g.ShaderIndex,2} meshlets {count,5} spheres holding their vertices {contained,5} worst overshoot {worst * 100,7:0.0} cm " +
                    $"mean radius {(count > 0 ? radiusSum / count : 0):0.000} mean reach {(count > 0 ? reachSum / count : 0):0.000} | w2>>24: {Top(high2)} | w3>>12 ({high3.Count} values): {Top(high3)}";
            }
    }

    /// <summary>Each shader of a body's most detailed level: program, texture slots, and the bones its geometries sit on.</summary>
    public static IEnumerable<string> DescribeShaders(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        var shaders = resource.PointerArray(resource.PointerAt(drawable + 0x10) + 0x10);
        var lod = template.Model.Lods.First(g => g.Count > 0);
        var named = new[] { "DiffuseTex", "BumpTex", "SpecularTex", "EmissiveTex" }.ToDictionary(n => Hashing.GtaHash.Joaat(n), n => n[..1]);
        for (int i = 0; i < shaders.Length; i++)
        {
            var geometries = lod.Where(g => g.ShaderIndex == i).ToList();
            var bones = geometries.SelectMany(VertexBones).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b)
                .OrderByDescending(g => g.Count()).Take(6).Select(g => skeleton.Bones[g.Key].Name);
            var slots = TextureSlots(resource, shaders[i]);
            yield return $"shader {i,2} {template.Shaders[i].NameHash:X8} bucket {Bucket(resource, shaders[i]),2} slots {slots.Count,2} {string.Concat(slots.Select(s => named.GetValueOrDefault(s.Parameter, "")))} " +
                $"geoms {geometries.Count} tris {geometries.Sum(g => g.Indices.Length / 3),6} bones {string.Join(",", bones)}";
        }
    }

    /// <summary>
    /// For each geometry of a body's most detailed level: the commonest values of the vertex element in <paramref name="slot"/>
    /// (as hex) and the bones the vertices having each sit on.
    /// </summary>
    public static IEnumerable<string> DescribeVertexValues(byte[] data, ulong flags, uint kind, int slot)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        var lod = template.Model.Lods.First(g => g.Count > 0);
        var offsets = resource.PointerArray(resource.PointerAt(drawable + 0x50)).SelectMany(model => resource.PointerArray(model + 0x08)).ToArray();
        for (int g = 0; g < lod.Count && g < offsets.Length; g++)
        {
            long vertexBuffer = resource.PointerAt(offsets[g] + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            int found = Array.FindIndex(elements, e => e.Slot == slot);
            if (found < 0)
                continue;
            var element = elements[found];
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var bones = VertexBones(lod[g]);
            var groups = Enumerable.Range(0, lod[g].VertexCount)
                .GroupBy(v => Convert.ToHexString(stream, element.Offset + v * element.Stride, element.Stride))
                .OrderByDescending(group => group.Count()).Take(4);
            foreach (var group in groups)
            {
                var names = group.Select(v => bones[v]).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b)
                    .OrderByDescending(b => b.Count()).Take(5).Select(b => skeleton.Bones[b.Key].Name);
                yield return $"g{g,2} shader {lod[g].ShaderIndex,2} s{slot} {group.Key} x{group.Count(),6} bones {string.Join(",", names)}";
            }
        }
    }

    /// <summary>The models of a body's most detailed level and their first geometry's structures, as hex.</summary>
    public static IEnumerable<string> DescribeModels(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = resource.PointerAt(0x18);
        foreach (long model in resource.PointerArray(resource.PointerAt(drawable + 0x50)))
        {
            yield return $"model 0x{model:X}: {Convert.ToHexString(resource.Slice(model, 0x40))}";
            long shaderIndices = resource.PointerAt(model + 0x20);
            var all = resource.PointerArray(model + 0x08);
            for (int g = 0; g < all.Length; g++)
            {
                long vbg = resource.PointerAt(all[g] + 0x08);
                yield return $"  g{g} shader {resource.U16(shaderIndices + g * 2),2} geo+20 {Convert.ToHexString(resource.Slice(all[g] + 0x20, 0x20))} vb+08 {Convert.ToHexString(resource.Slice(vbg + 0x08, 0x10))} decl+138 {resource.U32(resource.PointerAt(vbg + 0x40) + 0x138):X8}";
            }
            long geometry = all[0];
            yield return $"  geometry 0x{geometry:X}: {Convert.ToHexString(resource.Slice(geometry, 0x60))}";
            long vb = resource.PointerAt(geometry + 0x08), descriptor = resource.PointerAt(geometry + 0x40);
            yield return $"  vertex buffer 0x{vb:X}: {Convert.ToHexString(resource.Slice(vb, 0x50))}";
            yield return $"  descriptor 0x{descriptor:X}: {Convert.ToHexString(resource.Slice(descriptor, 0x30))}";
            long ib = resource.PointerAt(descriptor);
            yield return $"  index buffer 0x{ib:X}: {Convert.ToHexString(resource.Slice(ib, 0x30))}";
        }
    }

    /// <summary>The resource root's page map (root +08), as hex.</summary>
    public static string DescribePageMap(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long map = resource.PointerAt(0x08);
        return map < 0 ? "none" : $"at 0x{map:X}: " + Convert.ToHexString(resource.Slice(map, 0x40));
    }

    /// <summary>Each geometry of a fragment's main drawable (most detailed level): its vertex count, buffer size and streams.</summary>
    public static IEnumerable<string> DescribeStreams(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long root = resource.PointerAt(0x18);
        foreach (long model in resource.PointerArray(resource.PointerAt(root + 0x50)))
        {
            var geometries = resource.PointerArray(model + 0x08);
            long shaderIndices = resource.PointerAt(model + 0x20);
            for (int g = 0; g < geometries.Length; g++)
            {
                long geometry = geometries[g];
                int shader = shaderIndices < 0 ? -1 : resource.U16(shaderIndices + g * 2);
                long vertexBuffer = resource.PointerAt(geometry + 0x08);
                long declaration = resource.PointerAt(vertexBuffer + 0x40);
                int count = (int)(resource.U32(declaration + Gta6GeometryWriter.DeclarationCount) >> 10);
                var streams = new List<string>();
                for (int slot = 0; slot < Gta6GeometryWriter.SlotCount; slot++)
                    if (resource.U8(declaration + Gta6GeometryWriter.DeclarationStrides + slot) is > 0 and var stride)
                        streams.Add($"s{slot}:f{resource.U8(declaration + Gta6GeometryWriter.DeclarationFormats + slot)}x{stride}@{resource.U32(declaration + slot * 4):X}");
                yield return $"shader {shader,2} count {count,6} {string.Join(" ", streams.Select(x => x[..x.IndexOf('@')]))}";
            }
        }
    }

    static readonly uint DiffuseParameter = Hashing.GtaHash.Joaat("DiffuseTex"), BumpParameter = Hashing.GtaHash.Joaat("BumpTex"),
        SpecularParameter = Hashing.GtaHash.Joaat("SpecularTex"), EmissiveParameter = Hashing.GtaHash.Joaat("EmissiveTex");

    // The shader a shader group's shader i takes its textures through: (parameter hash, pointer slot) of each.
    static List<(uint Parameter, long Slot)> TextureSlots(Gta6Resource resource, long shader)
    {
        var slots = new List<(uint, long)>();
        long layout = resource.PointerAt(shader + 0x20), pointers = resource.PointerAt(shader + 0x10);
        int count = layout < 0 || pointers < 0 ? 0 : resource.U8(layout + 1);
        for (int i = 0; i < count; i++)
            slots.Add((resource.U32(layout + 8 + i * 8), pointers + i * 8));
        return slots;
    }

    // The model's textures embedded in the shader group (+08: a dictionary {+18 u32 1; +20 atArray of u32 joaat keys,
    // sorted; +30 atArray of texture blocks}), and the textured shader's colour, normal and specular slots pointed at them
    // through references of their own (the donor's are shared with its other shaders). A reference (0x50) names its
    // texture at +30 through a record: a tagged pointer to {u32 6; u32 0; u32 joaat(name); u32 0} 0x10 before it, then
    // the name's 64-bit hash. The game finds an embedded texture by those hashes.
    // The 64-bit name hash of the texture a shader's slot names (reference +30 -> record: hash at +08), if any.
    static ulong? TextureHash(Gta6Resource resource, long slot)
    {
        long reference = resource.PointerAt(slot);
        long record = reference < 0 ? -1 : resource.PointerAt(reference + 0x30);
        return record < 0 ? null : resource.U64(record + 8);
    }

    // Texture name hashes two or more shaders of a shader group name.
    static HashSet<ulong> SharedTextureHashes(Gta6Resource resource, long group)
    {
        var users = new Dictionary<ulong, HashSet<long>>();
        foreach (long shader in resource.PointerArray(group + 0x10))
            foreach (var (_, slot) in TextureSlots(resource, shader))
                if (TextureHash(resource, slot) is ulong hash)
                {
                    if (!users.TryGetValue(hash, out var set))
                        users[hash] = set = [];
                    set.Add(shader);
                }
        return [.. users.Where(u => u.Value.Count >= 2).Select(u => u.Key)];
    }

    static void EmbedTextures(Gta6Resource resource, byte[] patch, long drawable, int shaderIndex, Gta6VehicleTextures textures,
        List<(byte[] Bytes, Action<long> Placed)> appended, List<(byte[] Bytes, Action<long> Placed)> pixels, List<string> notes)
    {
        long group = resource.PointerAt(drawable + 0x10);
        long shader = resource.PointerArray(group + 0x10)[shaderIndex];
        string prefix = textures.Name.ToLowerInvariant();
        var flat = new byte[16 * 16 * 4];
        var plain = new byte[16 * 16 * 4];
        var dark = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            (flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2], flat[i * 4 + 3]) = (255, 128, 128, 255);   // BGRA: x 0.5, y 0.5, z 1
            (plain[i * 4], plain[i * 4 + 1], plain[i * 4 + 2], plain[i * 4 + 3]) = (64, 64, 64, 255);
            dark[i * 4 + 3] = 255;
        }
        var slots = TextureSlots(resource, shader);
        // The colour map always; a flat normal, a plain specular and a dark emissive map (the donor's would glow its own
        // pattern over the model) only for the slots the shader has.
        var maps = new List<(uint Parameter, Texture Texture, bool Srgb)> { (DiffuseParameter, textures.Atlas(), true) };
        // A normal or specular map the shader shares with other shaders of the body is one of the game's own defaults
        // (engine-resident, in no texture database: 5A693BBE's specular 78D93E08A015F5B5 and normal AD54F974B44DD962): it
        // stays, as the game's own materials keep it (a plain grey specular map of ours made black plastic glossy enough to
        // mirror the street in sparkles, sierra25's bed floor, 2026-12-13). Only a map of the donor's own parts is replaced.
        var shared = SharedTextureHashes(resource, group);
        bool Own(uint parameter) => slots.Where(s => s.Parameter == parameter).Any(s => TextureHash(resource, s.Slot) is ulong hash && !shared.Contains(hash));
        if (slots.Any(s => s.Parameter == BumpParameter) && Own(BumpParameter))
            maps.Add((BumpParameter, Imaging.TextureEncoder.Encode(prefix + "_flat_n", 16, 16, flat, TextureFormat.A8R8G8B8, 1), false));
        if (slots.Any(s => s.Parameter == SpecularParameter) && Own(SpecularParameter))
            maps.Add((SpecularParameter, Imaging.TextureEncoder.Encode(prefix + "_plain_s", 16, 16, plain, TextureFormat.A8R8G8B8, 1), false));
        if (slots.Any(s => s.Parameter == EmissiveParameter))
            maps.Add((EmissiveParameter, Imaging.TextureEncoder.Encode(prefix + "_dark_e", 16, 16, dark, TextureFormat.A8R8G8B8, 1), true));
        static ulong System(long at) => 0x5000_0000UL | (ulong)at;

        var entries = new List<(uint Joaat, byte[] Block)>();
        var blockAts = new Dictionary<byte[], long>(ReferenceEqualityComparer.Instance);
        foreach (var (parameter, texture, srgb) in maps)
        {
            string name = texture.Name;
            uint joaat = Hashing.GtaHash.Joaat(name);
            ulong hash = Gta6TextureDatabase.NameHash(name);
            // A name record: header, then a tagged pointer to it and the hash; its owner points at +10. Each owner needs a
            // record of its own: the game turns the record's pointer into an address in place when it loads, once per owner
            // (a shared record is turned twice and the load fails).
            Func<long> NameRecord()
            {
                var nameRecord = new byte[0x20];
                BinaryPrimitives.WriteUInt32LittleEndian(nameRecord, 6);
                BinaryPrimitives.WriteUInt32LittleEndian(nameRecord.AsSpan(8), joaat);
                BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x18), hash);
                long recordAt = 0;
                appended.Add((nameRecord, at =>
                {
                    recordAt = at;
                    BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x10), System(at) | 5);
                }));
                return () => recordAt + 0x10;
            }
            // The shader's own reference: a copy of its old one, naming the new texture.
            foreach (var (_, slot) in slots.Where(s => s.Parameter == parameter))
            {
                long old = resource.PointerAt(slot);
                if (old < 0)
                    continue;
                var record = NameRecord();
                var reference = resource.Slice(old, 0x50).ToArray();
                long slotAt = slot;
                appended.Add((reference, at =>
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(reference.AsSpan(0x30), System(record()));
                    BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)slotAt), System(at));
                }));
            }
            var blockRecord = NameRecord();
            var written = Gta6TextureWriter.Write(texture, Gta6TextureWriter.Dxgi(texture, srgb));
            var block = written.Block;
            pixels.Add((written.Pixels, at => BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x18), 0x6000_0000UL | (ulong)at)));
            entries.Add((joaat, block));
            appended.Add((block, at =>
            {
                BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x28), System(at + 0x50));
                BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x30), System(blockRecord()));
                blockAts[block] = at;
            }));
        }
        // Keys sorted, the blocks in the same order.
        var sorted = entries.OrderBy(e => e.Joaat).ToList();
        var keys = new byte[Math.Max(16, sorted.Count * 4)];
        for (int i = 0; i < sorted.Count; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(keys.AsSpan(i * 4), sorted[i].Joaat);
        var pointerArray = new byte[sorted.Count * 8];
        long keysAt = 0, pointersAt = 0;
        appended.Add((keys, at => keysAt = at));
        appended.Add((pointerArray, at =>
        {
            pointersAt = at;
            for (int i = 0; i < sorted.Count; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(pointerArray.AsSpan(i * 8), System(blockAts[sorted[i].Block]));
        }));
        var dictionary = new byte[0x40];
        appended.Add((dictionary, at =>
        {
            var span = dictionary.AsSpan();
            uint counts = (uint)sorted.Count | (uint)sorted.Count << 16;
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x18..], 1);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x20..], System(keysAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x28..], counts);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x30..], System(pointersAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x38..], counts);
            BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)group + 0x08), System(at));
        }));
        notes.Add($"Embedded {maps[0].Texture.Name} ({maps[0].Texture.Width}x{maps[0].Texture.Height}, {maps[0].Texture.Levels} mips)" +
            (maps.Count > 1 ? $" and {string.Join(", ", maps.Skip(1).Select(m => m.Texture.Name))}" : "") + $" for shader {shaderIndex}.");
    }

    // Where each appended item goes (16-byte aligned after the old data), so that none crosses the boundary between the
    // section's memory chunks once its final size is known.
    static long[] PlaceAppended(long start, List<int> sizes)
    {
        var placed = new long[sizes.Count];
        long boundary = 0;
        for (int round = 0; round < 8; round++)
        {
            long at = start;
            for (int i = 0; i < sizes.Count; i++)
            {
                at = (at + 15) & ~15L;
                if (boundary > 0 && at < boundary && at + sizes[i] > boundary)
                    at = boundary;
                placed[i] = at;
                at += sizes[i];
            }
            long end = (at + 15) & ~15L;
            long next = end > ChunkSize && end % ChunkSize != 0 ? end / ChunkSize * ChunkSize : 0;
            if (next == boundary)
                return placed;
            boundary = next;
        }
        return placed;
    }

    // Per-vertex tangents from the texture coordinates (handedness in w), perpendicular to the normals.
    static Vector4[] Tangents(Vector3[] positions, Vector3[] normals, Vector2[] uvs, ushort[] indices)
    {
        var tan = new Vector3[positions.Length];
        var bit = new Vector3[positions.Length];
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            int a = indices[t], b = indices[t + 1], c = indices[t + 2];
            Vector3 e1 = positions[b] - positions[a], e2 = positions[c] - positions[a];
            Vector2 d1 = uvs[b] - uvs[a], d2 = uvs[c] - uvs[a];
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-12f)
                continue;
            float r = 1 / det;
            var sdir = (e1 * d2.Y - e2 * d1.Y) * r;
            var tdir = (e2 * d1.X - e1 * d2.X) * r;
            foreach (int v in (int[])[a, b, c])
            {
                tan[v] += sdir;
                bit[v] += tdir;
            }
        }
        var result = new Vector4[positions.Length];
        for (int v = 0; v < positions.Length; v++)
        {
            var n = normals[v].LengthSquared() > 0 ? Vector3.Normalize(normals[v]) : Vector3.UnitZ;
            var t = tan[v] - n * Vector3.Dot(n, tan[v]);
            if (t.LengthSquared() < 1e-12f)
                t = Vector3.Cross(n, MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
            t = Vector3.Normalize(t);
            float w = Vector3.Dot(Vector3.Cross(n, t), bit[v]) < 0 ? -1 : 1;
            result[v] = new Vector4(t, w);
        }
        return result;
    }
}

/// <summary>A GTA VI vehicle a model could be built on, and how far its wheels, seat and steering wheel are from the model's.</summary>
public sealed record Gta6VehicleDonor(string Name, string Class, double Score, IReadOnlyDictionary<string, Vector3> Bones, Gta6VehicleFit Fit);

/// <summary>
/// How a model is fitted onto a donor: scaled across (track) and along (wheelbase) and moved so its wheel arches sit over the
/// donor's wheels, which stay where the donor has them.
/// </summary>
public sealed record Gta6VehicleFit(Vector3 Scale, Vector3 Offset)
{
    public static readonly Gta6VehicleFit None = new(Vector3.One, Vector3.Zero);

    public Vector3 Apply(Vector3 position) => position * Scale + Offset;

    public Gta6VehiclePart Apply(Gta6VehiclePart part) => part with
    {
        Positions = [.. part.Positions.Select(Apply)],
        Normals = [.. part.Normals.Select(n => n / Scale is var m && m.LengthSquared() > 0 ? Vector3.Normalize(m) : n)],
    };

    /// <summary>The fit of a model's wheels (wheel_lf, wheel_lr) onto a donor's; null when either lacks them.</summary>
    public static Gta6VehicleFit? Between(IReadOnlyDictionary<string, Vector3> model, IReadOnlyDictionary<string, Vector3> donor)
    {
        if (!model.TryGetValue("wheel_lf", out var mf) || !model.TryGetValue("wheel_lr", out var mr)
            || !donor.TryGetValue("wheel_lf", out var df) || !donor.TryGetValue("wheel_lr", out var dr))
            return null;
        float track = MathF.Abs(mf.X) + MathF.Abs(mr.X), wheelbase = mf.Y - mr.Y;
        if (track < 0.1f || wheelbase < 0.1f)
            return null;
        float sx = (MathF.Abs(df.X) + MathF.Abs(dr.X)) / track;
        float sy = (df.Y - dr.Y) / wheelbase;
        return new Gta6VehicleFit(new Vector3(sx, sy, 1), new Vector3(0, df.Y - sy * mf.Y, (df.Z + dr.Z - mf.Z - mr.Z) / 2));
    }
}

public static class Gta6VehicleDonors
{
    /// <summary>The bones a donor is matched on, and how much each counts.</summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> MatchedBones =
        [("wheel_lf", 1), ("wheel_lr", 1), ("seat_dside_f", 0.5), ("steeringwheel", 0.5)];

    /// <summary>The vehicle classes (<c>levels/americas/vehicles/vehicles_&lt;class&gt;</c>) in levels.rpf.</summary>
    public static IReadOnlyList<string> Classes(Archives.Rpf9.Rpf9Archive levels)
    {
        const string prefix = "levels/americas/vehicles/vehicles_";
        return [.. levels.Entries.Where(e => e.IsArchive && (e.Path ?? "").Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(e => Path.GetFileNameWithoutExtension(e.Path!.Replace('\\', '/')[prefix.Length..])).Distinct()];
    }

    /// <summary>
    /// Every GTA VI vehicle (a fragment with a <c>_hi</c> body beside it), best match for the model's bone positions first.
    /// </summary>
    public static IReadOnlyList<Gta6VehicleDonor> Rank(Archives.Rpf9.Rpf9Archive levels, IReadOnlyDictionary<string, Vector3> model,
        IEnumerable<string>? classes = null, IProgress<string>? progress = null)
    {
        var result = new List<Gta6VehicleDonor>();
        foreach (string vehicleClass in classes ?? Classes(levels))
        {
            ulong hash = Archives.Rpf9.Rpf9Names.Hash($"levels/americas/vehicles/vehicles_{vehicleClass}");
            var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash);
            if (nested == null)
                continue;
            progress?.Report(vehicleClass);
            using var archive = levels.OpenNested(nested);
            var names = archive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && e.Path is { Length: > 0 })
                .ToDictionary(e => Path.GetFileNameWithoutExtension(e.Path!), e => e, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, entry) in names)
            {
                if (!names.ContainsKey(name + "_hi"))
                    continue;
                try
                {
                    var file = Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                    var skeleton = file.Drawables[0].Skeleton?.ToSkeleton();
                    if (skeleton == null)
                        continue;
                    var bones = new Dictionary<string, Vector3>();
                    foreach (var (bone, _) in MatchedBones)
                        if (skeleton.FindByName(bone) is { } found)
                            bones[bone] = found.Global.Translation;
                    if (bones.Count < MatchedBones.Count || Gta6VehicleFit.Between(model, bones) is not { } fit)
                        continue;
                    // How much the model must be stretched to sit on the donor's wheels, and how far the driver then is
                    // from the donor's seat and steering wheel.
                    double score = 2 * (Math.Abs(Math.Log(fit.Scale.X)) + Math.Abs(Math.Log(fit.Scale.Y)));
                    foreach (var (bone, weight) in MatchedBones.Where(b => !b.Bone.StartsWith("wheel_", StringComparison.Ordinal)))
                        if (model.TryGetValue(bone, out var wanted))
                            score += weight * Vector3.Distance(fit.Apply(wanted), bones[bone]);
                    result.Add(new Gta6VehicleDonor(name, vehicleClass, score, bones, fit));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentException)
                {
                }
            }
        }
        return [.. result.OrderBy(donor => donor.Score)];
    }

    /// <summary>The bone positions export_vehicle.py wrote to <paramref name="stem"/>.json.</summary>
    public static IReadOnlyDictionary<string, Vector3> ModelBones(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var bones = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("bones", out var list))
            foreach (var bone in list.EnumerateObject())
            {
                var v = bone.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                bones[bone.Name] = new Vector3(v[0], v[1], v[2]);
            }
        return bones;
    }
}
