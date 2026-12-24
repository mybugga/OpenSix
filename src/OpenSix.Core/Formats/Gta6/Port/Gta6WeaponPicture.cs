using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>A picture's size and the box its weapon fills, outline included (pixels, both ends inside it).</summary>
public sealed record Gta6WeaponPictureFrame(int Width, int Height, int Left, int Top, int Right, int Bottom)
{
    /// <summary>The frame of a picture the game has: its size and the box of what is nearly opaque in it, which its shadow isn't.</summary>
    public static Gta6WeaponPictureFrame Of(ReadOnlySpan<byte> bgra, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (bgra[(y * width + x) * 4 + 3] > 200)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        return right < 0 ? new(width, height, 0, 0, width - 1, height - 1) : new(width, height, left, top, right, bottom);
    }
}

/// <summary>
/// The pictures of a ported weapon in the weapon wheel, drawn from its model as the game's own are: from its right side,
/// the muzzle to the right (an upright one, as a bat is modelled, laid down with its top to the right), in flat colours
/// without small detail, a black outline around it and black lines where one part
/// stands before another, a pale edge on top and a pink one below, and a soft violet shadow. The game's guns are dark blue
/// greys: dark metal is lifted to their tone, parts of a colour to that of their wood, and lighter ones keep their own. The picture of a weapon that can't be chosen
/// is the same in greys, and that of the weapon in hand (at the top of the screen) faces left and has no shadow.
/// </summary>
internal static class Gta6WeaponPicture
{
    /// <summary>Samples along each side of a pixel.</summary>
    const int Samples = 4;
    /// <summary>The outline's width, and how far the light and the pink edge reach in, in pixels.</summary>
    const float Outline = 3.4f, Edge = 1.75f;
    /// <summary>The least room left between the outline and the picture's upper and lower side, in pixels.</summary>
    const float Margin = 2;
    /// <summary>The usual brightness of the game's guns and of the coloured parts they have, and that of the lightest weapon.</summary>
    const float GunTone = 0.245f, ColouredTone = 0.4f, LightestTone = 0.7f;
    /// <summary>How many times taller than long a weapon is that stands upright in its model.</summary>
    const float Upright = 1.5f;
    /// <summary>How far behind (metres) a surface next to another is for a line, or a light edge, between them.</summary>
    const float LineDepth = 0.0025f, LedgeDepth = 0.002f;
    const float Nothing = float.PositiveInfinity;
    static readonly Vector3 Cool = new(1, 0.96f, 1.1f), LightEdge = new(0.95f, 0.93f, 0.8f), PinkEdge = new(0.86f, 0.56f, 0.84f), Ledge = new(0.8f, 0.78f, 0.74f);
    static readonly Vector3 Luminance = new(0.3f, 0.59f, 0.11f), ShadowColour = new Vector3(5, 2, 11) / 255;
    /// <summary>The greys the game's grey pictures have for a brightness of its coloured ones (measured on three guns).</summary>
    static readonly (float From, float To)[] Greys = [(0, 66), (28, 86), (60, 96), (95, 102), (140, 111), (215, 123), (255, 127)];

    /// <summary>The weapon <paramref name="source"/> (<see cref="Gta6WeaponModels.Gather"/>) in <paramref name="frame"/>, in colour and in grey (BGRA).</summary>
    /// <param name="inHand">As the picture of the weapon in hand: facing left, against the frame's right side, without a shadow.</param>
    public static (byte[] Colour, byte[] Grey) Draw(Drawable source, IReadOnlyList<Gta6WeaponModels.Surface> surfaces, Gta6WeaponPictureFrame frame, bool inHand)
    {
        int width = frame.Width * Samples, height = frame.Height * Samples;
        var view = Look(source, surfaces, inHand ? frame with { Left = frame.Width - 1 - frame.Right, Right = frame.Width - 1 - frame.Left } : frame, inHand ? 0 : 0.5f);
        var solid = view.Depth.Select(depth => depth < Nothing).ToArray();
        if (!solid.Contains(true))
            throw new InvalidDataException("The model shows nothing from its side.");
        var colour = Lit(view, solid, width, height);

        // The lines and edges, each laid softly over the colour.
        int line = Samples / 2, edge = (int)(Edge * Samples);
        Lay(Marks((x, y) => Behind(x - line, y, x, y, LineDepth) || Behind(x + line, y, x, y, LineDepth) || Behind(x, y - line, x, y, LineDepth) || Behind(x, y + line, x, y, LineDepth)),
            Vector3.Zero, 0.85f, 1.6f);
        Lay(Marks((_, _) => false, above: edge), LightEdge, 0.92f);
        Lay(Marks((_, _) => false, above: -edge), PinkEdge, 0.8f);
        Lay(Marks((x, y) => Behind(x, y - edge / 2, x, y, LedgeDepth)), Ledge, 0.55f);

        var ring = Grown(solid, width, height, Outline * Samples);
        return Finished(colour, solid, ring, frame, inHand);

        // Whether the surface at (x0, y0) lies behind the one at (x, y); the background is no surface.
        bool Behind(int x0, int y0, int x, int y, float by) =>
            (uint)x0 < (uint)width && (uint)y0 < (uint)height && view.Depth[y0 * width + x0] is < Nothing and var other && other - view.Depth[y * width + x] > by;

        // The solid samples `marked`, or (with `above`) those with none solid that far above them (below, when negative).
        float[] Marks(Func<int, int, bool> marked, int above = 0)
        {
            var marks = new float[width * height];
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                    if (solid[y * width + x] && (above == 0 ? marked(x, y) : (uint)(y - above) >= (uint)height || !solid[(y - above) * width + x]))
                        marks[y * width + x] = 1;
            });
            return marks;
        }

        void Lay(float[] marks, Vector3 with, float strength, float gain = 1)
        {
            Blur(marks, width, height, 0.25f * Samples);
            for (int i = 0; i < marks.Length; i++)
                if (marks[i] > 0)
                    colour[i] = Vector3.Lerp(colour[i], with, Math.Min(marks[i] * gain, 1) * strength);
        }
    }

    sealed record View(float[] Depth, Vector3[] Normals, Vector3[] Colours);

    // What is seen of the model from its right (-Y, its muzzle at +X), scaled to the length of the frame's box inside the outline
    // (less, when it would be too tall for the picture), at `across` of the room left beside it and at the box's height.
    static View Look(Drawable source, IReadOnlyList<Gta6WeaponModels.Surface> surfaces, Gta6WeaponPictureFrame frame, float across)
    {
        int width = frame.Width * Samples, height = frame.Height * Samples;
        var view = new View(new float[width * height], new Vector3[width * height], new Vector3[width * height]);
        Array.Fill(view.Depth, Nothing);
        var shapes = source.Lods[0].Select(geometry => (Geometry: geometry, Positions: geometry.Positions())).ToList();
        var used = shapes.SelectMany(shape => shape.Geometry.Indices.Select(index => shape.Positions[index])).ToList();
        if (used.Count == 0)
            return view;
        var (low, high) = (used.Aggregate(Vector3.Min), used.Aggregate(Vector3.Max));
        bool upright = high.Z - low.Z > Upright * (high.X - low.X);
        if (upright)
            (low, high) = (new(low.Z, low.Y, -high.X), new(high.Z, high.Y, -low.X));
        float roomX = frame.Right - frame.Left + 1 - 2 * Outline, roomY = frame.Height - 2 * (Outline + Margin);
        float scale = Math.Min(roomX / Math.Max(high.X - low.X, 1e-4f), roomY / Math.Max(high.Z - low.Z, 1e-4f));
        float tall = (high.Z - low.Z) * scale, left = frame.Left + Outline + (roomX - (high.X - low.X) * scale) * across;
        float top = Math.Clamp((frame.Top + frame.Bottom + 1 - tall) / 2, Outline + Margin, Outline + Margin + Math.Max(roomY - tall, 0));
        var textures = surfaces.Select(surface => surface.Diffuse == null ? null : Gta6WeaponModels.Painted(surface.Diffuse, surface.Palette)).ToList();
        foreach (var (geometry, positions) in shapes)
        {
            var normals = geometry.Normals();
            var coordinates = geometry.TexCoords();
            var pixels = textures[geometry.ShaderIndex];
            var texture = surfaces[geometry.ShaderIndex].Diffuse;
            var points = positions.Select(Laid).Select(at => new Vector3(((at.X - low.X) * scale + left) * Samples, ((high.Z - at.Z) * scale + top) * Samples, at.Y)).ToArray();
            for (int i = 0; i + 2 < geometry.Indices.Length; i += 3)
            {
                int a = geometry.Indices[i], b = geometry.Indices[i + 1], c = geometry.Indices[i + 2];
                Vector3 p = points[a], ab = points[b] - p, ac = points[c] - p;
                float area = ab.X * ac.Y - ac.X * ab.Y;
                if (Math.Abs(area) < 1e-9f)
                    continue;
                var (first, last) = (Vector3.Min(p, Vector3.Min(points[b], points[c])), Vector3.Max(p, Vector3.Max(points[b], points[c])));
                for (int y = Math.Max((int)first.Y, 0); y <= Math.Min((int)last.Y, height - 1); y++)
                    for (int x = Math.Max((int)first.X, 0); x <= Math.Min((int)last.X, width - 1); x++)
                    {
                        float dx = x + 0.5f - p.X, dy = y + 0.5f - p.Y, u = (dx * ac.Y - dy * ac.X) / area, v = (dy * ab.X - dx * ab.Y) / area;
                        float depth = p.Z + u * ab.Z + v * ac.Z;
                        int at = y * width + x;
                        if (u < 0 || v < 0 || u + v > 1 || depth >= view.Depth[at])
                            continue;
                        view.Depth[at] = depth;
                        view.Normals[at] = normals == null ? -Vector3.UnitY : Laid(normals[a] + u * (normals[b] - normals[a]) + v * (normals[c] - normals[a]));
                        view.Colours[at] = new Vector3(GunTone);
                        if (pixels == null || texture == null || coordinates == null)
                            continue;
                        var on = coordinates[a] + u * (coordinates[b] - coordinates[a]) + v * (coordinates[c] - coordinates[a]);
                        int texel = (Wrapped(on.Y, texture.Height) * texture.Width + Wrapped(on.X, texture.Width)) * 4;
                        view.Colours[at] = new Vector3(pixels[texel + 2], pixels[texel + 1], pixels[texel]) / 255;
                    }
            }
        }
        return view;

        Vector3 Laid(Vector3 at) => upright ? new(at.Z, at.Y, -at.X) : at;
        static int Wrapped(float coordinate, int size) => float.IsFinite(coordinate) ? Math.Clamp((int)((coordinate - MathF.Floor(coordinate)) * size), 0, size - 1) : 0;
    }

    // The colours without their small detail, at the brightness of the game's pictures, in light from above.
    static Vector3[] Lit(View view, bool[] solid, int width, int height)
    {
        var colours = Smoothed(view.Colours, solid, width, height, 0.6f * Samples);
        var normals = Smoothed([.. view.Normals.Select(normal => normal.LengthSquared() > 1e-9f ? Vector3.Normalize(normal) : -Vector3.UnitY)], solid, width, height, 0.35f * Samples);
        var tones = colours.Select(colour => (Level: Vector3.Dot(colour, Luminance), Coloured: ColouredOf(colour))).ToArray();
        var (greyLevel, greyTone) = Usual(coloured: false, GunTone);
        var (colouredLevel, colouredTone) = Usual(coloured: true, ColouredTone);
        for (int i = 0; i < solid.Length; i++)
        {
            if (!solid[i])
                continue;
            var colour = colours[i];
            var (level, coloured) = tones[i];
            // Greys take the pictures' cool tint, a colour stays itself.
            var tint = Vector3.Lerp(Cool, colour / Math.Max(level, 0.02f), coloured);
            float brightness = float.Lerp(Brightness(level, greyLevel, greyTone), Brightness(level, colouredLevel, colouredTone), coloured * Math.Clamp(level / 0.08f - 0.5f, 0, 1));
            float up = normals[i].Z, front = -normals[i].Y;
            float light = 0.74f + 0.95f * Math.Max(up, 0) - 0.45f * Math.Max(-up, 0) + 0.3f * front;
            colours[i] = Vector3.Clamp(tint * brightness * light, Vector3.Zero, Vector3.One);
        }
        return colours;

        // The usual brightness of the parts that have a colour, or of the others, and the one they are drawn at.
        (float Level, float Tone) Usual(bool coloured, float darkest)
        {
            var levels = Enumerable.Range(0, solid.Length).Where(i => solid[i] && tones[i].Coloured > 0.5f == coloured).Select(i => tones[i].Level).ToArray();
            Array.Sort(levels);
            float level = levels.Length == 0 ? darkest : Math.Max(levels[levels.Length / 2], 0.02f);
            return (level, Math.Clamp(level, darkest, LightestTone));
        }

        static float Brightness(float level, float usual, float tone) =>
            Math.Clamp(tone * MathF.Pow(Math.Max(level, 0.004f) / usual, 0.62f), 0.1f, Math.Max(0.6f, tone * 1.3f));

        // How much of a colour it is, 0 for a grey.
        static float ColouredOf(Vector3 colour)
        {
            float most = Math.Max(colour.X, Math.Max(colour.Y, colour.Z)), least = Math.Min(colour.X, Math.Min(colour.Y, colour.Z));
            return Math.Clamp(((most - least) / Math.Max(most, 1e-3f) - 0.12f) / 0.35f, 0, 1);
        }
    }

    // The samples brought down to pixels, with the outline and the shadow: in colour and in grey, BGRA with straight alpha.
    static (byte[] Colour, byte[] Grey) Finished(Vector3[] colour, bool[] solid, bool[] ring, Gta6WeaponPictureFrame frame, bool inHand)
    {
        int width = frame.Width, height = frame.Height;
        var body = new Vector3[width * height];
        var cover = new float[width * height];
        for (int y = 0; y < height * Samples; y++)
            for (int x = 0; x < width * Samples; x++)
            {
                int from = y * width * Samples + x, to = y / Samples * width + x / Samples;
                if (solid[from])
                    body[to] += colour[from] / (Samples * Samples);
                if (ring[from])
                    cover[to] += 1f / (Samples * Samples);
            }
        var shade = (float[])cover.Clone();
        Blur(shade, width, height, 5);
        byte[] coloured = new byte[body.Length * 4], grey = new byte[body.Length * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int from = y * width + x, to = (y * width + (inHand ? width - 1 - x : x)) * 4;
                float shadow = inHand || y < 7 || x < 1 ? 0 : shade[(y - 7) * width + x - 1] * (1 - cover[from]);
                Put(coloured, to, body[from], ShadowColour, shadow * 0.6f);
                Put(grey, to, new Vector3(Grey(Vector3.Dot(body[from], Luminance) / Math.Max(cover[from], 1e-6f)) * cover[from]), Vector3.Zero, shadow * 0.28f);

                void Put(byte[] pixels, int at, Vector3 light, Vector3 dark, float behind)
                {
                    float alpha = cover[from] + behind;
                    var straight = Vector3.Clamp((light + dark * behind) / Math.Max(alpha, 1e-6f), Vector3.Zero, Vector3.One) * 255;
                    (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)MathF.Round(straight.Z), (byte)MathF.Round(straight.Y), (byte)MathF.Round(straight.X),
                        (byte)MathF.Round(Math.Min(alpha, 1) * 255));
                }
            }
        return (coloured, grey);
    }

    static float Grey(float brightness)
    {
        float level = Math.Clamp(brightness, 0, 1) * 255;
        int i = Math.Max(Array.FindIndex(Greys, grey => grey.From >= level), 1);
        var (before, after) = (Greys[i - 1], Greys[i]);
        return (before.To + (after.To - before.To) * (level - before.From) / (after.From - before.From)) / 255;
    }

    // The samples within `radius` of a solid one.
    static bool[] Grown(bool[] solid, int width, int height, float radius)
    {
        var grown = new bool[solid.Length];
        int reach = (int)radius;
        var ways = Enumerable.Range(-reach, 2 * reach + 1).Select(dy => (Down: dy, Across: (int)MathF.Sqrt(radius * radius - dy * dy))).ToArray();
        Parallel.For(0, height, y =>
        {
            foreach (var (down, across) in ways)
            {
                if ((uint)(y + down) >= (uint)height)
                    continue;
                int last = -1;
                for (int x = 0; x < width; x++)
                    if (solid[(y + down) * width + x])
                    {
                        for (int at = Math.Max(last + 1, x - across); at <= Math.Min(x + across, width - 1); at++)
                            grown[y * width + at] = true;
                        last = Math.Min(x + across, width - 1);
                    }
            }
        });
        return grown;
    }

    // `values` blurred over the solid samples only, so nothing of the background comes in.
    static Vector3[] Smoothed(Vector3[] values, bool[] solid, int width, int height, float sigma)
    {
        var weights = solid.Select(sample => sample ? 1f : 0f).ToArray();
        Blur(weights, width, height, sigma);
        var result = new Vector3[values.Length];
        for (int channel = 0; channel < 3; channel++)
        {
            var plane = new float[values.Length];
            for (int i = 0; i < plane.Length; i++)
                plane[i] = solid[i] ? values[i][channel] : 0;
            Blur(plane, width, height, sigma);
            for (int i = 0; i < plane.Length; i++)
                if (solid[i])
                    result[i][channel] = plane[i] / weights[i];
        }
        return result;
    }

    // A Gaussian blur, in place.
    static void Blur(float[] plane, int width, int height, float sigma)
    {
        int reach = (int)MathF.Ceiling(sigma * 3);
        var weights = Enumerable.Range(0, reach + 1).Select(i => MathF.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        float sum = weights[0] + 2 * weights.Skip(1).Sum();
        var across = new float[plane.Length];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float value = plane[y * width + x] * weights[0];
                for (int i = 1; i <= reach; i++)
                    value += weights[i] * ((x >= i ? plane[y * width + x - i] : 0) + (x + i < width ? plane[y * width + x + i] : 0));
                across[y * width + x] = value / sum;
            }
        });
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float value = across[y * width + x] * weights[0];
                for (int i = 1; i <= reach; i++)
                    value += weights[i] * ((y >= i ? across[(y - i) * width + x] : 0) + (y + i < height ? across[(y + i) * width + x] : 0));
                plane[y * width + x] = value / sum;
            }
        });
    }
}
