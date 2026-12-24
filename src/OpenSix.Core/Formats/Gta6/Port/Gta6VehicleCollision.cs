using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A GTA V vehicle's collision bound (one of its composite's, not a wheel disc) as triangles in the vehicle's space.</summary>
public sealed record Gta6CollisionMesh(string Bound, string Bone, Vector3[] Positions, int[] Indices, string Type = "")
{
    /// <summary>Whether it is a box bound (GTA V's chassis_dummy: the vehicle's box, not its hull).</summary>
    public bool IsBox => Type.Contains("box", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A vehicle body fragment's collision: the composite bound at fragType +10 → +20 (in every body entry, <c>&lt;name&gt;</c>,
/// <c>_hi</c>, <c>_mid</c>; hull, chassis box, panel pieces and the wheels as discs).
/// </summary>
/// <remarks>
/// Layout (zorrusso, 2026-12-15), RDR2's phBound with GTA VI pointers: a bound's +10 type (4 geometry, 3 box, 6 composite,
/// 8 disc), +14 radius about its centroid, +20 box maximum (+2C margin), +30 box minimum, +40 centroid, +50 centre of
/// gravity, +60 inertia per unit mass (xyz) and volume (w). A geometry's +78 shrunk vertices and +B0 vertices (int16 x3 each,
/// times the quantum at +90, plus the origin at +A0), +88 polygons (16 bytes: unknown bytes, vertex indices at +4, neighbours
/// at +A), +D0 vertex and +D4 polygon counts. A composite's +70 children, +78 and +80 their matrices (rows, translation at
/// +30), +98 count, +A0 its BVH over the children: +00 minimum, +10 maximum, +20 centre, +30 inverse quantum (32767 / half
/// size), +40 quantum, +50 nodes (16 bytes: int16 minimum and maximum about the centre; a leaf's first child and child
/// count, an inner node's subtree size and 0), +58 node count.
/// <para>
/// The rest of the fragment (2026-12-15, zorrusso and contender; RDR2's fragType with its groups and children inline):
/// fragType +10 is the body's phArchetypeDamp (+18 name, +20 the composite, +40 angular inertia xyz and +4C mass, +50
/// their inverses; the inertia is the composite's +60 times the mass, the mass the children's sum), +20 the groups
/// (0x70 each), +28 the children (0x50 each, one per composite child in its order), +30 u16 1, 1, group count, child
/// count. A group: +08 joaat of its bone's name, +10 u32 bone index, +14 u16 first child group (FFFF none), +16 u16
/// parent group (FFFF the root), +18 u16 child group count, +1A u16 first child, +1C u16 end of its children (three
/// times), then half floats (strength 100, force transmission 0.25/0.25, ... the same in every group of both vehicles).
/// A child: +00 rotation (quaternion), +10 a position (the chassis box's: its matrix translation; 0 for the others), +20
/// angular inertia xyz and mass w (the bound's +60 times the mass), +30 its bound (the composite's child), +38 type and
/// +40 include flags, +48 u16 group, +4A u16 its index.
/// </para>
/// <para>
/// A geometry the game deforms (the hull, bonnet, boot, doors, bumpers... 20 of the zorrusso's 51 pieces, none of its
/// glass) has a rest copy at +F8: +00 u32 count and capacity, +08 its vertices (int16 x3, the bound's quantum and origin:
/// the first vertex-count of them byte for byte the bound's +B0, then up to 127 points inside the piece), +10 and +18 the
/// same for the shrunk vertices (+78), +20 two clusters, +28 the bound back, +30 u32 and float (unknown). The clusters
/// (+10 and +70 of that, 0x60 each): +00 box minimum (w: u32 cluster index), +10 maximum (w: its x again), +20 u32
/// vertex indices (into the copy) and count, +30 polygons (copies of the bound's, 16 bytes) and count, +40 a byte per
/// polygon, +50 a table of the same kind with the two it is cut into, or none, +58 adjacency.
/// </para>
/// <para>
/// More of a geometry (2026-12-15): +2C its margin (the shrunk vertices sit about 1.5 margins in), +84 the vertex count
/// again, polygon bytes 0-2 each edge's convex angle (see EdgeAngles), +C0 its octant map (eight u32 counts, then eight
/// pointers to u32 vertex lists: per octant of directions the vertices that can lie furthest along one; +C8 points at
/// the pointers), +F0 its materials (u64 each, the low 16 bits the material), +108 per vertex the last polygon using it
/// (+10 u32 count and capacity, +18 the u16s), +118 a material index per polygon (a byte), +120 the material count.
/// </para>
/// </remarks>
public static class Gta6VehicleCollision
{
    const byte GeometryType = 4, BoxType = 3, CompositeType = 6;

    /// <summary>The fragment's composite bound, or null when the body has none there.</summary>
    public static CollisionBound? Read(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long composite = CompositeAt(resource);
        return composite < 0 ? null : CollisionBound.ReadGta6(resource, 0x50000000UL | (ulong)composite);
    }

    static long CompositeAt(Gta6Resource resource)
    {
        long physics = resource.PointerAt(0x10);
        long composite = physics < 0 ? -1 : resource.PointerAt(physics + 0x20);
        return composite >= 0 && resource.U8(composite + 0x10) == CompositeType ? composite : -1;
    }

    /// <summary>The bounds export_collision.py wrote (<paramref name="path"/>), or null when there is no such file.</summary>
    public static IReadOnlyList<Gta6CollisionMesh>? LoadModel(string path)
    {
        if (!File.Exists(path))
            return null;
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var result = new List<Gta6CollisionMesh>();
        foreach (var bound in json.RootElement.GetProperty("bounds").EnumerateArray())
        {
            var p = bound.GetProperty("positions").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            result.Add(new Gta6CollisionMesh(bound.GetProperty("bound").GetString()!, bound.GetProperty("bone").GetString()!,
                [.. Enumerable.Range(0, p.Length / 3).Select(i => new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]))],
                [.. bound.GetProperty("indices").EnumerateArray().Select(v => v.GetInt32())],
                bound.TryGetProperty("type", out var type) ? type.GetString() ?? "" : ""));
        }
        return result;
    }

    sealed record Child(int Index, long At, byte Type, Matrix4x4 Old, Matrix4x4 New, Vector3[] Vertices, Vector3[]? Shrunk, Rest? Rest = null);

    // A deformable geometry's rest copy (+F8, see the remarks), decoded: its points (the bound's vertices, then those
    // inside it), their shrunk copies, and its clusters.
    sealed record Rest(long At, Vector3[] Points, Vector3[]? Shrunk, long Clusters);

    /// <summary>
    /// The donor's collision reshaped to the model's own (<paramref name="model"/>, already fitted onto the donor): every
    /// hull, box and panel piece of the donor keeps its polygons, their order and neighbours, materials and flags (which the
    /// fragment and the game's tables refer to), and its vertices move onto the model's collision: its outer surface onto
    /// the model's, its inside pieces (seats, the cab) with it. Wheel discs stay (the wheels are the donor's). Everything derived is recomputed: quantum and origin, boxes,
    /// centroids, radii, inertia, the composite's box and its BVH. A donor hull left as it was drove, crashed and was shot
    /// as the donor (the AMG One's roof 8 cm above the zorrusso's: shots went through it, 2026-12-15). The model's bounds
    /// no piece covers then (a pickup's bed, whose donor has it as a part of its own) are added to the hull (Shells), and
    /// what is still uncovered is noted. New arrays (the hull's, grown) go to <paramref name="appended"/>; without it the
    /// hull isn't grown.
    /// </summary>
    internal static void Rebuild(Gta6Resource resource, byte[] patch, IReadOnlyList<Gta6CollisionMesh> model, List<string> notes, bool physics = true,
        List<(byte[] Bytes, Action<long> Placed)>? appended = null, float bigger = 1)
    {
        long composite = CompositeAt(resource);
        if (composite < 0 || model.Count == 0)
            return;
        long childTable = resource.PointerAt(composite + 0x70), matrices = resource.PointerAt(composite + 0x78), last = resource.PointerAt(composite + 0x80);
        int count = resource.U16(composite + 0x98);
        if (childTable < 0 || matrices < 0)
            return;

        var children = new List<Child>();
        for (int i = 0; i < count; i++)
        {
            long at = resource.PointerAt(childTable + i * 8L);
            if (at < 0)
                continue;
            byte type = resource.U8(at + 0x10);
            // The child's matrix as the donor has it, and as the body's patch now has it (the hinges moved: MoveHinges).
            var old = Matrix(resource.Slice(matrices + i * 64L, 64));
            var now = Matrix(patch.AsSpan((int)(matrices + i * 64L), 64));
            if (type == GeometryType)
            {
                var (vertices, shrunk, rest) = ReadGeometry(resource, at);
                children.Add(new Child(i, at, type, old, now, vertices, shrunk, rest));
            }
            // Only the vehicle's own box (chassis_dummy, as long as the vehicle). The small ones are the doors' droop pieces
            // (door_droop_*, 6 cm cubes of 65 g at the hinges, the doors' groups hang from theirs): reshaped face by face
            // onto the model's box they went 17 to 20 cm out and up from the hinges they belong to (the AMG One's, on the
            // zorrusso, 2026-12-15). They stay where MoveHinges put them.
            else if (type == BoxType && Vec(resource.Slice(at + 0x20, 12)).Y * 2 >= (Vec(resource.Slice(composite + 0x20, 12)).Y - Vec(resource.Slice(composite + 0x30, 12)).Y) / 2)
                children.Add(new Child(i, at, type, old, now, BoxCorners(Vec(resource.Slice(at + 0x30, 12)), Vec(resource.Slice(at + 0x20, 12))), null));
        }
        if (children.Count == 0)
            return;

        // The donor's surfaces (each geometry's polygons), in the vehicle's space.
        var donorTriangles = new List<(Vector3, Vector3, Vector3)>();
        var placed = new Dictionary<Child, Vector3[]>();
        var polygonsOf = new Dictionary<Child, List<(int A, int B, int C)>>();
        foreach (var child in children)
        {
            placed[child] = [.. child.Vertices.Select(v => Vector3.Transform(v, child.Old))];
            if (child.Type == BoxType)
            {
                donorTriangles.AddRange(BoxTriangles(placed[child]));
                continue;
            }
            var list = polygonsOf[child] = [];
            long polygons = resource.PointerAt(child.At + 0x88);
            int polygonCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(resource.Slice(child.At + 0xD4, 4));
            for (int p = 0; p < polygonCount; p++)
            {
                var row = resource.Slice(polygons + p * 16L, 16);
                if ((row[3] & 7) != 0)
                    continue;
                int a = BinaryPrimitives.ReadUInt16LittleEndian(row[4..]) & 0x7FFF, b = BinaryPrimitives.ReadUInt16LittleEndian(row[6..]) & 0x7FFF,
                    c = BinaryPrimitives.ReadUInt16LittleEndian(row[8..]) & 0x7FFF;
                if (a < placed[child].Length && b < placed[child].Length && c < placed[child].Length)
                {
                    list.Add((a, b, c));
                    donorTriangles.Add((placed[child][a], placed[child][b], placed[child][c]));
                }
            }
        }
        // The model's, centred across on its own middle: a model's collision can sit off its drawn body (the AMG One's is
        // centred where its body is 2.2 cm to the right), and fitted with the body's shift it leant 2 cm to one side.
        // The model's polygon bounds and its box bounds (GTA V's chassis_dummy, the vehicle's box), each centred across on its
        // own middle: a model's collision can sit off its drawn body (the AMG One's polygons are centred where its body is
        // 2.2 cm to the right, its box with the body), and fitted with the body's shift it leant 2 cm to one side. Hull pieces
        // go onto the outermost of both (the AMG One's polygons end 14 cm short of its tail, its box doesn't), boxes onto the
        // box.
        static (List<(Vector3, Vector3, Vector3)> Triangles, Vector3 Shift) Centred(IEnumerable<Gta6CollisionMesh> meshes, List<string> notes, string what)
        {
            List<(Vector3, Vector3, Vector3)> triangles = [.. meshes.SelectMany(m => Enumerable.Range(0, m.Indices.Length / 3)
                .Select(t => (m.Positions[m.Indices[t * 3]], m.Positions[m.Indices[t * 3 + 1]], m.Positions[m.Indices[t * 3 + 2]])))];
            if (triangles.Count == 0)
                return (triangles, Vector3.Zero);
            var (low, high) = BoxOf(triangles.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }));
            float across = (low.X + high.X) / 2;
            if (MathF.Abs(across) is <= 0.001f or >= 0.05f)
                return (triangles, Vector3.Zero);
            var shift = new Vector3(across, 0, 0);
            notes.Add(FormattableString.Invariant($"Collision: the model's {what} centred across ({across * 100:+0.0;-0.0} cm off the donor's middle)."));
            return ([.. triangles.Select(t => (t.Item1 - shift, t.Item2 - shift, t.Item3 - shift))], shift);
        }
        var (modelPolygons, polygonShift) = Centred(model.Where(m => !m.IsBox), notes, "polygon bounds");
        var modelBoxTriangles = Centred(model.Where(m => m.IsBox), notes, "box").Triangles;
        var modelTriangles = modelPolygons.Concat(modelBoxTriangles).ToList();
        if (modelBoxTriangles.Count == 0)
            modelBoxTriangles = modelTriangles;

        // Each outer vertex of a hull or panel piece (nothing of the donor more than Shell beyond it along its normal: the
        // zorrusso has three whole-body hulls and a box over each other, so "nothing beyond" left 38 of 1,227 outer) goes to
        // its own part of the model's collision (see Targets) along its normal, the nearest hit either way within Reach, else
        // to the nearest point within NearReach; the piece's other vertices move as the outer ones about them do. A ratio
        // along rays from the middle (the first version) took the donor's own extremes for its outline: the Contender's roof
        // rack shrank the Sierra's cab 25 cm under its roof, and its hitch took 40 cm off the back (2026-12-15).
        //
        // Pieces inside the body (engine, radiator, fan, exhaust, fuel tank, seats, steering, struts, arch liners, lamp
        // cases...: see RoleOf) keep the donor's shape. Snapped with the hull to the outermost hit within 50 cm of all of
        // the model's collision, the S500's (on pmp700) engine block rose from 19 to 68 cm, up to its roof line, its bonnet
        // grew from 7-28 cm to 3-68 cm and 19 cm wider each side, its radiator and front bumper 30 cm taller: at rest they
        // lay in each other, and a bump under the nose threw the bonnet open or off and set the engine on fire (2026-12-16).
        // (The chassis box, a bounding volume, still goes face by face onto the outermost of the model's box within 50 cm:
        // the Contender's is 34 cm above the Sierra's roof.)
        // (On a donor made bigger, see Gta6VehicleResize, all of them as much.)
        float Reach = 0.3f * bigger, NearReach = 0.1f * bigger, BoxReach = 0.5f * bigger, Shell = 0.08f * bigger;
        var info = PieceInfo(resource, count);
        var meshTriangles = model.Where(m => !m.IsBox).Select(m => (m.Bone, Triangles: Enumerable.Range(0, m.Indices.Length / 3)
            .Select(t => (m.Positions[m.Indices[t * 3]] - polygonShift, m.Positions[m.Indices[t * 3 + 1]] - polygonShift, m.Positions[m.Indices[t * 3 + 2]] - polygonShift)).ToList())).ToList();
        var targets = new Dictionary<Child, List<(Vector3, Vector3, Vector3)>>();
        var ownBox = Centred(model.Where(m => m.IsBox), [], "box").Triangles;
        foreach (var child in children.Where(c => c.Type == GeometryType && RoleOf(info[c.Index]) != Role.Inside))
            targets[child] = Targets(info[child.Index], meshTriangles, modelPolygons, ownBox);
        // A door whose hinge went far (see MoveHinges): its piece starts on the model's bound of it, not where the donor's
        // door was, out of the snap's reach (the C2 bus's front leaves' pieces stayed 2 m ahead of them, and its rear door,
        // on bus2's side door's bone, had none, 2026-12-22).
        var starts = new Dictionary<Child, Matrix4x4>();
        foreach (var (child, target) in targets.Where(t => Gta6DoorAxes.IsDoor(info[t.Key.Index].Group)
            && Vector3.Distance(t.Key.Old.Translation, t.Key.New.Translation) > Reach
            && meshTriangles.Any(m => m.Bone.Equals(info[t.Key.Index].Group, StringComparison.OrdinalIgnoreCase))))
            if (Onto(BoxOf(placed[child]), BoxOf(target.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }))) is { } start)
                starts[child] = start;
        if (starts.Count > 0)
            notes.Add($"Collision: the pieces of doors moved far put onto the model's: {string.Join(", ", starts.Keys.Select(c => info[c.Index].Group))}.");
        // A hull longer than the donor's by more than the snap's reach, at either end (the C2 bus is 1.1 m longer behind the wheels
        // than bus2: its last corners had no collision, 2026-12-22): the donor's pieces that go onto it start stretched to
        // its ends, from the wheels on, which stay where they are.
        bool OnHull(Child child) => !starts.ContainsKey(child) && (child.Type == BoxType ? RoleOf(info[child.Index]) == Role.Hull
            : targets.ContainsKey(child) && (RoleOf(info[child.Index]) == Role.Hull || !meshTriangles.Any(m => m.Bone.Equals(info[child.Index].Group, StringComparison.OrdinalIgnoreCase))));
        var stretch = LengthStretch.Between(
            BoxOf(children.Where(c => c.Type == GeometryType && targets.ContainsKey(c) && RoleOf(info[c.Index]) == Role.Hull).SelectMany(c => placed[c])),
            BoxOf(Targets(new Piece("chassis", false), meshTriangles, modelPolygons, []).SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 })),
            WheelSpan(OtherPieces(resource, childTable, matrices, info)), Reach);
        if (stretch != null)
            notes.Add(FormattableString.Invariant($"Collision: the hull's pieces stretched along to the model's ends (behind {stretch.Back.From:0.00} to {stretch.Back.To:0.00} m, ahead {stretch.Front.From:0.00} to {stretch.Front.To:0.00} m)."));
        Vector3 Begin(Child child, Vector3 p) => starts.TryGetValue(child, out var start) ? Vector3.Transform(p, start) : stretch != null && OnHull(child) ? stretch.Apply(p) : p;
        var begun = children.ToDictionary(c => c, c => placed[c].Select(p => Begin(c, p)).ToArray());
        Vector3[] Start(Child child) => begun[child];
        // The doors put into the model's ends: a stretched wall stops at their inside (bus2 has no door in its rear, so its
        // wall there leaves none room: the C2 bus's rear door lay up to 17 cm in it).
        var endDoors = stretch == null ? [] : starts.Keys.Select(d => BoxOf(targets[d].SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 })))
            .Where(d => d.High.Y - d.Low.Y < d.High.X - d.Low.X).ToList();
        // What counts as the donor's shell for the outside test: its polygon pieces, not its boxes (bounding volumes, the
        // Contender's 9 cm wider on the right than the left: every right-hand hull piece lay "inside" it and followed other
        // pieces' moves, and the Sierra's collision came out 10 cm narrower on the right, 2026-12-15).
        var donorShell = children.Where(c => c.Type == GeometryType)
            .SelectMany(c => (starts.ContainsKey(c) ? placed[c] : begun[c]) is var p ? polygonsOf[c].Select(t => (p[t.A], p[t.B], p[t.C])) : []).ToList();
        // (A piece put onto the model's door is no longer in the donor's: only it itself is in its way.)
        List<(Vector3, Vector3, Vector3)> ShellOf(Child child, Vector3[] points) =>
            starts.ContainsKey(child) ? [.. polygonsOf[child].Select(t => (points[t.A], points[t.B], points[t.C]))] : donorShell;
        var (donorLow, donorHigh) = BoxOf(donorTriangles.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }));
        var donorMiddle = (donorLow + donorHigh) / 2;
        var anchors = new List<(Vector3 At, Vector3 Move)>();
        var ownAnchors = new Dictionary<Child, List<(Vector3 At, Vector3 Move)>>();
        var moves = new Dictionary<Child, Vector3?[]>();
        int outer = 0;
        foreach (var child in children.Where(c => c.Type == GeometryType && targets.ContainsKey(c)))
        {
            var points = Start(child);
            var shell = ShellOf(child, points);
            var normals = new Vector3[points.Length];
            foreach (var (a, b, c) in polygonsOf[child])
            {
                var n = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                normals[a] += n;
                normals[b] += n;
                normals[c] += n;
            }
            // Outward whatever the piece's winding: the Contender's right-hand pieces are mirrored copies wound the other way,
            // their normals pointed in, and the Sierra's right side snapped to the model's inner surfaces, 10 cm narrower than
            // its left (2026-12-15). A closed piece wound inside out has a negative signed volume: all its normals turn. (Not
            // per vertex by the vehicle's middle: a wheel well's ceiling or a bed's walls face the middle and are right.) A
            // flat piece (no volume to speak of) goes by the middle.
            var pieceMiddle = points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / Math.Max(1, points.Length);
            float volume = polygonsOf[child].Sum(t => Vector3.Dot(points[t.A] - pieceMiddle, Vector3.Cross(points[t.B] - pieceMiddle, points[t.C] - pieceMiddle))) / 6;
            var (pieceLow, pieceHigh) = BoxOf(points);
            var pieceSize = pieceHigh - pieceLow;
            bool sheet = MathF.Abs(volume) < 0.05f * pieceSize.X * pieceSize.Y * pieceSize.Z;
            var move = moves[child] = new Vector3?[points.Length];
            for (int v = 0; v < points.Length; v++)
            {
                if (normals[v].LengthSquared() < 1e-12f)
                    continue;
                var n = Vector3.Normalize(normals[v]);
                if (sheet ? Vector3.Dot(n, points[v] - donorMiddle) < 0 : volume < 0)
                    n = -n;
                if (Beyond(points[v] + n * 0.01f, n, shell) > Shell)
                    continue;
                // (A stretched piece's end lies level with the model's, where a corner's normal can pass it by: then it goes
                // where it would have gone unstretched, and that stretched. The C2 bus's whole-length block stayed 25 cm
                // wide of it at the back.)
                var to = Snap(points[v], n, targets[child], Reach, NearReach);
                if (to == null && stretch != null && OnHull(child) && Snap(placed[child][v], n, targets[child], Reach, NearReach) is { } before)
                    to = stretch.Apply(before);
                if (to is not { } onto)
                    continue;
                if (points[v] != placed[child][v] && OnHull(child) && !info[child.Index].Slab)
                    foreach (var door in endDoors.Where(d => polygonsOf[child].Any(t => (t.A == v || t.B == v || t.C == v) && Covers(points[t.A], points[t.B], points[t.C], d))))
                        onto = InsideOf(onto, door);
                move[v] = onto - points[v];
                anchors.Add((points[v], onto - points[v]));
                (ownAnchors.TryGetValue(child, out var own) ? own : ownAnchors[child] = []).Add((points[v], onto - points[v]));
                outer++;
            }
        }
        // A box face by face: each outer face's middle goes along the face's axis to the model's surface.
        var faces = new Dictionary<Child, float[]>();
        foreach (var child in children.Where(c => c.Type == BoxType))
        {
            var (low, high) = BoxOf(Start(child));
            var middle = (low + high) / 2;
            var face = faces[child] = [low.X, low.Y, low.Z, high.X, high.Y, high.Z];
            for (int f = 0; f < 6; f++)
            {
                int axis = f % 3;
                var n = Axis(axis) * (f < 3 ? -1 : 1);
                var centre = middle + n * ((high - low)[axis] / 2);
                if (Beyond(centre + n * 0.01f, n, donorShell) > Shell || OutermostAlong(centre, n, modelBoxTriangles, BoxReach) is not float t)
                    face[f] = float.NaN;
                else
                {
                    face[f] = (centre + n * t)[axis];
                    anchors.Add((centre, n * t));
                }
            }
        }
        if (anchors.Count == 0)
            return;
        // The move of a point inside: its nearest outer points', by inverse distance.
        // (A hull or panel piece's other vertices go by its own outer ones, when it has a few: a bonnet's underside with
        // its top. By all pieces' the S500's bonnet underside followed the hull's nose down into the engine block, 2026-12-16.)
        Vector3 Inner(Vector3 p, Child? of = null)
        {
            Vector3 sum = Vector3.Zero;
            float weights = 0;
            var near = of != null && ownAnchors.TryGetValue(of, out var own) && own.Count >= 3 ? own : anchors;
            foreach (var (at, move) in near.OrderBy(a => Vector3.DistanceSquared(a.At, p)).Take(6))
            {
                float w = 1 / (Vector3.Distance(at, p) + 0.02f);
                sum += move * w;
                weights += w;
            }
            return sum / weights;
        }

        var placedBoxes = new Dictionary<int, (Vector3 Low, Vector3 High)>();
        var shapes = new Dictionary<Child, (Vector3[] Moved, Vector3[] Local, Vector3[] Inside)>();
        var kept = new HashSet<Child>();
        int movedVertices = 0, flat = 0, rests = 0;
        foreach (var child in children)
        {
            Matrix4x4.Invert(child.New, out var toLocal);
            if (child.Type == BoxType)
            {
                // A box stays a box, about its own middle (the translation follows it).
                var (oldBoxLow, oldBoxHigh) = BoxOf(Start(child));
                var face = faces[child];
                float Face(int f, float old) => float.IsNaN(face[f]) ? old + Inner(f < 3 ? oldBoxLow : oldBoxHigh)[f % 3] : face[f];
                var low = new Vector3(Face(0, oldBoxLow.X), Face(1, oldBoxLow.Y), Face(2, oldBoxLow.Z));
                var high = new Vector3(Face(3, oldBoxHigh.X), Face(4, oldBoxHigh.Y), Face(5, oldBoxHigh.Z));
                if (low.X >= high.X || low.Y >= high.Y || low.Z >= high.Z)
                    (low, high) = (oldBoxLow, oldBoxHigh);
                var middle = (low + high) / 2;
                var half = (high - low) / 2;
                var rotation = child.New with { M41 = 0, M42 = 0, M43 = 0 };
                if (!rotation.IsIdentity)
                    continue;
                WriteVector(patch, child.At + 0x30, -half);
                WriteVector(patch, child.At + 0x20, half);
                WriteFloat(patch, child.At + 0x14, half.Length());
                var size = half * 2;
                if (physics)
                {
                    WriteVector(patch, child.At + 0x60, new Vector3(size.Y * size.Y + size.Z * size.Z, size.X * size.X + size.Z * size.Z, size.X * size.X + size.Y * size.Y) / 12);
                    WriteFloat(patch, child.At + 0x6C, size.X * size.Y * size.Z);
                }
                foreach (long table in new[] { matrices, last }.Where(t => t >= 0).Distinct())
                    WriteVector(patch, table + child.Index * 64L + 48, middle);
                // The fragment's child record keeps the box's place too (+10, see the remarks).
                if (physics && FragmentChild(resource, child) is long record && Vector3.Distance(Vec(resource.Slice(record + 0x10, 12)), child.Old.Translation) < 1e-4f)
                    WriteVector(patch, record + 0x10, middle);
                placedBoxes[child.Index] = (low, high);
                movedVertices += 8;
                continue;
            }
            var points = Start(child);
            if (!moves.ContainsKey(child))
            {
                // Inside the body: the donor's shape, where its matrix (MoveHinges) puts it; nothing written.
                shapes[child] = ([.. child.Vertices.Select(v => Vector3.Transform(v, child.New))], child.Vertices, []);
                kept.Add(child);
                continue;
            }
            var moved = points.Select((p, v) => p + (moves[child][v] ?? Inner(p, child))).ToArray();
            flat += polygonsOf[child].Count(t => Vector3.Cross(moved[t.B] - moved[t.A], moved[t.C] - moved[t.A]).Length() < 1e-6f);
            // The rest copy's points inside the piece move as the vertices around them do (see WriteGeometry).
            Vector3[] inside = child.Rest is { } rest
                ? [.. rest.Points.Skip(points.Length).Select(v => Begin(child, Vector3.Transform(v, child.Old)))
                    .Select(p => Vector3.Transform(p + Inner(p, child), toLocal))]
                : [];
            if (child.Rest != null)
                rests++;
            shapes[child] = (moved, [.. moved.Select(v => Vector3.Transform(v, toLocal))], inside);
        }
        if (flat > 0)
            notes.Add($"Collision: {flat} polygons came out flat (their corners met on the model's surface).");
        FollowPanels(children, placed, shapes, polygonsOf, info, kept, [.. starts.Keys], notes);

        // What of the model's collision no piece now covers (the Sierra's bed and tailgate: the Contender's are a part of
        // their own, 2026-12-15), added to the hull (see Shells), then what still isn't covered, for the notes.
        var shells = Shells(resource, model, polygonShift, children, shapes, polygonsOf, info, notes);
        if (kept.Count > 0)
            notes.Add($"Collision: {kept.Count} pieces inside the body keep the donor's shape: {string.Join(", ", kept.Select(c => info[c.Index].Group).Distinct())}.");
        Overlaps(children.Where(c => c.Type == GeometryType).ToList(), placed, shapes, polygonsOf, info, notes);
        foreach (var child in children.Where(c => c.Type == GeometryType && (!kept.Contains(c) || shells?.Hull == c)))
        {
            var (_, local, inside) = shapes[child];
            var (boundsLow, boundsHigh) = WriteGeometry(resource, patch, child, local, inside, physics, polygonsOf[child],
                shells != null && shells.Hull == child ? shells : null, appended);
            // (The BVH's leaves hold the child's bounds as written, padding included, where its matrix places them.)
            placedBoxes[child.Index] = Placed(boundsLow, boundsHigh, child.New);
            movedVertices += local.Length;
        }
        if (rests > 0)
            notes.Add($"Collision: the rest copies of the {rests} pieces the game deforms rewritten with them.");

        // The composite: its box (with the children left as they were: the discs), middle and radius, and its BVH.
        var all = new List<(Vector3 Low, Vector3 High)>();
        var leaves = new Dictionary<int, (Vector3 Low, Vector3 High)>();
        for (int i = 0; i < count; i++)
        {
            long at = resource.PointerAt(childTable + i * 8L);
            if (at < 0)
                continue;
            var box = placedBoxes.TryGetValue(i, out var newBox) ? newBox : Placed(Vec(resource.Slice(at + 0x30, 12)), Vec(resource.Slice(at + 0x20, 12)), Matrix(patch.AsSpan((int)(matrices + i * 64L), 64)));
            leaves[i] = box;
            all.Add(box);
        }
        var compositeLow = all.Select(b => b.Low).Aggregate(Vector3.Min);
        var compositeHigh = all.Select(b => b.High).Aggregate(Vector3.Max);
        var oldLow = Vec(resource.Slice(composite + 0x30, 12));
        var oldHigh = Vec(resource.Slice(composite + 0x20, 12));
        WriteVector(patch, composite + 0x30, compositeLow);
        WriteVector(patch, composite + 0x20, compositeHigh);
        WriteVector(patch, composite + 0x40, (compositeLow + compositeHigh) / 2);
        WriteFloat(patch, composite + 0x14, (compositeHigh - compositeLow).Length() / 2);
        if (physics)
            ScaleInertia(resource, patch, composite, (oldHigh - oldLow) / 2, (compositeHigh - compositeLow) / 2);
        long bvh = resource.PointerAt(composite + 0xA0);
        if (bvh >= 0)
            RebuildBvh(resource, patch, bvh, leaves, compositeLow, compositeHigh);
        if (physics)
            UpdateMasses(resource, patch, children, composite);
        notes.Add(FormattableString.Invariant($"Collision: the donor's {children.Count} hull, panel and box pieces ({movedVertices:N0} vertices, {outer:N0} on the outside) reshaped to the model's own collision ") +
            FormattableString.Invariant($"({model.Count} bounds, {modelTriangles.Count:N0} triangles); box x {compositeLow.X:0.000}..{compositeHigh.X:0.000} y {compositeLow.Y:0.000}..{compositeHigh.Y:0.000} z {compositeLow.Z:0.000}..{compositeHigh.Z:0.000} ") +
            FormattableString.Invariant($"(was z {oldLow.Z:0.000}..{oldHigh.Z:0.000}); wheel discs kept") + ".");
    }

    static (Vector3[] Vertices, Vector3[]? Shrunk, Rest? Copy) ReadGeometry(Gta6Resource resource, long at)
    {
        int vertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(resource.Slice(at + 0xD0, 4));
        var quantum = Vec(resource.Slice(at + 0x90, 12));
        var origin = Vec(resource.Slice(at + 0xA0, 12));
        Vector3[]? Read(long array, int count) => array < 0 ? null : [.. Enumerable.Range(0, count).Select(i =>
        {
            var row = resource.Slice(array + i * 6L, 6);
            return origin + new Vector3(BinaryPrimitives.ReadInt16LittleEndian(row), BinaryPrimitives.ReadInt16LittleEndian(row[2..]), BinaryPrimitives.ReadInt16LittleEndian(row[4..])) * quantum;
        })];
        Rest? rest = null;
        if (resource.PointerAt(at + 0xF8) is var copy and >= 0)
        {
            int count = (int)resource.U32(copy);
            if (count >= vertexCount && resource.PointerAt(copy + 8) is var points and >= 0)
                rest = new Rest(copy, Read(points, count)!, resource.U32(copy + 0x10) == count ? Read(resource.PointerAt(copy + 0x18), count) : null,
                    resource.PointerAt(copy + 0x20));
        }
        return (Read(resource.PointerAt(at + 0xB0), vertexCount)!, Read(resource.PointerAt(at + 0x78), vertexCount), rest);
    }

    // A geometry with new vertices (local): quantum and origin to fit them, the shrunk copy keeping each vertex's inward
    // offset, its box (with the donor's padding about the vertices), centroid and centre of gravity moved with the vertices'
    // middle, radius and inertia scaled, its polygons' edge angles; a deformable piece's rest copy (inside: its points
    // beyond the vertices, moved); and the hull's added shells (see Shells), when it is the hull.
    //
    // The rest copy is the game's undamaged shape of the piece, in the bound's own int16 encoding (2026-12-15). Left as
    // the donor's while the vertices (and the quantum and origin they are read with) changed, every deformable piece
    // disagreed with its own undamaged shape from the start: the builds with the collision reshaped (on and shape both)
    // broke their glass, dropped the AMG One's engine cover and lost the Sierra's windows within seconds of standing
    // still (God Mode off), while those with the donor's collision (copy and bound the same, byte for byte) stood
    // unharmed. Now the copy gets the very bytes the bound gets, its inside points move as the vertices about them do
    // (Inner), and the quantum and origin cover both. The clusters' boxes move with their points (each side by its
    // points' own move, which keeps the few millimetres they sit off them).
    static (Vector3 Low, Vector3 High) WriteGeometry(Gta6Resource resource, byte[] patch, Child child, Vector3[] local, Vector3[] inside, bool physics,
        List<(int A, int B, int C)> triangles, ShellSet? shells, List<(byte[] Bytes, Action<long> Placed)>? appended)
    {
        long at = child.At;
        if (shells != null && appended == null)
            shells = null;
        Vector3[] all = shells == null ? local : [.. local, .. shells.Points];
        var (oldLow, oldHigh) = BoxOf(child.Vertices);
        var (low, high) = BoxOf(local);
        var (allLow, allHigh) = BoxOf(all);
        var (codeLow, codeHigh) = inside.Length == 0 ? (allLow, allHigh) : BoxOf(all.Concat(inside));
        var origin = (codeLow + codeHigh) / 2;
        var quantum = Vector3.Max((codeHigh - codeLow) / 2 / 32760f, new Vector3(1e-6f));
        void EncodeInto(Span<byte> target, Vector3[] points)
        {
            for (int i = 0; i < points.Length; i++)
            {
                var q = (points[i] - origin) / quantum;
                for (int k = 0; k < 3; k++)
                    BinaryPrimitives.WriteInt16LittleEndian(target[(i * 6 + k * 2)..], (short)Math.Clamp(MathF.Round(q[k]), -32767, 32767));
            }
        }
        void Encode(long array, Vector3[] points) => EncodeInto(patch.AsSpan((int)array, points.Length * 6), points);
        // A new array in place of the one a field points to (the bound's arrays have no room for the shells).
        void Replace(long field, byte[] bytes) => appended!.Add((bytes, placedAt => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)field), 0x5000_0000UL | (ulong)placedAt)));
        byte[] Encoded(Vector3[] points)
        {
            var bytes = new byte[(points.Length * 6 + 15) & ~15];
            EncodeInto(bytes, points);
            return bytes;
        }

        Vector3[]? shrunk = child.Shrunk == null ? null : [.. local.Select((v, i) => v + (child.Shrunk[i] - child.Vertices[i]))];
        long polygons = resource.PointerAt(at + 0x88);
        int polygonCount = (int)resource.U32(at + 0xD4);
        if (shells == null)
        {
            Encode(resource.PointerAt(at + 0xB0), local);
            if (shrunk != null)
                Encode(resource.PointerAt(at + 0x78), shrunk);
            // The polygons' edge angles (bytes 0-2, see EdgeAngles) for the new shape.
            var rows = resource.Slice(polygons, polygonCount * 16L).ToArray();
            EdgeAngles(rows, local);
            for (int p = 0; p < polygonCount; p++)
                rows.AsSpan(p * 16, 3).CopyTo(patch.AsSpan((int)(polygons + p * 16L), 3));
        }
        else
        {
            int vertexCount = local.Length, added = shells.Points.Length;
            Replace(at + 0xB0, Encoded(all));
            if (shrunk != null)
                Replace(at + 0x78, Encoded([.. shrunk, .. shells.Shrunk]));
            // Polygons: the hull's, then the shells' (vertex and neighbour indices after the hull's).
            int total = polygonCount + shells.Triangles.Count;
            var rows = new byte[total * 16];
            resource.Slice(polygons, polygonCount * 16L).CopyTo(rows);
            for (int t = 0; t < shells.Triangles.Count; t++)
            {
                var row = rows.AsSpan((polygonCount + t) * 16, 16);
                var (a, b, c) = shells.Triangles[t];
                BinaryPrimitives.WriteUInt16LittleEndian(row[4..], (ushort)(a + vertexCount));
                BinaryPrimitives.WriteUInt16LittleEndian(row[6..], (ushort)(b + vertexCount));
                BinaryPrimitives.WriteUInt16LittleEndian(row[8..], (ushort)(c + vertexCount));
                for (int e = 0; e < 3; e++)
                    BinaryPrimitives.WriteInt16LittleEndian(row[(10 + e * 2)..], (short)(shells.Neighbours[t * 3 + e] < 0 ? -1 : shells.Neighbours[t * 3 + e] + polygonCount));
            }
            EdgeAngles(rows, all);
            Replace(at + 0x88, rows.Length % 16 == 0 ? rows : [.. rows, .. new byte[16 - rows.Length % 16]]);
            // A material per polygon (+118), the shells' that of the hull's painted metal.
            var materials = new byte[(total + 15) & ~15];
            resource.Slice(resource.PointerAt(at + 0x118), polygonCount).CopyTo(materials);
            materials.AsSpan(polygonCount, shells.Triangles.Count).Fill(shells.Material);
            Replace(at + 0x118, materials);
            // Per vertex the last polygon using it (+108: +10 count and capacity, +18 the u16s).
            long uses = resource.PointerAt(at + 0x108);
            if (uses >= 0)
            {
                var last = new byte[((vertexCount + added) * 2 + 15) & ~15];
                resource.Slice(resource.PointerAt(uses + 0x18), vertexCount * 2L).CopyTo(last);
                for (int t = 0; t < shells.Triangles.Count; t++)
                    foreach (int v in new[] { shells.Triangles[t].A, shells.Triangles[t].B, shells.Triangles[t].C })
                        BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan((vertexCount + v) * 2), (ushort)(polygonCount + t));
                BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)uses + 0x10), (uint)(vertexCount + added));
                BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)uses + 0x14), (uint)(vertexCount + added));
                Replace(uses + 0x18, last);
            }
            // The octant map (+C0: eight u32 counts, then eight lists; +C8 points at the lists): per octant of directions
            // the vertices that can be furthest along one, the hull's as they were plus the shells' that are.
            long octants = resource.PointerAt(at + 0xC0);
            if (octants >= 0)
                for (int o = 0; o < 8; o++)
                {
                    var list = new SortedSet<int>(Enumerable.Range(0, (int)resource.U32(octants + o * 4)).Select(k => (int)resource.U32(resource.PointerAt(octants + 0x20 + o * 8) + k * 4L)));
                    list.UnionWith(Supports(all, o).Where(v => v >= vertexCount));
                    var bytes = new byte[(list.Count * 4 + 15) & ~15];
                    int k = 0;
                    foreach (int v in list)
                        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(k++ * 4), (uint)v);
                    BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)octants + o * 4), (uint)list.Count);
                    Replace(octants + 0x20 + o * 8, bytes);
                }
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)at + 0xD0), (uint)(vertexCount + added));
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)at + 0xD4), (uint)total);
            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)at + 0x84), (uint)(vertexCount + added));
        }
        if (child.Rest is { } rest)
        {
            // In the copy, the shells' vertices come after the hull's and before the inside points (the copy starts with
            // the bound's vertices, all of them): the clusters' indices of inside points move up by their count.
            Vector3[] now = [.. local, .. inside];
            MoveClusters(resource, patch, rest, now);
            if (shells == null)
            {
                Encode(resource.PointerAt(rest.At + 8), now);
                if (rest.Shrunk != null && resource.PointerAt(rest.At + 0x18) is var shrunkCopy and >= 0)
                    Encode(shrunkCopy, [.. now.Select((v, i) => v + (rest.Shrunk[i] - rest.Points[i]))]);
            }
            else
            {
                int vertexCount = local.Length, added = shells.Points.Length;
                Vector3[] copy = [.. local, .. shells.Points, .. inside];
                Replace(rest.At + 8, Encoded(copy));
                BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)rest.At), (uint)copy.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)rest.At + 4), (uint)copy.Length);
                if (rest.Shrunk != null && resource.PointerAt(rest.At + 0x18) >= 0)
                {
                    Replace(rest.At + 0x18, Encoded([.. local.Select((v, i) => v + (rest.Shrunk[i] - rest.Points[i])), .. shells.Shrunk,
                        .. inside.Select((v, i) => v + (rest.Shrunk[vertexCount + i] - rest.Points[vertexCount + i]))]));
                    BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)rest.At + 0x10), (uint)copy.Length);
                    BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)rest.At + 0x14), (uint)copy.Length);
                }
                foreach (var (node, _) in Gta6VehicleResize.Clusters(resource, rest.Clusters))
                {
                    long list = resource.PointerAt(node + 0x20);
                    for (int k = 0; list >= 0 && k < resource.U32(node + 0x28); k++)
                        if (resource.U32(list + k * 4L) is var index && index >= vertexCount)
                            BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan((int)(list + k * 4L)), (uint)(index + added));
                }
            }
        }
        WriteVector(patch, at + 0x90, quantum);
        WriteVector(patch, at + 0xA0, origin);
        var boundsLow = Vec(resource.Slice(at + 0x30, 12));
        var boundsHigh = Vec(resource.Slice(at + 0x20, 12));
        var newLow = Vector3.Min(low + (boundsLow - oldLow), allLow);
        var newHigh = Vector3.Max(high + (boundsHigh - oldHigh), allHigh);
        WriteVector(patch, at + 0x30, newLow);
        WriteVector(patch, at + 0x20, newHigh);
        // The centroid, centre of gravity, volume and inertia from the reshaped piece alone: the shells only stop what
        // the donor's missing part would have, they weigh nothing (the archetype's mass stays the donor's anyway).
        var shift = local.Aggregate(Vector3.Zero, (s, v) => s + v) / local.Length - child.Vertices.Aggregate(Vector3.Zero, (s, v) => s + v) / child.Vertices.Length;
        var centroid = Vec(resource.Slice(at + 0x40, 12)) + shift;
        WriteVector(patch, at + 0x40, centroid);
        if (physics)
            WriteVector(patch, at + 0x50, Vec(resource.Slice(at + 0x50, 12)) + shift);
        float oldReach = child.Vertices.Max(v => Vector3.Distance(v, centroid - shift)), reach = local.Max(v => Vector3.Distance(v, centroid));
        float radius = BinaryPrimitives.ReadSingleLittleEndian(resource.Slice(at + 0x14, 4));
        radius = oldReach > 0 ? radius * reach / oldReach : radius;
        WriteFloat(patch, at + 0x14, Math.Max(radius, all.Max(v => Vector3.Distance(v, centroid))));
        if (physics)
            ScaleInertia(resource, patch, at, (oldHigh - oldLow) / 2, (high - low) / 2);
        return (newLow, newHigh);
    }

    // The polygons' edge angles (16-byte rows: bytes 0-2 for the edges v0-v1, v1-v2, v2-v0, neighbours at +A): a convex
    // edge's angle between the two faces, 255 to 180 degrees rounded down; 0 where the edge folds in or lies flat; 255 for
    // an edge with no neighbour (2026-12-15: so on every polygon of the zorrusso and contender, 95% to the unit, the rest
    // one above, from their own int16 vertices). Only triangles (byte 3's low bits 0) are touched.
    internal static void EdgeAngles(byte[] rows, Vector3[] vertices)
    {
        int count = rows.Length / 16;
        (int A, int B, int C) Corners(int p) => (BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(p * 16 + 4)) & 0x7FFF,
            BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(p * 16 + 6)) & 0x7FFF, BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(p * 16 + 8)) & 0x7FFF);
        bool Valid(int p) => p >= 0 && p < count && (rows[p * 16 + 3] & 7) == 0 && Corners(p) is var (a, b, c) && a < vertices.Length && b < vertices.Length && c < vertices.Length;
        Vector3 Normal(int p)
        {
            var (a, b, c) = Corners(p);
            var n = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            return n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.Zero;
        }
        for (int p = 0; p < count; p++)
        {
            if (!Valid(p))
                continue;
            var (a, b, c) = Corners(p);
            int[] corner = [a, b, c];
            var normal = Normal(p);
            for (int e = 0; e < 3; e++)
            {
                int other = BinaryPrimitives.ReadInt16LittleEndian(rows.AsSpan(p * 16 + 10 + e * 2));
                if (other < 0 || other >= count)
                {
                    rows[p * 16 + e] = 255;
                    continue;
                }
                if (!Valid(other))
                    continue;
                var (oa, ob, oc) = Corners(other);
                int from = corner[e], to = corner[(e + 1) % 3];
                int far = new[] { oa, ob, oc }.FirstOrDefault(v => v != from && v != to, -1);
                if (far < 0)
                    continue;
                float side = Vector3.Dot(normal, vertices[far] - vertices[from]);
                float angle = MathF.Acos(Math.Clamp(Vector3.Dot(normal, Normal(other)), -1, 1)) * 180 / MathF.PI;
                rows[p * 16 + e] = side >= 0 ? (byte)0 : (byte)Math.Min(255, (int)(angle * 255 / 180));
            }
        }
    }

    // The vertices furthest along some direction of an octant (o: bit 0 x negative, bit 1 y, bit 2 z; the order of the
    // octant map's lists), over a fine spread of directions.
    internal static IEnumerable<int> Supports(Vector3[] points, int octant)
    {
        var sign = new Vector3((octant & 1) != 0 ? -1 : 1, (octant & 2) != 0 ? -1 : 1, (octant & 4) != 0 ? -1 : 1);
        var found = new HashSet<int>();
        const int Steps = 24;
        for (int i = 0; i <= Steps; i++)
            for (int j = 0; j <= Steps - i; j++)
            {
                var d = new Vector3(i, j, Steps - i - j) * sign + sign * 0.01f;
                int best = 0;
                float bestDot = float.MinValue;
                for (int v = 0; v < points.Length; v++)
                    if (Vector3.Dot(points[v], d) is var dot && dot > bestDot)
                        (best, bestDot) = (v, dot);
                found.Add(best);
            }
        return found;
    }

    // The model's collision added to the hull: shells (closed or not) in the hull's space, their triangles, each edge's
    // neighbour (-1: none), shrunk copies, and the material their polygons get.
    sealed record ShellSet(Child Hull, Vector3[] Points, List<(int A, int B, int C)> Triangles, int[] Neighbours, Vector3[] Shrunk, byte Material);

    // Per composite child: its group's bone name, and whether it is the vehicle's slab (all its materials SlabMaterial).
    internal sealed record Piece(string Group, bool Slab, bool Root = false);

    // The material of the donors' whole-length slab (zorrusso child 0, contender child 1: one convex block from bumper to
    // bumper, every polygon of it this material, 2026-12-15). Peds walk through it: on the Sierra, whose bed (the
    // Contender's is a part of its own) only it and the chassis box (chassis_dummy) spanned, a ped walked through the
    // tailgate and stood on the ground inside the bed. The two share every flag with the other pieces (composite +88,
    // child records +38/+40: 3E and 7F33E40 on all of them), so it is the material that sets them apart.
    const ushort SlabMaterial = 0x58BC;
    // The material of the donors' body panels (bonnet, bumpers, wings, doors and part of the hull, on both): the shells'.
    const ushort PanelMaterial = 0x3056;
    // How near a piece's surface a point of the model's collision must be (or inside a piece) to count as covered; and
    // how far from every piece a point is a hole (a ped's capsule, a dropped box go through; the reshape leaves parts of
    // a hull 10 to 25 cm inside the model's: the Sierra's cab sides behind its doors, its underside).
    const float CoverReach = 0.06f, HoleReach = 0.25f;

    // What a donor piece is to the reshape (2026-12-16): the hull (the root group's pieces, chassis, bodyshell and their
    // stand-ins), a panel of the outside (bonnet, boot, doors, bumpers, wings, glass, grille, mirrors, spoiler...), or a
    // piece inside the body (everything else: engine, radiator, fans, exhaust, fuel tank, seats, steering, struts, arch
    // liners, lamp cases; on a bike its tank and seat too), which keeps the donor's shape.
    internal enum Role { Hull, Panel, Inside }

    static readonly string[] PanelBones = ["bonnet", "boot", "door_", "bumper_", "wing_", "window", "windscreen", "grill", "mirror", "spoiler",
        "splitter", "roof", "tailgate", "skirt", "hood", "trunk", "fender", "quarter", "bodypanel"];

    internal static Role RoleOf(Piece piece) =>
        piece.Root || piece.Group is "chassis" or "bodyshell" or "chassis_lowlod" or "chassis_dummy" ? Role.Hull
        : PanelBones.Any(b => piece.Group.StartsWith(b, StringComparison.OrdinalIgnoreCase)) ? Role.Panel : Role.Inside;

    /// <summary>
    /// What takes a door's piece (its box) onto the model's bound of the door: turned a quarter about z when they lie in
    /// different sides of the vehicle (a side door's piece onto a rear door), its outside out, and stretched to its size.
    /// Null when they already overlap.
    /// </summary>
    internal static Matrix4x4? Onto((Vector3 Low, Vector3 High) piece, (Vector3 Low, Vector3 High) target)
    {
        if (piece.Low.X <= target.High.X && target.Low.X <= piece.High.X && piece.Low.Y <= target.High.Y && target.Low.Y <= piece.High.Y
            && piece.Low.Z <= target.High.Z && target.Low.Z <= piece.High.Z)
            return null;
        // The quarter of a turn the box's outside (away from the origin along its thin side) faces: 0 right, 1 ahead, 2 left, 3 back.
        static int Facing((Vector3 Low, Vector3 High) box)
        {
            var (size, middle) = (box.High - box.Low, box.Low + box.High);
            return size.X <= size.Y ? middle.X >= 0 ? 0 : 2 : middle.Y >= 0 ? 1 : 3;
        }
        int quarters = (Facing(target) - Facing(piece) + 4) % 4;
        Vector3 from = Vector3.Max(piece.High - piece.Low, new Vector3(1e-3f)), to = Vector3.Max(target.High - target.Low, new Vector3(1e-3f));
        if (quarters % 2 == 1)
            from = new Vector3(from.Y, from.X, from.Z);
        return Matrix4x4.CreateTranslation(-(piece.Low + piece.High) / 2) * Matrix4x4.CreateRotationZ(quarters * MathF.PI / 2)
            * Matrix4x4.CreateScale(to / from) * Matrix4x4.CreateTranslation((target.Low + target.High) / 2);
    }

    /// <summary>
    /// Takes the donor's hull pieces to a longer model's ends: what lies behind (or ahead of) the wheels is stretched
    /// evenly to the model's end, what lies between them stays. Never shorter: a donor's end can be a hitch (the
    /// Contender's), and a body squeezed by it came out 40 cm short.
    /// </summary>
    internal sealed record LengthStretch((float Fixed, float From, float To) Back, (float Fixed, float From, float To) Front)
    {
        /// <summary>The stretch from the donor's hull to the model's; null when neither end is more than <paramref name="reach"/> past the donor's.</summary>
        internal static LengthStretch? Between((Vector3 Low, Vector3 High) donor, (Vector3 Low, Vector3 High) model, (float Low, float High)? span, float reach)
        {
            // (A boat has no wheels to stretch from: its hull stays, and what it leaves open is added, see Shells.)
            if (span is not { } wheels)
                return null;
            // (A donor with next to nothing past its wheels has no pieces there to stretch.)
            float Target(float from, float to, float line, int side) => (to - from) * side > reach && (from - line) * side > reach ? to : from;
            float back = Target(donor.Low.Y, model.Low.Y, wheels.Low, -1), front = Target(donor.High.Y, model.High.Y, wheels.High, 1);
            return back == donor.Low.Y && front == donor.High.Y ? null : new((wheels.Low, donor.Low.Y, back), (wheels.High, donor.High.Y, front));
        }

        internal Vector3 Apply(Vector3 p)
        {
            static float Along(float y, (float Fixed, float From, float To) end) => end.Fixed + (y - end.Fixed) * (end.To - end.Fixed) / (end.From - end.Fixed);
            return p.Y < Back.Fixed && Back.To != Back.From ? p with { Y = Along(p.Y, Back) }
                : p.Y > Front.Fixed && Front.To != Front.From ? p with { Y = Along(p.Y, Front) } : p;
        }
    }

    // Whether a triangle's box, seen along the vehicle, lies over a door's.
    static bool Covers(Vector3 a, Vector3 b, Vector3 c, (Vector3 Low, Vector3 High) door)
    {
        Vector3 low = Vector3.Min(Vector3.Min(a, b), c), high = Vector3.Max(Vector3.Max(a, b), c);
        return low.X < door.High.X && high.X > door.Low.X && low.Z < door.High.Z && high.Z > door.Low.Z;
    }

    /// <summary>A point of a wall over a door in the vehicle's front or rear, taken back to the door's inside when it lies past it.</summary>
    internal static Vector3 InsideOf(Vector3 p, (Vector3 Low, Vector3 High) door) =>
        p with { Y = door.Low.Y + door.High.Y < 0 ? MathF.Max(p.Y, door.High.Y) : MathF.Min(p.Y, door.Low.Y) };

    /// <summary>
    /// Where the wheels end behind and ahead, of the pieces that are neither polygons nor boxes; null for a vehicle without
    /// wheels. By their bones: calder's glass and hull are such pieces too, up to 40 cm from its bow, mammatus' lamps
    /// lie a metre behind its hull, and helicopters' rotors are discs like wheels.
    /// </summary>
    internal static (float Low, float High)? WheelSpan(IEnumerable<(string Group, float Low, float High)> pieces)
    {
        var wheels = pieces.Where(p => p.Group.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).ToList();
        return wheels.Count == 0 ? null : (wheels.Min(w => w.Low), wheels.Max(w => w.High));
    }

    static IEnumerable<(string Group, float Low, float High)> OtherPieces(Gta6Resource resource, long childTable, long matrices, Piece[] info)
    {
        for (int i = 0; i < info.Length; i++)
        {
            long at = resource.PointerAt(childTable + i * 8L);
            if (at < 0 || resource.U8(at + 0x10) is GeometryType or BoxType)
                continue;
            var (low, high) = Placed(Vec(resource.Slice(at + 0x30, 12)), Vec(resource.Slice(at + 0x20, 12)), Matrix(resource.Slice(matrices + i * 64L, 64)));
            yield return (info[i].Group, low.Y, high.Y);
        }
    }

    // The part of the model's collision a hull or panel piece goes onto: a panel onto the model's bounds of its own bone
    // (the bonnet onto the model's bonnet: of all of it, the S500's bonnet took the windscreen and roof for its own); the
    // hull, and a panel the model has no bound for, onto the model's hull (chassis, bodyshell, else all its polygon
    // bounds) and its box (GTA V's chassis_dummy, where the polygons stop short: the AMG One's 17 cm before its tail).
    static List<(Vector3, Vector3, Vector3)> Targets(Piece piece, List<(string Bone, List<(Vector3, Vector3, Vector3)> Triangles)> meshes,
        List<(Vector3, Vector3, Vector3)> all, List<(Vector3, Vector3, Vector3)> box)
    {
        var own = meshes.Where(m => m.Bone.Equals(piece.Group, StringComparison.OrdinalIgnoreCase)).SelectMany(m => m.Triangles).ToList();
        if (RoleOf(piece) == Role.Panel && own.Count > 0)
            return own;
        var hull = meshes.Where(m => m.Bone is "chassis" or "bodyshell").SelectMany(m => m.Triangles).ToList();
        return [.. hull.Count > 0 ? hull : all, .. box];
    }

    // How far the pieces lie in each other at rest, the donor's and the port's: for each pair (not the slab nor the
    // stand-ins), the deepest vertex of one inside the other. A pair of two pieces off the hull the port has more than 5 cm
    // deeper than the donor is a warning: the S500's engine block 49 cm up into its bonnet, which a jolt threw off
    // (2026-12-16). With the hull it is a note: every donor's pieces sit in its hull (pmp700's bonnet 12 cm, radiator 29,
    // arch liners 25 to 29), and a reshaped hull is the model's size around the donor's insides.
    static void Overlaps(List<Child> pieces, Dictionary<Child, Vector3[]> donor, Dictionary<Child, (Vector3[] Moved, Vector3[] Local, Vector3[] Inside)> port,
        Dictionary<Child, List<(int A, int B, int C)>> polygonsOf, Piece[] info, List<string> notes)
    {
        var list = pieces.Where(c => !info[c.Index].Slab && info[c.Index].Group is not ("chassis_lowlod" or "chassis_dummy") && port.ContainsKey(c)).ToList();
        var worse = new List<(float Excess, string Text)>();
        var withHull = new List<(float Excess, string Text)>();
        foreach (var a in list)
            foreach (var b in list)
            {
                bool hullA = RoleOf(info[a.Index]) == Role.Hull, hullB = RoleOf(info[b.Index]) == Role.Hull;
                if (a == b || hullA && hullB)
                    continue;
                float before = Depth(donor[a], donor[b], polygonsOf[b]), after = Depth(port[a].Moved, port[b].Moved, polygonsOf[b]);
                if (after > before + 0.05f)
                    (hullA || hullB ? withHull : worse).Add((after - before, FormattableString.Invariant($"{info[a.Index].Group} (child {a.Index}) in {info[b.Index].Group} (child {b.Index}) {after * 100:0} cm (donor {before * 100:0})")));
            }
        if (withHull.Count > 0)
            notes.Add($"Collision: pieces deeper in the hull than the donor's (more than 5 cm): {string.Join("; ", withHull.OrderByDescending(w => w.Excess).Take(6).Select(w => w.Text))}{(withHull.Count > 6 ? $" (and {withHull.Count - 6} more)" : "")}.");
        notes.Add(worse.Count == 0
            ? "Collision: no two pieces off the hull lie in each other more than 5 cm deeper than the donor's do."
            : $"WARNING: Collision: pieces lying in each other deeper than the donor's (a jolt is an impact between them): {string.Join("; ", worse.OrderByDescending(w => w.Excess).Take(8).Select(w => w.Text))}{(worse.Count > 8 ? $" (and {worse.Count - 8} more)" : "")}.");
    }

    // How deep the deepest of points a lies inside the closed piece b (its points and polygons), 0 when none is.
    static float Depth(Vector3[] a, Vector3[] b, List<(int A, int B, int C)> polygons)
    {
        if (polygons.Count < 4)
            return 0;
        List<(Vector3 A, Vector3 B, Vector3 C)> triangles = [.. polygons.Select(t => (b[t.A], b[t.B], b[t.C]))];
        var (low, high) = BoxOf(b);
        float deepest = 0;
        foreach (var p in a)
        {
            if (Vector3.Min(p, low) != low || Vector3.Max(p, high) != high || MathF.Abs(Winding(p, triangles)) < 0.5f)
                continue;
            float d = triangles.Min(t => Vector3.Distance(p, ClosestOnTriangle(p, t.A, t.B, t.C)));
            deepest = Math.Max(deepest, d);
        }
        return deepest;
    }

    // A piece inside the body (which keeps the donor's shape) and a panel the port lays deeper in it than the donor's lay,
    // or deeper into which it reaches (by more than 2 cm): the piece's vertices near the panel (in the donor) move as the
    // panel's vertices about them did, fully within 5 cm of the donor's panel, fading to nothing at 25 cm; the rest of
    // it stays. granger3600lx's cargo_volume (a 175 kg box filling its load space up to its tailgate) kept its shape in
    // the V-Class, whose tailgate is 25 cm further forward: the model's boot lay 16 cm in it (the donor's 1 cm), its rear
    // window 7, and the box reached 9 cm out past the boot's collision. A knock that loosened the tailgate was an impact
    // between them (the rear window broke, 2026-12-16). Following the boot, the box ends where the model's load space
    // does; an engine block under a lowered bonnet likewise. A door put somewhere else (<elsewhere>) dents nothing where it
    // was: the C2 bus's front leaves, 2.7 m further back, twisted its cargo_volume, which then left its bonnet and boot
    // without a piece (2026-12-22).
    static void FollowPanels(List<Child> children, Dictionary<Child, Vector3[]> donor, Dictionary<Child, (Vector3[] Moved, Vector3[] Local, Vector3[] Inside)> port,
        Dictionary<Child, List<(int A, int B, int C)>> polygonsOf, Piece[] info, HashSet<Child> kept, HashSet<Child> elsewhere, List<string> notes)
    {
        const float Full = 0.05f, Fade = 0.25f, Worse = 0.02f;
        var panels = children.Where(c => c.Type == GeometryType && port.ContainsKey(c) && !kept.Contains(c) && !elsewhere.Contains(c) && !info[c.Index].Slab
            && RoleOf(info[c.Index]) == Role.Panel).ToList();
        var lines = new List<string>();
        foreach (var piece in children.Where(c => c.Type == GeometryType && kept.Contains(c) && !info[c.Index].Slab && RoleOf(info[c.Index]) == Role.Inside).ToList())
        {
            var before = donor[piece];
            var now = port[piece].Moved;
            var worse = panels.Where(q => Math.Max(Depth(port[q].Moved, now, polygonsOf[piece]) - Depth(donor[q], before, polygonsOf[piece]),
                Depth(now, port[q].Moved, polygonsOf[q]) - Depth(before, donor[q], polygonsOf[q])) > Worse).ToList();
            if (worse.Count == 0)
                continue;
            var result = new Vector3[now.Length];
            for (int v = 0; v < now.Length; v++)
            {
                var p = before[v];
                Vector3 sum = Vector3.Zero;
                float weights = 0, most = 0;
                foreach (var q in worse)
                {
                    List<(Vector3 A, Vector3 B, Vector3 C)> triangles = [.. polygonsOf[q].Select(t => (donor[q][t.A], donor[q][t.B], donor[q][t.C]))];
                    float d = polygonsOf[q].Count >= 4 && MathF.Abs(Winding(p, triangles)) >= 0.5f ? 0
                        : triangles.Count == 0 ? float.MaxValue : triangles.Min(t => Vector3.Distance(p, ClosestOnTriangle(p, t.A, t.B, t.C)));
                    float f = Math.Clamp((Fade - d) / (Fade - Full), 0, 1);
                    if (f <= 0)
                        continue;
                    // The panel's move about here: its nearest vertices' moves, by inverse distance.
                    Vector3 move = Vector3.Zero;
                    float w = 0;
                    foreach (int i in Enumerable.Range(0, donor[q].Length).OrderBy(i => Vector3.DistanceSquared(donor[q][i], p)).Take(4))
                    {
                        float wi = 1 / (Vector3.Distance(donor[q][i], p) + 0.02f);
                        move += (port[q].Moved[i] - donor[q][i]) * wi;
                        w += wi;
                    }
                    sum += move / w * f;
                    weights += f;
                    most = Math.Max(most, f);
                }
                result[v] = weights == 0 ? now[v] : p + (now[v] - p) * (1 - most) + sum / weights * most;
            }
            float furthest = result.Select((r, v) => Vector3.Distance(r, now[v])).Max();
            if (furthest < 0.005f)
                continue;
            Matrix4x4.Invert(piece.New, out var toLocal);
            // The rest copy's points inside the piece move as the vertices nearest them did.
            Vector3[] inside = piece.Rest is { } rest
                ? [.. rest.Points.Skip(now.Length).Select(local => Vector3.Transform(local, piece.New)).Select(at =>
                {
                    Vector3 change = Vector3.Zero;
                    float w = 0;
                    foreach (int i in Enumerable.Range(0, now.Length).OrderBy(i => Vector3.DistanceSquared(now[i], at)).Take(4))
                    {
                        float wi = 1 / (Vector3.Distance(now[i], at) + 0.02f);
                        change += (result[i] - now[i]) * wi;
                        w += wi;
                    }
                    return Vector3.Transform(at + change / w, toLocal);
                })]
                : [];
            port[piece] = (result, [.. result.Select(r => Vector3.Transform(r, toLocal))], inside);
            kept.Remove(piece);
            lines.Add(FormattableString.Invariant($"{info[piece.Index].Group} (child {piece.Index}) with {string.Join(" and ", worse.Select(q => info[q.Index].Group).Distinct())}, up to {furthest * 100:0} cm"));
        }
        if (lines.Count > 0)
            notes.Add($"Collision: pieces inside the body moved with the panels the port laid deeper in them than the donor's (a jolt would be an impact between them): {string.Join("; ", lines)}.");
    }

    static Piece[] PieceInfo(Gta6Resource resource, int count)
    {
        var result = Enumerable.Range(0, count).Select(_ => new Piece("", false)).ToArray();
        long groups = resource.PointerAt(0x20), drawable = resource.PointerAt(0x18);
        var records = Gta6VehicleResize.RecordsByChild(resource);
        long skeletonAt = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        var names = skeletonAt < 0 ? [] : Gta6Skeleton.Read(resource, skeletonAt).Bones.Where(b => b.Name.Length > 0).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First().Name);
        long childTable = resource.PointerAt(CompositeAt(resource) + 0x70);
        for (int i = 0; i < count; i++)
        {
            string group = "";
            if (groups >= 0 && records.TryGetValue(i, out var record))
                group = names.GetValueOrDefault(resource.U32(groups + record.Group * 0x70L + 8)) ?? "";
            long bound = resource.PointerAt(childTable + i * 8L);
            bool slab = false;
            if (bound >= 0 && resource.U8(bound + 0x10) == GeometryType && resource.PointerAt(bound + 0xF0) is var materials and >= 0 && resource.U32(bound + 0x120) is var materialCount and > 0 and < 64)
                slab = Enumerable.Range(0, (int)materialCount).All(m => (resource.U32(materials + m * 8L) & 0xFFFF) == SlabMaterial);
            bool root = groups >= 0 && records.TryGetValue(i, out record) && resource.U16(groups + record.Group * 0x70L + 0x16) == 0xFFFF;
            result[i] = new Piece(group, slab, root);
        }
        return result;
    }

    // The model's collision that no piece covers after the reshape, the pieces' surfaces taken as they now are. The
    // Contender's bed and tailgate are a separate GTA VI part (contender_pickup, at mod_bed_attach) the port no longer
    // fits (its tailgate drew inside the Sierra's); the body's composite has nothing there but the slab and the chassis
    // box, which peds pass (see SlabMaterial). So a model bound mostly uncovered (half its surface or more) whose bone is
    // the chassis or bodyshell, or one the donor hasn't (sierra25's boot: the Contender's tailgate is the bed part's),
    // is added to the hull as it is: the bed's floor, walls and tailgate as the model has them, not a block (they are
    // polygons of the hull; its collision goes polygon by polygon: the donors' hulls and bonnets fill 18 to 63% of their
    // convex hulls). Not added: one whose bone is a moving part of the donor's (a door, the bonnet: its own piece moves
    // with it), chassis_lowlod and chassis_dummy (stand-ins), extra_* (they come and go). What is left uncovered is noted.
    static ShellSet? Shells(Gta6Resource resource, IReadOnlyList<Gta6CollisionMesh> model, Vector3 shift, List<Child> children,
        Dictionary<Child, (Vector3[] Moved, Vector3[] Local, Vector3[] Inside)> shapes, Dictionary<Child, List<(int A, int B, int C)>> polygonsOf,
        Piece[] info, List<string> notes)
    {
        static bool Stand_in(string group) => group.Equals("chassis_lowlod", StringComparison.OrdinalIgnoreCase) || group.Equals("chassis_dummy", StringComparison.OrdinalIgnoreCase);
        var geometry = children.Where(c => c.Type == GeometryType && shapes.ContainsKey(c)).ToList();
        var pieces = geometry.Where(c => !info[c.Index].Slab && !Stand_in(info[c.Index].Group))
            .Select(c => polygonsOf[c].Select(t => (shapes[c].Moved[t.A], shapes[c].Moved[t.B], shapes[c].Moved[t.C])).ToList()).Where(p => p.Count > 0).ToList();
        var meshes = model.Where(m => !m.IsBox && m.Indices.Length >= 3).Select(m => m with { Positions = [.. m.Positions.Select(p => p - shift)] }).ToList();
        if (meshes.Count == 0)
            return null;
        var before = meshes.Select(m => Uncovered(m, pieces, false)).ToList();
        // OPENSIX_COLLISION_DEBUG=<file.obj>: the pieces and the model's bounds as the coverage sees them, the uncovered points
        // as comments (# uncovered <bound> x y z).
        if (Environment.GetEnvironmentVariable("OPENSIX_COLLISION_DEBUG") is { Length: > 0 } debug)
        {
            using var writer = new StreamWriter(debug);
            int based = 1;
            void Shape(string name, IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> tris)
            {
                writer.WriteLine($"o {name}");
                foreach (var (a, b, c) in tris)
                {
                    foreach (var v in new[] { a, b, c })
                        writer.WriteLine(FormattableString.Invariant($"v {v.X} {v.Y} {v.Z}"));
                    writer.WriteLine($"f {based} {based + 1} {based + 2}");
                    based += 3;
                }
            }
            for (int k = 0; k < pieces.Count; k++)
                Shape($"piece{k}", pieces[k]);
            foreach (var m in meshes)
                Shape($"model_{m.Bound}", Enumerable.Range(0, m.Indices.Length / 3).Select(t => (m.Positions[m.Indices[t * 3]], m.Positions[m.Indices[t * 3 + 1]], m.Positions[m.Indices[t * 3 + 2]])));
            foreach (var m in meshes)
                foreach (var p in Uncovered(m, pieces, true).Missed)
                    writer.WriteLine(FormattableString.Invariant($"# uncovered {m.Bound} {p.X} {p.Y} {p.Z}"));
        }

        // The hull: the root group's biggest geometry that isn't the slab.
        long groups = resource.PointerAt(0x20);
        var records = Gta6VehicleResize.RecordsByChild(resource);
        bool InRoot(Child c) => groups >= 0 && records.TryGetValue(c.Index, out var record) && resource.U16(groups + record.Group * 0x70L + 0x16) == 0xFFFF;
        var hull = geometry.Where(c => InRoot(c) && !info[c.Index].Slab).MaxBy(c => c.Vertices.Length);
        var donorBones = info.Select(p => p.Group).Where(g => g.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long drawable = resource.PointerAt(0x18), skeletonAt = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (skeletonAt >= 0)
            donorBones.UnionWith(Gta6Skeleton.Read(resource, skeletonAt).Bones.Select(b => b.Name).Where(n => n.Length > 0));
        bool Static(string bone) => bone.Equals("chassis", StringComparison.OrdinalIgnoreCase) || bone.Equals("bodyshell", StringComparison.OrdinalIgnoreCase)
            || !donorBones.Contains(bone) && !Stand_in(bone) && !bone.StartsWith("extra_", StringComparison.OrdinalIgnoreCase);
        var adding = hull == null ? [] : Enumerable.Range(0, meshes.Count).Where(i => before[i].Area > 0 && before[i].Uncovered >= before[i].Area / 2 && Static(meshes[i].Bone)).ToList();

        ShellSet? shells = null;
        if (hull != null && adding.Count > 0)
        {
            Matrix4x4.Invert(hull.New, out var toLocal);
            var points = new List<Vector3>();
            var triangles = new List<(int A, int B, int C)>();
            foreach (int i in adding)
            {
                // Welded (the export splits vertices by normal), wound outward (a closed shell's volume positive).
                var mesh = meshes[i];
                var index = new int[mesh.Positions.Length];
                var welded = new List<Vector3>();
                for (int v = 0; v < mesh.Positions.Length; v++)
                {
                    int same = welded.FindIndex(w => Vector3.DistanceSquared(w, mesh.Positions[v]) < 1e-8f);
                    index[v] = same >= 0 ? same : welded.Count;
                    if (same < 0)
                        welded.Add(mesh.Positions[v]);
                }
                var own = new List<(int A, int B, int C)>();
                for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
                {
                    int a = index[mesh.Indices[t]], b = index[mesh.Indices[t + 1]], c = index[mesh.Indices[t + 2]];
                    if (a != b && b != c && a != c && Vector3.Cross(welded[b] - welded[a], welded[c] - welded[a]).LengthSquared() > 1e-12f)
                        own.Add((a, b, c));
                }
                var middle = welded.Aggregate(Vector3.Zero, (s, p) => s + p) / welded.Count;
                if (own.Sum(t => Vector3.Dot(welded[t.A] - middle, Vector3.Cross(welded[t.B] - middle, welded[t.C] - middle))) < 0)
                    own = [.. own.Select(t => (t.A, t.C, t.B))];
                int start = points.Count;
                points.AddRange(welded.Select(p => Vector3.Transform(p, toLocal)));
                triangles.AddRange(own.Select(t => (t.A + start, t.B + start, t.C + start)));
            }
            var neighbours = Neighbours(triangles);
            // Shrunk in along each vertex's normal by the hull's margin (the donor hulls' shrunk copies sit 1 to 3 mm in).
            float margin = Math.Max(BinaryPrimitives.ReadSingleLittleEndian(resource.Slice(hull.At + 0x2C, 4)), 0.0005f);
            var normals = new Vector3[points.Count];
            foreach (var (a, b, c) in triangles)
            {
                var n = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                normals[a] += n;
                normals[b] += n;
                normals[c] += n;
            }
            Vector3[] shrunk = [.. points.Select((p, v) => normals[v].LengthSquared() > 1e-20f ? p - Vector3.Normalize(normals[v]) * margin * 1.5f : p)];
            byte material = HullMaterial(resource, hull.At);
            shells = new ShellSet(hull, [.. points], triangles, neighbours, shrunk, material);
            var names = adding.Select(i => FormattableString.Invariant($"{meshes[i].Bound} ({meshes[i].Bone}, {before[i].Uncovered / before[i].Area * 100:0}% out of reach, {before[i].Hole / before[i].Area * 100:0}% a hole)"));
            notes.Add(FormattableString.Invariant($"Collision: the model's {string.Join(", ", names)} added to the hull (child {hull.Index}, {info[hull.Index].Group}): ") +
                FormattableString.Invariant($"{points.Count} vertices, {triangles.Count} polygons of material {material} (the donor has no piece there that peds or objects stop at)."));
            pieces.Add([.. triangles.Select(t => (Vector3.Transform(points[t.A], hull.New), Vector3.Transform(points[t.B], hull.New), Vector3.Transform(points[t.C], hull.New)))]);
        }

        // What is left uncovered, the pieces (and shells) as written: off (more than CoverReach out of reach, at least a
        // tenth of a bound), and holes (more than HoleReach: a warning from 0.05 m2 on).
        var after = shells == null ? before : meshes.Select(m => Uncovered(m, pieces, false)).ToList();
        var off = new List<string>();
        var holes = new List<string>();
        for (int i = 0; i < meshes.Count; i++)
        {
            var (area, uncovered, hole, _) = after[i];
            var mesh = meshes[i];
            float volume = MathF.Abs(Enumerable.Range(0, mesh.Indices.Length / 3).Sum(t => Vector3.Dot(mesh.Positions[mesh.Indices[t * 3]],
                Vector3.Cross(mesh.Positions[mesh.Indices[t * 3 + 1]], mesh.Positions[mesh.Indices[t * 3 + 2]])) / 6));
            if (area > 0 && uncovered >= area * 0.1f)
                off.Add(FormattableString.Invariant($"{mesh.Bound} {uncovered / area * 100:0}% of {area:0.00} m2"));
            if (hole >= 0.05f)
                holes.Add(FormattableString.Invariant($"{mesh.Bound} ({mesh.Bone}) {hole:0.00} of {area:0.00} m2 ({hole / area * 100:0}%; the bound's volume {volume:0.000} m3)"));
        }
        if (off.Count > 0)
            notes.Add(FormattableString.Invariant($"Collision: the model's collision more than {CoverReach * 100:0} cm from every piece: {string.Join(", ", off)}."));
        notes.Add(holes.Count == 0
            ? FormattableString.Invariant($"Collision: no holes: every part of the model's collision ({meshes.Count} bounds) has a piece within {HoleReach * 100:0} cm.")
            : FormattableString.Invariant($"WARNING: Collision: model collision with no piece within {HoleReach * 100:0} cm (peds and objects pass it): {string.Join("; ", holes)}."));
        return shells;
    }

    // The hull's material index for the shells: its panel material's (PanelMaterial), else the one most of its polygons have.
    static byte HullMaterial(Gta6Resource resource, long bound)
    {
        long materials = resource.PointerAt(bound + 0xF0), perPolygon = resource.PointerAt(bound + 0x118);
        int count = (int)resource.U32(bound + 0x120), polygons = (int)resource.U32(bound + 0xD4);
        for (int m = 0; materials >= 0 && m < count && m < 64; m++)
            if ((resource.U32(materials + m * 8L) & 0xFFFF) == PanelMaterial)
                return (byte)m;
        return perPolygon < 0 ? (byte)0 : resource.Slice(perPolygon, polygons).ToArray().GroupBy(b => b).MaxBy(g => g.Count())!.Key;
    }

    // Each triangle edge's neighbour (the other triangle on that edge, -1 when none or more than one).
    internal static int[] Neighbours(List<(int A, int B, int C)> triangles)
    {
        var edges = new Dictionary<(int, int), List<int>>();
        for (int t = 0; t < triangles.Count; t++)
        {
            var (a, b, c) = triangles[t];
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = (Math.Min(u, v), Math.Max(u, v));
                if (!edges.TryGetValue(key, out var list))
                    edges[key] = list = [];
                list.Add(t);
            }
        }
        var result = new int[triangles.Count * 3];
        for (int t = 0; t < triangles.Count; t++)
        {
            var (a, b, c) = triangles[t];
            var corners = new[] { a, b, c };
            for (int e = 0; e < 3; e++)
            {
                var list = edges[(Math.Min(corners[e], corners[(e + 1) % 3]), Math.Max(corners[e], corners[(e + 1) % 3]))];
                result[t * 3 + e] = list.Count == 2 ? list[0] == t ? list[1] : list[0] : -1;
            }
        }
        return result;
    }

    // A model bound's surface (m2), how much of it no piece covers (none within CoverReach, nor around it) and how much
    // is a hole (none within HoleReach): points about every 10 cm over its triangles (the uncovered ones kept if asked).
    internal static (float Area, float Uncovered, float Hole, List<Vector3> Missed) Uncovered(Gta6CollisionMesh mesh, List<List<(Vector3 A, Vector3 B, Vector3 C)>> pieces, bool keep)
    {
        var boxes = pieces.Select(p => BoxOf(p.SelectMany(t => new[] { t.A, t.B, t.C }))).ToList();
        bool Covered(Vector3 p, float reach, bool inside)
        {
            var margin = new Vector3(reach);
            for (int k = 0; k < pieces.Count; k++)
            {
                var (low, high) = boxes[k];
                if (Vector3.Min(p, low - margin) != low - margin || Vector3.Max(p, high + margin) != high + margin)
                    continue;
                foreach (var (a, b, c) in pieces[k])
                    if (Vector3.DistanceSquared(p, ClosestOnTriangle(p, a, b, c)) <= reach * reach)
                        return true;
                if (inside && MathF.Abs(Winding(p, pieces[k])) > 0.5f)
                    return true;
            }
            return false;
        }
        var missedPoints = new List<Vector3>();
        float area = 0, uncovered = 0, holes = 0;
        for (int t = 0; t + 2 < mesh.Indices.Length; t += 3)
        {
            Vector3 a = mesh.Positions[mesh.Indices[t]], b = mesh.Positions[mesh.Indices[t + 1]], c = mesh.Positions[mesh.Indices[t + 2]];
            float size = Vector3.Cross(b - a, c - a).Length() / 2;
            if (size <= 1e-8f)
                continue;
            int n = Math.Max(1, (int)MathF.Ceiling(Math.Max(Vector3.Distance(a, b), Math.Max(Vector3.Distance(b, c), Vector3.Distance(c, a))) / 0.1f));
            int samples = 0, missed = 0, far = 0;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n - i; j++)
                {
                    // Points just inside the triangle (a third of a step in from its edges).
                    float u = (i + 1 / 3f) / (n + 1), v = (j + 1 / 3f) / (n + 1);
                    var point = a + (b - a) * u + (c - a) * v;
                    samples++;
                    if (Covered(point, CoverReach, true))
                        continue;
                    missed++;
                    if (keep)
                        missedPoints.Add(point);
                    if (!Covered(point, HoleReach, false))
                        far++;
                }
            area += size;
            uncovered += size * missed / samples;
            holes += size * far / samples;
        }
        return (area, uncovered, holes, missedPoints);
    }

    // The winding number of triangles about p (about 1 inside a closed surface, 0 outside; the sign by its winding).
    static float Winding(Vector3 p, List<(Vector3 A, Vector3 B, Vector3 C)> triangles)
    {
        double total = 0;
        foreach (var (ta, tb, tc) in triangles)
        {
            Vector3 a = ta - p, b = tb - p, c = tc - p;
            float la = a.Length(), lb = b.Length(), lc = c.Length();
            double det = Vector3.Dot(a, Vector3.Cross(b, c));
            double div = la * lb * lc + Vector3.Dot(a, b) * lc + Vector3.Dot(b, c) * la + Vector3.Dot(c, a) * lb;
            total += 2 * Math.Atan2(det, div);
        }
        return (float)(total / (4 * Math.PI));
    }

    // A rest copy's clusters (see the remarks): each box moved side by side as its points moved.
    static void MoveClusters(Gta6Resource resource, byte[] patch, Rest rest, Vector3[] now)
    {
        foreach (var (node, c) in Gta6VehicleResize.Clusters(resource, rest.Clusters))
        {
            long list = resource.PointerAt(node + 0x20);
            int count = (int)resource.U32(node + 0x28);
            if (resource.U32(node + 0xC) != c || list < 0 || count == 0)
                continue;
            var indices = Enumerable.Range(0, count).Select(i => (int)resource.U32(list + i * 4L)).ToArray();
            if (indices.Any(i => i >= now.Length))
                continue;
            var (oldLow, oldHigh) = BoxOf(indices.Select(i => rest.Points[i]));
            var (newLow, newHigh) = BoxOf(indices.Select(i => now[i]));
            var low = Vec(resource.Slice(node, 12)) + (newLow - oldLow);
            var high = Vec(resource.Slice(node + 0x10, 12)) + (newHigh - oldHigh);
            (low, high) = (Vector3.Min(low, high), Vector3.Max(low, high));
            WriteVector(patch, node, low);
            WriteVector(patch, node + 0x10, high);
            WriteFloat(patch, node + 0x1C, high.X);
        }
    }

    // The fragment's record of a composite child (fragType +28, 0x50 each; see the remarks), or null when it isn't there.
    static long? FragmentChild(Gta6Resource resource, Child child) =>
        Gta6VehicleResize.RecordsByChild(resource).TryGetValue(child.Index, out var record) && record.Shape == child.At ? record.At : null;

    // The masses' inertia, which the fragment keeps besides the bounds' inertia per unit mass (+60): each child record's
    // (+20, times its mass +2C) and the body archetype's (fragType +10: +40 and its inverse +50, the composite's times the
    // whole mass +4C). Written from the reshaped bounds' wherever the donor's agreed with its bound's (2026-12-15: they
    // all do on the zorrusso and the contender); the masses stay.
    static void UpdateMasses(Gta6Resource resource, byte[] patch, List<Child> children, long composite)
    {
        static bool Agrees(Vector3 stored, Vector3 expected) => Vector3.Distance(stored, expected) <= 1e-3f * Math.Max(1, expected.Length());
        foreach (var child in children)
        {
            if (FragmentChild(resource, child) is not long record)
                continue;
            float mass = resource.F32(record + 0x2C);
            if (Agrees(Vec(resource.Slice(record + 0x20, 12)), Vec(resource.Slice(child.At + 0x60, 12)) * mass))
                WriteVector(patch, record + 0x20, Vec(patch.AsSpan((int)child.At + 0x60, 12)) * mass);
        }
        long archetype = resource.PointerAt(0x10);
        float total = resource.F32(archetype + 0x4C);
        if (Agrees(Vec(resource.Slice(archetype + 0x40, 12)), Vec(resource.Slice(composite + 0x60, 12)) * total))
        {
            var inertia = Vec(patch.AsSpan((int)composite + 0x60, 12)) * total;
            WriteVector(patch, archetype + 0x40, inertia);
            WriteVector(patch, archetype + 0x50, Vector3.One / Vector3.Max(inertia, new Vector3(1e-6f)));
        }
    }

    // Inertia per unit mass (+60) and volume (+6C) scaled with a bound's size along each axis.
    static void ScaleInertia(Gta6Resource resource, byte[] patch, long at, Vector3 oldHalf, Vector3 newHalf)
    {
        var k = new Vector3(oldHalf.X > 0 ? newHalf.X / oldHalf.X : 1, oldHalf.Y > 0 ? newHalf.Y / oldHalf.Y : 1, oldHalf.Z > 0 ? newHalf.Z / oldHalf.Z : 1);
        var inertia = Vec(resource.Slice(at + 0x60, 12));
        WriteVector(patch, at + 0x60, inertia * new Vector3((k.Y * k.Y + k.Z * k.Z) / 2, (k.X * k.X + k.Z * k.Z) / 2, (k.X * k.X + k.Y * k.Y) / 2));
        WriteFloat(patch, at + 0x6C, BinaryPrimitives.ReadSingleLittleEndian(resource.Slice(at + 0x6C, 4)) * k.X * k.Y * k.Z);
    }

    // The BVH over the children, with its quantisation fitted to the new box: each leaf the box of its children, each
    // inner node the union of its subtree (the next subtree-size nodes).
    static void RebuildBvh(Gta6Resource resource, byte[] patch, long bvh, Dictionary<int, (Vector3 Low, Vector3 High)> leaves, Vector3 low, Vector3 high)
    {
        long nodes = resource.PointerAt(bvh + 0x50);
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(resource.Slice(bvh + 0x58, 4));
        if (nodes < 0 || count == 0)
            return;
        var centre = (low + high) / 2;
        var half = Vector3.Max((high - low) / 2, new Vector3(1e-4f));
        var inverse = new Vector3(32767) / half;
        WriteVector(patch, bvh + 0x00, low);
        WriteVector(patch, bvh + 0x10, high);
        WriteVector(patch, bvh + 0x20, centre);
        WriteVector(patch, bvh + 0x30, inverse);
        WriteVector(patch, bvh + 0x40, Vector3.One / inverse);
        var boxes = new (Vector3 Low, Vector3 High)[count];
        for (int i = count - 1; i >= 0; i--)
        {
            var row = resource.Slice(nodes + i * 16L, 16);
            int first = BinaryPrimitives.ReadInt16LittleEndian(row[12..]), children = BinaryPrimitives.ReadInt16LittleEndian(row[14..]);
            var box = (Low: new Vector3(float.MaxValue), High: new Vector3(float.MinValue));
            if (children > 0)
            {
                for (int c = first; c < first + children; c++)
                    if (leaves.TryGetValue(c, out var leaf))
                        box = (Vector3.Min(box.Low, leaf.Low), Vector3.Max(box.High, leaf.High));
            }
            else
                for (int n = i + 1; n < Math.Min(count, i + first); n++)
                    box = (Vector3.Min(box.Low, boxes[n].Low), Vector3.Max(box.High, boxes[n].High));
            if (box.Low.X > box.High.X)
                box = (centre, centre);
            boxes[i] = box;
            for (int k = 0; k < 3; k++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(patch.AsSpan((int)(nodes + i * 16L + k * 2)), (short)Math.Clamp(MathF.Floor((box.Low[k] - centre[k]) * inverse[k]), -32767, 32767));
                BinaryPrimitives.WriteInt16LittleEndian(patch.AsSpan((int)(nodes + i * 16L + 6 + k * 2)), (short)Math.Clamp(MathF.Ceiling((box.High[k] - centre[k]) * inverse[k]), -32767, 32767));
            }
        }
    }

    static Vector3 Axis(int axis) => axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;

    // How far ahead the farthest of the triangles a ray from origin along direction hits lies (0 when it hits none).
    static float Beyond(Vector3 origin, Vector3 direction, List<(Vector3 A, Vector3 B, Vector3 C)> triangles)
    {
        float farthest = 0;
        foreach (var (a, b, c) in triangles)
            if (Intersect(origin, direction, a, b, c) is float t && t > farthest)
                farthest = t;
        return farthest;
    }

    // The outermost hit on the line along direction, either way, within reach (signed distance; null when none): the
    // model's outside there. The nearest hit took the AMG One's window and windscreen pieces, inside its hull, for its roof.
    static float? OutermostAlong(Vector3 origin, Vector3 direction, List<(Vector3 A, Vector3 B, Vector3 C)> triangles, float reach)
    {
        float? best = null;
        foreach (var (a, b, c) in triangles)
            if (Intersect(origin, direction, a, b, c) is float t && MathF.Abs(t) <= reach && (best == null || t > best.Value))
                best = t;
        return best;
    }

    // The nearest hit on the line along direction (the outward normal) within reach (signed distance; null when none):
    // the first surface outward, else the nearest inward. (Only the first: not the outermost of all, which took the
    // S500's windscreen and roof for its bonnet; and outward first, so that a surface of the model's inside, nearer
    // behind than its skin is ahead, never draws a piece in.)
    internal static float? NearestAlong(Vector3 origin, Vector3 direction, List<(Vector3 A, Vector3 B, Vector3 C)> triangles, float reach)
    {
        float? ahead = null, behind = null;
        foreach (var (a, b, c) in triangles)
            if (Intersect(origin, direction, a, b, c) is float t && MathF.Abs(t) <= reach)
            {
                if (t >= 0 && (ahead == null || t < ahead.Value))
                    ahead = t;
                else if (t < 0 && (behind == null || t > behind.Value))
                    behind = t;
            }
        return ahead ?? behind;
    }

    // Where p goes on its part of the model's surface: the nearest hit along its normal within reach, else the nearest
    // point within nearReach (null when nothing is). (The outermost hit, of all the model's collision, once kept the
    // AMG One's windows inside its hull from passing for its roof; each piece now sees only its own part, see Targets.)
    static Vector3? Snap(Vector3 p, Vector3 normal, List<(Vector3 A, Vector3 B, Vector3 C)> triangles, float reach, float nearReach)
    {
        if (NearestAlong(p, normal, triangles, reach) is float t)
            return p + normal * t;
        Vector3? best = null;
        float bestDistance = nearReach * nearReach;
        foreach (var (a, b, c) in triangles)
        {
            var q = ClosestOnTriangle(p, a, b, c);
            float d = Vector3.DistanceSquared(p, q);
            if (d < bestDistance)
                (best, bestDistance) = (q, d);
        }
        return best;
    }

    // The line's hit with a triangle (signed distance along direction), or null.
    static float? Intersect(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(direction, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f)
            return null;
        var s = origin - a;
        float u = Vector3.Dot(s, p) / det;
        if (u < 0 || u > 1)
            return null;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(direction, q) / det;
        if (v < 0 || u + v > 1)
            return null;
        return Vector3.Dot(e2, q) / det;
    }

    // The point of triangle abc nearest p (Ericson, Real-Time Collision Detection 5.1.5).
    static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float denominator = 1 / (va + vb + vc);
        return a + ab * (vb * denominator) + ac * (vc * denominator);
    }

    static Vector3[] BoxCorners(Vector3 low, Vector3 high) => [.. Enumerable.Range(0, 8).Select(i =>
        new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))];

    static IEnumerable<(Vector3, Vector3, Vector3)> BoxTriangles(Vector3[] c)
    {
        int[][] faces = [[0, 1, 3, 2], [4, 6, 7, 5], [0, 4, 5, 1], [2, 3, 7, 6], [0, 2, 6, 4], [1, 5, 7, 3]];
        foreach (var f in faces)
        {
            yield return (c[f[0]], c[f[1]], c[f[2]]);
            yield return (c[f[0]], c[f[2]], c[f[3]]);
        }
    }

    static (Vector3 Low, Vector3 High) BoxOf(IEnumerable<Vector3> points)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var p in points)
        {
            low = Vector3.Min(low, p);
            high = Vector3.Max(high, p);
        }
        return (low, high);
    }

    static (Vector3 Low, Vector3 High) Placed(Vector3 low, Vector3 high, Matrix4x4 transform) => BoxOf(BoxCorners(low, high).Select(p => Vector3.Transform(p, transform)));

    static Matrix4x4 Matrix(ReadOnlySpan<byte> m)
    {
        Vector3 x = Vec(m), y = Vec(m[16..]), z = Vec(m[32..]), t = Vec(m[48..]);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1);
    }

    static Vector3 Vec(ReadOnlySpan<byte> b) => new(BinaryPrimitives.ReadSingleLittleEndian(b), BinaryPrimitives.ReadSingleLittleEndian(b[4..]), BinaryPrimitives.ReadSingleLittleEndian(b[8..]));

    static void WriteVector(byte[] patch, long at, Vector3 v)
    {
        WriteFloat(patch, at, v.X);
        WriteFloat(patch, at + 4, v.Y);
        WriteFloat(patch, at + 8, v.Z);
    }

    static void WriteFloat(byte[] patch, long at, float value) => BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at), value);

    /// <summary>The composite's children, one line each: index, type, vertices and polygons, material, box in the vehicle's space.</summary>
    public static IEnumerable<string> Describe(CollisionBound composite)
    {
        yield return FormattableString.Invariant($"composite: {composite.Children.Count} children, box {Box(composite.BoundsMin, composite.BoundsMax)}");
        foreach (var child in composite.Children)
        {
            var bound = child.Bound;
            var (low, high) = Placed(bound.BoundsMin, bound.BoundsMax, child.Transform);
            string shape = bound.AxialShape is { } axial ? FormattableString.Invariant($" radius {axial.Radius:0.000} height {axial.Height:0.000}") : "";
            yield return FormattableString.Invariant($"{child.SourceIndex,3} {bound.Type,-9} v {bound.Vertices.Count,4} p {bound.Polygons.Count,4} mat {bound.MaterialId,3} box {Box(low, high)}{shape}");
        }
    }

    /// <summary>
    /// The fragment's records about its composite (see the remarks), one line each: the body archetype, every group
    /// (bone, parent, children, its half floats) and every child (group, record, bound, matrix and, for a deformable
    /// geometry, its rest copy: how far it lies from the bound's vertices, its inside points and its clusters).
    /// </summary>
    /// <summary>Each fragment group's collision (its children's boxes together, in the vehicle's space), by its bone's name.</summary>
    public static Dictionary<string, (Vector3 Low, Vector3 High)> GroupBoxes(byte[] data, ulong flags)
    {
        var result = new Dictionary<string, (Vector3 Low, Vector3 High)>(StringComparer.OrdinalIgnoreCase);
        var resource = new Gta6Resource(data, flags);
        long composite = CompositeAt(resource);
        long drawable = resource.PointerAt(0x18), skeletonAt = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (composite < 0 || skeletonAt < 0)
            return result;
        var skeleton = Gta6Skeleton.Read(resource, skeletonAt);
        var boneNames = skeleton.Bones.Where(b => b.Name.Length > 0).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First().Name);
        Vector3 At(long offset) => Vec(resource.Slice(offset, 12));
        long groups = resource.PointerAt(0x20);
        int groupCount = resource.U16(0x34);
        var records = Gta6VehicleResize.RecordsByChild(resource);
        if (groups < 0)
            return result;
        long childTable = resource.PointerAt(composite + 0x70), matrices = resource.PointerAt(composite + 0x78);
        int count = resource.U16(composite + 0x98);
        for (int i = 0; i < count; i++)
        {
            long bound = resource.PointerAt(childTable + i * 8L);
            if (bound < 0 || !records.TryGetValue(i, out var record) || record.Group is var group && group >= groupCount || boneNames.GetValueOrDefault(resource.U32(groups + group * 0x70L + 8)) is not { } name)
                continue;
            var (low, high) = Placed(At(bound + 0x30), At(bound + 0x20), Matrix(resource.Slice(matrices + i * 64L, 64)));
            result[name] = result.TryGetValue(name, out var box) ? (Vector3.Min(box.Low, low), Vector3.Max(box.High, high)) : (low, high);
        }
        return result;
    }

    public static IEnumerable<string> DescribeFragment(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long composite = CompositeAt(resource);
        if (composite < 0)
            yield break;
        long drawable = resource.PointerAt(0x18), skeletonAt = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        var skeleton = skeletonAt < 0 ? null : Gta6Skeleton.Read(resource, skeletonAt);
        var boneNames = skeleton?.Bones.Where(b => b.Name.Length > 0).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First().Name) ?? [];
        string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string V(Vector3 v) => $"{F(v.X)} {F(v.Y)} {F(v.Z)}";
        Vector3 At(long offset) => Vec(resource.Slice(offset, 12));

        long archetype = resource.PointerAt(0x10);
        yield return $"archetype +{archetype:X}: mass {F(resource.F32(archetype + 0x4C))} inertia {V(At(archetype + 0x40))}; composite +{composite:X}: inertia per kg {V(At(composite + 0x60))} volume {F(resource.F32(composite + 0x6C))} cg {V(At(composite + 0x50))}";

        long groups = resource.PointerAt(0x20);
        int groupCount = resource.U16(0x34);
        var records = Gta6VehicleResize.RecordsByChild(resource);
        var groupOf = new Dictionary<int, string>();
        for (int g = 0; groups >= 0 && g < groupCount; g++)
        {
            long at = groups + g * 0x70L;
            string name = boneNames.GetValueOrDefault(resource.U32(at + 8)) ?? $"#{resource.U32(at + 8):X8}";
            groupOf[g] = name;
            string U(long o) => resource.U16(o) == 0xFFFF ? "-" : resource.U16(o).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var halves = Enumerable.Range(0, 0x48 / 2).Select(k => F((float)BitConverter.UInt16BitsToHalf(resource.U16(at + 0x28 + k * 2))));
            yield return $"group {g,2} {name,-22} bone {resource.U32(at + 0x10),3} parent {U(at + 0x16),2} groups {U(at + 0x14)}+{resource.U16(at + 0x18)} children {resource.U16(at + 0x1A)}..{resource.U16(at + 0x1C)} | {string.Join(" ", halves)}";
        }

        long childTable = resource.PointerAt(composite + 0x70), matrices = resource.PointerAt(composite + 0x78);
        int count = resource.U16(composite + 0x98);
        for (int i = 0; i < count; i++)
        {
            long bound = resource.PointerAt(childTable + i * 8L);
            if (bound < 0)
                continue;
            byte type = resource.U8(bound + 0x10);
            var matrix = Matrix(resource.Slice(matrices + i * 64L, 64));
            var (low, high) = Placed(At(bound + 0x30), At(bound + 0x20), matrix);
            string line = $"child {i,2} {(type == GeometryType ? "geometry" : type == BoxType ? "box" : type == 8 ? "disc" : $"type {type}"),-8}";
            if (records.TryGetValue(i, out var recorded))
            {
                var (record, _, group, _) = recorded;
                var inertia = At(record + 0x20);
                float mass = resource.F32(record + 0x2C);
                line += $" group {group,2} {groupOf.GetValueOrDefault(group, "?"),-22} mass {F(mass)} inertia {V(inertia)}" +
                    $" (bound's x mass: {V(At(bound + 0x60) * mass)}) pos {V(At(record + 0x10))} rot {V(At(record))} flags {resource.U32(record + 0x38):X} {resource.U32(record + 0x40):X}" +
                    (resource.PointerAt(record + 0x30) == bound ? "" : " (record's bound is another)");
            }
            line += $" | at {V(matrix.Translation)} box {Box(low, high)} volume {F(resource.F32(bound + 0x6C))}";
            if (type == GeometryType)
            {
                var (vertices, _, rest) = ReadGeometry(resource, bound);
                line += $" v {vertices.Length}";
                if (rest != null)
                {
                    float apart = vertices.Select((v, k) => Vector3.Distance(v, rest.Points[k])).Max();
                    line += $" | rest copy: {rest.Points.Length - vertices.Length} inside, {F(apart * 100)} cm from the bound's vertices at most";
                    for (int c = 0; rest.Clusters >= 0 && c < 2; c++)
                    {
                        long node = rest.Clusters + 0x10 + c * 0x60L;
                        line += $"; cluster {c}: {resource.U32(node + 0x28)} points, {resource.U32(node + 0x38)} polygons, box {Box(At(node), At(node + 0x10))}";
                    }
                    line += $"; +30 {resource.U32(rest.At + 0x30)} {F(resource.F32(rest.At + 0x34))}";
                }
            }
            yield return line;
        }
    }

    static string Box(Vector3 low, Vector3 high) => FormattableString.Invariant(
        $"x {low.X:0.000}..{high.X:0.000} y {low.Y:0.000}..{high.Y:0.000} z {low.Z:0.000}..{high.Z:0.000}");
}
