using System.Collections.Concurrent;
using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>Which of a model's maps a part takes plain colours from.</summary>
public enum Gta6PlainColours { None, ColourMap, DecalMap }

/// <summary>A paint colour of the game's palette (common_vehicle): the material's name, its colour (sRGB, 0 to 1), and whether it has the finish most have.</summary>
public sealed record Gta6VehiclePaint(uint Material, Vector3 Colour, bool Usual);

/// <summary>
/// Plain colours for a body that can't draw the model's colour map: every triangle takes the paint of the game's palette
/// nearest to what the map shows on it. The body program colours a vertex by its material ID (vertex slot 24) from the
/// vehicle's material table, and an addon has its own copy of its donor's: IDs none of the donor's bodies use are given the
/// paints there (see <see cref="Gta6VehicleMetadata.Build"/>). The game does the same (bus2's 3E is a green, mammatus's D1 to
/// D4 a red). GTA VI's far bodies have no shader taking a colour map in 18 of the first 20 ports: the school bus's yellow
/// and the flatbed's green cab were drawn as dark trim from 125 m on (2026-12-22).
/// </summary>
public sealed class Gta6VehicleColours
{
    /// <summary>The most colours a vehicle gets, and how much nearer (of the whole difference) one more must bring it.</summary>
    const int Most = 24;
    const double Worth = 0.002;

    /// <summary>
    /// The last material ID that is a paint. The body program takes those after it for something else, whatever the table
    /// says: in 78 stock bodies E1 to EC are ordinary paint, ED and up never are (EF, F1, F4, F5, F6 and FB lie on lamps, with
    /// the lamp's number in slot 24's other bytes; the rest are stray values). The school bus's yellow on F4 was drawn grey
    /// from 125 m on, its browns on EB and EE as they should (2026-12-23).
    /// </summary>
    public const int LastPaintId = 0xEC;

    // How much farther a paint of an unusual finish counts, and how much the vehicle's inside counts of its surface.
    const float OtherFinish = 4, Inside = 0.1f;

    // How far apart two of a vehicle's colours are at least: shades nearer than this make a patchwork of one panel.
    const float Apart = 12;

    // A livery colours a triangle it covers at least half of.
    const float Covered = 0.5f;

    // The surface is looked at every so many metres on the model, and on a level's triangles.
    const float Fine = 0.03f, Coarse = 0.05f;

    // A triangle more than this of which is of another colour is split, at most so often, down to edges of this many metres.
    const float Mixed = 0.15f, Shortest = 0.15f;
    const int Splits = 4;

    readonly (int Id, Gta6VehiclePaint Paint, Vector3 Lab)[] colours;
    readonly ConcurrentDictionary<int, uint> used = new();

    Gta6VehicleColours((int, Gta6VehiclePaint, Vector3)[] colours) => this.colours = colours;

    /// <summary>The IDs paints can have, the highest first: plain black in the vehicle's table, not the cabin's, on none of the donor's bodies.</summary>
    public static List<int> FreeIds(Gta6VehicleMaterialTable table, IReadOnlySet<int> donorIds) =>
        [.. Enumerable.Range(0, LastPaintId + 1).Reverse().Where(id => !donorIds.Contains(id) && !table.Cabin[id] && table.Materials[id] == GtaHash.Joaat("black"))];

    /// <summary>Whether more colours were wanted than IDs were free: what they would have shown has the nearest of the others.</summary>
    public bool RanOut { get; private init; }

    /// <summary>The paint of each material ID the parts split so far took: what the addon's material table must say.</summary>
    public IReadOnlyDictionary<int, uint> Used => used;

    /// <summary>
    /// The colours that bring the model nearest to its maps, the most telling first, on the free material IDs; null without
    /// textured parts or liveries, paints or free IDs.
    /// </summary>
    public static Gta6VehicleColours? Of(IReadOnlyList<Gta6VehiclePart> parts, Gta6VehicleTextures textures, IReadOnlyList<Gta6VehiclePaint> palette, IReadOnlyList<int> free)
    {
        // The surface of each colour, 32 steps a channel.
        var surface = new Dictionary<int, (Vector3 Sum, double Area)>();
        var plain = PaintInLiveries(parts).Select(part => part.Category is Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled ? InPlain(part, textures) : part)
            .Where(part => part.Plain != Gta6PlainColours.None).ToList();
        foreach (var (part, looks) in plain.AsParallel().AsOrdered().Select(part => (part, Looks(part, textures))))
        {
            float weight = Gta6VehicleBody.IsInsidePart(part) ? Inside : 1;
            foreach (var look in looks.Where(look => look.Alpha >= Covered))
            {
                var colour = Shown(look.Colour);
                var step = Vector3.Min(colour * 32, new Vector3(31));
                int key = (int)step.X << 10 | (int)step.Y << 5 | (int)step.Z;
                var sum = surface.GetValueOrDefault(key);
                surface[key] = (sum.Sum + colour * look.Area * weight, sum.Area + look.Area * weight);
            }
        }
        var shades = surface.Values.Where(s => s.Area > 0).Select(s => (Lab: Lab(s.Sum / (float)s.Area), s.Area)).ToArray();
        var paints = palette.GroupBy(p => p.Colour).Select(g => g.OrderByDescending(p => p.Usual).ThenBy(p => p.Material).First()).Select(p => (Paint: p, Lab: Lab(p.Colour))).ToArray();
        if (shades.Length == 0 || paints.Length == 0 || free.Count == 0)
            return null;
        var away = paints.Select(p => shades.Select(s => (double)Away(s.Lab, p.Lab, p.Paint)).ToArray()).ToArray();
        var best = Enumerable.Repeat(double.MaxValue, shades.Length).ToArray();
        var chosen = new List<(int Id, Gta6VehiclePaint Paint, Vector3 Lab)>();
        double first = 0;
        bool ranOut = false;
        while (chosen.Count < Most)
        {
            double Total(int paint) => Enumerable.Range(0, shades.Length).Sum(s => shades[s].Area * Math.Min(best[s], away[paint][s]));
            var open = Enumerable.Range(0, paints.Length).Where(p => chosen.All(c => Vector3.Distance(c.Lab, paints[p].Lab) >= Apart)).ToList();
            if (open.Count == 0)
                break;
            var (next, total) = open.AsParallel().AsOrdered().Select(p => (p, Total(p))).ToList().MinBy(p => p.Item2);
            if (chosen.Count == 0)
                first = total;
            else if (Enumerable.Range(0, shades.Length).Sum(s => shades[s].Area * best[s]) - total <= first * Worth)
                break;
            if (chosen.Count == free.Count)
            {
                ranOut = true;
                break;
            }
            for (int s = 0; s < shades.Length; s++)
                best[s] = Math.Min(best[s], away[next][s]);
            chosen.Add((free[chosen.Count], paints[next].Paint, paints[next].Lab));
        }
        return new Gta6VehicleColours([.. chosen]) { RanOut = ranOut };
    }

    /// <summary>A textured part as paint in plain colours (a repeating material's its own map's swatch in the colour map).</summary>
    public static Gta6VehiclePart InPlain(Gta6VehiclePart part, Gta6VehicleTextures textures)
    {
        var swatch = part.Category == Gta6VehiclePart.Tiled ? textures.Tiles.FirstOrDefault(tile => tile.Material == part.Material)?.Swatch ?? Vector2.Zero : (Vector2?)null;
        return part with
        {
            Kind = Gta6VehiclePart.Paint, Layer = "", Plain = Gta6PlainColours.ColourMap,
            TexCoords = swatch is { } at ? [.. part.TexCoords.Select(_ => at)] : part.TexCoords,
        };
    }

    /// <summary>
    /// The parts with each livery's paint (the part of the same mesh and material with as many faces) on the livery's own
    /// faces, which then tell where it shows; the liveries themselves stay in the list.
    /// </summary>
    public static List<Gta6VehiclePart> PaintInLiveries(IReadOnlyList<Gta6VehiclePart> parts)
    {
        var result = parts.ToList();
        foreach (var livery in parts.Where(part => part.IsLivery))
            if (Gta6VehicleFarBody.PaintUnder(result, livery) is { } paint)
                result[result.IndexOf(paint)] = livery with { Kind = Gta6VehiclePart.Paint, Layer = paint.Layer, Livery = null, Plain = Gta6PlainColours.DecalMap };
        return result;
    }

    /// <summary>
    /// A level's parts in pieces of one colour each (<see cref="Gta6VehiclePart.ColourId"/>), what no livery covers in its own
    /// paint: each triangle takes the colour of the model's own surface next to it (<paramref name="whole"/>, the same parts
    /// before they were simplified), and those across two colours are split, the most surface first, up to
    /// <paramref name="extra"/> triangles more. Read through its own texture coordinates instead, a simplified triangle has
    /// to keep the texture's seams: the school bus's far body came out three times as large and without its windows.
    /// </summary>
    public List<Gta6VehiclePart> Split(IReadOnlyList<Gta6VehiclePart> level, IReadOnlyList<Gta6VehiclePart> whole, Gta6VehicleTextures textures, int extra)
    {
        var painters = level.Select((part, p) => (part, p)).AsParallel().AsOrdered()
            .Select(x => x.part.Plain == Gta6PlainColours.None || x.part.Indices.Length == 0 ? null : new Painter(this, x.part, Looks(whole[x.p], textures))).ToList();
        var queue = new PriorityQueue<(Painter Painter, int Face), float>();
        foreach (var painter in painters)
            for (int f = 0; painter != null && f < painter.Faces.Count; f++)
                if (painter.Faces[f].Wrong > 0)
                    queue.Enqueue((painter, f), -painter.Faces[f].Wrong);
        for (; extra >= 3 && queue.TryDequeue(out var next, out _); extra -= 3)
            foreach (int f in next.Painter.Halve(next.Face))
                if (next.Painter.Faces[f].Wrong > 0)
                    queue.Enqueue((next.Painter, f), -next.Painter.Faces[f].Wrong);
        return [.. level.SelectMany((part, p) => painters[p]?.Pieces() ?? [part])];
    }

    // A part's triangles with their colours. Wrong: the surface of another colour of a triangle that may be split, else 0.
    sealed class Painter
    {
        readonly Gta6VehicleColours colours;
        readonly Gta6VehiclePart part;
        readonly List<Vector3> positions, normals;
        readonly List<Vector2> texCoords;
        readonly (int Id, Vector3 Lab)[] looks;
        readonly Gta6PedPartConverter.NearestGrid near;

        public List<(int A, int B, int C, int Id, float Wrong, int Depth)> Faces { get; } = [];

        public Painter(Gta6VehicleColours colours, Gta6VehiclePart part, IReadOnlyList<Look> looks)
        {
            this.colours = colours;
            this.part = part;
            (positions, normals, texCoords) = ([.. part.Positions], [.. part.Normals], [.. part.TexCoords]);
            this.looks = [.. looks.Select(look => look.Alpha < Covered ? (-1, Vector3.Zero) : Lab(Shown(look.Colour)) is var lab ? (colours.Nearest(lab), lab) : default)];
            near = new([.. looks.Select(look => look.Position)]);
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
                Faces.Add(Coloured(part.Indices[i], part.Indices[i + 1], part.Indices[i + 2], 0));
        }

        // The colour (or no colour) that is nearest to what the model shows over the triangle, all in all.
        (int, int, int, int, float, int) Coloured(int a, int b, int c, int depth)
        {
            var (pa, ab, ac) = (positions[a], positions[b] - positions[a], positions[c] - positions[a]);
            float longest = MathF.Max(ab.Length(), MathF.Max(ac.Length(), (ac - ab).Length()));
            var seen = Points(longest, Coarse, 12).Select(at => looks[near.Nearest(pa + ab * at.X + ac * at.Y)]).ToList();
            float Off(int id, (int Id, Vector3 Lab) look) => id == look.Id ? 0 : id < 0 || look.Id < 0 ? 100 : Vector3.Distance(colours.LabOf(id), look.Lab);
            int best = seen.Select(look => look.Id).Distinct().Order().MinBy(id => seen.Sum(look => id == look.Id && id >= 0 ? Vector3.Distance(colours.LabOf(id), look.Lab) : Off(id, look)));
            float wrong = seen.Count(look => Off(best, look) > Apart) / (float)seen.Count;
            return (a, b, c, best, wrong > Mixed && depth < Splits && longest > Shortest ? wrong * Vector3.Cross(ab, ac).Length() / 2 : 0, depth);
        }

        // Splits a triangle into four; which they are.
        public int[] Halve(int face)
        {
            var (a, b, c, _, _, depth) = Faces[face];
            int Middle(int u, int v)
            {
                positions.Add((positions[u] + positions[v]) / 2);
                normals.Add(normals[u] + normals[v] is var sum && sum.LengthSquared() > 1e-6f ? Vector3.Normalize(sum) : normals[u]);
                texCoords.Add((texCoords[u] + texCoords[v]) / 2);
                return positions.Count - 1;
            }
            var (ab, bc, ca) = (Middle(a, b), Middle(b, c), Middle(c, a));
            Faces[face] = Coloured(ab, bc, ca, depth + 1);
            Faces.Add(Coloured(a, ab, ca, depth + 1));
            Faces.Add(Coloured(ab, b, bc, depth + 1));
            Faces.Add(Coloured(ca, bc, c, depth + 1));
            return [face, Faces.Count - 3, Faces.Count - 2, Faces.Count - 1];
        }

        public IEnumerable<Gta6VehiclePart> Pieces()
        {
            var all = part with
            {
                Positions = [.. positions], Normals = [.. normals], TexCoords = [.. texCoords], Indices = [.. Faces.SelectMany(f => new[] { f.A, f.B, f.C })],
            };
            foreach (int id in Faces.Select(f => f.Id).Distinct().Order())
            {
                var piece = Gta6VehicleFarBody.Only(all, [.. Faces.Select(f => f.Id == id)]);
                if (id >= 0)
                    colours.used[id] = colours.colours.First(c => c.Id == id).Paint.Material;
                yield return id < 0 ? piece : piece with { ColourId = id, Layer = "" };
            }
        }
    }

    int Nearest(Vector3 lab) => colours.MinBy(c => Away(lab, c.Lab, c.Paint)).Id;

    Vector3 LabOf(int id) => colours.First(c => c.Id == id).Lab;

    // What a part's map shows at a point of its surface (linear light), how much of it is drawn there, and the surface it stands for.
    readonly record struct Look(Vector3 Position, Vector3 Colour, float Alpha, float Area);

    // Points spread over a triangle, as shares along its two edges from its first corner: one every so many metres.
    static IEnumerable<Vector2> Points(float longest, float every, int most)
    {
        int steps = Math.Clamp((int)MathF.Ceiling(longest / every), 1, most);
        for (int i = 0; i < steps; i++)
            for (int j = 0; j < steps - i; j++)
            {
                yield return new Vector2(i + 1 / 3f, j + 1 / 3f) / steps;
                if (j < steps - i - 1)
                    yield return new Vector2(i + 2 / 3f, j + 2 / 3f) / steps;
            }
    }

    // The part's surface as its map colours it.
    static List<Look> Looks(Gta6VehiclePart part, Gta6VehicleTextures textures)
    {
        bool clear = part.Plain == Gta6PlainColours.DecalMap;
        var (bgra, width, height) = clear ? textures.Decals ?? default : (textures.Bgra, textures.Width, textures.Height);
        var looks = new List<Look>();
        for (int f = 0; f + 2 < part.Indices.Length; f += 3)
        {
            var (a, b, c) = (part.Indices[f], part.Indices[f + 1], part.Indices[f + 2]);
            Vector3 origin = part.Positions[a], ab = part.Positions[b] - origin, ac = part.Positions[c] - origin;
            Vector2 uv = part.TexCoords[a], u = part.TexCoords[b] - uv, v = part.TexCoords[c] - uv;
            float longest = MathF.Max(ab.Length(), MathF.Max(ac.Length(), (ac - ab).Length()));
            var points = Points(longest, Fine, 64).ToList();
            float area = Vector3.Cross(ab, ac).Length() / 2 / points.Count;
            // (The texels about each point, not one alone: a scratch or a screw is no colour.)
            var spread = new Vector2(width, height) * MathF.Sqrt(MathF.Abs(u.X * v.Y - u.Y * v.X) / 2 / points.Count) / 2;
            foreach (var at in points)
            {
                var middle = (uv + u * at.X + v * at.Y) * new Vector2(width, height);
                var sum = Vector3.Zero;
                float weight = 0;
                foreach (var off in Around)
                {
                    int x = Math.Clamp((int)(middle.X + off.X * spread.X), 0, width - 1), y = Math.Clamp((int)(middle.Y + off.Y * spread.Y), 0, height - 1);
                    int p = (y * width + x) * 4;
                    float alpha = clear ? bgra[p + 3] / 255f : 1;
                    sum += new Vector3(Linear[bgra[p + 2]], Linear[bgra[p + 1]], Linear[bgra[p]]) * alpha;
                    weight += alpha;
                }
                looks.Add(new(origin + ab * at.X + ac * at.Y, weight > 0 ? sum / weight : sum, weight / Around.Length, area));
            }
        }
        return looks;
    }

    static readonly Vector2[] Around = [new(0, 0), new(-0.5f, -0.5f), new(0.5f, -0.5f), new(-0.5f, 0.5f), new(0.5f, 0.5f)];

    static readonly float[] Linear = [.. Enumerable.Range(0, 256).Select(i => ToLinear(i / 255f))];

    static float ToLinear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);

    static Vector3 Shown(Vector3 linear)
    {
        static float One(float value) => value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
        return new(One(linear.X), One(linear.Y), One(linear.Z));
    }

    static float Away(Vector3 lab, Vector3 paintLab, Gta6VehiclePaint paint) => Vector3.Distance(lab, paintLab) + (paint.Usual ? 0 : OtherFinish);

    // CIE L*a*b* (D65), in which distances are about as different as they look.
    static Vector3 Lab(Vector3 srgb)
    {
        static float Curve(float t) => t > 0.008856f ? MathF.Cbrt(t) : 7.787f * t + 16 / 116f;
        var (r, g, b) = (ToLinear(srgb.X), ToLinear(srgb.Y), ToLinear(srgb.Z));
        float x = Curve((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f), y = Curve(0.2126f * r + 0.7152f * g + 0.0722f * b),
            z = Curve((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f);
        return new(116 * y - 16, 500 * (x - y), 200 * (y - z));
    }
}
