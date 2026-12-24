using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// What a vehicle's far levels keep of the model: the parts of its inside that show from outside, and enough triangles of
/// every part for its shape.
/// </summary>
public static class Gta6VehicleFarBody
{
    // Cells along the longest side of a view, and the share of a view the inside must fill to count as open.
    const int Cells = 512;
    const float OpenShare = 0.05f;

    // To tell glass and lamps that show from those that don't: more cells, none larger than this in metres (at 512 the 747's are
    // as large as half a cabin window), how far behind the panel over it glass still counts as in front of it, and the share
    // of a triangle that must show from some side.
    const int FineCells = 2048;
    const float FineCell = 0.03f, Flush = 0.0005f, ShowsShare = 0.1f;

    // A part may lose this share of its surface, but never more than LostMost square metres of it, or this much of it in
    // square metres, before it gets more triangles; and how far over its budget a level may go for them. By its share alone
    // the school bus's side lost 4 of its 14 m2 at bus2_mid's coarser level: a dark wedge behind the door (2026-12-23).
    const float LostShare = 0.2f, LostArea = 0.05f, LostMost = 0.25f, MostOver = 1.5f;

    // Glass keeps nearly all of its: a window is few triangles, and what it loses is a hole one sees the sky through. The
    // Sierra's front side windows had lost a fifth, their front corner, at 150 m (2026-12-23).
    const float GlassLostShare = 0.03f, GlassLostMost = 0.02f;

    // How many times another part's surface glass is worth when a level's triangles run out: under a panel's lost corner
    // there is mostly another surface, under a window's the sky.
    const float GlassWorth = 10;

    // Nor may it cover more than this many square metres it left open. A yellow triangle of the school bus's rear door lay
    // across half its window from 90 m on, 2 cm before the glass: the surface it gained there hid as much lost elsewhere
    // (2026-12-23).
    const float CoveredMost = 0.02f;

    // A simplified surface this far off the model's own lies where the model has none, and the model's own this far off the
    // simplified one is lost. A long part's may be off by a share of its length: a fuselage drawn with fewer triangles lies
    // inside the round one. By its surface alone, or 3 cm, every panel of the 747 counted as lost, and the triangles went
    // elsewhere than to the holes in its nose and fin (2026-12-23).
    const float Off = 0.03f, OffShare = 0.004f, OffMost = 0.3f;

    // The sides, the ends, the top, and between them; not from below.
    internal static readonly (string Name, Vector3 Towards)[] Views = [.. new (string, Vector3)[]
    {
        ("the right", new(1, 0, 0)), ("the left", new(-1, 0, 0)), ("ahead", new(0, 1, 0)), ("behind", new(0, -1, 0)), ("above", new(0, 0, 1)),
        ("above right", new(1, 0, 0.6f)), ("above left", new(-1, 0, 0.6f)), ("above ahead", new(0, 1, 0.6f)), ("above behind", new(0, -1, 0.6f)),
        ("above ahead right", new(1, 1, 0.6f)), ("above ahead left", new(-1, 1, 0.6f)), ("above behind right", new(1, -1, 0.6f)), ("above behind left", new(-1, -1, 0.6f)),
    }.Select(v => (v.Item1, Vector3.Normalize(v.Item2)))];

    // Those, and level ones between the sides and the ends: what someone standing by the vehicle sees under its edges. Without
    // them the top of the BMW's rear wheel arch counted as never seen, and one saw the runway through it (2026-12-24).
    static readonly Vector3[] AllRound = [.. Views.Select(v => v.Towards), .. Enumerable.Range(0, 16).Where(i => i % 4 != 0)
        .Select(i => new Vector3(MathF.Cos(i * MathF.PI / 8), MathF.Sin(i * MathF.PI / 8), 0))];

    /// <summary>
    /// The parts of <paramref name="inside"/> a far level needs, each with only its triangles that show from outside: none
    /// for a closed vehicle (glass counts as closed: far off it is dark), the deck and seats of an open boat or convertible.
    /// The Tecnomar's deck, roof and seats are named "Interior1" to "Interior3" by its author: left out by name alone, the
    /// yacht was an empty hull from 50 m on (2026-12-22).
    /// </summary>
    public static List<Gta6VehiclePart> SeenInside(IReadOnlyList<Gta6VehiclePart> parts, IReadOnlySet<Gta6VehiclePart> inside)
    {
        if (inside.Count == 0)
            return [];
        var seen = parts.Where(p => p.Indices.Length >= 3 && inside.Contains(p)).ToDictionary(p => p, p => new bool[p.Indices.Length / 3], (IEqualityComparer<Gta6VehiclePart>)ReferenceEqualityComparer.Instance);
        bool open = false;
        foreach (var (owner, _) in Looks(parts))
        {
            int shown = 0, ofInside = 0;
            foreach (var (part, face) in owner)
            {
                if (part == null)
                    continue;
                shown++;
                if (!seen.TryGetValue(part, out var faces))
                    continue;
                ofInside++;
                faces[face] = true;
            }
            open |= ofInside > shown * OpenShare;
        }
        if (!open)
            return [];
        return [.. seen.Where(s => s.Value.Contains(true)).Select(s => Only(s.Key, s.Value))];
    }

    /// <summary>
    /// The parts without the triangles that never show from outside, for a level of a small share of the model's: those that
    /// show and the ones touching them stay, and whatever lies behind glass, lamps and decals. The inner skin of a door,
    /// a centimetre behind the outer one, came through it once both were a few triangles, and was lit from the wrong side
    /// (18 % of the school bus's far body, 11 % of the Sierra's, 2026-12-22). A livery loses what the paint under it loses.
    /// </summary>
    public static List<Gta6VehiclePart> OnlySeen(IReadOnlyList<Gta6VehiclePart> parts)
    {
        var solid = parts.Where(IsSolid).ToList();
        var seen = solid.ToDictionary(p => p, p => new bool[p.Indices.Length / 3], (IEqualityComparer<Gta6VehiclePart>)ReferenceEqualityComparer.Instance);
        foreach (var (owner, _) in Looks(solid, AllRound))
            foreach (var (part, face) in owner)
                if (part != null)
                    seen[part][face] = true;
        foreach (var (part, faces) in seen)
            AddTouching(part, faces);
        return [.. parts.Select(part => seen.GetValueOrDefault(part.IsLivery && PaintUnder(parts, part) is { } paint ? paint : part) is { } faces && faces.Contains(false) ? Only(part, faces) : part)];
    }

    /// <summary>
    /// The parts without the glass and lamps that panels cover from every side, for a level simpler than the model: its panels
    /// lie some centimetres further in, and what was right behind them comes through. The 747's cabin has an inner pane 1 to
    /// 2 cm behind the whole of its side: black patches along it from 100 m on; and the lamps of the Sierra's indicators came
    /// through the covers 2 mm over them at 95 m (2026-12-23). What lies behind glass or a lens stays, and glass touching glass
    /// that shows: a window's edge under its frame.
    /// </summary>
    public static List<Gta6VehiclePart> WithoutCovered(IReadOnlyList<Gta6VehiclePart> parts)
    {
        var clear = parts.Where(p => IsGlassOrLamp(p) && p.Indices.Length >= 3).ToList();
        if (clear.Count == 0)
            return [.. parts];
        var seen = clear.ToDictionary(p => p, p => new bool[Faces(p)], (IEqualityComparer<Gta6VehiclePart>)ReferenceEqualityComparer.Instance);
        foreach (var look in Looked(parts, IsSolid, FineCells, FineCell))
            foreach (var (part, faces) in seen)
                for (int f = 0; f < faces.Length; f++)
                {
                    if (faces[f] || look.EdgeOn(part, f))
                        continue;
                    var (all, shown) = (0, 0);
                    foreach (var (at, height) in look.Covered(part, f))
                    {
                        all++;
                        if (height >= look.Depth[at] - Flush)
                            shown++;
                    }
                    faces[f] = shown > all * ShowsShare;
                }
        foreach (var (part, faces) in seen)
            if (part.Category == Gta6VehiclePart.Glass)
                AddTouching(part, faces);
        return [.. parts.Select(part => seen.TryGetValue(part, out var faces) && faces.Contains(false) ? Only(part, faces) : part)];
    }

    /// <summary>Whether a part is window glass, a lamp or a lamp's lens.</summary>
    public static bool IsGlassOrLamp(Gta6VehiclePart part) => part.Category is Gta6VehiclePart.Glass or Gta6VehiclePart.Light or Gta6VehiclePart.Lens;

    static bool IsSolid(Gta6VehiclePart part) =>
        part.Indices.Length >= 3 && part.Category is Gta6VehiclePart.Paint or Gta6VehiclePart.Trim or Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled;

    // Adds the triangles that share a corner with one of those picked.
    static void AddTouching(Gta6VehiclePart part, bool[] faces)
    {
        var touched = new HashSet<Vector3>();
        for (int i = 0; i < faces.Length * 3; i++)
            if (faces[i / 3])
                touched.Add(part.Positions[part.Indices[i]]);
        for (int i = 0; i < faces.Length * 3; i++)
            faces[i / 3] |= touched.Contains(part.Positions[part.Indices[i]]);
    }

    /// <summary>The paint a livery lies on: the part of the same mesh and material with as many faces; null when there isn't one, or several.</summary>
    internal static Gta6VehiclePart? PaintUnder(IReadOnlyList<Gta6VehiclePart> parts, Gta6VehiclePart livery)
    {
        var under = parts.Where(p => p.Category == Gta6VehiclePart.Paint && p.Plain == Gta6PlainColours.None && p.Bone == livery.Bone && p.Object == livery.Object
            && p.Material == livery.Material && p.Indices.Length == livery.Indices.Length).ToList();
        return under.Count == 1 ? under[0] : null;
    }

    /// <summary>The share of what shows of the parts from outside, over every view, that is of the parts <paramref name="wanted"/> picks.</summary>
    public static float ShareSeen(IReadOnlyList<Gta6VehiclePart> parts, Func<Gta6VehiclePart, bool> wanted)
    {
        var picked = parts.Where(wanted).ToHashSet((IEqualityComparer<Gta6VehiclePart>)ReferenceEqualityComparer.Instance);
        if (picked.Count == 0)
            return 0;
        long shown = 0, ofPicked = 0;
        foreach (var (owner, _) in Looks(parts))
            foreach (var (part, _) in owner)
                if (part != null)
                {
                    shown++;
                    if (picked.Contains(part))
                        ofPicked++;
                }
        return shown == 0 ? 0 : (float)ofPicked / shown;
    }

    // What each view sees: the part and face in each cell (one array, filled again for the next view), and a cell's side in metres.
    static IEnumerable<((Gta6VehiclePart? Part, int Face)[] Owner, float Cell)> Looks(IReadOnlyList<Gta6VehiclePart> parts, IReadOnlyList<Vector3>? from = null) =>
        Looked(parts, _ => true, Cells, float.MaxValue, from).Select(look => (look.Owner, look.Cell));

    // A view of the vehicle: what each cell shows, how near the eye, and the cells a triangle covers in it.
    sealed record View((Gta6VehiclePart? Part, int Face)[] Owner, float[] Depth, float Cell, int Side, Vector3 Towards, Func<Vector3, Vector3> Project)
    {
        // Whether a triangle is turned more than about 80 degrees from the eye: a sheet then hides nothing behind it here.
        public bool EdgeOn(Gta6VehiclePart part, int face)
        {
            var a = part.Positions[part.Indices[face * 3]];
            var normal = Vector3.Cross(part.Positions[part.Indices[face * 3 + 1]] - a, part.Positions[part.Indices[face * 3 + 2]] - a);
            return MathF.Abs(Vector3.Dot(normal, Towards)) < 0.17f * normal.Length();
        }

        public IEnumerable<(int At, float Height)> Covered(Gta6VehiclePart part, int face) => Gta6VehicleFarBody.Covered(Project(part.Positions[part.Indices[face * 3]]),
            Project(part.Positions[part.Indices[face * 3 + 1]]), Project(part.Positions[part.Indices[face * 3 + 2]]), Side);
    }

    // The views, large enough for all the parts, with only the wanted ones drawn (the same arrays for every view).
    static IEnumerable<View> Looked(IReadOnlyList<Gta6VehiclePart> parts, Func<Gta6VehiclePart, bool> drawn, int cells, float largestCell, IReadOnlyList<Vector3>? from = null)
    {
        var all = parts.Where(p => p.Indices.Length >= 3).ToList();
        var points = all.SelectMany(p => p.Positions).ToList();
        if (points.Count == 0)
            yield break;
        Vector3 low = points.Aggregate(Vector3.Min), high = points.Aggregate(Vector3.Max);
        float cell = Math.Clamp(MathF.Max(high.X - low.X, MathF.Max(high.Y - low.Y, high.Z - low.Z)) / cells, 1e-4f, largestCell);
        var middle = (low + high) / 2;
        float radius = (high - low).Length() / 2;
        int side = (int)(2 * radius / cell) + 3;
        var depth = new float[side * side];
        var owner = new (Gta6VehiclePart? Part, int Face)[side * side];
        foreach (var towards in from ?? [.. Views.Select(v => v.Towards)])
        {
            Array.Fill(depth, float.MinValue);
            Array.Clear(owner);
            var view = new View(owner, depth, cell, side, towards, Projection(towards, middle, radius, cell));
            foreach (var part in all.Where(drawn))
                for (int f = 0; f < Faces(part); f++)
                    foreach (var (at, height) in view.Covered(part, f))
                        if (height > depth[at])
                            (depth[at], owner[at]) = (height, (part, f));
            yield return view;
        }
    }

    // Points as a view towards the eye sees them: across and up in cells, and how near the eye in metres.
    internal static Func<Vector3, Vector3> Projection(Vector3 view, Vector3 middle, float radius, float cell)
    {
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(view.Z) > 0.9f ? Vector3.UnitY : Vector3.UnitZ, view));
        var up = Vector3.Cross(view, right);
        return p => new((Vector3.Dot(p - middle, right) + radius) / cell + 1, (Vector3.Dot(p - middle, up) + radius) / cell + 1, Vector3.Dot(p - middle, view));
    }

    // The part with only the faces wanted, and only their vertices.
    internal static Gta6VehiclePart Only(Gta6VehiclePart part, bool[] faces)
    {
        var map = new Dictionary<int, int>();
        var indices = new List<int>();
        for (int i = 0; i < faces.Length * 3; i++)
        {
            if (!faces[i / 3])
                continue;
            if (!map.TryGetValue(part.Indices[i], out int vertex))
                map[part.Indices[i]] = vertex = map.Count;
            indices.Add(vertex);
        }
        int[] kept = [.. map.OrderBy(m => m.Value).Select(m => m.Key)];
        return part with
        {
            Positions = [.. kept.Select(v => part.Positions[v])], Normals = [.. kept.Select(v => part.Normals[v])],
            TexCoords = [.. kept.Select(v => part.TexCoords[v])], Indices = [.. indices],
        };
    }

    // The cells whose middle a projected triangle covers (at least the one it lies in), with its height there.
    internal static IEnumerable<(int At, float Height)> Covered(Vector3 a, Vector3 b, Vector3 c, int side)
    {
        float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        bool any = false;
        if (MathF.Abs(area) > 1e-6f)
        {
            int x0 = Math.Max(0, (int)MathF.Min(a.X, MathF.Min(b.X, c.X))), x1 = Math.Min(side - 1, (int)MathF.Max(a.X, MathF.Max(b.X, c.X)));
            int y0 = Math.Max(0, (int)MathF.Min(a.Y, MathF.Min(b.Y, c.Y))), y1 = Math.Min(side - 1, (int)MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float u = ((px - a.X) * (c.Y - a.Y) - (c.X - a.X) * (py - a.Y)) / area, v = ((b.X - a.X) * (py - a.Y) - (px - a.X) * (b.Y - a.Y)) / area;
                    if (u < 0 || v < 0 || u + v > 1)
                        continue;
                    any = true;
                    yield return (y * side + x, a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z));
                }
        }
        if (any)
            yield break;
        var centre = (a + b + c) / 3;
        int cx = (int)centre.X, cy = (int)centre.Y;
        if (cx >= 0 && cy >= 0 && cx < side && cy < side)
            yield return (cy * side + cx, centre.Z);
    }

    /// <summary>
    /// A level's parts reduced to about <paramref name="budget"/> triangles: every part by the same share, and up to half as
    /// many triangles again spent where they bring back the most surface seen from outside each (a window pane's 32 for
    /// 2.35 m²), or uncover the most of an opening, until every part keeps its surface (see <see cref="Simplify"/>) or the triangles are spent. All or nothing,
    /// two parts of 49,052 triangles that lose their surface at any reduction left the school bus none for its panes
    /// (2026-12-22). <paramref name="note"/> says when they were spent before all parts had theirs.
    /// </summary>
    public static List<Gta6VehiclePart> SimplifyLevel(IReadOnlyList<Gta6VehiclePart> parts, int budget, Func<Gta6VehiclePart, bool> keepSeams, out string? note)
    {
        double share = (double)budget / Math.Max(1, parts.Sum(Faces));
        var steps = parts.AsParallel().AsOrdered().Select(part => Steps(part, share, keepSeams(part)).Select(s => (s.Part, Faces: Faces(s.Part), Area: s.Kept)).ToList()).ToList();
        var shown = new Dictionary<Gta6VehiclePart, float>(ReferenceEqualityComparer.Instance);
        if (steps.Any(s => s.Count > 1))
            foreach (var (owner, cell) in Looks(parts))
                foreach (var view in owner.Where(o => o.Part != null).GroupBy(o => o.Part!, (IEqualityComparer<Gta6VehiclePart>)ReferenceEqualityComparer.Instance))
                    shown[view.Key] = MathF.Max(shown.GetValueOrDefault(view.Key), view.Count() * cell * cell);
        // (How much of a part's surface shows, at most half of it from any one side.)
        var visible = parts.Select(part => MathF.Min(1, 2 * shown.GetValueOrDefault(part) / MathF.Max(1e-6f, Area(part)))).ToArray();
        var worths = parts.Select((part, p) => visible[p] * (part.Category == Gta6VehiclePart.Glass ? GlassWorth : 1)).ToArray();
        var chosen = new int[parts.Count];
        int total = steps.Sum(s => s[0].Faces);
        // (Parts under a livery and small ones start above their share: the 747's together above the whole limit, and no part
        // of it got a triangle more, 2026-12-23.)
        int most = (int)(Math.Max(budget, total) * MostOver);
        while (true)
        {
            var (part, step, worth) = (-1, 0, 0f);
            for (int p = 0; p < steps.Count; p++)
                for (int k = chosen[p] + 1; k < steps[p].Count; k++)
                {
                    int more = steps[p][k].Faces - steps[p][chosen[p]].Faces;
                    float gain = (steps[p][k].Area - steps[p][chosen[p]].Area) * worths[p] / Math.Max(1, more);
                    if (gain > worth && total + more <= most)
                        (part, step, worth) = (p, k, gain);
                }
            if (part < 0)
                break;
            total += steps[part][step].Faces - steps[part][chosen[part]].Faces;
            chosen[part] = step;
        }
        var left = Enumerable.Range(0, steps.Count).Select(p => (Area: (steps[p][^1].Area - steps[p][chosen[p]].Area) * visible[p], Glass: parts[p].Category == Gta6VehiclePart.Glass))
            .Where(l => l.Area > (l.Glass ? GlassLostMost : LostArea)).ToList();
        note = left.Count == 0 ? null : FormattableString.Invariant($"its limit of {most:N0} triangles was reached: {left.Count} parts stay simpler than they should ({left.Sum(l => l.Area):F1} m² of surface that shows, {left.Where(l => l.Glass).Sum(l => l.Area):F2} m² of it glass).");
        return [.. steps.Select((s, p) => s[chosen[p]].Part is var part && Faces(part) < Faces(parts[p]) ? Shaded(part) : part)];
    }

    /// <summary>
    /// The part reduced to <paramref name="share"/> of its triangles, or to as few more as keep its surface. The same share of
    /// every part left none of the school bus's window panes, 32 triangles each (2026-12-22).
    /// </summary>
    public static Gta6VehiclePart Simplify(Gta6VehiclePart part, double share, bool keepSeams) => Steps(part, share, keepSeams).Last().Part;

    // The part at that share, at twice the triangles and so on, up to the first that keeps its surface and its openings, and
    // how much each keeps: its surface where the model has some, less what it covers of the model's openings.
    static IEnumerable<(Gta6VehiclePart Part, float Kept)> Steps(Gta6VehiclePart part, double share, bool keepSeams)
    {
        int faces = Faces(part), target = (int)(faces * share);
        bool glass = part.Category == Gta6VehiclePart.Glass;
        float whole = Area(part), off = OffOf(part);
        float allowed = glass ? MathF.Min(whole * GlassLostShare, GlassLostMost) : MathF.Max(LostArea, MathF.Min(whole * LostShare, LostMost));
        var surface = target < faces ? SurfaceCells(part, off) : [];
        while (true)
        {
            var reduced = Gta6MeshDecimator.Decimate(part, target, keepSeams);
            bool less = Faces(reduced) < faces;
            float covered = less ? Beyond(reduced, surface, off) : 0;
            float lost = !less ? 0 : glass ? MathF.Max(0, whole - Area(reduced) + covered) : Beyond(part, SurfaceCells(reduced, off), off);
            yield return (reduced, whole - lost - covered);
            if (target >= faces || covered <= CoveredMost && lost <= allowed)
                yield break;
            target = Math.Min(faces, Math.Max(4, target * 2));
        }
    }

    static float OffOf(Gta6VehiclePart part)
    {
        if (part.Positions.Length == 0)
            return Off;
        var size = part.Positions.Aggregate(Vector3.Max) - part.Positions.Aggregate(Vector3.Min);
        return Math.Clamp(MathF.Max(size.X, MathF.Max(size.Y, size.Z)) * OffShare, Off, OffMost);
    }

    static readonly Vector3[] Ways = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];

    // The cells, `off` on a side, a part's surface goes through, each with the ways (a bit each) it faces there. Without them
    // the school bus's front lost pieces of its outer sheet unseen: the sheet's inner side lies 1 cm behind (2026-12-23).
    static Dictionary<(int, int, int), int> SurfaceCells(Gta6VehiclePart part, float off)
    {
        var cells = new Dictionary<(int, int, int), int>();
        foreach (var (point, _, facing) in Points(part, off / 2))
        {
            int ways = 0;
            for (int w = 0; w < Ways.Length; w++)
                if (Vector3.Dot(facing, Ways[w]) > 0.3f)
                    ways |= 1 << w;
            var cell = Cell(point, off);
            cells[cell] = cells.GetValueOrDefault(cell) | ways;
        }
        return cells;
    }

    // How much of a part's surface lies off the one whose cells are given, or is there only from its back.
    static float Beyond(Gta6VehiclePart part, Dictionary<(int, int, int), int> surface, float off)
    {
        float beyond = 0;
        foreach (var (point, area, facing) in Points(part, off))
        {
            // (Its main way: one of a normal's is always over 0.57, so a surface turned 15 degrees from it still has it.)
            int way = 1 << Enumerable.Range(0, Ways.Length).MaxBy(w => Vector3.Dot(facing, Ways[w]));
            var (x, y, z) = Cell(point, off);
            bool on = (surface.GetValueOrDefault((x, y, z)) & way) != 0;
            for (int i = 0; i < 27 && !on; i++)
                on = (surface.GetValueOrDefault((x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1)) & way) != 0;
            if (!on)
                beyond += area;
        }
        return beyond;
    }

    static (int, int, int) Cell(Vector3 point, float off) => ((int)MathF.Floor(point.X / off), (int)MathF.Floor(point.Y / off), (int)MathF.Floor(point.Z / off));

    // Points spread over a part's triangles, no further than about `apart` from one another, each with the surface it stands for and
    // the way it faces, by its triangle's winding.
    internal static IEnumerable<(Vector3 Point, float Area, Vector3 Facing)> Points(Gta6VehiclePart part, float apart)
    {
        for (int i = 0; i + 2 < part.Indices.Length; i += 3)
        {
            Vector3 a = part.Positions[part.Indices[i]], b = part.Positions[part.Indices[i + 1]], c = part.Positions[part.Indices[i + 2]];
            // (In rows along its longest side: a strip's metres of a centimetre's width take as many as its surface needs.)
            float ab = (b - a).Length(), bc = (c - b).Length(), ca = (a - c).Length(), side = MathF.Max(ab, MathF.Max(bc, ca));
            if (side < 1e-6f)
                continue;
            if (side == bc)
                (a, b, c) = (b, c, a);
            else if (side == ca)
                (a, b, c) = (c, a, b);
            var normal = Vector3.Cross(b - a, c - a);
            float area = normal.Length() / 2;
            var facing = area > 1e-9f ? normal / (area * 2) : Vector3.UnitZ;
            int rows = Math.Max(1, (int)MathF.Ceiling(area * 2 / side / apart));
            for (int row = 0; row < rows; row++)
            {
                float up = (row + 0.5f) / rows, share = 1 - (float)row / rows, above = 1 - (row + 1f) / rows;
                Vector3 from = Vector3.Lerp(a, c, up), to = Vector3.Lerp(b, c, up);
                int count = Math.Max(1, (int)MathF.Ceiling(side * (1 - up) / apart));
                for (int k = 0; k < count; k++)
                    yield return (Vector3.Lerp(from, to, (k + 0.5f) / count), area * (share * share - above * above) / count, facing);
            }
        }
    }

    // Faces at a corner that turn less than this from one another are one smooth surface; a corner's own normal stays while it
    // is this near what the faces say.
    static readonly float Smooth = MathF.Cos(40 * MathF.PI / 180), Near = MathF.Cos(10 * MathF.PI / 180);

    /// <summary>
    /// A simplified part with normals of the faces it has left. A corner kept from a bevelled edge keeps that edge's slant, and
    /// where a flat panel is only a few triangles the slant spreads over the whole of it: the Sierra's doors looked crumpled
    /// from 90 m on, 5 % of its surface more than 60 degrees off its own faces (1 % in the model itself, 2026-12-22).
    /// </summary>
    internal static Gta6VehiclePart Shaded(Gta6VehiclePart part)
    {
        int faces = Faces(part);
        var flat = new Vector3[faces];
        var corners = new Dictionary<Vector3, List<(int Face, float Weight)>>();
        for (int f = 0; f < faces; f++)
        {
            Vector3 a = part.Positions[part.Indices[f * 3]], b = part.Positions[part.Indices[f * 3 + 1]], c = part.Positions[part.Indices[f * 3 + 2]];
            var cross = Vector3.Cross(b - a, c - a);
            float area = cross.Length();
            if (area < 1e-10f)
                continue;
            var given = part.Normals[part.Indices[f * 3]] + part.Normals[part.Indices[f * 3 + 1]] + part.Normals[part.Indices[f * 3 + 2]];
            flat[f] = cross / area * (Vector3.Dot(cross, given) < 0 ? -1 : 1);
            foreach (var (at, to, from) in new[] { (a, b, c), (b, c, a), (c, a, b) })
            {
                float angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(to - at), Vector3.Normalize(from - at)), -1, 1));
                if (!corners.TryGetValue(at, out var list))
                    corners[at] = list = [];
                list.Add((f, area * angle));
            }
        }
        var vertices = new Dictionary<(int, Vector3), int>();
        var normals = new List<Vector3>();
        var sources = new List<int>();
        var indices = new int[part.Indices.Length];
        for (int i = 0; i < faces * 3; i++)
        {
            int vertex = part.Indices[i];
            var face = flat[i / 3];
            var normal = part.Normals[vertex];
            if (face != Vector3.Zero)
            {
                var sum = Vector3.Zero;
                foreach (var (other, weight) in corners[part.Positions[vertex]])
                    if (Vector3.Dot(flat[other], face) > Smooth)
                        sum += flat[other] * weight;
                sum = Vector3.Normalize(sum);
                if (normal.LengthSquared() < 1e-6f || Vector3.Dot(Vector3.Normalize(normal), sum) < Near)
                    normal = new(MathF.Round(sum.X, 3), MathF.Round(sum.Y, 3), MathF.Round(sum.Z, 3));
            }
            if (!vertices.TryGetValue((vertex, normal), out int index))
            {
                vertices[(vertex, normal)] = index = normals.Count;
                normals.Add(normal);
                sources.Add(vertex);
            }
            indices[i] = index;
        }
        return part with
        {
            Positions = [.. sources.Select(v => part.Positions[v])], Normals = [.. normals],
            TexCoords = [.. sources.Select(v => part.TexCoords[v])], Indices = indices,
        };
    }

    static int Faces(Gta6VehiclePart part) => part.Indices.Length / 3;

    static float Area(Gta6VehiclePart part)
    {
        float area = 0;
        for (int i = 0; i + 2 < part.Indices.Length; i += 3)
            area += Vector3.Cross(part.Positions[part.Indices[i + 1]] - part.Positions[part.Indices[i]], part.Positions[part.Indices[i + 2]] - part.Positions[part.Indices[i]]).Length() / 2;
        return area;
    }
}
