using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The colours GTA V's tint palettes give a drawable's vertices. A tinted shader names a palette texture: a row per tint an
/// object can be placed with, whose column is the blue byte of the vertex's colour.
/// </summary>
/// <param name="tint">The row used; 0 is the default, and what a palette without that row gives.</param>
sealed class Gta6ObjectTints(Drawable source, Func<string, Texture?> find, int tint = 0)
{
    public const int White = 0xFFFFFF;
    // A geometry with more colours than this gets the average of its vertices'.
    const int MostColours = 8;
    const int FirstColour = 4, SecondColour = 5;

    static readonly uint PaletteSampler = GtaHash.Joaat("TintPaletteSampler");
    // Trees keep the wind in their first colour and the palette's column in the second.
    static readonly HashSet<uint> SecondColourShaders = [.. new[] { "trees_tnt", "trees_normal_spec_tnt", "trees_normal_diffspec_tnt" }.Select(GtaHash.Joaat)];

    readonly Dictionary<string, int[]?> palettes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Palettes that weren't found; their geometries stay untinted.</summary>
    public SortedSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The most rows a palette read so far has.</summary>
    int Rows { get; set; }

    /// <summary>The tints that colour the drawable differently from every one before them, the default first.</summary>
    public static IReadOnlyList<int> Distinct(Drawable source, Func<string, Texture?> find)
    {
        var geometries = source.Lods.SelectMany(lod => lod).ToList();
        var tints = new List<int>();
        var looks = new List<List<int[]?>>();
        int rows = 1;
        for (int tint = 0; tint < rows; tint++)
        {
            var palettes = new Gta6ObjectTints(source, find, tint);
            var look = geometries.Select(palettes.Of).ToList();
            rows = palettes.Rows;
            if (looks.Any(other => other.Zip(look).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second))))
                continue;
            looks.Add(look);
            tints.Add(tint);
        }
        return tints;
    }

    /// <summary>A colour (0xRRGGBB) for each of the geometry's vertices, or null when it isn't tinted.</summary>
    public int[]? Of(DrawableGeometry geometry)
    {
        var shader = source.Shaders[geometry.ShaderIndex];
        int at = geometry.OffsetOf(SecondColourShaders.Contains(shader.NameHash) ? SecondColour : FirstColour);
        if (at < 0 || !shader.Textures.TryGetValue(PaletteSampler, out var name) || string.IsNullOrEmpty(name) || Palette(name) is not { } palette)
            return null;
        var colours = Enumerable.Range(0, geometry.VertexCount)
            .Select(vertex => palette[geometry.Vertices[vertex * geometry.Stride + at + 2] * palette.Length / 256]).ToArray();
        if (colours.Distinct().Count() <= MostColours)
            return colours;
        int Average(int shift) => (int)Math.Round(colours.Average(colour => colour >> shift & 0xFF)) << shift;
        return [.. Enumerable.Repeat(Average(16) | Average(8) | Average(0), colours.Length)];
    }

    // A palette's row for the tint.
    int[]? Palette(string name)
    {
        if (palettes.TryGetValue(name, out var known))
            return known;
        int[]? row = null;
        if (find(name) is { } texture)
        {
            var pixels = BcDecoder.DecodeToBgra(texture);
            int first = tint < texture.Height ? tint * texture.Width : 0;
            row = [.. Enumerable.Range(first, texture.Width).Select(i => pixels[i * 4] | pixels[i * 4 + 1] << 8 | pixels[i * 4 + 2] << 16)];
            Rows = Math.Max(Rows, texture.Height);
        }
        else
            Missing.Add(name);
        return palettes[name] = row;
    }
}
