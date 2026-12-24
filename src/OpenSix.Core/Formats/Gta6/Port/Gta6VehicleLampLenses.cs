using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Lenses for a model's lamps that have none. GTA V paints a tail lamp's red into its picture; GTA VI's lamp program draws
/// only the reflector, chrome, and the colour is that of the lens over it. The school bus's tail and brake lamps, plain
/// faces without glass, were bare mirrors (2026-12-23).
/// </summary>
internal static class Gta6VehicleLampLenses
{
    /// <summary>What a lamp's picture shows: red, amber, or neither (a clear lamp).</summary>
    internal enum Look { Clear, Red, Amber }

    // How far before a lamp the glass over it lies at most (a pane; the lamp's own lens, over a deep reflector), and the
    // share of a lamp that must be covered for it to need none.
    const float PaneBefore = 0.05f, LensBefore = 0.15f, CoveredShare = 0.3f;

    // The grid a lamp is looked at in, and how far behind its face a lens still counts as over it (the two drawn as one).
    const float Grid = 0.01f, Level = 0.001f;

    // How far a new lens lies before its lamp: past the lift of a layer over another.
    const float Before = 0.004f;

    static readonly string[] Families = ["taillight", "brakelight", "indicator"];

    /// <summary>
    /// The parts with a lens, a copy of the lamp's own surface, over each tail lamp, brake lamp and indicator that has none
    /// and is red or amber in the model's colour map, on the lamp's own glass in the donor (whose colour and breaking it
    /// takes), else on another of its colour (<paramref name="glass"/>: the donor's glass bones that draw something).
    /// <paramref name="notes"/> names the lamps given one and those that stay bare.
    /// </summary>
    public static List<Gta6VehiclePart> Add(List<Gta6VehiclePart> parts, IReadOnlyList<string> glass, Gta6VehicleTextures? textures, List<string> notes)
    {
        var glasses = parts.Where(p => p.Category is Gta6VehiclePart.Lens or Gta6VehiclePart.Glass && p.Positions.Length > 0)
            .Select(p => (Part: p, Low: p.Positions.Aggregate(Vector3.Min), High: p.Positions.Aggregate(Vector3.Max))).ToList();
        var added = new List<Gta6VehiclePart>();
        SortedSet<string> given = [], bare = [], clear = [];
        foreach (var lamp in parts.Where(p => p.Category == Gta6VehiclePart.Light && !p.Unlit && p.Indices.Length > 0).GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant()))
        {
            if (Families.FirstOrDefault(f => lamp.Key.StartsWith(f, StringComparison.Ordinal)) is not { } family)
                continue;
            if (Covered([.. lamp], glasses) is not < CoveredShare)
                continue;
            var look = LookOf(lamp, textures);
            // (No indicator is red at the front: the Ferrari's side markers there borrow the tail lamps' picture.)
            if (look == Look.Red && family == "indicator" && lamp.SelectMany(p => p.Positions).Average(p => p.Y) > 0)
                look = Look.Amber;
            if (look == Look.Clear)
                clear.Add(lamp.Key);
            else if (GlassFor(lamp.Key, family, look, glass) is { } bone)
            {
                added.AddRange(lamp.Select(p => p with { Bone = bone, Kind = Gta6VehiclePart.Lens, Tint = look, Positions = [.. p.Positions.Zip(p.Normals, (at, normal) =>
                    normal.LengthSquared() > 1e-6f ? at + Vector3.Normalize(normal) * Before : at)] }));
                given.Add($"{lamp.Key} ({look.ToString().ToLowerInvariant()}, on {bone})");
            }
            else
                bare.Add($"{lamp.Key} ({look.ToString().ToLowerInvariant()})");
        }
        if (given.Count > 0)
            notes.Add($"Lamps without a lens in the model given one of their own surface, in the donor's colour: {string.Join(", ", given)}.");
        if (clear.Count > 0)
            notes.Add($"Lamps without a lens that are clear in the model stay bare reflectors: {string.Join(", ", clear)}.");
        if (bare.Count > 0)
            notes.Add($"WARNING: Lamps: {string.Join(", ", bare)} without a lens in the model or lamp glass of that colour in the donor: bare metal.");
        return added.Count == 0 ? parts : [.. parts, .. added];
    }

    // The glass colours of vertex slot 25's first byte, the same in nine of the game's vehicles (2026-12-24): 0E and 10 on red
    // tail and brake lenses, 0A and 12 on amber indicators, 00 and 02 on clear glass.
    const byte RedGlass = 0x0E, DarkRedGlass = 0x10, AmberGlass = 0x0A, OrangeGlass = 0x12;

    /// <summary>
    /// Gives the vertices of a lens (four bytes each, of the slot of its glass colour) glass of the lamp's colour where they
    /// have another. Slot 24 only names the lamp that lights the lens: italirsx has clear glass over its red, both with the
    /// tail lamp's name, and the Ferrari's lenses took the clear one's colour (2026-12-24).
    /// </summary>
    internal static void TintAll(Span<byte> values, Look look)
    {
        if (look == Look.Clear)
            return;
        var (colour, other) = look == Look.Red ? (RedGlass, DarkRedGlass) : (AmberGlass, OrangeGlass);
        for (int at = 0; at < values.Length; at += 4)
            if (values[at] != colour && values[at] != other)
                values[at] = colour;
    }

    /// <summary>Gives a lens's clear vertices (material ID FF, the third byte of four) its commonest coloured value, if it has one.</summary>
    internal static void ColourAll(Span<byte> values)
    {
        var colours = new Dictionary<uint, int>();
        foreach (uint value in MemoryMarshal.Cast<byte, uint>(values))
            if ((value >> 16 & 0xFF) != 0xFF)
                colours[value] = colours.GetValueOrDefault(value) + 1;
        if (colours.Count == 0)
            return;
        uint colour = colours.MaxBy(c => c.Value).Key;
        foreach (ref uint value in MemoryMarshal.Cast<byte, uint>(values))
            if ((value >> 16 & 0xFF) == 0xFF)
                value = colour;
    }

    // The donor's glass of the lamp (taillight_l_glass, or taillight_glass_l), else another lamp's of the colour, on the
    // lamp's side when there is one.
    internal static string? GlassFor(string lamp, string family, Look look, IReadOnlyList<string> glass)
    {
        static string LampOf(string bone) => bone.ToLowerInvariant().Replace("_glass", "", StringComparison.Ordinal);
        if (glass.FirstOrDefault(g => LampOf(g) == lamp) is { } own)
            return own;
        string[] alike = look == Look.Red ? ["taillight", "brakelight"] : ["indicator"];
        // (taillight_l, indicator_lr, brakelight_m: l, l, neither.)
        static string SideOf(string name) => name.Split('_').Last() is ['l' or 'r', ..] and var last ? last[..1] : "";
        return glass.Where(g => alike.Any(a => LampOf(g).StartsWith(a, StringComparison.Ordinal)))
            .OrderByDescending(g => LampOf(g).StartsWith(family, StringComparison.Ordinal))
            .ThenByDescending(g => SideOf(LampOf(g)) == SideOf(lamp))
            .ThenBy(g => g, StringComparer.Ordinal).FirstOrDefault();
    }

    // A lamp's glass that the model draws as a layer of its picture (the police Mustang's tail lamps, vehicle_generic_
    // glasswindows2 with GTA V's badge shader): grey over the red, it made the lamp clear and hid it (2026-12-24).
    internal static bool IsPaintedGlass(Gta6VehiclePart part) => part.Category is Gta6VehiclePart.Textured or Gta6VehiclePart.Decal
        && part.Shader.Equals("vehicle_badges.sps", StringComparison.OrdinalIgnoreCase) && part.Material.Contains("glass", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a lamp glass's bone is a red or amber lamp's: tail, brake, indicator.</summary>
    internal static bool IsColoured(string bone) => Families.Any(f => bone.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    // The mean of the model's colour map over a lamp's glowing faces (over all of it when none glow): the school bus's tail lamps are 150 68 58 there, its indicators
    // 184 129 41, its clear lamps 150 147 135, the Sierra's (dark) tail lamps 85 33 33.
    static Look LookOf(IEnumerable<Gta6VehiclePart> lamp, Gta6VehicleTextures? textures)
    {
        if (textures == null)
            return Look.Clear;
        var glowing = lamp.Where(p => p.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase)).ToList();
        var (sum, all) = (Vector3.Zero, 0f);
        foreach (var part in glowing.Count > 0 ? glowing : lamp)
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
            {
                int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                float area = Vector3.Cross(part.Positions[b] - part.Positions[a], part.Positions[c] - part.Positions[a]).Length() / 2;
                foreach (var weights in Samples)
                {
                    var uv = part.TexCoords[a] * weights.X + part.TexCoords[b] * weights.Y + part.TexCoords[c] * weights.Z;
                    int x = Math.Clamp((int)(uv.X * textures.Width), 0, textures.Width - 1), y = Math.Clamp((int)(uv.Y * textures.Height), 0, textures.Height - 1);
                    int at = (y * textures.Width + x) * 4;
                    sum += new Vector3(textures.Bgra[at + 2], textures.Bgra[at + 1], textures.Bgra[at]) * area;
                    all += area;
                }
            }
        return LookOf(all > 0 ? sum / all : Vector3.Zero);
    }

    static readonly Vector3[] Samples = [new(1 / 3f), new(0.6f, 0.2f, 0.2f), new(0.2f, 0.6f, 0.2f), new(0.2f, 0.2f, 0.6f)];

    internal static Look LookOf(Vector3 colour) =>
        colour.X < 1.4f * colour.Z ? Look.Clear : colour.Y > 1.35f * colour.Z ? Look.Amber : colour.X > 1.4f * colour.Y ? Look.Red : Look.Clear;

    // The share of a lamp, as seen from where it faces, that has glass before it; null for a lamp without a surface. (By
    // distance alone the 300 SL's tail lamps had a lens: it lies in the lamp, 1 cm behind its red shell, and the shell was
    // a bare mirror, 2026-12-24.)
    static float? Covered(List<Gta6VehiclePart> lamp, List<(Gta6VehiclePart Part, Vector3 Low, Vector3 High)> glasses)
    {
        var points = lamp.SelectMany(p => Gta6VehicleFarBody.Points(p, Grid / 2)).ToList();
        if (points.Sum(p => p.Area) <= 0)
            return null;
        Vector3 low = points.Select(p => p.Point).Aggregate(Vector3.Min), high = points.Select(p => p.Point).Aggregate(Vector3.Max);
        var facing = points.Aggregate(Vector3.Zero, (sum, p) => sum + p.Facing * p.Area) / points.Sum(p => p.Area);
        // (A closed shell faces everywhere: ahead or behind, by its end of the vehicle.)
        var front = facing.Length() > 0.2f ? Vector3.Normalize(facing) : low.Y + high.Y < 0 ? -Vector3.UnitY : Vector3.UnitY;
        var across = Vector3.Normalize(Vector3.Cross(front, MathF.Abs(front.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
        var up = Vector3.Cross(across, front);
        (int, int) Cell(Vector3 p) => ((int)MathF.Floor(Vector3.Dot(p, across) / Grid), (int)MathF.Floor(Vector3.Dot(p, up) / Grid));
        var face = new Dictionary<(int X, int Y), float>();
        foreach (var (point, _, _) in points)
            face[Cell(point)] = MathF.Max(face.GetValueOrDefault(Cell(point), float.MinValue), Vector3.Dot(point, front));
        var covered = new HashSet<(int, int)>();
        var reach = new Vector3(LensBefore);
        foreach (var (glass, from, to) in glasses.Where(g => Vector3.Min(g.High, high + reach) is var top && Vector3.Max(g.Low, low - reach) is var bottom
            && bottom.X <= top.X && bottom.Y <= top.Y && bottom.Z <= top.Z))
        {
            float before = glass.Category == Gta6VehiclePart.Lens ? LensBefore : PaneBefore;
            foreach (var (point, _, _) in Gta6VehicleFarBody.Points(glass, Grid / 2))
                if (Cell(point) is var cell && face.TryGetValue(cell, out float depth) && Vector3.Dot(point, front) - depth is var ahead && ahead >= -Level && ahead <= before)
                    covered.Add(cell);
        }
        return (float)covered.Count / face.Count;
    }
}
