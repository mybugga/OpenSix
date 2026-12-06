using System.Windows.Media;

namespace OpenSix.App.Viewers;

/// <summary>
/// Surface colors for collision geometry, chosen from the material's name the way OpenIV's collision viewer tints
/// grass green, stone grey, wood brown and so on. The game's materials table has no colors, so the palette goes by
/// keywords in the name; unnamed materials fall back to a stable color per ID.
/// </summary>
static class CollisionMaterialPalette
{
    static readonly (string Keyword, Color Color)[] Keywords =
    [
        ("GRASS", Color.FromRgb(0x36, 0xD8, 0x2C)),
        ("BUSHES", Color.FromRgb(0x1C, 0x8C, 0x24)),
        ("LEAVES", Color.FromRgb(0x24, 0xA0, 0x2C)),
        ("TREE", Color.FromRgb(0x6E, 0x4A, 0x1E)),
        ("MOSS", Color.FromRgb(0x4C, 0x9C, 0x3A)),
        ("HAY", Color.FromRgb(0xD8, 0xC2, 0x5C)),
        ("WOOD", Color.FromRgb(0x9C, 0x6A, 0x34)),
        ("PLANK", Color.FromRgb(0x9C, 0x6A, 0x34)),
        ("SAND", Color.FromRgb(0xD8, 0xC0, 0x84)),
        ("DIRT", Color.FromRgb(0x8C, 0x6C, 0x44)),
        ("MUD", Color.FromRgb(0x6C, 0x52, 0x34)),
        ("SOIL", Color.FromRgb(0x7C, 0x5C, 0x3A)),
        ("GRAVEL", Color.FromRgb(0xA0, 0x98, 0x8C)),
        ("CLAY", Color.FromRgb(0xB0, 0x74, 0x4C)),
        ("SNOW", Color.FromRgb(0xF0, 0xF4, 0xF8)),
        ("ICE", Color.FromRgb(0xC8, 0xE8, 0xF4)),
        ("WATER", Color.FromRgb(0x3C, 0x7C, 0xD8)),
        ("GLASS", Color.FromRgb(0xA8, 0xD8, 0xE8)),
        ("METAL", Color.FromRgb(0x8C, 0x9C, 0xAC)),
        ("STEEL", Color.FromRgb(0x8C, 0x9C, 0xAC)),
        ("ALUMIN", Color.FromRgb(0xB4, 0xBC, 0xC4)),
        ("TARMAC", Color.FromRgb(0x5C, 0x5C, 0x60)),
        ("ROCK", Color.FromRgb(0x8C, 0x84, 0x7C)),
        ("STONE", Color.FromRgb(0x9C, 0x96, 0x8C)),
        ("CONCRETE", Color.FromRgb(0xA8, 0xA8, 0xA4)),
        ("PAVING", Color.FromRgb(0xB4, 0xB0, 0xA8)),
        ("BRICK", Color.FromRgb(0xA8, 0x5C, 0x44)),
        ("MARBLE", Color.FromRgb(0xE0, 0xDC, 0xD4)),
        ("TILE", Color.FromRgb(0xC8, 0xC4, 0xBC)),
        ("PLASTER", Color.FromRgb(0xD8, 0xD0, 0xC0)),
        ("ROOF", Color.FromRgb(0xC8, 0x8C, 0x2C)),
        ("PLASTIC", Color.FromRgb(0xE8, 0xD8, 0x3C)),
        ("RUBBER", Color.FromRgb(0x3C, 0x3C, 0x3C)),
        ("CARPET", Color.FromRgb(0x8C, 0x3C, 0x48)),
        ("FABRIC", Color.FromRgb(0xA0, 0x60, 0x80)),
        ("CLOTH", Color.FromRgb(0xA0, 0x60, 0x80)),
        ("LINOLEUM", Color.FromRgb(0xC0, 0xB4, 0x8C)),
        ("CARDBOARD", Color.FromRgb(0xC4, 0x9C, 0x64)),
        ("PAPER", Color.FromRgb(0xF0, 0xEC, 0xE0)),
        ("PED", Color.FromRgb(0xE8, 0xB0, 0x90)),
        ("CAR", Color.FromRgb(0xD0, 0x40, 0x40)),
    ];

    public static Func<byte, Color> For(Func<byte, string?>? materialName) => id =>
    {
        if (materialName?.Invoke(id) is { Length: > 0 } name)
            foreach (var (keyword, color) in Keywords)
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    return color;
        // A fixed pseudo-random hue per ID keeps unknown surfaces distinguishable between files.
        double hue = (id * 0.618034) % 1;
        return FromHsv(hue, 0.45, 0.85);
    };

    static Color FromHsv(double hue, double saturation, double value)
    {
        double h = hue * 6, c = value * saturation, x = c * (1 - Math.Abs(h % 2 - 1)), m = value - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
