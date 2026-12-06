using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using OpenSix.Core.Formats.Meta;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// One strand colour of the hair colour database (<c>rage::crsmHairStrandColorDatabase</c>): four colours (sRGB, 0–1)
/// from a strand's root to its tip, and a Bézier curve (<c>ColorBezierPoints</c>, x along the strand, y along the four
/// colours) that says where each is reached; bleached hair keeps a dark first colour for its roots alone, ombré hair
/// turns at its tips.
/// </summary>
public sealed class Gta6HairColour
{
    const int CurveSamples = 64;
    readonly float[] curve;

    public string Name { get; }
    /// <summary>The four colours, root first (sRGB, 0–1).</summary>
    public IReadOnlyList<Vector3> Colours { get; }
    /// <summary>The Bézier curve's control points, in segments of four sharing their ends.</summary>
    public IReadOnlyList<Vector2> CurvePoints { get; }

    public Gta6HairColour(string name, IReadOnlyList<Vector3> colours, IReadOnlyList<Vector2> curvePoints)
    {
        if (colours.Count == 0)
            throw new ArgumentException("A hair colour needs at least one colour.", nameof(colours));
        Name = name;
        Colours = colours;
        CurvePoints = curvePoints;
        curve = Sample(curvePoints);
    }

    /// <summary>The colour at a point along a strand, 0 at its root and 1 at its tip.</summary>
    public Vector3 At(float along)
    {
        float position = curve[Math.Clamp((int)MathF.Round(Math.Clamp(along, 0, 1) * (CurveSamples - 1)), 0, CurveSamples - 1)];
        float scaled = Math.Clamp(position, 0, 1) * (Colours.Count - 1);
        int index = Math.Min((int)scaled, Colours.Count - 2);
        return index < 0 ? Colours[0] : Vector3.Lerp(Colours[index], Colours[index + 1], scaled - index);
    }

    // The curve as y at evenly spaced x: the control points make cubic segments (0-3, 3-6, ...); the padding the database
    // fills its ten points with, (1, 1), adds nothing. Without a curve the colours run evenly from root to tip.
    static float[] Sample(IReadOnlyList<Vector2> points)
    {
        var table = new float[CurveSamples];
        var path = new List<Vector2>();
        for (int start = 0; start + 3 < points.Count; start += 3)
        {
            var (a, b, c, d) = (points[start], points[start + 1], points[start + 2], points[start + 3]);
            if (start > 0 && a == d && b == d && c == d)
                break;
            for (int step = start == 0 ? 0 : 1; step <= 32; step++)
            {
                float s = step / 32f, r = 1 - s;
                path.Add(r * r * r * a + 3 * r * r * s * b + 3 * r * s * s * c + s * s * s * d);
            }
        }
        for (int i = 0; i < CurveSamples; i++)
        {
            float x = i / (CurveSamples - 1f);
            if (path.Count < 2)
            {
                table[i] = x;
                continue;
            }
            // The first crossing of x along the path (the curve need not be a function of x everywhere).
            float y = path[^1].Y;
            for (int k = 1; k < path.Count; k++)
            {
                var (from, to) = (path[k - 1], path[k]);
                if ((from.X <= x && x <= to.X) || (to.X <= x && x <= from.X))
                {
                    y = Math.Abs(to.X - from.X) < 1e-6f ? to.Y : from.Y + (to.Y - from.Y) * (x - from.X) / (to.X - from.X);
                    break;
                }
            }
            table[i] = y;
        }
        return table;
    }
}

/// <summary>
/// GTA VI's hair colours (<c>packs/base/secondary_motion/material_databases</c>): the strand colour database
/// (<c>hair_color_database.rbf</c>, 484 colours such as <c>Brown_Dark_000</c>) and its presets
/// (<c>hair_color_presets_database.rbf</c>), each naming four colours for a groom's four kinds of strands (as the
/// material presets name <c>Beard_MidGloss</c>, <c>Beard_Flyaways_MidGloss</c>, <c>Beard_BabyHair_MidGloss</c> ...).
/// Groom kits and the outfits' groom colour kits pick presets by the joaat of their name.
/// </summary>
public sealed class Gta6HairColours
{
    /// <summary>The colour slots of a preset, one per kind of strand; the first is the main hair.</summary>
    public const int Slots = 4;

    public const string ColourDatabasePath = "packs/base/secondary_motion/material_databases/hair_color_database";
    public const string PresetDatabasePath = "packs/base/secondary_motion/material_databases/hair_color_presets_database";

    readonly Dictionary<uint, Gta6HairColour> colours = [];
    readonly Dictionary<uint, string[]> presets = [];

    public int ColourCount => colours.Count;
    public int PresetCount => presets.Count;

    /// <summary>Reads the two databases (GTA VI RBF files).</summary>
    public static Gta6HairColours Read(byte[] colourDatabase, byte[] presetDatabase)
    {
        var result = new Gta6HairColours();
        foreach (var item in Items(colourDatabase, "Colors"))
        {
            string name = Name(item);
            var list = new List<Vector3>();
            for (int i = 0; item.Element($"Color{i}") is { } colour; i++)
                list.Add(new Vector3(Float(colour, "x"), Float(colour, "y"), Float(colour, "z")));
            // An unused last colour is black (Dark_Root_White_Tip_000 has white tips).
            while (list.Count > 1 && list[^1] == Vector3.Zero)
                list.RemoveAt(list.Count - 1);
            if (list.Count == 0)
                continue;
            var points = (item.Element("ColorBezierPoints")?.Value ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('\t', ' ')).Where(pair => pair.Length >= 2)
                .Select(pair => new Vector2(ParseFloat(pair[0]), ParseFloat(pair[1]))).ToList();
            result.colours.TryAdd(GtaHash.Joaat(name), new Gta6HairColour(name, list, points));
        }
        foreach (var item in Items(presetDatabase, "Presets"))
        {
            string[] slots = [.. (item.Element("Colors")?.Elements("Item") ?? []).Select(slot => slot.Value.Trim()).Where(slot => slot.Length > 0)];
            if (slots.Length > 0)
                result.presets.TryAdd(GtaHash.Joaat(Name(item)), slots);
        }
        return result;
    }

    /// <summary>A colour by the joaat of its name.</summary>
    public Gta6HairColour? Colour(uint name) => colours.GetValueOrDefault(name);

    /// <summary>
    /// The colours of a preset's four slots, by the joaat of the preset's name; a colour's name stands for a preset of that
    /// colour alone. Null when neither is known.
    /// </summary>
    public Gta6HairColour[]? Preset(uint name)
    {
        if (presets.TryGetValue(name, out var slots))
        {
            var found = slots.Select(slot => colours.GetValueOrDefault(GtaHash.Joaat(slot))).ToArray();
            if (found.FirstOrDefault(colour => colour != null) is { } first)
                return [.. Enumerable.Range(0, Slots).Select(i => (i < found.Length ? found[i] : null) ?? found[0] ?? first)];
        }
        return colours.TryGetValue(name, out var single) ? [.. Enumerable.Repeat(single, Slots)] : null;
    }

    static IEnumerable<XElement> Items(byte[] database, string list)
    {
        var root = XDocument.Parse(RbfFile.ToXml(database)).Root ?? throw new InvalidDataException("The hair database has no root.");
        return root.Element(list)?.Elements("Item") ?? throw new InvalidDataException($"The hair database has no {list}.");
    }

    static string Name(XElement item) => item.Element("UniqueName")?.Value.Trim() is { Length: > 0 } name ? name : item.Attribute("key")?.Value ?? "";

    static float Float(XElement element, string attribute) => ParseFloat(element.Attribute(attribute)?.Value ?? "0");

    static float ParseFloat(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? value : 0;

    // ------------------------------------------------------------------ strand texture

    /// <summary>Width and height of <see cref="Bake"/>'s texture.</summary>
    public const int TextureWidth = 256, TextureHeight = 64;
    // How bright a strand is at its root, under the hair over it, against its tip.
    const float RootShade = 0.72f;

    /// <summary>
    /// The texture hair cards (<see cref="Gta6HairSetup.ToCards"/>) are drawn with: four bands across (u), one per preset
    /// slot, each a run of single strands of slightly different brightness; down the texture (v) a strand from root (0) to
    /// tip (1) in its colour, shaded darker towards the root as the hair under other hair is. Returns BGRA bytes.
    /// </summary>
    public static byte[] Bake(IReadOnlyList<Gta6HairColour> slots)
    {
        if (slots.Count == 0)
            throw new ArgumentException("No hair colours to bake.", nameof(slots));
        var pixels = new byte[TextureWidth * TextureHeight * 4];
        int band = TextureWidth / Slots;
        for (int x = 0; x < TextureWidth; x++)
        {
            var colour = slots[Math.Min(x / band, slots.Count - 1)];
            // Each column a strand: its brightness and where along it the colour turns vary a little.
            uint seed = Hash((uint)x);
            float brightness = 0.78f + 0.4f * (seed & 0xFFFF) / 65535f;
            float shift = ((seed >> 16) & 0xFF) / 255f * 0.12f - 0.06f;
            for (int y = 0; y < TextureHeight; y++)
            {
                float along = (y + 0.5f) / TextureHeight;
                float shade = RootShade + (1 - RootShade) * SmoothStep(0, 0.7f, along);
                var rgb = colour.At(along + shift) * (brightness * shade) * 255;
                int at = (y * TextureWidth + x) * 4;
                pixels[at] = (byte)Math.Clamp(rgb.Z, 0, 255);
                pixels[at + 1] = (byte)Math.Clamp(rgb.Y, 0, 255);
                pixels[at + 2] = (byte)Math.Clamp(rgb.X, 0, 255);
                pixels[at + 3] = 255;
            }
        }
        return pixels;
    }

    static float SmoothStep(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static uint Hash(uint value)
    {
        value ^= value >> 16;
        value *= 0x7FEB352D;
        value ^= value >> 15;
        value *= 0x846CA68B;
        value ^= value >> 16;
        return value;
    }
}
