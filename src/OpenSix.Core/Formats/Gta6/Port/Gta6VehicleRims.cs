using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A rim's face as seen along the axle: how much of it is solid (<see cref="Cover"/>, 0 to 1, over the ring between the
/// hub and the lip), its spokes (the strongest repeat round it, 3 to 18; 0 for a disc, hubcap or one too fine to count),
/// and its profile from the hub out in <see cref="Gta6VehicleRims.Rings"/> rings to 0.9 of its radius: each ring's solid
/// share (<see cref="Solid"/>) and its mean depth below the face's outermost point, over the radius (<see cref="Depth"/>:
/// a domed hubcap falls away from the middle, a dish or a steel wheel's small cap drops at once).
/// </summary>
public sealed record Gta6RimShape(int Spokes, float Cover, float[] Solid, float[] Depth)
{
    public override string ToString() => $"{(Spokes == 0 ? "no spokes (a disc)" : $"{Spokes} spokes")}, {Cover:P0} solid";

    /// <summary>
    /// How unlike two faces are: the mean difference of the rings' solid shares, twice that of their depths, and a
    /// little for spokes against none or a different count.
    /// </summary>
    public double Distance(Gta6RimShape other)
    {
        double solid = 0, depth = 0;
        for (int i = 0; i < Solid.Length; i++)
        {
            solid += Math.Abs(Solid[i] - other.Solid[i]);
            depth += Math.Abs(Depth[i] - other.Depth[i]);
        }
        double spokes = (Spokes, other.Spokes) switch
        {
            (0, 0) => 0,
            (0, _) or (_, 0) => 1,
            var (a, b) => Math.Min(1, Math.Abs(a - b) / (double)Math.Max(a, b) * 2),
        };
        return solid / Solid.Length + 2 * depth / Depth.Length + 0.1 * spokes;
    }
}

/// <summary>The rim the port fits in place of the donor's, and why.</summary>
public sealed record Gta6RimChoice(string Rim, Gta6RimShape Shape, string Note);

/// <summary>
/// The GTA VI rim closest to a GTA V model's own (2026-12-16). GTA VI draws every wheel itself: the rim a config or spawn
/// generator names (a RIMS mod of common_vehicle; its model rim_&lt;family&gt;_&lt;n&gt; in vehicles_wheels.rpf, one unit across,
/// which the game scales to the vehicle record's wheel size) and a tyre around it; the port leaves the model's rims out
/// (<see cref="Gta6VehicleBody"/>'s OwnRims). The donor's rims are of the donor's kind (comet7's 2010s sports alloys under
/// a 1950s 300 SL), so the addon gets one of the families that fit the model's GTA V class (vehicles.meta: a sport
/// classic takes the hot-rod, retro, steel and classic rims; the game's own 1950s cars, stanier55, declasse500, hermes,
/// spawn on hot-rod hubcaps), the one whose face is most like the model's rim's, measured on both the same way: its
/// profile from the hub out (how solid and how deep each ring is) and its spokes. Solid share and spokes alone told a
/// domed chrome hubcap from nothing: the 300 SL got rim_retro_019, a plain steel wheel with a small cap (2026-12-16).
/// </summary>
/// <remarks>
/// A rim's finish isn't compared: every GTA VI rim draws with one shared shader and texture set (C5CDBDD2), its finish
/// picked per vertex by layer indices whose meaning isn't known, and its colour is the vehicle's wheel colour. The
/// model's (chrome or painted, from the export's baked metalness) is said in the note.
/// </remarks>
public static class Gta6VehicleRims
{
    public const string WheelsArchive = "levels/americas/vehicles/vehicles_wheels";

    /// <summary>The rings a rim's face profile has (see <see cref="Gta6RimShape"/>).</summary>
    public const int Rings = 12;

    /// <summary>The rim families (rim_&lt;family&gt;_&lt;n&gt;) for a GTA V vehicle class, best first; null keeps the donor's rims.</summary>
    public static IReadOnlyList<string>? Families(string? vehicleClass) => vehicleClass?.ToUpperInvariant() switch
    {
        "VC_SPORT_CLASSIC" => ["hotrod", "retro", "uni_steel", "uni_70_classic", "uni_80_classic", "uni_80_wire", "uni_90_classic", "uni_00_classic"],
        "VC_MUSCLE" => ["muscle", "hotrod", "uni_70_sports", "uni_90_sports"],
        "VC_OFF_ROAD" or "VC_SUV" => ["offroad", "uni_10_suv", "truck"],
        "VC_SUPER" => ["highend", "race"],
        "VC_SPORT" => ["highend", "street", "race", "uni_10_sports"],
        "VC_COMMERCIAL" or "VC_INDUSTRIAL" or "VC_UTILITY" => ["truck", "industrial", "uni_steel", "uni_10_suv"],
        "VC_VAN" => ["uni_10_suv", "uni_10_alloy", "uni_steel"],
        "VC_EMERGENCY" => ["uni_steel", "uni_10_alloy", "uni_10_suv"],
        "VC_SEDAN" or "VC_COMPACT" or "VC_COUPE" => ["uni_10_alloy", "uni_10_sports", "uni_00_sports", "uni_90_sports", "street"],
        _ => null,
    };

    static readonly Regex RimName = new(@"^rim_(?<family>[a-z0-9_]+?)_(?<n>\d+)$", RegexOptions.Compiled);

    /// <summary>The family of a rim's name (rim_uni_10_sports_003: uni_10_sports), or null.</summary>
    public static string? FamilyOf(string rim) => RimName.Match(rim) is { Success: true } m ? m.Groups["family"].Value : null;

    /// <summary>
    /// The face of a rim (triangles in the rim's space, axle along x through <paramref name="axle"/>) seen along the axle,
    /// on a grid over its radius <paramref name="radius"/>: the solid share between 0.25 and 0.85 of the radius, and the
    /// strongest repeat (3 to 18 times round) of the solid share by angle between 0.45 and 0.8 of it. Only the outer half
    /// of the rim counts (<paramref name="outside"/>: -1 when its face looks down x, as GTA VI's rims and a left wheel's,
    /// +1 up x): many GTA VI rims close their back with a plate, which made every rim a solid disc seen through.
    /// </summary>
    public static Gta6RimShape Measure(IReadOnlyList<(Vector3[] Positions, int[] Indices)> meshes, Vector3 axle, float radius, float outside)
    {
        const int N = 160;
        var solid = new bool[N, N];
        // The nearest surface's distance outwards along the axle, per cell.
        var height = new float[N, N];
        float cell = 2 * radius / N;
        float minX = meshes.SelectMany(m => m.Positions).Min(p => p.X), maxX = meshes.SelectMany(m => m.Positions).Max(p => p.X);
        float middle = (minX + maxX) / 2;
        foreach (var (positions, indices) in meshes)
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                // (Not even a little past the middle: the Sierra's brake rotor, on its wheel bone just inside the middle, made
                // its rim a solid disc.)
                float along = (positions[indices[i]].X + positions[indices[i + 1]].X + positions[indices[i + 2]].X) / 3;
                if ((along - middle) * outside < 0)
                    continue;
                float outward = (along - axle.X) * outside;
                var a = Flat(positions[indices[i]]);
                var b = Flat(positions[indices[i + 1]]);
                var c = Flat(positions[indices[i + 2]]);
                float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (MathF.Abs(area) < 1e-12f)
                    continue;
                int x0 = Math.Max(0, (int)((MathF.Min(a.X, MathF.Min(b.X, c.X)) + radius) / cell)), x1 = Math.Min(N - 1, (int)((MathF.Max(a.X, MathF.Max(b.X, c.X)) + radius) / cell));
                int y0 = Math.Max(0, (int)((MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) + radius) / cell)), y1 = Math.Min(N - 1, (int)((MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + radius) / cell));
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                    {
                        if (solid[x, y] && height[x, y] >= outward)
                            continue;
                        var p = new Vector2((x + 0.5f) * cell - radius, (y + 0.5f) * cell - radius);
                        float w0 = Edge(b, c, p), w1 = Edge(c, a, p), w2 = Edge(a, b, p);
                        if (area > 0 ? w0 >= 0 && w1 >= 0 && w2 >= 0 : w0 <= 0 && w1 <= 0 && w2 <= 0)
                            (solid[x, y], height[x, y]) = (true, outward);
                    }
            }
        int inRing = 0, covered = 0;
        const int Bins = 180, MaxSpokes = 18;
        var ringCells = new int[Rings];
        var ringSolid = new int[Rings];
        var ringHeight = new double[Rings];
        float top = float.MinValue;
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
                if (solid[x, y])
                    top = MathF.Max(top, height[x, y]);
        var binTotal = new int[Bins];
        var binSolid = new int[Bins];
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                float px = (x + 0.5f) * cell - radius, py = (y + 0.5f) * cell - radius;
                float r = MathF.Sqrt(px * px + py * py) / radius;
                int ring = (int)(r / 0.9f * Rings);
                if (ring < Rings)
                {
                    ringCells[ring]++;
                    if (solid[x, y])
                    {
                        ringSolid[ring]++;
                        ringHeight[ring] += (height[x, y] - top) / radius;
                    }
                }
                if (r >= 0.25f && r <= 0.85f)
                {
                    inRing++;
                    if (solid[x, y])
                        covered++;
                }
                if (r >= 0.45f && r <= 0.8f)
                {
                    int bin = (int)((MathF.Atan2(py, px) + MathF.PI) / (2 * MathF.PI) * Bins) % Bins;
                    binTotal[bin]++;
                    if (solid[x, y])
                        binSolid[bin]++;
                }
            }
        float cover = inRing == 0 ? 0 : (float)covered / inRing;
        var profile = Enumerable.Range(0, Bins).Select(b => binTotal[b] == 0 ? 0.0 : (double)binSolid[b] / binTotal[b]).ToArray();
        double mean = profile.Average();
        int spokes = 0;
        double best = 0;
        for (int k = 3; k <= MaxSpokes; k++)
        {
            double re = 0, im = 0;
            for (int b = 0; b < Bins; b++)
            {
                double angle = 2 * Math.PI * k * b / Bins;
                re += (profile[b] - mean) * Math.Cos(angle);
                im -= (profile[b] - mean) * Math.Sin(angle);
            }
            double amplitude = 2 * Math.Sqrt(re * re + im * im) / Bins;
            if (amplitude > best)
                (best, spokes) = (amplitude, k);
        }
        // A face solid all round, or one whose openings are too small to show (a hubcap's slots): no spokes.
        if (best < 0.12 || mean > 0.93)
            spokes = 0;
        // (A ring with nothing in it lies as deep as the rim is wide.)
        var depth = Enumerable.Range(0, Rings).Select(i => ringSolid[i] == 0 ? -0.5f : (float)(ringHeight[i] / ringSolid[i])).ToArray();
        var solidShare = Enumerable.Range(0, Rings).Select(i => ringCells[i] == 0 ? 0f : (float)ringSolid[i] / ringCells[i]).ToArray();
        return new Gta6RimShape(spokes, cover, solidShare, depth);

        Vector2 Flat(Vector3 v) => new(v.Y - axle.Y, v.Z - axle.Z);
        static float Edge(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    }

    /// <summary>The model's rim as the export has it: its face, radius, and finish (metalness and colour, by area).</summary>
    public sealed record ModelRim(string Bone, Gta6RimShape Shape, float Radius, float Metalness, Vector3? Colour, bool Painted);

    /// <summary>
    /// The model's rim: the parts on its front left wheel bone (else another wheel bone) but the tyre (the part in the outer
    /// ring, as <see cref="Gta6VehicleBody"/> leaves it out), measured round the bone. Null without one.
    /// </summary>
    public static ModelRim? Model(IReadOnlyList<Gta6VehiclePart> parts, IReadOnlyDictionary<string, Vector3> bones, string stem)
    {
        var looks = Looks(stem);
        foreach (string bone in new[] { "wheel_lf", "wheel_rf", "wheel_lr", "wheel_rr" })
        {
            if (!bones.TryGetValue(bone, out var axle))
                continue;
            var wheel = parts.Where(p => string.Equals(p.Bone.Split('.')[0], bone, StringComparison.OrdinalIgnoreCase) && p.Positions.Length > 0).ToList();
            if (wheel.Count == 0)
                continue;
            float Radial(Vector3 p) => MathF.Sqrt((p.Y - axle.Y) * (p.Y - axle.Y) + (p.Z - axle.Z) * (p.Z - axle.Z));
            float outer = wheel.SelectMany(p => p.Positions).Max(Radial);
            var rim = wheel.Where(p => Median([.. p.Positions.Select(Radial)]) <= 0.75f * outer).ToList();
            if (rim.Count == 0)
                continue;
            float radius = rim.SelectMany(p => p.Positions).Max(Radial);
            // A left wheel's face looks to the left (down x).
            var shape = Measure([.. rim.Select(p => (p.Positions, p.Indices))], axle, radius, axle.X < 0 ? -1 : 1);
            // The finish by area: the baked metalness of each part's material (export_vehicle.py's "looks").
            double area = 0, metal = 0;
            var colour = Vector3.Zero;
            bool painted = false;
            foreach (var part in rim)
            {
                double a = 0;
                for (int i = 0; i + 2 < part.Indices.Length; i += 3)
                    a += Vector3.Cross(part.Positions[part.Indices[i + 1]] - part.Positions[part.Indices[i]], part.Positions[part.Indices[i + 2]] - part.Positions[part.Indices[i]]).Length() / 2;
                painted |= part.Category == Gta6VehiclePart.Paint && a > 0;
                if (!looks.TryGetValue(part.Material, out var look))
                    continue;
                area += a;
                metal += a * look.Metalness;
                if (look.Colour is { } c)
                    colour += (float)a * c;
            }
            return new ModelRim(bone, shape, radius, area > 0 ? (float)(metal / area) : 0, area > 0 ? colour / (float)area : null, painted);
        }
        return null;
    }

    sealed record Look(float Metalness, Vector3? Colour);

    // export_vehicle.py's "looks": each textured material's baked metalness and colour.
    static Dictionary<string, Look> Looks(string stem)
    {
        var looks = new Dictionary<string, Look>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(stem + ".json"));
            if (!document.RootElement.TryGetProperty("looks", out var all) || all.ValueKind != JsonValueKind.Object)
                return looks;
            foreach (var material in all.EnumerateObject())
            {
                float metal = material.Value.TryGetProperty("metalness", out var m) ? m.GetSingle() : 0;
                Vector3? colour = material.Value.TryGetProperty("colour", out var c) && c.GetArrayLength() >= 3
                    ? new Vector3(c[0].GetSingle(), c[1].GetSingle(), c[2].GetSingle()) : null;
                looks[material.Name] = new Look(metal, colour);
            }
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException) { }
        return looks;
    }

    /// <summary>
    /// The GTA VI rim of the families fitting <paramref name="vehicleClass"/> (see <see cref="Families"/>) closest to the
    /// model's: the rims of those families in vehicles_wheels.rpf that common_vehicle has as RIMS mods
    /// (<paramref name="rimMods"/>, by name hash), each measured on its most detailed model. Null when the class keeps the
    /// donor's rims, the model has no rim, or none is found.
    /// </summary>
    public static Gta6RimChoice? Choose(Rpf9Archive levels, IReadOnlySet<uint> rimMods, ModelRim model, string? vehicleClass, Action<string>? log = null)
    {
        if (Families(vehicleClass) is not { } families)
            return null;
        var wheelsEntry = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(WheelsArchive));
        if (wheelsEntry == null)
            return null;
        using var wheels = levels.OpenNested(wheelsEntry);
        var byName = new Dictionary<string, Rpf9Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in wheels.Entries.Where(e => e.IsResource && e.Path != null))
            byName.TryAdd(Path.GetFileNameWithoutExtension(entry.Path!), entry);
        var candidates = byName.Keys.Where(n => FamilyOf(n) is { } f && families.Contains(f) && rimMods.Contains(GtaHash.Joaat(n))).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Gta6RimChoice? best = null;
        double bestScore = double.MaxValue;
        foreach (string rim in candidates)
        {
            var entry = byName.GetValueOrDefault(rim + "_hi") ?? byName[rim];
            Gta6RimShape shape;
            try
            {
                var drawable = Gta6DrawableFile.Load(wheels.Extract(entry), entry.ResourceFlags!.Value, entry.Flags & 0xFF).Drawables[0];
                var lod = drawable.Model.Lods.First(l => l.Count > 0);
                // GTA VI's rims are one unit across, the axle along x through the origin, the face looking down x.
                shape = Measure([.. lod.Select(g => (g.Positions(), g.Indices.Select(i => (int)i).ToArray()))], Vector3.Zero, 0.5f, -1);
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
            {
                log?.Invoke($"  {rim}: not read ({error.Message})");
                continue;
            }
            // (Families earlier in the list a little ahead: the hot-rod hubcaps for a classic, as the game's own 1950s cars have.)
            double score = model.Shape.Distance(shape) + 0.03 * families.ToList().IndexOf(FamilyOf(rim)!);
            log?.Invoke($"  rim {rim}: {shape}, score {score:F2}");
            if (score < bestScore)
                (bestScore, best) = (score, new Gta6RimChoice(rim, shape, ""));
        }
        if (best == null)
            return null;
        string finish = model.Painted ? "painted in a vehicle colour" : model.Metalness >= 0.5f ? $"chrome (metalness {model.Metalness:F2})" : $"not chrome (metalness {model.Metalness:F2})";
        string colour = model.Colour is { } c ? $", colour {c.X * 255:F0} {c.Y * 255:F0} {c.Z * 255:F0}" : "";
        string note = $"Wheels: GTA VI rim {best.Rim} fitted in place of the donor's ({vehicleClass}: {string.Join(", ", families)} rims; {candidates.Count} compared). " +
            $"The model's rim ({model.Bone}, {model.Radius * 2 * 39.37f:F0} in across): {model.Shape}, {finish}{colour}; {best.Rim}: {best.Shape}. " +
            "Its finish and size are the game's (one material set for every rim; the wheel size is the donor's vehicle record's).";
        return best with { Note = note };
    }

    static float Median(float[] values)
    {
        if (values.Length == 0)
            return 0;
        Array.Sort(values);
        return values[values.Length / 2];
    }
}
