using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// What a port looks at in its own result, so that nobody has to find it in the game: whether each farther level still
/// covers what the closest one does, at the same depth (an empty hull seen through to its bottom doesn't), and whether the
/// driver will sit where the model's seat is. The school bus's windows and the Tecnomar's deck were missing from their far
/// models, and both drivers sat 2 m off, with nothing said (2026-12-22). Whether the surfaces face as the closest level's do:
/// the Sierra's rear door and front corner looked crumpled at 90 m, the outline being right (2026-12-22). Colours it doesn't
/// see; the body builder says which parts lose their own (see <see cref="Look"/>).
/// </summary>
public static class Gta6VehicleSelfCheck
{
    public const string Warning = "WARNING";

    // Cells along the vehicle's longest side; how much deeper a farther level's surface may lie, in metres and as a share
    // of the vehicle's length; the share of a view that may be missing or deeper.
    const int Cells = 160;
    const float Deeper = 0.15f, DeeperShare = 0.02f, Missing = 0.10f;

    /// <summary>What the body builder says of parts it can't draw as the model has them, before how much of the outside they are.</summary>
    public const string LostLook = Warning + ": their own look is lost on";

    /// <summary>The same of parts it draws in the plain colours nearest to their maps'.</summary>
    public const string PlainLook = "Plain colours, without lettering or patterns, on";

    /// <summary>
    /// What to say of a builder's note on how a body looks; null for any other note. Plain colours are what a far body has to
    /// make do with (18 of 20 donors have no textured shader there), but a loss on a body seen from close by.
    /// </summary>
    public static string? Look(string entry, string note) =>
        note.Contains(LostLook, StringComparison.Ordinal) ? $"{entry}: {note}"
        : !note.Contains(PlainLook, StringComparison.Ordinal) ? null
        : entry.EndsWith("_mid", StringComparison.OrdinalIgnoreCase) || entry.EndsWith("_hi", StringComparison.OrdinalIgnoreCase) ? $"{Warning}: {entry}: {note}"
        : $"{entry}: {note}";

    // The share of a view whose surface may face more than 60 degrees (its cosine) off the closest level's.
    const float Facing = 0.5f, Turned = 0.10f;

    // The share of a view that may show the back of a surface where the closest level shows a front: on the middle body (its
    // coarser level had 3.3 % with a wedge missing from the school bus's side, 0.9 % whole, 2026-12-23), and on the far one,
    // where the two sheets of a windscreen run through each other.
    const float Holes = 0.02f, FarHoles = 0.05f;

    // How far behind a surface's back the front of another may lie for the view to count as that front: the game doesn't draw
    // backs, and simplified, the two sheets of a thin panel run through each other (the Peterbilt's wind deflector and the
    // 300 SL's wings counted as 10.7 and 6.9 % open with both their sheets whole, 2026-12-23).
    const float Crossing = 0.05f;

    /// <summary>The check's lines for a pack's bodies, those starting with <see cref="Warning"/> first.</summary>
    public static List<string> Run(Gta6VehiclePackManifest manifest, IReadOnlyDictionary<string, byte[]> files)
    {
        var lines = new List<string>();
        var close = manifest.Entries.FirstOrDefault(e => e.Entry.EndsWith("_hi", StringComparison.OrdinalIgnoreCase)) ?? manifest.Entries.FirstOrDefault();
        if (close == null)
            return lines;
        var drawable = Load(close, files);
        var near = Meshes(drawable, 0);
        var eyes = new Eyes([.. near.SelectMany(m => m.Positions)]);
        var nearLook = eyes.Look(near);
        var nearParts = Parts(drawable, close, files, 0);
        foreach (var entry in manifest.Entries.OrderByDescending(e => e == close))
        {
            var body = entry == close ? drawable : Load(entry, files);
            lines.AddRange(BoneRecords(entry.Entry, Gta6VehicleBody.BoneRecordFaults(files[entry.File], entry.Flags, entry.Kind)));
            lines.AddRange(Layouts(entry.Entry, Gta6VehicleBody.LayoutFaults(files[entry.File], entry.Flags, entry.Kind)));
            for (int lod = 0; lod < body.Model.Lods.Length; lod++)
            {
                var meshes = Meshes(body, lod);
                if (meshes.Count == 0)
                    continue;
                string what = FormattableString.Invariant($"{entry.Entry} level {lod}: {meshes.Sum(m => m.Indices.Length / 3):N0} triangles");
                if (lod == 0)
                    what += FormattableString.Invariant($", file {files[entry.File].Length / 1e6:F1} MB");
                lines.AddRange(PartSizes($"{entry.Entry} level {lod}", entry == close, Parts(body, entry, files, lod)));
                if (entry == close && lod == 0)
                {
                    lines.Add($"Check: {what}.");
                    continue;
                }
                if (entry.Entry.EndsWith("_mid", StringComparison.OrdinalIgnoreCase) && nearParts.Count > 0 && Parts(body, entry, files, lod) is { Count: > 0 } parts)
                {
                    float same = SamePart(nearParts, parts);
                    lines.Add(FormattableString.Invariant($"{(same < StockSamePart ? $"{Warning}: " : "")}Check: {entry.Entry} level {lod}: {same:P0} of the close model's surface in the same part of the body (the game's own: 90 % and more){(same < StockSamePart ? "; the rest may be missing or drawn twice at some distances" : "")}."));
                }
                var look = eyes.Look(meshes);
                var (share, from) = eyes.Lost(nearLook, look).MaxBy(l => l.Share);
                var (turned, turnedFrom) = eyes.Turned(nearLook, look).MaxBy(l => l.Share);
                var (holes, holesFrom) = eyes.Holes(nearLook, look).MaxBy(l => l.Share);
                lines.Add(FormattableString.Invariant($"{(share > Missing || turned > Turned || holes > (entry.Entry.EndsWith("_mid", StringComparison.OrdinalIgnoreCase) ? Holes : FarHoles) ? $"{Warning}: " : "")}Check: {what}; {share:P0} of the close model missing or deeper, seen from {from}, ") +
                    FormattableString.Invariant($"{holes:P1} open to the back of what lies behind, seen from {holesFrom}, ") +
                    FormattableString.Invariant($"{turned:P0} of its surface facing elsewhere, seen from {turnedFrom} (its shape only, not its colours)."));
            }
        }
        if (Driver(manifest, drawable) is { } driver)
            lines.Add(driver);
        if (Paints(manifest.Paints) is { } paints)
            lines.Add(paints);
        return [.. lines.OrderByDescending(l => l.StartsWith(Warning, StringComparison.Ordinal))];
    }

    /// <summary>A warning when paints stand on material IDs that the game doesn't draw as paint (packs made before 2026-12-23); null when none do.</summary>
    public static string? Paints(IReadOnlyDictionary<int, uint>? paints)
    {
        var lost = (paints?.Keys ?? []).Where(id => id > Gta6VehicleColours.LastPaintId).Order().ToList();
        return lost.Count == 0 ? null
            : $"{Warning}: Check: {lost.Count} of {paints!.Count} far colours are on material IDs the game doesn't paint ({string.Join(", ", lost.Select(id => id.ToString("X2")))}); port the vehicle again.";
    }

    /// <summary>What the textures the model names but doesn't bring mean for it: a colour map's parts are left without their look.</summary>
    public static List<string> Textures(IReadOnlyDictionary<string, bool> missing)
    {
        var lines = new List<string>();
        foreach (bool colour in new[] { true, false })
            if (missing.Where(t => t.Value == colour).Select(t => t.Key).Order(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } names)
                lines.Add($"{(colour ? $"{Warning}: " : "")}Check: {names.Count} {(colour ? "colour maps" : "other textures")} not found in the model's files: {string.Join(", ", names)}.");
        return lines;
    }

    /// <summary>A line when the model's own collision (<paramref name="pieces"/>, null when it couldn't be read) is missing.</summary>
    internal static IEnumerable<string> Collision(int? pieces) => pieces > 0 ? []
        : [$"{Warning}: Check: {(pieces == null ? "the model's collision could not be read" : "the model has no collision of its own")}; the donor's is kept, and may end beside the model."];

    /// <summary>What a body's wrong bone records mean (see <see cref="Gta6VehicleBody.BoneRecordFaults"/>), for packs made before a port stopped on them.</summary>
    internal static IEnumerable<string> BoneRecords(string what, (List<string> Past, List<string> Lacking) faults)
    {
        if (faults.Past.Count > 0)
            yield return $"{Warning}: Check: {what}: bones the vehicle doesn't have are named ({string.Join("; ", faults.Past.Take(3))}); THE GAME CRASHES ON IT, port the vehicle again.";
        if (faults.Lacking.Count > 0)
            yield return $"Check: {what}: {faults.Lacking.Count} geometries don't name all their bones; port the vehicle again when parts of it are missing.";
    }

    /// <summary>A line when geometries lack what their program reads of a vertex (see <see cref="Gta6VehicleBody.LayoutFaults(byte[], ulong, uint)"/>).</summary>
    internal static IEnumerable<string> Layouts(string what, List<string> faults) => faults.Count == 0 ? []
        : [$"{Warning}: Check: {what}: {faults.Count} geometries lack what their shader reads of a vertex and may not draw right ({string.Join("; ", faults.Take(3))}); port the vehicle again."];

    /// <summary>
    /// Lines for a body laid out as none of the game's is: a part with more geometries than any of theirs has, or, in the
    /// close body, one that draws nothing. Neither is known to do harm: the crash once put down to them (+4DA5B7D) came
    /// from the bone records (see <see cref="Gta6VehicleBody.BoneRecordFaults"/>, 2026-12-23).
    /// </summary>
    internal static List<string> PartSizes(string what, bool close, IReadOnlyList<(Vector3[] Positions, int[] Indices, int Part)> geometries)
    {
        var lines = new List<string>();
        foreach (var part in geometries.GroupBy(g => g.Part).OrderBy(g => g.Key))
        {
            if (part.Count() > Gta6VehicleBody.StockGeometries)
                lines.Add($"Check: {what}: part {part.Key} has {part.Count()} geometries, the game's own bodies {Gta6VehicleBody.StockGeometries} at most.");
            if (close && part.SelectMany(g => g.Positions).Distinct().Take(2).Count() < 2)
                lines.Add($"Check: {what}: part {part.Key} draws nothing, which none of the game's own close bodies has.");
        }
        return lines;
    }

    // The least the game's own bodies have (bus2, level 1; five others have 94 to 99 %), and the cells they were measured in.
    const float StockSamePart = 0.9f, PartCell = 0.12f;

    static List<(Vector3[] Positions, int[] Indices, int Part)> Parts(Gta6Drawable drawable, Gta6VehiclePackEntry entry, IReadOnlyDictionary<string, byte[]> files, int lod)
    {
        var parts = Gta6VehicleBody.PartsOf(files[entry.File], entry.Flags, entry.Kind, lod);
        var geometries = drawable.Model.Lods[lod];
        return parts.Length != geometries.Count ? [] : [.. geometries.Select((g, i) => (g.Positions(), Array.ConvertAll(g.Indices, index => (int)index), parts[i]))];
    }

    /// <summary>
    /// How much of <paramref name="near"/>'s surface <paramref name="far"/> has in the same part, by area, over the cells both
    /// have some in. The game switches a body's parts from one to the other one by one (see <see cref="Gta6VehicleBody.SortIntoParts"/>).
    /// </summary>
    internal static float SamePart(IReadOnlyList<(Vector3[] Positions, int[] Indices, int Part)> near, IReadOnlyList<(Vector3[] Positions, int[] Indices, int Part)> far)
    {
        static IEnumerable<((int, int, int) Cell, int Part, float Area)> Triangles(IReadOnlyList<(Vector3[] Positions, int[] Indices, int Part)> meshes)
        {
            foreach (var (positions, indices, part) in meshes)
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]], middle = (a + b + c) / 3 / PartCell;
                    yield return (((int)MathF.Floor(middle.X), (int)MathF.Floor(middle.Y), (int)MathF.Floor(middle.Z)), part, Vector3.Cross(b - a, c - a).Length() / 2);
                }
        }
        static Dictionary<(int, int, int), Dictionary<int, float>> Cells(IReadOnlyList<(Vector3[] Positions, int[] Indices, int Part)> meshes)
        {
            var cells = new Dictionary<(int, int, int), Dictionary<int, float>>();
            foreach (var (cell, part, area) in Triangles(meshes))
            {
                if (!cells.TryGetValue(cell, out var held))
                    cells[cell] = held = [];
                held[part] = held.GetValueOrDefault(part) + area;
            }
            return cells;
        }
        var others = Cells(far);
        double same = 0, all = 0;
        // (By each cell's shares: two parts' surfaces lie in one cell where a wing meets the body.)
        foreach (var (cell, held) in Cells(near))
            if (held.Values.Sum() is > 0 and var here && others.TryGetValue(cell, out var there) && there.Values.Sum() is > 0 and var sum)
            {
                same += here * held.Sum(p => MathF.Min(p.Value / here, there.GetValueOrDefault(p.Key) / sum));
                all += here;
            }
        return all > 0 ? (float)(same / all) : 1;
    }

    static string? Driver(Gta6VehiclePackManifest manifest, Gta6Drawable drawable)
    {
        if (manifest.ClipSeat is not [var x, var y, var z] || manifest.ModelSeat is not [var mx, var my, var mz])
            return null;
        var bone = drawable.Model.Skeleton?.Bones.FirstOrDefault(b => b.Name.Equals("seat_dside_f", StringComparison.OrdinalIgnoreCase));
        if (bone == null)
            return null;
        var seat = new Vector3(mx, my, mz);
        var held = bone.Global.Translation + (manifest.SeatMove is [var ox, var oy, var oz] ? new Vector3(ox, oy, oz) : Vector3.Zero);
        var body = Gta6VehicleSeats.BodyAt(new Vector3(x, y, z), held, manifest.SeatMove is [var rx, var ry, var rz] && (rx, ry, rz) != (0, 0, 0));
        float bodyOff = Vector3.Distance(body, seat), viewOff = Vector3.Distance(held, seat);
        return FormattableString.Invariant($"{(MathF.Max(bodyOff, viewOff) > Gta6VehicleBody.DriverReach ? $"{Warning}: " : "")}Check: the driver's body is expected {bodyOff:F2} m from the model's seat, the camera {viewOff:F2} m.");
    }

    static Gta6Drawable Load(Gta6VehiclePackEntry entry, IReadOnlyDictionary<string, byte[]> files) => Gta6DrawableFile.Load(files[entry.File], entry.Flags, entry.Kind).Drawables[0];

    /// <summary>A geometry as the check sees it; without normals it is only looked at for its outline and depth.</summary>
    internal sealed record Mesh(Vector3[] Positions, int[] Indices, Vector3[]? Normals = null);

    static List<Mesh> Meshes(Gta6Drawable drawable, int lod) =>
        [.. drawable.Model.Lods[lod].Select(g => new Mesh(g.Positions(), Array.ConvertAll(g.Indices, i => (int)i), g.Normals())).Where(m => m.Indices.Length >= 3)];

    /// <summary>The largest share of a view of <paramref name="near"/> that <paramref name="far"/> leaves out or has deeper.</summary>
    internal static float Lost(IReadOnlyList<Mesh> near, IReadOnlyList<Mesh> far)
    {
        var eyes = new Eyes([.. near.SelectMany(m => m.Positions)]);
        return eyes.Lost(eyes.Look(near), eyes.Look(far)).Max(l => l.Share);
    }

    /// <summary>The largest share of a view of <paramref name="near"/> whose surface <paramref name="far"/> has facing elsewhere.</summary>
    internal static float Turning(IReadOnlyList<Mesh> near, IReadOnlyList<Mesh> far)
    {
        var eyes = new Eyes([.. near.SelectMany(m => m.Positions)]);
        return eyes.Turned(eyes.Look(near), eyes.Look(far)).Max(l => l.Share);
    }

    /// <summary>The largest share of a view where <paramref name="far"/> shows a surface's back and <paramref name="near"/> a front.</summary>
    internal static float Opened(IReadOnlyList<Mesh> near, IReadOnlyList<Mesh> far)
    {
        var eyes = new Eyes([.. near.SelectMany(m => m.Positions)]);
        return eyes.Holes(eyes.Look(near), eyes.Look(far)).Max(l => l.Share);
    }

    // The vehicle seen from its sides, ends, top and between them, each view a grid of surface heights towards the eye, of
    // the normals there and of whether the surface is seen from its back (by its triangle's winding).
    sealed class Eyes
    {
        readonly Vector3 middle;
        readonly float radius, cell, deeper;
        readonly int side;

        public Eyes(Vector3[] points)
        {
            Vector3 low = points.Aggregate(Vector3.Min), high = points.Aggregate(Vector3.Max), size = high - low;
            float longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            middle = (low + high) / 2;
            radius = size.Length() / 2;
            cell = MathF.Max(1e-4f, longest / Cells);
            side = (int)(2 * radius / cell) + 3;
            deeper = MathF.Max(Deeper, longest * DeeperShare);
        }

        public (float[] Depth, Vector3[] Normal, bool[] Back)[] Look(IReadOnlyList<Mesh> meshes) => [.. Gta6VehicleFarBody.Views.Select(v => Look(meshes, v.Towards))];

        (float[] Depth, Vector3[] Normal, bool[] Back) Look(IReadOnlyList<Mesh> meshes, Vector3 view)
        {
            var depth = new float[side * side];
            var facing = new Vector3[side * side];
            var back = new bool[side * side];
            var front = new (float Depth, Vector3 Normal)[side * side];
            Array.Fill(depth, float.MinValue);
            Array.Fill(front, (float.MinValue, Vector3.Zero));
            var project = Gta6VehicleFarBody.Projection(view, middle, radius, cell);
            foreach (var (positions, indices, normals) in meshes)
            {
                var seen = Array.ConvertAll(positions, p => project(p));
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    var normal = normals == null ? Vector3.Zero : normals[indices[i]] + normals[indices[i + 1]] + normals[indices[i + 2]];
                    normal = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.Zero;
                    var corner = positions[indices[i]];
                    bool away = Vector3.Dot(Vector3.Cross(positions[indices[i + 1]] - corner, positions[indices[i + 2]] - corner), view) < 0;
                    foreach (var (at, height) in Gta6VehicleFarBody.Covered(seen[indices[i]], seen[indices[i + 1]], seen[indices[i + 2]], side))
                    {
                        if (height > depth[at])
                            (depth[at], facing[at], back[at]) = (height, normal, away);
                        if (!away && height > front[at].Depth)
                            front[at] = (height, normal);
                    }
                }
            }
            for (int at = 0; at < depth.Length; at++)
                if (back[at] && front[at].Depth >= depth[at] - Crossing)
                    (depth[at], facing[at], back[at]) = (front[at].Depth, front[at].Normal, false);
            return (depth, facing, back);
        }

        // A cell counts as turned when the farther level has a surface as high in it or beside it, and none of those faces as
        // the near one does there or beside it: small parts and edges move by a cell.
        public IEnumerable<(float Share, string From)> Turned((float[] Depth, Vector3[] Normal, bool[] Back)[] near, (float[] Depth, Vector3[] Normal, bool[] Back)[] far)
        {
            int[] around = [0, -1, 1, -side, side, -side - 1, -side + 1, side - 1, side + 1];
            for (int v = 0; v < near.Length; v++)
            {
                int compared = 0, turned = 0;
                for (int at = side + 1; at < side * (side - 1) - 1; at++)
                {
                    if (near[v].Depth[at] == float.MinValue || near[v].Normal[at] == Vector3.Zero)
                        continue;
                    var there = around.Select(d => at + d).Where(c => far[v].Depth[c] >= near[v].Depth[at] - deeper && far[v].Normal[c] != Vector3.Zero).ToList();
                    if (there.Count == 0)
                        continue;
                    compared++;
                    if (!there.Any(c => Vector3.Dot(far[v].Normal[c], near[v].Normal[at]) >= Facing) &&
                        !around.Any(d => near[v].Depth[at + d] != float.MinValue && Vector3.Dot(far[v].Normal[there[0]], near[v].Normal[at + d]) >= Facing))
                        turned++;
                }
                yield return (compared == 0 ? 0 : (float)turned / compared, Gta6VehicleFarBody.Views[v].Name);
            }
        }

        // A cell counts as a hole when the farther level shows a surface's back in it and in half of those around it, and the near one a front:
        // the inner skin of a panel lies a few centimetres behind the outer one, which Lost takes for kept. (Not in
        // all of those around it: the bus's holes were strips between its ribs, one or two cells wide.)
        public IEnumerable<(float Share, string From)> Holes((float[] Depth, Vector3[] Normal, bool[] Back)[] near, (float[] Depth, Vector3[] Normal, bool[] Back)[] far)
        {
            int[] around = [0, -1, 1, -side, side, -side - 1, -side + 1, side - 1, side + 1];
            for (int v = 0; v < near.Length; v++)
            {
                int filled = 0, holes = 0;
                for (int at = side + 1; at < side * (side - 1) - 1; at++)
                {
                    if (near[v].Depth[at] == float.MinValue)
                        continue;
                    filled++;
                    if (around.All(d => near[v].Depth[at + d] == float.MinValue || !near[v].Back[at + d])
                        && far[v].Back[at] && around.Count(d => far[v].Back[at + d]) > around.Length / 2)
                        holes++;
                }
                yield return (filled == 0 ? 0 : (float)holes / filled, Gta6VehicleFarBody.Views[v].Name);
            }
        }

        // A cell counts as kept when the farther level has a surface as high in it or in one beside it: a simplified edge
        // runs a little elsewhere.
        public IEnumerable<(float Share, string From)> Lost((float[] Depth, Vector3[] Normal, bool[] Back)[] near, (float[] Depth, Vector3[] Normal, bool[] Back)[] far)
        {
            for (int v = 0; v < near.Length; v++)
            {
                int filled = 0, lost = 0;
                for (int at = side + 1; at < side * (side - 1) - 1; at++)
                {
                    if (near[v].Depth[at] == float.MinValue)
                        continue;
                    filled++;
                    bool kept = false;
                    for (int dy = -side; dy <= side && !kept; dy += side)
                        for (int dx = -1; dx <= 1 && !kept; dx++)
                            kept = far[v].Depth[at + dy + dx] >= near[v].Depth[at] - deeper;
                    if (!kept)
                        lost++;
                }
                yield return (filled == 0 ? 0 : (float)lost / filled, Gta6VehicleFarBody.Views[v].Name);
            }
        }
    }
}
