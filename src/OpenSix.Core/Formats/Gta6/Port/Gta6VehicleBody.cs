using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A part of a GTA V vehicle as <c>Tools/Blender/export_vehicle.py</c> writes it: one mesh object's triangles of one
/// material, in the vehicle's space, moving with one bone.
/// </summary>
public sealed record Gta6VehiclePart(string Bone, string Object, string Material, string Shader, string Layer,
    Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int[] Indices, string? Kind = null)
{
    public const string Paint = "paint", Glass = "glass", Light = "light", Trim = "trim", Textured = "textured", Lens = "lens", Decal = "decal",
        Tiled = "tiled";

    /// <summary>
    /// What the part is drawn as: body paint, glass, lights, or anything else (trim); "textured" when the export baked its
    /// look into the model's colour map (its texture coordinates are the map's), "decal" when it baked it, alpha and all,
    /// into the model's decal map (a see-through badge, decal or cutout: see export_vehicle.py), "tiled" when it kept its
    /// repeating colour map and its own coordinates over it (see <see cref="Gta6VehicleTile"/>).
    /// </summary>
    public string Category
    {
        get
        {
            if (Kind is { Length: > 0 })
                return Kind;
            string shader = Shader.ToLowerInvariant();
            if (shader.StartsWith("vehicle_paint", StringComparison.Ordinal) || Layer is "PRIMARY" or "SECONDARY")
                return Paint;
            if (shader.Contains("glass", StringComparison.Ordinal))
                return Glass;
            if (shader.Contains("lightsemissive", StringComparison.Ordinal))
                return Light;
            return Trim;
        }
    }

    /// <summary>
    /// The livery a "decal" part draws (export_vehicle.py's name of it): the part is the painted faces again, GTA V's livery
    /// (vehicle_paint3's second colour map, blended by its alpha over the paint) baked into the decal map.
    /// </summary>
    public string? Livery { get; init; }

    /// <summary>Whether the part is a livery over the paint (see <see cref="Livery"/>).</summary>
    public bool IsLivery => Livery != null && Category == Decal;

    /// <summary>Which of the model's maps gives the part plain colours, one a triangle, where the body can't draw the map (see <see cref="Gta6VehicleColours"/>).</summary>
    public Gta6PlainColours Plain { get; init; }

    /// <summary>
    /// What the part was before it took plain colours or trim for want of a shader with colour maps: it keeps that kind's
    /// model of the body (see <see cref="Gta6VehicleBody.HomePart"/>), as the close body has it there.
    /// </summary>
    public string? PlainOf { get; init; }

    /// <summary>The material ID of the part's plain colour; -1 for none.</summary>
    public int ColourId { get; init; } = -1;

    /// <summary>The colour of the glass of a lens the port made for a lamp (see <see cref="Gta6VehicleLampLenses"/>); clear for the model's own, which take the donor's.</summary>
    internal Gta6VehicleLampLenses.Look Tint { get; init; }

    /// <summary>Whether a part of an emissive shader is a lamp that never lights here (see <see cref="Gta6VehicleBody.UnlitMirrorLamps"/>).</summary>
    public bool Unlit { get; init; }

    /// <summary>Reads the parts export_vehicle.py wrote to <paramref name="stem"/>.json and .bin.</summary>
    public static IReadOnlyList<Gta6VehiclePart> Load(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var blob = File.ReadAllBytes(stem + ".bin");
        var parts = new List<Gta6VehiclePart>();
        foreach (var part in json.RootElement.GetProperty("parts").EnumerateArray())
        {
            int vertices = part.GetProperty("vertices").GetInt32(), indices = part.GetProperty("indices").GetInt32();
            int at = part.GetProperty("at").GetInt32();
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var uvs = new Vector2[vertices];
            for (int v = 0; v < vertices; v++)
            {
                int vertexAt = at + v * 32;
                float F(int i) => BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(vertexAt + i * 4));
                positions[v] = new Vector3(F(0), F(1), F(2));
                normals[v] = new Vector3(F(3), F(4), F(5));
                uvs[v] = new Vector2(F(6), F(7));
            }
            var triangles = new int[indices];
            for (int i = 0; i < indices; i++)
                triangles[i] = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(at + vertices * 32 + i * 4));
            string shader = part.GetProperty("shader").GetString()!;
            string? category = part.TryGetProperty("category", out var kind) ? kind.GetString() : null;
            // GTA V's lamp lens shader (vehicle_lights.sps, a see-through lens over the lamp) is glass: the export bakes it
            // as an opaque textured part, and the S500's tail lamp lenses (vehicle_generic_glasswindows2) covered their red
            // lamps in grey (2026-12-15). As glass on a lamp's bone it is drawn as that lamp's lens.
            if (shader.Equals("vehicle_lights.sps", StringComparison.OrdinalIgnoreCase) && category == Textured)
                category = Glass;
            parts.Add(new Gta6VehiclePart(part.GetProperty("bone").GetString()!, part.GetProperty("object").GetString()!,
                part.GetProperty("material").GetString()!, shader, part.GetProperty("layer").GetString()!,
                positions, normals, uvs, triangles, category)
            {
                Livery = part.TryGetProperty("livery", out var livery) ? livery.GetString() : null,
            });
        }
        return parts;
    }

    /// <summary>The colour map export_vehicle.py baked (<c>&lt;stem&gt;_atlas.bgra</c>: u32 width, u32 height, BGRA rows), if any.</summary>
    public static (byte[] Bgra, int Width, int Height)? LoadAtlas(string stem) => LoadMap(stem + "_atlas.bgra");

    /// <summary>The spec map export_vehicle.py baked (<c>&lt;stem&gt;_spec.bgra</c>, as the colour map), if any.</summary>
    public static (byte[] Bgra, int Width, int Height)? LoadSpec(string stem) => LoadMap(stem + "_spec.bgra");

    /// <summary>The decals' map export_vehicle.py baked (<c>&lt;stem&gt;_decals.bgra</c>, as the colour map, its alpha kept), if any.</summary>
    public static (byte[] Bgra, int Width, int Height)? LoadDecals(string stem) => LoadMap(stem + "_decals.bgra");

    static (byte[] Bgra, int Width, int Height)? LoadMap(string path)
    {
        if (!File.Exists(path))
            return null;
        var data = File.ReadAllBytes(path);
        int width = BinaryPrimitives.ReadInt32LittleEndian(data), height = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        return (data[8..], width, height);
    }
}

/// <summary>
/// The model's own textures for its "textured" parts: the baked colour map, embedded in the body with a flat normal map and
/// the baked spec map (<see cref="SpecBgra"/>, else a plain one), under names of the model's own (<paramref name="Name"/>_atlas ...).
/// </summary>
public sealed record Gta6VehicleTextures(string Name, byte[] Bgra, int Width, int Height, int Skip = 0)
{
    // One box for this and its copies (made with a different Skip), so the map is encoded once.
    readonly Texture?[] atlas = new Texture?[1];
    readonly Texture?[] specMap = new Texture?[1];

    /// <summary>
    /// The spec map (BGRA rows from the top: R metalness, G roughness, B 1, as GTA VI's textured vehicle program reads
    /// it), in the colour map's layout at <see cref="SpecWidth"/> x <see cref="SpecHeight"/>; null for an export from
    /// before 2026-12-15 (the engine's default map stays).
    /// </summary>
    public byte[]? SpecBgra { get; init; }
    public int SpecWidth { get; init; }
    public int SpecHeight { get; init; }

    /// <summary>
    /// A model's textures from its export (<c>&lt;stem&gt;_atlas.bgra</c>, <c>_spec.bgra</c> and <c>_decals.bgra</c>), null
    /// without a colour map.
    /// </summary>
    public static Gta6VehicleTextures? Load(string name, string stem)
    {
        if (Gta6VehiclePart.LoadAtlas(stem) is not var (bgra, width, height))
            return null;
        var spec = Gta6VehiclePart.LoadSpec(stem);
        return new Gta6VehicleTextures(name, bgra, width, height)
        {
            SpecBgra = spec?.Bgra, SpecWidth = spec?.Width ?? 0, SpecHeight = spec?.Height ?? 0,
            Decals = Gta6VehiclePart.LoadDecals(stem),
            Tiles = Gta6VehicleTile.Load(stem),
        };
    }

    /// <summary>The model's repeating materials (export_vehicle.py's "tiles"), each drawn with a shader of its own.</summary>
    public IReadOnlyList<Gta6VehicleTile> Tiles { get; init; } = [];

    /// <summary>A repeating material's colour map (see <see cref="Gta6VehicleTile.Colour"/>), without the <see cref="Skip"/> largest levels.</summary>
    internal Texture TileColour(int index) => Skipped(Tiles[index].Colour($"{Name.ToLowerInvariant()}_tile{index}"), Skip);

    /// <summary>A repeating material's spec map: its look all over, 4 pixels square.</summary>
    internal Texture TileSpec(int index) => Tiles[index].Spec($"{Name.ToLowerInvariant()}_tile{index}_s");

    /// <summary>The spec map, block compressed with its mips, without its <see cref="Skip"/> largest levels; null without one.</summary>
    internal Texture? SpecMap()
    {
        if (SpecBgra == null || SpecWidth <= 0 || SpecHeight <= 0)
            return null;
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(SpecWidth, SpecHeight)) - 1);
        return Skipped(specMap[0] ??= Imaging.TextureEncoder.Encode(Name.ToLowerInvariant() + "_atlas_s", SpecWidth, SpecHeight, SpecBgra, TextureFormat.DXT1, levels), Skip);
    }

    readonly Texture?[] decalMap = new Texture?[1];

    /// <summary>The decals' map (see <see cref="Gta6VehiclePart.LoadDecals"/>), if the model has see-through decals.</summary>
    public (byte[] Bgra, int Width, int Height)? Decals { get; init; }

    /// <summary>
    /// The decals' map, BC3 (DXT5) with its mips: DXT1 keeps one bit of alpha, and the decals' edges and lettering (the AMG
    /// One's "AMG" on its grille, a few pixels high) need their soft edges. Null without decals.
    /// </summary>
    internal Texture? DecalMap()
    {
        if (Decals is not var (bgra, width, height))
            return null;
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(width, height)) - 1);
        return Skipped(decalMap[0] ??= Imaging.TextureEncoder.Encode(Name.ToLowerInvariant() + "_decals", width, height, bgra, TextureFormat.DXT5, levels), Skip);
    }

    /// <summary>
    /// The colour map, block compressed with its mips (encoded once for every body it goes into), without its
    /// <see cref="Skip"/> largest levels (the far bodies take a smaller one).
    /// </summary>
    internal Texture Atlas()
    {
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(Width, Height)) - 1);
        return Skipped(atlas[0] ??= Imaging.TextureEncoder.Encode(Name.ToLowerInvariant() + "_atlas", Width, Height, Bgra, TextureFormat.DXT1, levels), Skip);
    }

    // A texture without its `skip` largest levels.
    internal static Texture Skipped(Texture full, int skip)
    {
        skip = Math.Clamp(skip, 0, full.Levels - 1);
        if (skip == 0)
            return full;
        int width = Math.Max(1, full.Width >> skip), height = Math.Max(1, full.Height >> skip);
        return new Texture
        {
            Name = full.Name, Width = width, Height = height, Levels = full.Levels - skip, Format = full.Format,
            Stride = Texture.ComputeStride(full.Format, width), Data = full.Data[full.GetLevelOffset(skip)..],
        };
    }

    readonly Gta6VehicleGlow?[] glow = new Gta6VehicleGlow?[1];
    readonly Texture?[] glowMap = new Texture?[1];

    /// <summary>
    /// Where the model's glowing parts are in the colour map (made once, from the first parts given, before the map is
    /// encoded: it may copy swatches into free cells of <see cref="Bgra"/>, so glowing faces get swatches of their own).
    /// </summary>
    internal Gta6VehicleGlow Glow(IReadOnlyList<Gta6VehiclePart> parts) => glow[0] ??= Gta6VehicleGlow.Make(this, parts);

    /// <summary>
    /// The emissive map: the colour map where the glowing parts are, black elsewhere, at half the colour map's size (and
    /// without its <see cref="Skip"/> largest levels); null when nothing glows.
    /// </summary>
    internal Texture? GlowMap()
    {
        if (glow[0] is not { Bgra: { } full })
            return null;
        if (glowMap[0] == null)
        {
            int width = Math.Max(1, Width / 2), height = Math.Max(1, Height / 2);
            var half = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int sum = 0;
                        for (int dy = 0; dy < 2; dy++)
                            for (int dx = 0; dx < 2; dx++)
                                sum += full[((Math.Min(Height - 1, y * 2 + dy) * Width) + Math.Min(Width - 1, x * 2 + dx)) * 4 + c];
                        half[(y * width + x) * 4 + c] = (byte)((sum + 2) / 4);
                    }
            int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(width, height)) - 1);
            glowMap[0] = Imaging.TextureEncoder.Encode(Name.ToLowerInvariant() + "_glow_e", width, height, half, TextureFormat.DXT1, levels);
        }
        return Skipped(glowMap[0]!, Skip);
    }
}

/// <summary>
/// A repeating material of the model (export_vehicle.py's "tiles", 2026-12-15): its own colour map (BGRA rows from the top,
/// <see cref="Width"/> x <see cref="Height"/>), embedded repeated <see cref="Repeat"/> times each way (the tiled parts'
/// texture coordinates are over that), the swatch of the colour map its parts fall back on when the donor has no shader or
/// geometry to spare for it, and its look (GTA VI spec map: metalness, roughness).
/// </summary>
public sealed record Gta6VehicleTile(string Material, byte[] Bgra, int Width, int Height, int Repeat, Vector2 Swatch, float Metalness, float Roughness)
{
    readonly Texture?[] colour = new Texture?[1];
    readonly Texture?[] spec = new Texture?[1];

    /// <summary>The tiles export_vehicle.py listed in <c>&lt;stem&gt;.json</c>, with their maps (none for an older export).</summary>
    public static IReadOnlyList<Gta6VehicleTile> Load(string stem)
    {
        if (!File.Exists(stem + ".json"))
            return [];
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        if (!json.RootElement.TryGetProperty("tiles", out var list) || list.ValueKind != JsonValueKind.Array)
            return [];
        var tiles = new List<Gta6VehicleTile>();
        foreach (var tile in list.EnumerateArray())
        {
            string path = Path.Combine(Path.GetDirectoryName(stem)!, tile.GetProperty("file").GetString()!);
            if (!File.Exists(path))
                continue;
            var data = File.ReadAllBytes(path);
            int width = BinaryPrimitives.ReadInt32LittleEndian(data), height = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            var swatch = tile.GetProperty("swatch");
            tiles.Add(new Gta6VehicleTile(tile.GetProperty("material").GetString()!, data[8..], width, height, tile.GetProperty("repeat").GetInt32(),
                new Vector2(swatch[0].GetSingle(), swatch[1].GetSingle()), tile.GetProperty("metalness").GetSingle(), tile.GetProperty("roughness").GetSingle()));
        }
        return tiles;
    }

    /// <summary>The colour map repeated <see cref="Repeat"/> times each way, block compressed with its mips (made once).</summary>
    internal Texture Colour(string name)
    {
        if (colour[0] != null)
            return colour[0]!;
        int width = Width * Repeat, height = Height * Repeat;
        var bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < Repeat; x++)
                Array.Copy(Bgra, (y % Height) * Width * 4, bgra, (y * width + x * Width) * 4, Width * 4);
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(width, height)) - 1);
        return colour[0] = Imaging.TextureEncoder.Encode(name, width, height, bgra, TextureFormat.DXT1, levels);
    }

    /// <summary>Its look as a GTA VI spec map (R metalness, G roughness, B 1), 4 pixels square.</summary>
    internal Texture Spec(string name)
    {
        if (spec[0] != null)
            return spec[0]!;
        var bgra = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++)
            (bgra[i * 4], bgra[i * 4 + 1], bgra[i * 4 + 2], bgra[i * 4 + 3]) =
                (255, (byte)Math.Clamp(Roughness * 255 + 0.5f, 0, 255), (byte)Math.Clamp(Metalness * 255 + 0.5f, 0, 255), 255);
        return spec[0] = Imaging.TextureEncoder.Encode(name, 4, 4, bgra, TextureFormat.A8R8G8B8, 1);
    }

    /// <summary>
    /// A tiled part with each triangle's texture coordinates moved by whole repeats to lie about 0 (the texture repeats, so
    /// that changes nothing drawn): the textured program reads them as 16-bit numbers of 1/8192, -4 to 4, and the export's
    /// reach into the hundreds. A vertex of triangles moved differently is split. How many triangles still reach past
    /// 3.99 (clamped) is counted in <paramref name="over"/>.
    /// </summary>
    public static Gta6VehiclePart Wrap(Gta6VehiclePart part, ref int over)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var map = new Dictionary<(int, Vector2), int>();
        var indices = new int[part.Indices.Length];
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            Vector2 a = part.TexCoords[part.Indices[t]], b = part.TexCoords[part.Indices[t + 1]], c = part.TexCoords[part.Indices[t + 2]];
            var low = Vector2.Min(a, Vector2.Min(b, c));
            var high = Vector2.Max(a, Vector2.Max(b, c));
            var shift = new Vector2(MathF.Floor((low.X + high.X) / 2), MathF.Floor((low.Y + high.Y) / 2));
            if (Vector2.Max(Vector2.Abs(low - shift), Vector2.Abs(high - shift)) is var reach && MathF.Max(reach.X, reach.Y) > 3.99f)
                over++;
            for (int k = 0; k < 3; k++)
            {
                int vertex = part.Indices[t + k];
                var uv = part.TexCoords[vertex] - shift;
                if (!map.TryGetValue((vertex, shift), out int n))
                {
                    map[(vertex, shift)] = n = positions.Count;
                    positions.Add(part.Positions[vertex]);
                    normals.Add(part.Normals[vertex]);
                    uvs.Add(uv);
                }
                indices[t + k] = n;
            }
        }
        return part with { Positions = [.. positions], Normals = [.. normals], TexCoords = [.. uvs], Indices = indices };
    }
}

/// <summary>
/// The model's glowing parts among its textured ones (GTA V's emissive shaders: vehicle_lightsemissive off the lamps,
/// vehicle_dash_emissive, vehicle_emissive_opaque...): an emissive map for the textured shader, lit where they are in the
/// colour map, and texture coordinates of their own for faces that shared a flat colour's swatch with unlit ones.
/// </summary>
/// <remarks>
/// GTA VI's textured vehicle program 5A693BBE takes an emissive map (EmissiveTex) and the game's own cars light screens
/// with it: the zorrusso's dash display (its shaders 8 and 11) names the same texture as its colour and its emissive map.
/// The export bakes a flat-coloured face into a 32-pixel swatch it shares with every face of that colour (glowing or not),
/// so a glowing face whose swatch an unlit face uses too gets a copy of the swatch in a free cell of the map.
/// </remarks>
internal sealed class Gta6VehicleGlow
{
    const int Cell = 32;

    /// <summary>The emissive map at the colour map's size (BGRA rows from the top), null when nothing glows.</summary>
    public byte[]? Bgra { get; private init; }
    /// <summary>A glowing face's swatch (its corners' texture coordinates) -> the copy of its own.</summary>
    public IReadOnlyDictionary<Vector2, Vector2> Swatches { get; private init; } = new Dictionary<Vector2, Vector2>();
    public int Shared { get; private init; }
    public int Unplaced { get; private init; }

    /// <summary>
    /// Whether a GTA V part glows all the time: its shader is one of the emissive ones, and it is no switched lamp (one
    /// whose bone or object is a head, tail, brake, reversing, fog or extra light, an indicator or a siren). Such a lamp
    /// the donor has no light for stays unlit: lit always, sierra25's tail and reversing lights (left as textured parts,
    /// the Contender's tail lights coming with its tailgate) shone as if braking and reversing in daylight. Nor one marked
    /// <see cref="Gta6VehiclePart.Unlit"/> (a mirror's repeater).
    /// </summary>
    public static bool Glows(Gta6VehiclePart part) => part.Shader.Contains("emissive", StringComparison.OrdinalIgnoreCase) && !part.Unlit
        && !SwitchedLamps.Any(lamp => part.Bone.StartsWith(lamp, StringComparison.OrdinalIgnoreCase) || part.Object.StartsWith(lamp, StringComparison.OrdinalIgnoreCase));

    static readonly string[] SwitchedLamps = ["headlight", "taillight", "indicat", "brakelight", "reversinglight", "foglight", "extralight", "siren"];

    /// <summary>The part with its glowing faces on their own swatches.</summary>
    public Gta6VehiclePart Apply(Gta6VehiclePart part) => Swatches.Count == 0 || !Glows(part) || !part.TexCoords.Any(Swatches.ContainsKey) ? part
        : part with { TexCoords = [.. part.TexCoords.Select(uv => Swatches.TryGetValue(uv, out var own) ? own : uv)] };

    public static Gta6VehicleGlow Make(Gta6VehicleTextures textures, IReadOnlyList<Gta6VehiclePart> parts)
    {
        var textured = parts.Where(p => p.Category == Gta6VehiclePart.Textured).ToList();
        var glowing = textured.Where(Glows).ToList();
        if (glowing.Count == 0)
            return new Gta6VehicleGlow();
        int width = textures.Width, height = textures.Height;
        var atlas = textures.Bgra;
        var glow = new byte[width * height * 4];
        for (int i = 3; i < glow.Length; i += 4)
            glow[i] = 255;
        var occupied = new HashSet<(int, int)>();
        void Occupy(Vector2 low, Vector2 high)
        {
            for (int cy = Math.Max(0, (int)MathF.Floor(low.Y / Cell)); cy <= Math.Min((height - 1) / Cell, (int)MathF.Ceiling(high.Y / Cell) - 1); cy++)
                for (int cx = Math.Max(0, (int)MathF.Floor(low.X / Cell)); cx <= Math.Min((width - 1) / Cell, (int)MathF.Ceiling(high.X / Cell) - 1); cx++)
                    occupied.Add((cx, cy));
        }
        void Copy(byte[] from, int fromX, int fromY, byte[] to, int toX, int toY, int w, int h)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = fromX + x, sy = fromY + y, tx = toX + x, ty = toY + y;
                    if (sx >= 0 && sy >= 0 && sx < width && sy < height && tx >= 0 && ty >= 0 && tx < width && ty < height)
                        Array.Copy(from, (sy * width + sx) * 4, to, (ty * width + tx) * 4, 4);
                }
        }
        // A cell of a map of another size (the spec map, half the colour map's), given in colour map pixels.
        void CopyScaled(byte[] map, int mapWidth, int mapHeight, int fromX, int fromY, int toX, int toY)
        {
            int Scale(int value, int full, int scaled) => (int)((long)value * scaled / full);
            int w = Math.Max(1, Scale(Cell, width, mapWidth)), h = Math.Max(1, Scale(Cell, height, mapHeight));
            int sx0 = Scale(fromX, width, mapWidth), sy0 = Scale(fromY, height, mapHeight), tx0 = Scale(toX, width, mapWidth), ty0 = Scale(toY, height, mapHeight);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = sx0 + x, sy = sy0 + y, tx = tx0 + x, ty = ty0 + y;
                    if (sx >= 0 && sy >= 0 && sx < mapWidth && sy < mapHeight && tx >= 0 && ty >= 0 && tx < mapWidth && ty < mapHeight)
                        Array.Copy(map, (sy * mapWidth + sx) * 4, map, (ty * mapWidth + tx) * 4, 4);
                }
        }
        // Swatches (faces whose corners share one point) and whether only glowing faces use each; the islands of patterned
        // faces, glowing ones lit in the emissive map (a pixel past their edges too, for the mip levels).
        var size = new Vector2(width, height);
        var onlyGlowing = new Dictionary<Vector2, bool>();
        var glowingPoints = new HashSet<Vector2>();
        foreach (var part in textured)
        {
            bool glows = Glows(part);
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector2 a = part.TexCoords[part.Indices[t]], b = part.TexCoords[part.Indices[t + 1]], c = part.TexCoords[part.Indices[t + 2]];
                if (a == b && b == c)
                {
                    onlyGlowing[a] = onlyGlowing.GetValueOrDefault(a, true) && glows;
                    if (glows)
                        glowingPoints.Add(a);
                    Occupy(a * size - new Vector2(Cell / 2), a * size + new Vector2(Cell / 2));
                    continue;
                }
                Vector2 pa = a * size, pb = b * size, pc = c * size;
                var low = Vector2.Min(pa, Vector2.Min(pb, pc));
                var high = Vector2.Max(pa, Vector2.Max(pb, pc));
                // Blender's bake spreads an island 16 pixels past its edges.
                Occupy(low - new Vector2(16), high + new Vector2(16));
                if (!glows)
                    continue;
                float area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pc.X - pa.X) * (pb.Y - pa.Y);
                if (MathF.Abs(area) < 1e-6f)
                    continue;
                // Signed distance of a point from each edge (positive inside), in pixels.
                float Edge(Vector2 p, Vector2 from, Vector2 to)
                {
                    var d = to - from;
                    float length = d.Length();
                    return length < 1e-6f ? 0 : MathF.Sign(area) * (d.X * (p.Y - from.Y) - d.Y * (p.X - from.X)) / length;
                }
                for (int y = Math.Max(0, (int)low.Y - 2); y <= Math.Min(height - 1, (int)high.Y + 2); y++)
                    for (int x = Math.Max(0, (int)low.X - 2); x <= Math.Min(width - 1, (int)high.X + 2); x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        if (Edge(p, pa, pb) >= -1.5f && Edge(p, pb, pc) >= -1.5f && Edge(p, pc, pa) >= -1.5f)
                            Array.Copy(atlas, (y * width + x) * 4, glow, (y * width + x) * 4, 4);
                    }
            }
        }
        // Glowing swatches: lit where they are when only glowing faces use them, else copied (colour and glow) to a free
        // cell, the top of the map first (the export keeps its top sixteenth for swatches and fills it from the bottom up).
        var free = new Queue<(int X, int Y)>();
        for (int cy = 0; cy < height / Cell; cy++)
            for (int cx = 0; cx < width / Cell; cx++)
                if (!occupied.Contains((cx, cy)))
                    free.Enqueue((cx, cy));
        var swatches = new Dictionary<Vector2, Vector2>();
        int shared = 0, unplaced = 0;
        foreach (var (point, only) in onlyGlowing.Where(s => glowingPoints.Contains(s.Key)).OrderBy(s => s.Key.Y).ThenBy(s => s.Key.X))
        {
            int x0 = (int)MathF.Round(point.X * width - Cell / 2f), y0 = (int)MathF.Round(point.Y * height - Cell / 2f);
            if (only)
            {
                Copy(atlas, x0, y0, glow, x0, y0, Cell, Cell);
                continue;
            }
            shared++;
            if (!free.TryDequeue(out var cell))
            {
                unplaced++;
                continue;
            }
            Copy(atlas, x0, y0, atlas, cell.X * Cell, cell.Y * Cell, Cell, Cell);
            Copy(atlas, x0, y0, glow, cell.X * Cell, cell.Y * Cell, Cell, Cell);
            // The spec map's swatch with it (else the copy would take the matte background's look).
            if (textures.SpecBgra is { } spec && textures.SpecWidth > 0 && textures.SpecHeight > 0)
                CopyScaled(spec, textures.SpecWidth, textures.SpecHeight, x0, y0, cell.X * Cell, cell.Y * Cell);
            swatches[point] = new Vector2((cell.X * Cell + Cell / 2f) / width, (cell.Y * Cell + Cell / 2f) / height);
        }
        return new Gta6VehicleGlow
        {
            Bgra = glow, Swatches = swatches, Shared = shared, Unplaced = unplaced,
        };
    }
}

/// <summary>
/// A built body: its resource, how much it draws, its notes, where its lamp bones were to go (see
/// <see cref="Gta6VehicleBody.LampTargets"/>), for the port's other bodies to put theirs at the same places, and how far
/// each lamp bone moved (with its hinge or plate too), for the vehicle's light table (see
/// <see cref="Gta6VehicleRegistry.MoveLights"/>).
/// </summary>
public sealed record Gta6VehicleBodyResult(byte[] Data, ulong Flags, int Vertices, int Triangles, IReadOnlyList<string> Notes,
    IReadOnlyDictionary<string, Vector3>? LampTargets = null, IReadOnlyDictionary<string, Vector3>? LampMoves = null,
    IReadOnlyDictionary<string, int>? BreakableParts = null, IReadOnlyDictionary<string, int>? RoleParts = null, IReadOnlySet<uint>? LampPrograms = null);

/// <summary>
/// Puts a GTA V vehicle's body into a GTA VI vehicle body resource (a donor's <c>&lt;name&gt;.zft</c>, <c>_hi</c> or
/// <c>_mid</c>): every level of detail of the donor gets the parts, each vertex moving with the donor's bone of the same
/// name (GTA VI vehicles keep GTA V's bone names), drawn with the donor's shader for its kind (paint, glass, lights,
/// trim). The donor's skeleton, shaders, textures and everything but its geometry stay.
/// </summary>
/// <remarks>
/// A vehicle body's models address the skeleton directly: a model whose bone count is the skeleton's has blend indices that
/// are bone indices, and a bit mask of the bones it uses at +28. Geometries are given another shader only when they share
/// that shader's vertex layout (the stream header lists the streams in the shader's input order).
/// </remarks>
public static partial class Gta6VehicleBody
{
    const int MaxVertices = 60000;
    // A meshlet keeps its first triangle in 16 bits: a geometry of more triangles drew wrong ones past it.
    const int MaxTriangles = 65535;
    const float NoLimit = 9998;
    const bool OwnRims = false;
    const long ChunkSize = 0x10000;

    // Every vertex of the given donor geometries that has the element in slot: its place and its value (bytes).
    static List<(Vector3 Position, byte[] Value)> DonorValues(Gta6Resource resource, IEnumerable<Slot> slots, int slot)
    {
        var result = new List<(Vector3, byte[])>();
        foreach (var donor in slots)
        {
            if (donor.Layout.Find(slot) is not { Stride: > 0 } element)
                continue;
            long vertexBuffer = resource.PointerAt(donor.Offset + 0x08);
            var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            int offset = declared.First(e => e.Slot == slot).Offset;
            var positions = donor.Template.Positions();
            for (int v = 0; v < positions.Length; v++)
                result.Add((positions[v], data.AsSpan(offset + v * element.Stride, element.Stride).ToArray()));
        }
        return result;
    }

    /// <summary>
    /// The material ID (vertex slot 24) a donor body gives its body shell: the commonest value of the vertices on its
    /// <c>bodyshell</c> bone drawn with its paint shader's program, on its most detailed level; null when it has none.
    /// </summary>
    /// <remarks>
    /// The body program colours each vertex by its ID from the vehicle's variation table (<c>&lt;vehicle&gt;/f14244fd</c>,
    /// one material per ID, the same for all its bodies): the body panels' IDs take a paint colour, which the spawn sets
    /// (pmp700: shell 00, bonnet 01, front bumper 02, rear bumper 03, roof 04, boot 05, doors 3B-40, all 0x26400A11), others
    /// fixed materials (39, 5E and 78 chrome, 0x42725904; 23 the cabin's; 09 0xBA1BC026 or 0x5015ED7C). The model's PRIMARY
    /// paint once took the commonest ID of the paint shader's geometries, whatever that shader carried most: zorrusso's and
    /// granger3600lx's paint shader (1) carries their shells' 09, a fixed material, so the AMG One's and the V 250's bodies
    /// took no paint colour, and the far bodies, one shader for everything, the cabin's (pmp700's 23). The shell's ID is the
    /// main paint's on every donor seen (pmp700, zorrusso and granger3600lx 00, contender 3B, as sierra25 had, carbonrs 06).
    /// A far body puts its shell on other bones (carbonrs's shell votes 7C, a fixed material), so the port takes the ID from
    /// the donor's most detailed body for all of them (2026-12-16).
    /// </remarks>
    public static byte[]? PrimaryPaintMaterial(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton;
        if (skeleton?.Bones.FirstOrDefault(b => b.Name == "bodyshell")?.Index is not int shell)
            return null;
        var records = ShaderRecords(resource, drawable);
        if (!ShaderRoles(template, null, s => s < records.Length && Bucket(resource, records[s]) is 0 or -1).TryGetValue(Gta6VehiclePart.Paint, out int paint))
            return null;
        uint program = template.Shaders[paint].NameHash;
        int level = Enumerable.Range(0, 4).First(l => template.Model.Lods[l].Count > 0);
        var lod = template.Model.Lods[level];
        var offsets = resource.PointerArray(resource.PointerAt(drawable + 0x50 + level * 8)).SelectMany(model => resource.PointerArray(model + 0x08)).ToArray();
        var counts = new Dictionary<string, (int Count, byte[] Value)>();
        for (int g = 0; g < lod.Count && g < offsets.Length; g++)
        {
            if (template.Shaders[lod[g].ShaderIndex].NameHash != program)
                continue;
            long vertexBuffer = resource.PointerAt(offsets[g] + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            if (elements.FirstOrDefault(e => e.Slot == MaterialSlot) is not { Stride: > 0 } element)
                continue;
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var bones = VertexBones(lod[g]);
            for (int v = 0; v < bones.Length; v++)
                if (bones[v] == shell)
                {
                    var value = stream.AsSpan(element.Offset + v * element.Stride, element.Stride).ToArray();
                    string key = Convert.ToHexString(value);
                    counts[key] = (counts.GetValueOrDefault(key).Count + 1, value);
                }
        }
        return counts.Count == 0 ? null : counts.Values.MaxBy(c => c.Count).Value;
    }

    /// <summary>
    /// The shader the donor draws each kind of part with, found from the bones its geometries move with (on its most
    /// detailed level, or on <paramref name="level"/>). Body paint and trim only take shaders of the opaque pass
    /// (<paramref name="opaque"/>, when given); no kind takes a shader <paramref name="usable"/> turns down.
    /// </summary>
    public static IReadOnlyDictionary<string, int> ShaderRoles(Gta6Drawable template, List<string>? notes = null, Func<int, bool>? opaque = null, int? level = null,
        Func<int, bool>? usable = null)
    {
        opaque ??= _ => true;
        usable ??= _ => true;
        var skeleton = template.Skeleton ?? throw new InvalidDataException("The donor body has no skeleton.");
        var lod = level is int only ? template.Model.Lods[only] : template.Model.Lods.First(geometries => geometries.Count > 0);
        var scores = new Dictionary<(string Role, int Shader), long>();
        foreach (var geometry in lod)
        {
            var bones = VertexBones(geometry);
            int triangles = geometry.Indices.Length / 3;
            foreach (var group in bones.GroupBy(bone => bone))
            {
                string name = group.Key >= 0 && group.Key < skeleton.Bones.Count ? skeleton.Bones[group.Key].Name.ToLowerInvariant() : "";
                string role = BoneRole(name);
                long share = (long)triangles * group.Count() / Math.Max(1, bones.Length);
                scores[(role, geometry.ShaderIndex)] = scores.GetValueOrDefault((role, geometry.ShaderIndex)) + share;
            }
        }
        int Best(string role, bool solid, params int[] except) => scores.Where(s => s.Key.Role == role && !except.Contains(s.Key.Shader) && usable(s.Key.Shader) && (!solid || opaque(s.Key.Shader)))
            .OrderByDescending(s => s.Value).Select(s => s.Key.Shader).DefaultIfEmpty(-1).First();
        int paint = Best("panel", true);
        int glass = Best("glass", false, paint);
        int trim = Best("body", true, paint, glass);
        int light = Best("light", false, paint, glass, trim);
        int lens = Best("lens", false, paint, glass, trim);
        if (trim < 0)
            trim = Best("interior", true, paint, glass);
        // (A level whose only opaque shader is the paint's, granger3600lx's least detailed: trim takes it too.)
        if (trim < 0)
            trim = paint;
        var roles = new Dictionary<string, int>();
        if (paint >= 0) roles[Gta6VehiclePart.Paint] = paint;
        if (glass >= 0) roles[Gta6VehiclePart.Glass] = glass;
        if (trim >= 0) roles[Gta6VehiclePart.Trim] = trim;
        // (A level with neither a light nor a trim shader of its own, granger3600lx's least detailed, lights with its paint's.)
        if ((light >= 0 ? light : trim >= 0 ? trim : paint) is >= 0 and var lightShader)
            roles[Gta6VehiclePart.Light] = lightShader;
        if (lens >= 0) roles[Gta6VehiclePart.Lens] = lens;
        if (!roles.ContainsKey(Gta6VehiclePart.Paint) && trim >= 0) roles[Gta6VehiclePart.Paint] = trim;
        if (!roles.ContainsKey(Gta6VehiclePart.Glass) && trim >= 0) roles[Gta6VehiclePart.Glass] = trim;
        if (!roles.ContainsKey(Gta6VehiclePart.Lens) && roles.TryGetValue(Gta6VehiclePart.Glass, out int windows)) roles[Gta6VehiclePart.Lens] = windows;
        notes?.Add("Donor shaders: " + string.Join(", ", roles.Select(r => $"{r.Key} {r.Value} ({template.Shaders[r.Value].NameHash:X8})")));
        return roles;
    }

    /// <summary>A shader of the donor's that can draw the textured parts (see <see cref="BestTextured"/>).</summary>
    internal readonly record struct TexturedCandidate(int Shader, uint Program, bool Opaque, bool Dials, int Inside, int Body);

    /// <summary>
    /// The shader for the textured parts, -1 without one: of the opaque pass, not the live dials', of the game's own textured
    /// program (any of them on a far body), then the one that draws most of the cab's inside, then of the body.
    /// </summary>
    internal static int BestTextured(IEnumerable<TexturedCandidate> candidates, bool isFarBody) =>
        candidates.OrderByDescending(c => c.Opaque).ThenBy(c => c.Dials).ThenByDescending(c => isFarBody || c.Program == TexturedProgram).ThenByDescending(c => c.Inside)
            .ThenByDescending(c => c.Body).Select(c => c.Shader).DefaultIfEmpty(-1).First();

    internal readonly record struct LampCandidate(int Shader, uint Program, int Vertices);

    /// <summary>
    /// The shader for a lamp's parts among those the donor draws its bone with, -1 without one: the one that draws most of it.
    /// A middle body takes one of <see cref="LampTexturedProgram"/> only when the close body's lamps have it too
    /// (<paramref name="closeLamps"/>, null for the other bodies): every vehicle seen in game with it in the middle body alone
    /// lost its parts drawn with one of the two textured programs (the Ferrari from 9 m on, by two indicators; the old
    /// flatbed's chassis), every one with it in both bodies or in neither was whole (2026-12-24).
    /// </summary>
    internal static int BestLamp(IEnumerable<LampCandidate> candidates, IReadOnlySet<uint>? closeLamps) =>
        candidates.Where(c => c.Program != LampTexturedProgram || closeLamps?.Contains(c.Program) != false)
            .OrderByDescending(c => c.Vertices).Select(c => c.Shader).DefaultIfEmpty(-1).First();

    // Whether a record of the lens program tints its glass by the vertices' material ID: 1 at +140 of its values in every
    // record of the red and amber lenses compared, 0 in the clear covers over some of them.
    static bool IsTintedLens(Gta6Resource resource, long record)
    {
        const int Tint = 0x140;
        long values = resource.PointerAt(record + 0x08), pointers = resource.PointerAt(record + 0x10);
        return values >= 0 && pointers - values >= Tint + 4 && BitConverter.UInt32BitsToSingle(resource.U32(values + Tint)) == 1;
    }

    static string BoneRole(string name)
    {
        if (IsWindowBone(name))
            return "glass";
        if (name.Contains("glass", StringComparison.Ordinal))
            return "lens";
        // Every lamp of GTA VI's (drlight, bootlight, platelight... too: with only the five GTA V ones, the zorrusso's front
        // lamp shader lost the vote to its tail light one, and the headlights were drawn as tail lights, 2026-12-15).
        if (IsLampName(name))
            return "light";
        if (name.StartsWith("door_", StringComparison.Ordinal) || name is "bonnet" or "boot")
            return "panel";
        if (name.StartsWith("seat_", StringComparison.Ordinal) || name is "steeringwheel" or "dials")
            return "interior";
        return "body";
    }

    // Glass off the window bones holds every pane of the model (sierra25's "glassy": the windows' clear panes, the
    // window_* parts being only their tint, with every lamp's lens front to back) and the mirrors' glass. Drawn with the
    // window shader (refraction, its own late pass) a few mm over the lamps' chrome, the lamps flickered; drawn all with
    // the lens shader, the windows and mirrors looked gone (2026-12-13). So each connected piece goes by where it is: inside
    // a window's outline it stays window glass, within 15 cm of a lamp it is a lens (the donor's lens shader), anything
    // else (a mirror's glass) is drawn solid as trim.
    static List<Gta6VehiclePart> SortGlass(List<Gta6VehiclePart> parts, List<string> notes)
    {
        // (Not a glowing cabin window: the 747's lit window strips (front_windows, mid_windows, rear_windows, 30 m long)
        // made every cabin window pane over them a lamp lens, drawn solid black, 2026-12-17. No lamp is 3 m long.)
        static bool IsLamp(Gta6VehiclePart part)
        {
            string bone = part.Bone.Split('.')[0].ToLowerInvariant();
            bool windowLight = part.Material.Contains("window", StringComparison.OrdinalIgnoreCase) || part.Object.Contains("window", StringComparison.OrdinalIgnoreCase)
                || part.Positions.Length > 0 && (part.Positions.Aggregate(Vector3.Max) - part.Positions.Aggregate(Vector3.Min)) is var size && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) > 3f;
            return part.Category == Gta6VehiclePart.Light || part.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase) && !windowLight
                || new[] { "headlight", "taillight", "indicator", "brakelight", "reversinglight", "extralight" }.Any(prefix => bone.StartsWith(prefix, StringComparison.Ordinal));
        }
        var windows = parts.Where(p => p.Category == Gta6VehiclePart.Glass && IsWindowBone(p.Bone.Split('.')[0].ToLowerInvariant()) && p.Positions.Length > 0)
            .Select(p => (Low: p.Positions.Aggregate(Vector3.Min) - new Vector3(0.05f), High: p.Positions.Aggregate(Vector3.Max) + new Vector3(0.05f))).ToList();
        const float Near = 0.15f, PaneSize = 0.4f;
        var lamps = new HashSet<(int, int, int)>();
        foreach (var part in parts.Where(IsLamp))
            foreach (var v in part.Positions)
                lamps.Add(((int)MathF.Floor(v.X / Near), (int)MathF.Floor(v.Y / Near), (int)MathF.Floor(v.Z / Near)));
        bool NearLamp(Vector3 v)
        {
            var (x, y, z) = ((int)MathF.Floor(v.X / Near), (int)MathF.Floor(v.Y / Near), (int)MathF.Floor(v.Z / Near));
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (lamps.Contains((x + dx, y + dy, z + dz)))
                            return true;
            return false;
        }

        var result = new List<Gta6VehiclePart>();
        int windowPieces = 0, lensPieces = 0, solidPieces = 0;
        foreach (var part in parts)
        {
            if (part.Category != Gta6VehiclePart.Glass || IsWindowBone(part.Bone.Split('.')[0].ToLowerInvariant()))
            {
                result.Add(part);
                continue;
            }
            var piece = GlassPieces(part);
            int Find(int v) => piece[v];
            var kinds = new Dictionary<int, string>();
            bool mirror = new[] { part.Material, part.Object, part.Bone }.Any(n => n.Contains("mirror", StringComparison.OrdinalIgnoreCase));
            foreach (var group in Enumerable.Range(0, part.Positions.Length).GroupBy(Find))
            {
                var centre = group.Aggregate(Vector3.Zero, (sum, v) => sum + part.Positions[v]) / group.Count();
                var size = group.Select(v => part.Positions[v]).Aggregate(Vector3.Max) - group.Select(v => part.Positions[v]).Aggregate(Vector3.Min);
                // A lens lies mostly over its lamp; a pane longer than PaneSize that doesn't is a window of its own (the
                // V-Class's quarter windows, 1.3 m long, touched its tail lamps at one end and were drawn as red lenses,
                // 2026-12-16).
                bool overLamp = group.Count(v => NearLamp(part.Positions[v])) * 2 > group.Count();
                // (Solid only a mirror's glass: the 747's cabin windows, small panes on its fuselage far from any window bone
                // and lamp, were drawn as solid trim, 2026-12-17.)
                kinds[group.Key] = windows.Any(w => centre.X >= w.Low.X && centre.X <= w.High.X && centre.Y >= w.Low.Y && centre.Y <= w.High.Y && centre.Z >= w.Low.Z && centre.Z <= w.High.Z)
                    || !overLamp && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) > PaneSize
                    ? Gta6VehiclePart.Glass : group.Any(v => NearLamp(part.Positions[v])) ? Gta6VehiclePart.Lens
                    : mirror ? Gta6VehiclePart.Trim : Gta6VehiclePart.Glass;
            }
            windowPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Glass);
            lensPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Lens);
            solidPieces += kinds.Values.Count(k => k == Gta6VehiclePart.Trim);
            foreach (string kind in kinds.Values.Distinct())
                if (Triangles(part, t => kinds[Find(part.Indices[t * 3])] == kind) is { Indices.Length: > 0 } kept)
                    result.Add(kept with { Kind = kind });
        }
        if (windowPieces + lensPieces + solidPieces > 0)
            notes.Add($"Glass off the window bones: {windowPieces} pieces kept as window glass, {lensPieces} drawn as lamp lenses, {solidPieces} (mirror glass) as solid trim.");
        return result;
    }

    // A lamp shader's part on a door, outboard of the door's hinge (its bone, at the door's skin), is a lamp on its mirror (a
    // repeater, a puddle lamp), which lights with its lamp in GTA V: glowing all the time (see Gta6VehicleGlow.Glows),
    // kim4's right mirror repeater, its faces on a red patch of its lamp sheet, drew a red line along the housing day and
    // night (2026-12-20). The door cards' lamp-shader strips (sierra25's int_emis), inboard of the hinge, glow on.
    static IReadOnlyList<Gta6VehiclePart> UnlitMirrorLamps(IReadOnlyList<Gta6VehiclePart> parts, IReadOnlyDictionary<string, Vector3>? modelBones)
    {
        bool Mirror(Gta6VehiclePart part) => part.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase) && part.Positions.Length > 0
            && part.Bone.StartsWith("door_", StringComparison.OrdinalIgnoreCase) && modelBones != null && modelBones.TryGetValue(part.Bone.Split('.')[0], out var hinge)
            && MathF.Abs(part.Positions.Average(p => p.X)) > MathF.Abs(hinge.X);
        return parts.Any(Mirror) ? [.. parts.Select(part => Mirror(part) ? part with { Unlit = true } : part)] : parts;
    }

    // A glass part's connected pieces: each vertex's piece (faces joined by corners, seams welded at 0.1 mm).
    static int[] GlassPieces(Gta6VehiclePart part)
    {
        var root = Enumerable.Range(0, part.Positions.Length).ToArray();
        int Find(int v)
        {
            while (root[v] != v)
                v = root[v] = root[root[v]];
            return v;
        }
        void Join(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                root[Math.Max(a, b)] = Math.Min(a, b);
        }
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            Join(part.Indices[t], part.Indices[t + 1]);
            Join(part.Indices[t], part.Indices[t + 2]);
        }
        var welded = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < part.Positions.Length; v++)
        {
            var at = part.Positions[v] * 10000;
            var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
            if (welded.TryGetValue(key, out int other))
                Join(v, other);
            else
                welded[key] = v;
        }
        return [.. Enumerable.Range(0, part.Positions.Length).Select(Find)];
    }

    // A part with only the triangles (by index) kept, on only the vertices they use.
    static Gta6VehiclePart Triangles(Gta6VehiclePart part, Func<int, bool> keep)
    {
        var map = new Dictionary<int, int>();
        var indices = new List<int>();
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            if (!keep(t / 3))
                continue;
            for (int k = 0; k < 3; k++)
            {
                int v = part.Indices[t + k];
                if (!map.TryGetValue(v, out int n))
                    map[v] = n = map.Count;
                indices.Add(n);
            }
        }
        var order = map.OrderBy(e => e.Value).Select(e => e.Key).ToArray();
        return part with
        {
            Positions = [.. order.Select(v => part.Positions[v])],
            Normals = [.. order.Select(v => part.Normals[v])],
            TexCoords = [.. order.Select(v => part.TexCoords[v])],
            Indices = [.. indices],
        };
    }

    // GTA V and GTA VI share only a few bone names (doors, windows, the main lamps); a GTA V model keeps its mirrors,
    // wipers, seats and extra lamps inside generic parts (sierra25: misc_a, misc_b, int, chassis), which all moved with the
    // body: mirrors that never fold or break, wipers that never sweep, lenses that stay when their lamp breaks, extra lamps
    // that never light (audit of 2026-12-13: the model filled 18 of the donor's ~150 bones with geometry). Each connected
    // piece of a part on the body goes to the donor bone whose own geometry encloses it (most of its corners within 4 cm
    // of that bone's vertices; the bone with the least geometry wins a tie), among the bones of a function: mirrors,
    // wipers, seats, sun visors, the steering column and shifter, bumpers, grille, wings, exhaust tips, lamp housings and
    // (for lenses) the lamps' glass, and (for emissive pieces) the lamps, which then draw with the light shader.
    // Not the mirrors' and grille's bones: pieces put on them (mirror_l, mirror_r, grill) didn't draw at all on the
    // Contender, which hides those bones by something other than its part recipes (2026-12-13; still open).
    static readonly string[] FunctionalBones = ["wiper_arm_", "wiper_blade_", "seat_back_", "seat_base_", "sunvisor_", "steeringcolumn", "shifter_head",
        "bumper_f", "bumper_r", "wing_lf", "wing_rf", "exhaust_tip_", "headlightcase_"];
    static readonly string[] LampBones = ["headlight_", "taillight_", "indicator_", "brakelight_", "reversinglight_", "drlight_", "auxlight_",
        "marker_", "bootlight", "interiorlight", "doorlight_", "int_fixlight", "foglight_", "landinglight_"];

    static List<Gta6VehiclePart> AssignByPosition(List<Gta6VehiclePart> parts, Gta6Drawable template, Gta6Skeleton skeleton, List<string> notes)
    {
        const float Cell = 0.04f;
        static (int, int, int) Key(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell), (int)MathF.Floor(v.Z / Cell));
        // Each donor bone's geometry (most detailed level), as occupied cells.
        var cells = new Dictionary<int, HashSet<(int, int, int)>>();
        var counts = new Dictionary<int, int>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
            {
                int bone = bones[v];
                if (bone < 0 || bone >= skeleton.Bones.Count)
                    continue;
                if (!cells.TryGetValue(bone, out var set))
                    cells[bone] = set = [];
                set.Add(Key(positions[v]));
                counts[bone] = counts.GetValueOrDefault(bone) + 1;
            }
        }
        string NameOf(int bone) => skeleton.Bones[bone].Name.ToLowerInvariant();
        bool Is(int bone, string[] families) => families.Any(f => f.EndsWith('_') ? NameOf(bone).StartsWith(f, StringComparison.Ordinal) : NameOf(bone) == f
            || NameOf(bone).StartsWith(f, StringComparison.Ordinal) && !NameOf(bone).EndsWith("_glass", StringComparison.Ordinal));
        var functional = cells.Keys.Where(b => Is(b, FunctionalBones)).ToList();
        List<int> lampGlass = [.. cells.Keys.Where(b => NameOf(b).Contains("glass", StringComparison.Ordinal) && IsLampName(NameOf(b)))];
        var lamps = cells.Keys.Where(b => !NameOf(b).Contains("glass", StringComparison.Ordinal) && IsLampName(NameOf(b))).ToList();
        // The donor's outside lamps the model's own lamps don't take (not the cab's: interior and door lights light when a
        // door opens), for the model's other glowing pieces (the AMG One's day-time light strips "lit_1"/"lit_2" inside its
        // headlights: on the headlight cases they never lit, 2026-12-15).
        var taken = parts.Where(p => p.Category == Gta6VehiclePart.Light).Select(p => p.Bone.Split('.')[0].ToLowerInvariant()).ToHashSet();
        var spare = lamps.Where(b => !taken.Contains(NameOf(b)) && !NameOf(b).StartsWith("interiorlight", StringComparison.Ordinal)
            && !NameOf(b).StartsWith("doorlight", StringComparison.Ordinal) && !NameOf(b).StartsWith("int_", StringComparison.Ordinal)).ToList();
        var points = new Dictionary<int, List<Vector3>>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
                if (bones[v] >= 0 && bones[v] < skeleton.Bones.Count)
                    (points.TryGetValue(bones[v], out var list) ? list : points[bones[v]] = []).Add(positions[v]);
        }
        // The model's own lamps (as placed on the donor's), by the cells their vertices are in: a lens goes on the glass of
        // the lamp it covers most. By distance alone the AMG One's headlight lenses (over its headlight and day-time strip)
        // went on the day-time lights' glass, and its side repeaters' lenses found no glass within reach (the donor's side
        // indicators sit elsewhere) and stayed on the body (2026-12-15).
        var lampCells = parts.Where(p => p.Category == Gta6VehiclePart.Light).GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Positions).Select(Key).ToHashSet());
        // The model's tail and brake lamps the donor has no lamp for (they stay unlit, drawn as they look) under the donor's
        // red lamp glass: their lens over them took the shader's commonest, clear lens, and the Sierra's tail lamps looked
        // white (2026-12-15).
        const string Red = "\u0001red";
        int redGlass = lampGlass.Where(b => NameOf(b).StartsWith("brakelight", StringComparison.Ordinal) || NameOf(b).StartsWith("taillight", StringComparison.Ordinal))
            .OrderByDescending(b => counts[b]).DefaultIfEmpty(-1).First();
        if (redGlass >= 0)
        {
            var redCells = parts.Where(p => p.Category != Gta6VehiclePart.Light && p.Category != Gta6VehiclePart.Glass && p.Category != Gta6VehiclePart.Lens
                    && (p.Bone.Split('.')[0].ToLowerInvariant() is var b && b.IndexOf('_') is > 0 and var cut && LampFamily(b[..cut]) is "taillight" or "brakelight"
                        // (and red glowing pieces of no lamp: the Sierra's bed-side markers, "red.001", under their lens glsy_1)
                        || p.Shader.Contains("emissive", StringComparison.OrdinalIgnoreCase) && p.Material.ToLowerInvariant().Split('.', '_', ' ').Contains("red")))
                .SelectMany(p => p.Positions).Select(Key).ToHashSet();
            if (redCells.Count > 0)
                lampCells[Red] = redCells;
        }
        int Covered(Vector3[] corners)
        {
            string? best = null;
            int most = 0;
            foreach (var (lamp, set) in lampCells)
            {
                int near = corners.Count(corner =>
                {
                    var (x, y, z) = Key(corner);
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dz = -1; dz <= 1; dz++)
                                if (set.Contains((x + dx, y + dy, z + dz)))
                                    return true;
                    return false;
                });
                if (near > most)
                    (best, most) = (lamp, near);
            }
            return best == null ? -1 : best == Red ? redGlass : lampGlass.FirstOrDefault(b => NameOf(b).Replace("_glass", "", StringComparison.Ordinal) == best, -1);
        }
        // The candidate whose geometry comes nearest the piece's middle, within reach (-1 when none is).
        int Nearest(Vector3[] corners, List<int> candidates, float reach)
        {
            var centre = corners.Aggregate(Vector3.Zero, (sum, p) => sum + p) / corners.Length;
            int best = -1;
            float bestDistance = reach * reach;
            foreach (int bone in candidates)
                foreach (var p in points[bone])
                    if (Vector3.DistanceSquared(p, centre) < bestDistance)
                        (best, bestDistance) = (bone, Vector3.DistanceSquared(p, centre));
            return best;
        }
        // Mirrors and wipers differ most between models: a piece inside the donor's (grown by Grow) goes to it too.
        const float Grow = 0.2f;
        var boxes = new Dictionary<int, (Vector3 Low, Vector3 High)>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
                if (bones[v] >= 0 && bones[v] < skeleton.Bones.Count)
                    boxes[bones[v]] = boxes.TryGetValue(bones[v], out var box) ? (Vector3.Min(box.Low, positions[v]), Vector3.Max(box.High, positions[v])) : (positions[v], positions[v]);
        }
        var loose = cells.Keys.Where(b => NameOf(b).StartsWith("wiper_", StringComparison.Ordinal)).ToList();
        int Around(Vector3[] corners)
        {
            var low = corners.Aggregate(Vector3.Min);
            var high = corners.Aggregate(Vector3.Max);
            return loose.Where(b => Vector3.Min(low, boxes[b].Low - new Vector3(Grow)) == boxes[b].Low - new Vector3(Grow)
                    && Vector3.Max(high, boxes[b].High + new Vector3(Grow)) == boxes[b].High + new Vector3(Grow))
                .OrderBy(b => (boxes[b].High - boxes[b].Low).LengthSquared()).DefaultIfEmpty(-1).First();
        }

        int Best(Vector3[] corners, List<int> candidates)
        {
            int best = -1;
            float bestShare = 0.6f;
            foreach (int bone in candidates)
            {
                var set = cells[bone];
                int near = 0;
                foreach (var corner in corners)
                {
                    var (x, y, z) = Key(corner);
                    bool hit = false;
                    for (int dx = -1; dx <= 1 && !hit; dx++)
                        for (int dy = -1; dy <= 1 && !hit; dy++)
                            for (int dz = -1; dz <= 1 && !hit; dz++)
                                hit = set.Contains((x + dx, y + dy, z + dz));
                    if (hit)
                        near++;
                }
                float share = (float)near / corners.Length;
                if (share > bestShare || share == bestShare && best >= 0 && counts[bone] < counts[best])
                    (best, bestShare) = (bone, share);
            }
            return best;
        }

        // A glowing part across the car's width whose pieces lie on no lamp and near none (the AMG One's "lit", light strips
        // in both ends of its front bumper: drawn as textured trim on the bumper, they never lit, 2026-12-15): split at the
        // centre line, each half goes on its side's day-time light at the front, its tail light at the back (nearest the
        // half, within 60 cm; the lamps of the other side and of the inside never take it). (-1, -1) when it doesn't reach
        // 20 cm past the centre line on both sides, or a side has no such lamp.
        const float StripSide = 0.2f, StripReach = 0.6f;
        (int Left, int Right) Across(Vector3[] corners)
        {
            if (corners.Length == 0 || corners.Min(c => c.X) > -StripSide || corners.Max(c => c.X) < StripSide)
                return (-1, -1);
            bool front = corners.Average(c => c.Y) > 0;
            string family = front ? "drlight_" : "taillight_";
            int Side(char side, Func<Vector3, bool> half)
            {
                Vector3[] mine = [.. corners.Where(half)];
                var candidates = lamps.Where(b => NameOf(b).StartsWith(family, StringComparison.Ordinal) && NameOf(b).Length > family.Length
                    && NameOf(b)[family.Length] == side).ToList();
                return mine.Length == 0 ? -1 : Nearest(mine, candidates, StripReach);
            }
            int left = Side('l', c => c.X < 0), right = Side('r', c => c.X >= 0);
            return left >= 0 && right >= 0 ? (left, right) : (-1, -1);
        }
        var strips = new List<string>();
        // How far a piece's middle is from a bone's geometry.
        float Reach(IEnumerable<Vector3> corners, int bone)
        {
            var list = corners.ToList();
            var centre = list.Aggregate(Vector3.Zero, (sum, p) => sum + p) / Math.Max(1, list.Count);
            return points[bone].Min(p => Vector3.Distance(p, centre));
        }

        var bodyBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bodyshell", "chassis" };
        bool Placeable(Gta6VehiclePart part)
        {
            string bone = part.Bone.Split('.')[0];
            bool onBody = bodyBones.Contains(bone) || !skeleton.Bones.Any(b => string.Equals(b.Name, bone, StringComparison.OrdinalIgnoreCase));
            return onBody && part.Category is not (Gta6VehiclePart.Glass or Gta6VehiclePart.Light or Gta6VehiclePart.Paint) && !part.IsLivery && part.Indices.Length >= 3;
        }
        // A functional bone (or a wiper, by its box) the model's pieces would cover many times over (more than 4 times the
        // donor's own vertices on it) takes none of them: that is the model's cabin about it, not its own such part. The
        // AS350's cockpit at the windscreen's foot, where polmav keeps its wipers, went on them in many small pieces, 12,600
        // vertices on a wiper arm of 553, to sweep with it (2026-12-16).
        // (Again until none is: a cabin taken off the wiper arms went on the blades.)
        var crowdedNotes = new List<string>();
        while (true)
        {
            var claimed = new Dictionary<int, int>();
            foreach (var part in parts.Where(p => Placeable(p) && p.Category != Gta6VehiclePart.Lens && !p.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase)))
            {
                var component = Connected(part);
                foreach (var piece in Enumerable.Range(0, part.Positions.Length).GroupBy(v => component[v]))
                    if (piece.Select(v => part.Positions[v]).ToArray() is var corners && (Best(corners, functional) is >= 0 and var found ? found : Around(corners)) is >= 0 and var bone)
                        claimed[bone] = claimed.GetValueOrDefault(bone) + corners.Length;
            }
            var crowded = functional.Union(loose).Where(b => claimed.GetValueOrDefault(b) > 4 * counts.GetValueOrDefault(b)).ToList();
            if (crowded.Count == 0)
                break;
            crowdedNotes.AddRange(crowded.Select(b => $"{skeleton.Bones[b].Name} ({claimed[b]:N0} vertices for its {counts.GetValueOrDefault(b):N0})"));
            functional = [.. functional.Except(crowded)];
            loose = [.. loose.Except(crowded)];
        }
        if (crowdedNotes.Count > 0)
            notes.Add($"Pieces not put on the donor's {string.Join(", ", crowdedNotes)}: too many to be that part.");
        var result = new List<Gta6VehiclePart>();
        var moved = new Dictionary<string, int>();
        foreach (var part in parts)
        {
            // (A livery stays on its paint's bones: put on the wings by position while its paint stayed on the body, the
            // police Mustang's livery split from the paint under it, 2026-12-16.)
            if (!Placeable(part))
            {
                result.Add(part);
                continue;
            }
            bool emissive = part.Shader.Contains("lightsemissive", StringComparison.OrdinalIgnoreCase);
            bool lens = part.Category == Gta6VehiclePart.Lens;
            var component = Connected(part);
            // Each piece's bone, by (piece, side): side 0, or -1 and 1 for the halves of a glowing strip split at the
            // car's centre line.
            var target = new Dictionary<(int Piece, int Side), int>();
            var pieces = Enumerable.Range(0, part.Positions.Length).GroupBy(v => component[v]).ToDictionary(g => g.Key, g => (Vector3[])[.. g.Select(v => part.Positions[v])]);
            var unlit = new List<int>();
            var clear = new HashSet<int>();
            foreach (var (key, corners) in pieces)
            {
                // A lens: the lamp glass it lies on, else the nearest within 20 cm (lenses left on the body never broke
                // with their lamp, and drew with one lens shader front and back). A glowing piece: the lamp it lies on, else
                // the nearest spare one within 15 cm, else (below) its side's lamp, else a part of a function as any piece.
                int found = lens ? Covered(corners) is >= 0 and var cover ? cover : Best(corners, lampGlass) is >= 0 and var glass ? glass : Nearest(corners, lampGlass, 0.2f)
                    : emissive && Best(corners, lamps) is >= 0 and var lamp ? lamp
                    : emissive && Nearest(corners, spare, 0.15f) is >= 0 and var near ? near
                    : -1;
                // A lens over no lamp in the car's rear half (a side marker or reflector: red there, as on the cars GTA
                // draws) under the red lamp glass too: the Sierra's bed-side markers (glsy_1, over unlit "indy" pieces)
                // stayed clear on the body (2026-12-15).
                if (found < 0 && lens && redGlass >= 0 && corners.Average(c => c.Y) < 0
                    && (corners.Aggregate(Vector3.Max) - corners.Aggregate(Vector3.Min)) is var extent && MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) < 0.3f)
                    found = redGlass;
                if (found >= 0 && lens && NameOf(found).StartsWith("indicator", StringComparison.Ordinal) && corners.Average(c => c.Y) > 0
                    && Subset(part, v => component[v] == key) is { } pane && Gta6VehicleLampLenses.ClearLampUnder(pane, parts) is { } clearLamp)
                {
                    clear.Add(key);
                    if (Gta6VehicleLampLenses.ClearGlassFor(clearLamp, [.. lampGlass.Select(NameOf)]) is { } glassBone)
                        found = lampGlass.First(b => NameOf(b) == glassBone);
                }
                if (found < 0 && emissive)
                {
                    unlit.Add(key);
                    continue;
                }
                if (found < 0 && !lens)
                    found = Best(corners, functional);
                target[(key, 0)] = found >= 0 || lens ? found : Around(corners);
            }
            var split = new HashSet<int>();
            if (unlit.Count > 0 && Across([.. unlit.SelectMany(key => pieces[key])]) is var (left, right) && left >= 0 && right >= 0)
            {
                foreach (int key in unlit)
                {
                    split.Add(key);
                    target[(key, -1)] = left;
                    target[(key, 1)] = right;
                }
                var all = unlit.SelectMany(key => pieces[key]).ToList();
                strips.Add(FormattableString.Invariant($"{part.Object} -> {skeleton.Bones[left].Name} ({Reach(all.Where(c => c.X < 0), left) * 100:0} cm), {skeleton.Bones[right].Name} ({Reach(all.Where(c => c.X >= 0), right) * 100:0} cm)"));
            }
            else
                foreach (int key in unlit)
                    target[(key, 0)] = Best(pieces[key], functional) is >= 0 and var found ? found : Around(pieces[key]);
            (int, int) KeyOf(int v) => (component[v], split.Contains(component[v]) ? (part.Positions[v].X < 0 ? -1 : 1) : 0);
            foreach (var group in target.GroupBy(t => (Bone: t.Value, Clear: clear.Contains(t.Key.Piece))))
            {
                var members = group.Select(g => g.Key).ToHashSet();
                var piece = Subset(part, v => members.Contains(KeyOf(v)));
                if (piece == null)
                    continue;
                if (group.Key.Clear)
                    piece = piece with { Tint = Gta6VehicleLampLenses.Look.White };
                if (group.Key.Bone < 0)
                {
                    result.Add(piece);
                    continue;
                }
                string name = skeleton.Bones[group.Key.Bone].Name;
                bool lamp = lamps.Contains(group.Key.Bone);
                result.Add(piece with { Bone = name, Kind = lamp ? Gta6VehiclePart.Light : piece.Kind });
                moved[name] = moved.GetValueOrDefault(name) + 1;
            }
        }
        if (moved.Count > 0)
            notes.Add($"Pieces put on the donor's bones by position: {string.Join(", ", moved.OrderBy(m => m.Key).Select(m => $"{m.Key} {m.Value}"))}.");
        if (strips.Count > 0)
            notes.Add($"Glowing parts across the car near no lamp, split at its centre line, each half on its side's lamp: {string.Join("; ", strips.Distinct())}.");
        return result;
    }

    // Connected pieces of a part: faces joined by corners, seams welded at 0.1 mm. Each vertex's piece number.
    static int[] Connected(Gta6VehiclePart part)
    {
        var root = Enumerable.Range(0, part.Positions.Length).ToArray();
        int Find(int v)
        {
            while (root[v] != v)
                v = root[v] = root[root[v]];
            return v;
        }
        void Join(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                root[Math.Max(a, b)] = Math.Min(a, b);
        }
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            Join(part.Indices[t], part.Indices[t + 1]);
            Join(part.Indices[t], part.Indices[t + 2]);
        }
        var welded = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < part.Positions.Length; v++)
        {
            var at = part.Positions[v] * 10000;
            var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
            if (welded.TryGetValue(key, out int other))
                Join(v, other);
            else
                welded[key] = v;
        }
        return [.. Enumerable.Range(0, part.Positions.Length).Select(Find)];
    }

    // The faces of a part whose first corner passes, as a part of their own (null when none does).
    static Gta6VehiclePart? Subset(Gta6VehiclePart part, Func<int, bool> keep)
    {
        var map = new Dictionary<int, int>();
        var indices = new List<int>();
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            if (!keep(part.Indices[t]))
                continue;
            for (int k = 0; k < 3; k++)
            {
                int v = part.Indices[t + k];
                if (!map.TryGetValue(v, out int n))
                    map[v] = n = map.Count;
                indices.Add(n);
            }
        }
        if (indices.Count == 0)
            return null;
        var order = map.OrderBy(e => e.Value).Select(e => e.Key).ToArray();
        return part with
        {
            Positions = [.. order.Select(v => part.Positions[v])],
            Normals = [.. order.Select(v => part.Normals[v])],
            TexCoords = [.. order.Select(v => part.TexCoords[v])],
            Indices = [.. indices],
        };
    }

    static bool IsWindowBone(string name) => name.StartsWith("window_", StringComparison.Ordinal) || name.StartsWith("windscreen", StringComparison.Ordinal);

    // Bones of the cab's inside (the donor's own interior material sits on them).
    static bool IsInteriorBone(string name) => name.StartsWith("interior", StringComparison.Ordinal) || name.StartsWith("seat_", StringComparison.Ordinal)
        || name.StartsWith("doorcard", StringComparison.Ordinal) || name.StartsWith("steering", StringComparison.Ordinal) || name.StartsWith("dash", StringComparison.Ordinal)
        || name.StartsWith("shifter", StringComparison.Ordinal) || name == "dials";

    /// <summary>
    /// A shader's render bucket (+39; +3C holds 1 &lt;&lt; it): 0 is the opaque pass. Glass and lenses (1) and decal-like
    /// shaders (2, 3) draw later without writing depth, so solid parts given one show the cab through themselves. -1 when
    /// the two bytes disagree (a record this doesn't read).
    /// </summary>
    static int Bucket(Gta6Resource resource, long shader)
    {
        int bucket = resource.U8(shader + 0x39);
        return bucket < 8 && resource.U8(shader + 0x3C) == 1 << bucket ? bucket : -1;
    }

    // GTA VI's decal program (see Build) and the alpha below which a decal map's pixel counts as clear.
    const uint DecalProgram = 0x412DA645;
    const byte ClearAlpha = 4;

    // GTA VI's own textured vehicle program. 29648098 also takes a colour, a normal and a specular map, but what it draws on
    // a middle body's first level isn't there in game (biff_mid, 15 to 30 m: the flatbed lost its chassis, tanks, stacks and
    // door frames, 2026-12-24). On a far body it is (jet's, the 747).
    internal const uint TexturedProgram = 0x5A693BBE;
    // The program some donors draw their tail lights with (the italirsx, the zorrusso) or their daytime lights (the buffalo6).
    internal const uint LampTexturedProgram = 0x29648098;

    // A decal part without the triangles under which the decal map is clear all over: every map pixel whose middle lies
    // within 1.5 pixels of the triangle (in the map's coordinates) is looked at.
    internal static Gta6VehiclePart WithoutClearTriangles(Gta6VehiclePart part, (byte[] Bgra, int Width, int Height) map)
    {
        var keep = new List<int>();
        for (int t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            var corners = new[] { part.TexCoords[part.Indices[t]], part.TexCoords[part.Indices[t + 1]], part.TexCoords[part.Indices[t + 2]] }
                .Select(uv => new Vector2(uv.X * map.Width, uv.Y * map.Height)).ToArray();
            var low = Vector2.Min(corners[0], Vector2.Min(corners[1], corners[2])) - new Vector2(2);
            var high = Vector2.Max(corners[0], Vector2.Max(corners[1], corners[2])) + new Vector2(2);
            int x0 = Math.Clamp((int)MathF.Floor(low.X), 0, map.Width - 1), x1 = Math.Clamp((int)MathF.Ceiling(high.X), 0, map.Width - 1);
            int y0 = Math.Clamp((int)MathF.Floor(low.Y), 0, map.Height - 1), y1 = Math.Clamp((int)MathF.Ceiling(high.Y), 0, map.Height - 1);
            // How far inside each edge a point is (pixels; an edge of no length counts every point as inside it).
            float Inside(Vector2 p, Vector2 a, Vector2 b, float sign)
            {
                var edge = b - a;
                float length = edge.Length();
                return length < 1e-6f ? float.MaxValue : sign * (edge.X * (p.Y - a.Y) - edge.Y * (p.X - a.X)) / length;
            }
            var (c0, c1, c2) = (corners[0], corners[1], corners[2]);
            float winding = (c1.X - c0.X) * (c2.Y - c0.Y) - (c1.Y - c0.Y) * (c2.X - c0.X) >= 0 ? 1 : -1;
            bool drawn = (long)(x1 - x0 + 1) * (y1 - y0 + 1) > 1 << 22;
            for (int y = y0; y <= y1 && !drawn; y++)
                for (int x = x0; x <= x1 && !drawn; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    if (map.Bgra[(y * map.Width + x) * 4 + 3] >= ClearAlpha
                        && Math.Min(Inside(p, c0, c1, winding), Math.Min(Inside(p, c1, c2, winding), Inside(p, c2, c0, winding))) >= -1.5f)
                        drawn = true;
                }
            if (drawn)
                keep.AddRange([part.Indices[t], part.Indices[t + 1], part.Indices[t + 2]]);
        }
        return keep.Count == part.Indices.Length ? part : part with { Indices = [.. keep] };
    }

    // Puts a shader in the opaque pass (bucket 0, mask 1). The game's own records of one program differ in nothing else
    // between passes (contender_hi: 5A693BBE as shaders 10 and 11 in bucket 0, as 17 in bucket 3).
    static void MakeOpaque(byte[] patch, long shader)
    {
        patch[shader + 0x39] = 0;
        patch[shader + 0x3C] = 1;
    }

    static long[] ShaderRecords(Gta6Resource resource, long drawable)
    {
        long group = resource.PointerAt(drawable + 0x10);
        return group < 0 ? [] : resource.PointerArray(group + 0x10);
    }

    // Whether each vertex moves with one bone alone (its heaviest weight full; every vertex of a geometry without blend data).
    static bool[] RigidVertices(DrawableGeometry geometry)
    {
        var result = new bool[geometry.VertexCount];
        int weights = geometry.OffsetOf(1);
        for (int v = 0; v < result.Length; v++)
        {
            if (weights < 0)
            {
                result[v] = true;
                continue;
            }
            var vertex = geometry.Vertices.AsSpan(v * geometry.Stride, geometry.Stride);
            result[v] = Math.Max(Math.Max(vertex[weights], vertex[weights + 1]), Math.Max(vertex[weights + 2], vertex[weights + 3])) >= 250;
        }
        return result;
    }

    // The heaviest bone of each vertex (skeleton index), -1 when the geometry has no blend data.
    internal static int[] VertexBones(DrawableGeometry geometry)
    {
        var result = new int[geometry.VertexCount];
        int weights = geometry.OffsetOf(1), slots = geometry.OffsetOf(2);
        var palette = geometry.BonePalette.Span;
        for (int v = 0; v < result.Length; v++)
        {
            if (weights < 0 || slots < 0 || palette.Length == 0)
            {
                result[v] = geometry.RigidBoneIndex ?? -1;
                continue;
            }
            var vertex = geometry.Vertices.AsSpan(v * geometry.Stride, geometry.Stride);
            int best = 0;
            for (int k = 1; k < 4; k++)
                if (vertex[weights + k] > vertex[weights + best])
                    best = k;
            int slot = vertex[slots + best];
            result[v] = slot < palette.Length ? palette[slot] : -1;
        }
        return result;
    }

    // A GTA V lamp's GTA VI light bone. A vehicle's light shader (03B27476 on the Contender) colours each vertex from a
    // material ID (lens 0x0B, reflector 0x17, bulb 0x07) and holds no lamp ID: a lamp lights up with its bone (headlight_l,
    // indicator_lf, bootlight...), as the archetype's light table names them. So a GTA V lamp goes on the donor's bone of the
    // same function: rear indicators blink with the front ones of their side, brake lights light with its (third) brake
    // light. Lamps the donor's body has no light for stay as they are: the Contender's tail lights come with its tailgate
    // part (its bootlight and brakelight_m sit on the cab roof).
    // The donor bone of the same name, else (as models name their lamps loosely: the AMG One's "indicatior_lf", its front
    // indicators being the side repeaters on the wings) the donor's lamp of the same family (headlight, indicator, ...: the
    // model's name within one letter of it) on the same side nearest to the lamp, else the family's middle one (brakelight_m).
    // The zorrusso has no indicator_lf: the model's front indicators were drawn as unlit trim on the body (2026-12-15).
    static string? LampOf(Gta6VehiclePart part, Gta6Skeleton skeleton, IReadOnlyDictionary<int, Vector3> places)
    {
        string name = part.Bone.Split('.')[0].ToLowerInvariant();
        int split = name.IndexOf('_');
        if (split <= 0 || name.Contains("glass", StringComparison.Ordinal))
            return null;
        string? family = LampFamily(name[..split]);
        if (family == null)
            return null;
        if (skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, family + name[split..], StringComparison.OrdinalIgnoreCase)) is { } same)
            return same.Name;
        char side = name.Length > split + 1 && name[split + 1] is 'l' or 'r' ? name[split + 1] : 'm';
        var centre = part.Positions.Length == 0 ? Vector3.Zero : part.Positions.Aggregate(Vector3.Zero, (sum, p) => sum + p) / part.Positions.Length;
        // A lamp whose name has no side (extralight_1, extralight_2) takes its place's: both the S500's went on one fog
        // lamp, foglight_lf (2026-12-15).
        if (side == 'm' && MathF.Abs(centre.X) > 0.15f)
            side = centre.X < 0 ? 'l' : 'r';
        // Its own family first, then GTA VI's lamps of the same function (GTA V's extra lights are GTA VI's auxiliary ones),
        // a lamp of its own side before a centre one. (An alias may light from either side's lamp: GTA VI's auxiliary lamps
        // are often one centre row, auxlight_fs.)
        string[] kinds = LampAliases.TryGetValue(family, out var aliases) ? [family, .. aliases] : [family];
        foreach (char wanted in new[] { side, 'm', 'l', 'r' }.Distinct())
            foreach (string kind in kinds)
            {
                if (kind == family && wanted != side && wanted != 'm')
                    continue;
                char SideOf(Gta6Bone bone) => bone.Name.Length > kind.Length + 1 && char.ToLowerInvariant(bone.Name[kind.Length + 1]) is var c && (c is 'l' or 'r') ? c : 'm';
                if (skeleton.Bones.Where(b => b.Name.StartsWith(kind + "_", StringComparison.OrdinalIgnoreCase) && !b.Name.Contains("glass", StringComparison.OrdinalIgnoreCase)
                        && places.ContainsKey(b.Index) && SideOf(b) == wanted).OrderBy(b => Vector3.Distance(places[b.Index], centre)).FirstOrDefault() is { } near)
                    return near.Name;
            }
        return null;
    }

    // A GTA V lamp name's family (headlight, indicator...: the model's name within one letter of it), else null.
    static string? LampFamily(string prefix) => LampFamilies.FirstOrDefault(f => f == prefix) ?? LampFamilies.FirstOrDefault(f => prefix.Length >= 6 && WithinOneEdit(f, prefix));

    // GTA VI's lamps that do what a GTA V family's do, when the donor has none of the family's own (sierra25's extralight_1/2,
    // bumper fog lamps, on the Contender's auxlight_fs, 2026-12-15).
    static readonly Dictionary<string, string[]> LampAliases = new()
    {
        ["extralight"] = ["auxlight", "foglight", "landinglight"],
        ["foglight"] = ["auxlight"],
    };

    // A model's window whose bone the donor lacks goes to the donor's window (window_*, windscreen*) the model leaves empty
    // whose glass is nearest, within 40 cm: GTA V's rear side windows (window_lr/rr) are the zorrusso's quarter windows
    // (window_quarter_lr), and on the body they never broke (2026-12-15).
    static List<Gta6VehiclePart> WindowsByPlace(List<Gta6VehiclePart> parts, Gta6Skeleton skeleton, IReadOnlyDictionary<int, Vector3> places, List<string> notes)
    {
        bool Has(string name) => skeleton.Bones.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        var filled = parts.Select(p => p.Bone.Split('.')[0].ToLowerInvariant()).Where(Has).ToHashSet();
        var spare = skeleton.Bones.Where(b => IsWindowBone(b.Name.ToLowerInvariant()) && !b.Name.EndsWith("_mover", StringComparison.OrdinalIgnoreCase)
            && !filled.Contains(b.Name.ToLowerInvariant())).ToList();
        var moved = new List<string>();
        var stayed = new List<string>();
        var result = new List<Gta6VehiclePart>();
        foreach (var group in parts.GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant()))
        {
            if (!IsWindowBone(group.Key) || Has(group.Key) || group.All(p => p.Category != Gta6VehiclePart.Glass || p.Positions.Length == 0))
            {
                result.AddRange(group);
                continue;
            }
            var points = group.SelectMany(p => p.Positions).ToList();
            var centre = points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / points.Count;
            var nearest = spare.OrderBy(b => Vector3.Distance(places[b.Index], centre)).FirstOrDefault();
            if (nearest == null || Vector3.Distance(places[nearest.Index], centre) >= 0.4f)
            {
                stayed.Add(nearest == null ? group.Key : FormattableString.Invariant($"{group.Key} (nearest {nearest.Name} at {Vector3.Distance(places[nearest.Index], centre) * 100:0} cm)"));
                result.AddRange(group);
                continue;
            }
            var near = nearest;
            spare.Remove(near);
            moved.Add($"{group.Key} -> {near.Name} ({Vector3.Distance(places[near.Index], centre) * 100:0} cm)");
            result.AddRange(group.Select(p => p with { Bone = near.Name }));
        }
        if (moved.Count > 0)
            notes.Add($"Windows on the donor's window nearest them: {string.Join(", ", moved)}.");
        if (stayed.Count > 0)
            notes.Add($"Windows moving with the body (no spare donor window within 40 cm): {string.Join(", ", stayed)}.");
        return result;
    }

    // GTA V lamp names' families that have GTA VI lamps of the same function.
    static readonly string[] LampFamilies = ["headlight", "taillight", "indicator", "brakelight", "reversinglight", "foglight", "extralight"];

    static bool WithinOneEdit(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
            return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                i++;
                j++;
                continue;
            }
            if (++edits > 1)
                return false;
            if (a.Length > b.Length)
                i++;
            else if (b.Length > a.Length)
                j++;
            else
            {
                i++;
                j++;
            }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    // A lamp bone: a name of the list (a family ending in "_" as its prefix, any other as the whole name or followed by a
    // digit or "_": headlightcase_lf is no lamp), or a lamp's glass (its name without "_glass" a lamp's: taillight_glass_l,
    // headlight_l_glass).
    internal static bool IsLampName(string name)
    {
        name = name.Replace("_glass", "", StringComparison.Ordinal);
        return LampBones.Any(l => l.EndsWith('_') ? name.StartsWith(l, StringComparison.Ordinal)
            : name == l || name.StartsWith(l, StringComparison.Ordinal) && name.Length > l.Length && (char.IsDigit(name[l.Length]) || name[l.Length] == '_'));
    }

    // A bone the vehicle's light table has glow points for: a lamp's, or an aircraft's lights (mammatus's strobelight_2 and
    // navlight_ls on its wing tips, whose points stayed there while their bones went to the model's, 2026-12-21).
    internal static bool HasGlowPoints(string name) => IsLampName(name)
        || new[] { "strobe", "navlight", "siren", "beacon", "taxilight" }.Any(light => name.StartsWith(light, StringComparison.Ordinal));

    // Where each donor bone's own geometry is (its vertices' middle, most detailed level), else the bone itself.
    static Dictionary<int, Vector3> BonePlaces(Gta6Drawable template, Gta6Skeleton skeleton)
    {
        var sums = new Dictionary<int, (Vector3 Sum, int Count)>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
        {
            var positions = geometry.Positions();
            var bones = VertexBones(geometry);
            for (int v = 0; v < positions.Length && v < bones.Length; v++)
                if (bones[v] >= 0 && bones[v] < skeleton.Bones.Count)
                    sums[bones[v]] = sums.TryGetValue(bones[v], out var s) ? (s.Sum + positions[v], s.Count + 1) : (positions[v], 1);
        }
        var global = skeleton.ToSkeleton();
        return skeleton.Bones.ToDictionary(b => b.Index, b => sums.TryGetValue(b.Index, out var s) ? s.Sum / s.Count : global.Bones[b.Index].Global.Translation);
    }

    // The model's door, bonnet and boot hinges, written into the donor's skeleton: a door turns about its bone, whose
    // place comes from its parent (door_droop_dside_f at the hinge, door_dside_f at its origin), and the model's panels
    // were made to turn about its own hinges (13 to 18 cm from the Contender's on the Sierra: its doors swung out of their
    // openings). The hinge bone (the parent when the panel's bone sits at its origin) moves to the model's (bone +10 and
    // its local matrix, translation at elements 12-14), and it and everything under it keep their bind pose (inverse bind
    // matrices, translation at elements 12-14), so nothing moves until a door opens. A hinge whose parent is turned is left.
    // A door that opens its own way on the model or the donor (gullwing, scissor, butterfly: see TurnDoor) is turned to the
    // model's hinge axis instead, its hinge going where the model's is however far that is.
    // Returns the bones moved (with what hangs under them) and by how much.
    static List<(List<Gta6Bone> Roots, Vector3 Delta)> MoveHinges(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton,
        IReadOnlyDictionary<string, Vector3>? modelBones, Gta6VehicleFit? fit, List<string> notes, IReadOnlyDictionary<string, Vector3>? modelHinges = null,
        (IReadOnlyList<Gta6VehiclePart> Parts, IReadOnlyDictionary<string, Vector3[]>? Axes, bool Plane)? aircraft = null, bool boat = false, float reach = 1,
        IReadOnlyDictionary<string, Vector3[]>? doorAxes = null, Vector3? seatAt = null)
    {
        var plane = aircraft is { Plane: true } ? aircraft : null;
        var result = new List<(List<Gta6Bone> Roots, Vector3 Delta)>();
        long header = resource.PointerAt(drawable + 0x18);
        if (modelBones == null || header < 0)
            return result;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return result;
        var global = skeleton.ToSkeleton();
        var moved = new List<string>();
        var donorDoors = plane == null && aircraft == null && !boat ? DonorDoors(resource, drawable, skeleton, global) : [];
        foreach (string panel in new[] { "door_dside_f", "door_dside_r", "door_pside_f", "door_pside_r", "bonnet", "boot" })
        {
            var bone = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, panel, StringComparison.OrdinalIgnoreCase));
            if (bone == null || !modelBones.TryGetValue(panel, out var wanted))
                continue;
            var hinge = bone.Translation == Vector3.Zero && bone.Parent > 0 ? skeleton.Bones[bone.Parent] : bone;
            var delta = (fit?.Apply(wanted) ?? wanted) - global.Bones[bone.Index].Global.Translation;
            if (hinge.Parent >= 0 && global.Bones[hinge.Parent].Global.GetRotationIdentityError() > 1e-4f)
                continue;
            if (panel.StartsWith("door_", StringComparison.Ordinal) && modelHinges != null && modelHinges.TryGetValue(panel, out var modelAxis)
                && DoorAxis(resource, drawable, global, bone) is var donorAxis
                && (Gta6DoorAxes.Kind(modelAxis) != Gta6DoorKind.Swing || Gta6DoorAxes.Kind(donorAxis) != Gta6DoorKind.Swing))
            {
                // (The fit stretches the model; the hinge line stretches with it.)
                var axis = Vector3.Normalize(modelAxis * (fit?.Scale ?? Vector3.One));
                if (delta.Length() > TurnedHingeReach)
                    notes.Add(FormattableString.Invariant($"Doors: {panel} opens as a {Gta6DoorAxes.Name(modelAxis)} door on the model, but its hinge is {delta.Length() * 100:0} cm from {hinge.Name}'s: left as the donor's (it opens as the donor's does)."));
                else
                    moved.Add(TurnDoor(resource, patch, bones, inverse, locals, skeleton, global, bone, hinge, delta, donorAxis, axis,
                        AboutUpright(modelAxis, doorAxes != null && doorAxes.TryGetValue(panel, out var own) ? own : null)));
                continue;
            }
            // (A plane's doors as far as its cockpit: the Cessna 182's are 1.35 m behind mammatus's, as its seats are, and
            // swung about mammatus's hinges they would fly off the cabin, 2026-12-16.)
            if (delta.Length() < 0.01f)
                continue;
            if (!HingeMoves(panel, global.Bones[bone.Index].Global.Translation, delta, plane != null ? CabinReach * reach : null,
                modelHinges != null && modelHinges.TryGetValue(panel, out var opens) && donorDoors.TryGetValue(panel, out var donorDoor) && donorDoor.Turn != 0
                    && donorDoor.Turn == MathF.Sign(opens.Z)))
            {
                if (panel.StartsWith("door_", StringComparison.Ordinal))
                    notes.Add(FormattableString.Invariant($"WARNING: Doors: {panel}'s hinge is {delta.Length() * 100:0} cm from the model's: left as the donor's (the door opens away from its opening)."));
                continue;
            }
            // With it its lock on the body (bonnet_lock, a child of the chassis): the bonnet's latch closes on it, and left
            // behind it let the bonnet spring open at the first knock.
            var roots = skeleton.Bones.Where(b => b.Index == hinge.Index || b.Parent == hinge.Parent && b.Name.StartsWith(panel + "_", StringComparison.OrdinalIgnoreCase)
                && !IsUnder(skeleton, b.Index, hinge.Index)).ToList();
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
            result.Add((roots, delta));
            moved.Add(FormattableString.Invariant($"{panel} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; ")
                + $"{string.Join("+", roots.Select(r => r.Name))}, {copies} copies)");
        }
        // A helicopter's rotors on the model's hubs (2026-12-16): the blades are the model's, placed where its hubs are, and
        // the game spins them about the donor's rotor bones. The fit sets the main hub on the donor's and the tail rotor at
        // the donor's distance behind it, but no higher or lower and no further to the side: the AS350's tail rotor, 0.3 m
        // off polmav's, swung round the donor's hub as a cross behind the tail boom.
        // The exhausts' emitters (smoke and backfire, a jet's afterburner glow) at the model's exhausts (2026-12-16): each
        // donor exhaust (exhaust, exhaust_2...) at the model's of its name, a single afterburner at the middle of them all.
        // The F-22's afterburner glowed as lazer's one, between its two nozzles, 1.8 m behind and 21 cm above their exhausts.
        var modelExhausts = modelBones.Where(b => IsExhaustName(b.Key)).OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase).Select(b => fit?.Apply(b.Value) ?? b.Value).ToList();
        if (modelExhausts.Count > 0)
            foreach (var bone in skeleton.Bones.Where(b => IsExhaustName(b.Name) || b.Name.Equals("afterburner", StringComparison.OrdinalIgnoreCase)))
            {
                Vector3? wanted = modelBones.TryGetValue(bone.Name, out var own) ? fit?.Apply(own) ?? own
                    : bone.Name.Equals("afterburner", StringComparison.OrdinalIgnoreCase) ? modelExhausts.Aggregate(Vector3.Zero, (sum, e) => sum + e) / modelExhausts.Count : null;
                if (wanted is not { } to)
                    continue;
                var delta = to - global.Bones[bone.Index].Global.Translation;
                if (delta.Length() < 0.01f || delta.Length() > ExhaustReach * reach || bone.Parent >= 0 && global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
                    continue;
                var roots = new List<Gta6Bone> { bone };
                int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
                result.Add((roots, delta));
                moved.Add(FormattableString.Invariant($"{bone.Name} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {copies} copies)"));
            }
        foreach (string rotor in new[] { "rotor_main", "rotor_rear" })
        {
            var bone = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, rotor, StringComparison.OrdinalIgnoreCase));
            if (bone == null || !modelBones.TryGetValue(rotor, out var wanted))
                continue;
            var delta = (fit?.Apply(wanted) ?? wanted) - global.Bones[bone.Index].Global.Translation;
            if (delta.Length() < 0.01f)
                continue;
            if (delta.Length() > RotorReach * reach || bone.Parent >= 0 && global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
            {
                notes.Add(FormattableString.Invariant($"Rotors: {rotor}'s hub is {delta.Length() * 100:0} cm from the model's: left as the donor's."));
                continue;
            }
            var roots = new List<Gta6Bone> { bone };
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
            result.Add((roots, delta));
            moved.Add(FormattableString.Invariant($"{rotor} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {copies} copies)"));
        }
        // A plane's control surfaces and propellers on the model's hinge lines and hubs (2026-12-16): the game turns an
        // aileron, elevator, flap or air brake about its bone's x, a rudder about its z and spins a propeller about its y
        // (none has a rotation limit; lazer's aileron_l x leans back 9 degrees with its wing's trailing edge, its rudders' z
        // out 15 degrees with their fins), so only the bone's place across that axis counts. Modellers put the bone anywhere
        // on the line (the F-22's elevator_l on the centre line, for its two stabilators in one; its rudders, whole fins, at
        // the fins' tops), and the model's line may lean otherwise than the donor's (the F-22's fins 28 degrees out): the
        // donor's line goes through the model's line where it passes the middle of the model's part, so the part turns
        // about its own hinge there.
        var (planeParts, modelAxes, _) = plane ?? ([], null, false);
        // (Further on a big plane: the 747's ailerons' hinge lines are 1.7 m from jet2's at its fit, 2026-12-17.)
        float surfaceReach = Math.Max(SurfaceReach * reach, SurfaceReachShare * (planeParts.Count > 0 ? planeParts.SelectMany(p => p.Positions).Select(p => MathF.Abs(p.X)).DefaultIfEmpty(0).Max() : 0));
        foreach (var bone in plane != null ? skeleton.Bones.Where(b => PlaneAxis(b.Name) >= 0) : [])
        {
            if (!modelBones.TryGetValue(bone.Name, out var wanted))
                continue;
            var pose = global.Bones[bone.Index].Global;
            int k = PlaneAxis(bone.Name);
            var axis = Vector3.Normalize(k switch { 0 => new(pose.M11, pose.M12, pose.M13), 1 => new(pose.M21, pose.M22, pose.M23), _ => new(pose.M31, pose.M32, pose.M33) });
            var at = fit?.Apply(wanted) ?? wanted;
            // (The fit scales the model; its lines lean with it.)
            var line = modelAxes != null && modelAxes.TryGetValue(bone.Name, out var own) ? Vector3.Normalize(own[k] * (fit?.Scale ?? Vector3.One)) : axis;
            var on = planeParts.Where(p => IsUnder(skeleton, BoneIndex(skeleton, p.Bone), bone.Index)).SelectMany(p => p.Positions).ToList();
            var middle = on.Count == 0 ? at : on.Aggregate(Vector3.Zero, (sum, p) => sum + p) / on.Count;
            var delta = at + line * Vector3.Dot(middle - at, line) - pose.Translation;
            delta -= axis * Vector3.Dot(delta, axis);
            float lean = MathF.Acos(Math.Clamp(MathF.Abs(Vector3.Dot(line, axis)), 0, 1)) * 180 / MathF.PI;
            if (lean > 10)
                notes.Add(FormattableString.Invariant($"Plane: {bone.Name} turns about a line {lean:0} degrees off the model's (the donor's bone keeps its own)."));
            if (delta.Length() < 0.01f)
                continue;
            if (delta.Length() > surfaceReach || bone.Parent >= 0 && global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
            {
                notes.Add(FormattableString.Invariant($"Plane: {bone.Name}'s hinge line is {delta.Length() * 100:0} cm from the model's: left as the donor's."));
                continue;
            }
            var roots = new List<Gta6Bone> { bone };
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
            result.Add((roots, delta));
            moved.Add(FormattableString.Invariant($"{bone.Name} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {copies} copies)"));
        }
        // A plane's landing gear on the model's wheels (2026-12-16): the game draws its own tyres on the donor's wheel bones
        // and the plane stands on them, but the fit sets only the main wheels' middle on the donor's, and a model's gear
        // need not stand as the donor's does: the Cessna 182's nose wheel came 1.1 m behind mammatus's (its tyre under the
        // cowling), its main wheels 27 cm further out, the F-22's 50 cm from lazer's. So each leg (the bone under the root
        // its wheels hang from: mammatus's gear_lf, gear_lr; lazer's gear_f, suspension_lr) moves by its wheels' distance
        // from the model's of their names. A retracting leg then turns about a hinge that far from the donor's. (The leg is
        // the highest gear bone above the wheel: jet2 hangs its main legs, suspension_lr and suspension_rr, from its wings,
        // and the wing itself moved 1.1 m with them, 2026-12-17.)
        static bool GearName(string name) => name.StartsWith("gear", StringComparison.OrdinalIgnoreCase) || name.StartsWith("susp", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("landing", StringComparison.OrdinalIgnoreCase) || name.StartsWith("landgear", StringComparison.OrdinalIgnoreCase);
        var legs = new Dictionary<int, List<Vector3>>();
        foreach (var wheel in plane != null ? skeleton.Bones.Where(b => IsWheelBone(b.Name.ToLowerInvariant())) : [])
        {
            int leg = -1;
            for (int up = wheel.Parent; up > 0; up = skeleton.Bones[up].Parent)
                if (GearName(skeleton.Bones[up].Name))
                    leg = up;
            if (leg <= 0 || !modelBones.TryGetValue(wheel.Name, out var wanted))
                continue;
            (legs.TryGetValue(leg, out var list) ? list : legs[leg] = []).Add((fit?.Apply(wanted) ?? wanted) - global.Bones[wheel.Index].Global.Translation);
        }
        foreach (var (leg, deltas) in legs)
        {
            var delta = deltas.Aggregate(Vector3.Zero, (sum, d) => sum + d) / deltas.Count;
            var bone = skeleton.Bones[leg];
            if (delta.Length() < 0.02f)
                continue;
            if (delta.Length() > surfaceReach || global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
            {
                notes.Add(FormattableString.Invariant($"Plane: {bone.Name}'s wheels are {delta.Length() * 100:0} cm from the model's: left as the donor's."));
                continue;
            }
            var roots = new List<Gta6Bone> { bone };
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
            result.Add((roots, delta));
            moved.Add(FormattableString.Invariant($"{bone.Name} (landing gear) {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {copies} copies)"));
        }
        // A plane's gear doors on the model's hinges (2026-12-17). The game turns a gear door about its hinge bone (lazer's
        // gear_door_rl1_parent, y -100..0 degrees, which shuts it in flight and on the ground alike), and the F-22's main
        // gear doors, on lazer's gear_door_rl1 and gear_door_rr1, hang 1.2 m outboard of lazer's hinges: turned about them
        // they swung down under the belly, a V floating 1-2 m below the rear fuselage whatever the gear did. So each gear door
        // the model has, its hinge (the door's topmost bone under the root) moves onto the model's hinge line, across the
        // line it turns about (the model's hinge axis, else the hinge bone's limit's).
        if (plane != null)
        {
            var limits = JointLimits(resource, drawable);
            foreach (var door in skeleton.Bones.Where(b => b.Name.StartsWith("gear_door", StringComparison.OrdinalIgnoreCase)
                && !b.Name.EndsWith("_parent", StringComparison.OrdinalIgnoreCase) && !b.Name.EndsWith("_mesh", StringComparison.OrdinalIgnoreCase)))
            {
                if (!modelBones.TryGetValue(door.Name, out var wanted))
                    continue;
                var hinge = door;
                while (hinge.Parent > 0)
                    hinge = skeleton.Bones[hinge.Parent];
                if (hinge.Parent != 0 || result.Any(r => r.Roots.Any(root => IsUnder(skeleton, hinge.Index, root.Index))))
                    continue;
                var pose = global.Bones[hinge.Index].Global;
                Vector3? axis = modelHinges != null && modelHinges.TryGetValue(door.Name, out var modelAxis) ? Vector3.Normalize(modelAxis * (fit?.Scale ?? Vector3.One))
                    : limits.TryGetValue(hinge.Id, out var limit) && Vector3.Distance(limit.Min, limit.Max) > 1e-3f
                        ? Vector3.Normalize(Enumerable.Range(0, 3).MaxBy(i => limit.Max[i] - limit.Min[i]) switch { 0 => new(pose.M11, pose.M12, pose.M13), 1 => new(pose.M21, pose.M22, pose.M23), _ => new(pose.M31, pose.M32, pose.M33) })
                        : null;
                var delta = (fit?.Apply(wanted) ?? wanted) - global.Bones[door.Index].Global.Translation;
                if (axis is { } line)
                    delta -= line * Vector3.Dot(delta, line);
                if (delta.Length() < 0.02f)
                    continue;
                if (delta.Length() > surfaceReach || global.Bones[0].Global.GetRotationIdentityError() > 1e-4f)
                {
                    notes.Add(FormattableString.Invariant($"Plane: {door.Name}'s hinge is {delta.Length() * 100:0} cm from the model's: left as the donor's (the door swings about it)."));
                    continue;
                }
                var roots = new List<Gta6Bone> { hinge };
                int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
                result.Add((roots, delta));
                moved.Add(FormattableString.Invariant($"{hinge.Name} (gear door) {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {copies} copies)"));
            }
        }
        // And a plane's cockpit on the model's (2026-12-16): the fit sets the plane on the donor's main wheels, which the
        // game draws and the plane stands on, and a model need not have its seat where the donor has it from them (the
        // Cessna 182's pilot's seat is 28 cm ahead of its main wheels, mammatus's 1.76 m; on mammatus the Cessna's seat came
        // 1.4 m behind the donor's). The game sits the pilot on the donor's seat bone and reaches its hands for the donor's
        // yokes and pedals, so the seats, yokes, throttle and pedals (the bones under the interior bone, which they hang from
        // in every GTA VI plane: lazer's Interior, mammatus's interior) move as one by the pilot's seat's distance.
        if (plane != null && modelBones.TryGetValue("seat_dside_f", out var modelSeat)
            && skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, "seat_dside_f", StringComparison.OrdinalIgnoreCase)) is { } seat)
        {
            var delta = (fit?.Apply(modelSeat) ?? modelSeat) - global.Bones[seat.Index].Global.Translation;
            // (With them the cabin's lamp: lazer's interiorlight, left 68 cm behind the F-22's cockpit, would light the spine
            // behind its canopy, 2026-12-17.)
            var roots = skeleton.Bones.Where(b => b.Parent >= 0 && (string.Equals(skeleton.Bones[b.Parent].Name, "interior", StringComparison.OrdinalIgnoreCase)
                && CockpitBone(b.Name) || b.Name.Equals("interiorlight", StringComparison.OrdinalIgnoreCase))
                && global.Bones[b.Parent].Global.GetRotationIdentityError() <= 1e-4f).ToList();
            if (delta.Length() > CabinReach * reach)
                notes.Add(FormattableString.Invariant($"Plane: the pilot's seat is {delta.Length() * 100:0} cm from the model's: the cockpit is left as the donor's."));
            else if (delta.Length() >= 0.05f && roots.Count > 0 && roots.Any(r => IsUnder(skeleton, seat.Index, r.Index)))
            {
                int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
                result.Add((roots, delta));
                moved.Add(FormattableString.Invariant($"cockpit {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {string.Join("+", roots.Select(r => r.Name))}, {copies} copies)"));
            }
        }
        // A ground vehicle's driver's seat and steering wheel on the model's when they're far from the donor's (2026-12-17): the
        // C2 school bus, a hooded bus on coach, a flat-fronted one with its driver over the front axle, sat its driver on the
        // hood in front of the windscreen. Each moves from its highest bone that carries no other seat.
        if (plane == null && aircraft == null && !boat)
        {
            foreach (string place in new[] { "seat_dside_f", "steeringwheel" })
            {
                var bone = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, place, StringComparison.OrdinalIgnoreCase));
                if (bone == null || !modelBones.TryGetValue(place, out var wanted))
                    continue;
                var delta = (fit?.Apply(wanted) ?? wanted) - global.Bones[bone.Index].Global.Translation;
                if (delta.Length() < DriverReach || delta.Length() > CabinReach)
                    continue;
                var root = bone;
                while (root.Parent > 0 && skeleton.Bones[root.Parent] is var up
                    && !skeleton.Bones.Any(b => b.Index != bone.Index && IsOccupantSeat(b.Name) && IsUnder(skeleton, b.Index, up.Index) && !IsUnder(skeleton, b.Index, bone.Index)))
                    root = up;
                if (root.Parent >= 0 && global.Bones[root.Parent].Global.GetRotationIdentityError() > 1e-4f)
                    continue;
                // (A driver with a seat record of their own is moved by that, the bone staying: see Gta6VehicleSeats.Reach.)
                if (place == "seat_dside_f" && seatAt != null)
                {
                    MoveCab(root, delta);
                    continue;
                }
                int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, [root], delta);
                result.Add(([root], delta));
                moved.Add(FormattableString.Invariant($"{place} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; from {root.Name}, {copies} copies)"));
                if (place == "seat_dside_f")
                    MoveCab(root, delta);
            }
        }
        if (boat)
            MoveBoatBones(resource, patch, bones, inverse, locals, skeleton, global, modelBones, fit, notes, result, moved, BoatReach * reach, seatAt);
        if (aircraft is var (airParts, _, _))
            MoveAircraftLights(resource, patch, bones, inverse, locals, skeleton, global, airParts, modelBones, fit, result, notes);
        if (moved.Count > 0)
            notes.Add($"Hinges moved to the model's: {string.Join(", ", moved)}.");
        return result;

        // The rest of the cab with the driver's seat: the pedals, visor, mirror and lamp as far as the seat, each other
        // occupant's seat to the model's of its name (as far as the driver's when it has none). Left behind, the C2 bus's
        // pedals were 3.03 m ahead of its driver's seat, other vehicles' 0.7 to 0.95 m (2026-12-22).
        void MoveCab(Gta6Bone seatRoot, Vector3 delta)
        {
            var around = skeleton.Bones.Where(b => b.Index != seatRoot.Index && b.Parent >= 0 && !IsUnder(skeleton, b.Index, seatRoot.Index)
                && global.Bones[b.Parent].Global.GetRotationIdentityError() <= 1e-4f).ToList();
            var cab = around.Where(b => CabBone(b.Name) && !around.Any(up => up.Index != b.Index && CabBone(up.Name) && IsUnder(skeleton, b.Index, up.Index))).ToList();
            if (cab.Count > 0)
            {
                MoveBones(resource, patch, bones, inverse, locals, skeleton, global, cab, delta);
                result.Add((cab, delta));
                moved.Add(FormattableString.Invariant($"cab {delta.Length() * 100:0} cm ({string.Join("+", cab.Select(b => b.Name))})"));
            }
            foreach (var other in around.Where(b => IsOccupantSeat(b.Name)))
            {
                var by = modelBones.TryGetValue(other.Name, out var own) ? (fit?.Apply(own) ?? own) - global.Bones[other.Index].Global.Translation : delta;
                if (by.Length() > CabinReach)
                    by = delta;
                MoveBones(resource, patch, bones, inverse, locals, skeleton, global, [other], by);
                result.Add(([other], by));
                moved.Add(FormattableString.Invariant($"{other.Name} {by.Length() * 100:0} cm (x {by.X * 100:+0.0;-0.0} y {by.Y * 100:+0.0;-0.0} z {by.Z * 100:+0.0;-0.0})"));
            }
        }
    }

    // A ground vehicle's cab bone that goes with its driver's seat (see MoveHinges): pedals, visor, mirror, lamps, a second
    // seat frame (bus2's seatbase_lf); not the steering, which goes to the model's own.
    internal static bool CabBone(string bone) => new[] { "gas_mover", "brake_mover", "clutch_mover", "sunvisor_", "mirror_mover", "interiorlight", "dashglow", "seatbase_lf" }
        .Any(prefix => bone.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    static Dictionary<string, Gta6DonorDoor> DonorDoors(Gta6Resource resource, long drawable, Gta6Skeleton skeleton, Skeleton global)
    {
        var limits = JointLimits(resource, drawable);
        var doors = skeleton.Bones.Where(b => Gta6DoorAxes.IsDoor(b.Name)).ToList();
        return Gta6VehicleDoors.Turns(doors.ToDictionary(b => b.Name, b => global.Bones[b.Index].Global.Translation, StringComparer.OrdinalIgnoreCase),
            doors.Where(b => limits.TryGetValue(b.Id, out var limit) && Vector3.Distance(limit.Min, limit.Max) >= 1e-3f)
                .ToDictionary(b => b.Name, b => DoorAxis(resource, drawable, global, b, limits) is var axis && MathF.Abs(axis.Z) > 0.7f ? MathF.Sign(axis.Z) : 0, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A body's doors: their hinges and the way they turn (see <see cref="Gta6VehicleDoors"/>).</summary>
    public static IReadOnlyDictionary<string, Gta6DonorDoor> DonorDoors(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        return header < 0 ? new Dictionary<string, Gta6DonorDoor>() : Gta6Skeleton.Read(resource, header) is var skeleton
            ? DonorDoors(resource, drawable, skeleton, skeleton.ToSkeleton()) : [];
    }

    /// <summary>The bones of a body or part (the joaat of their names), none of its geometry read.</summary>
    public static HashSet<uint> BoneIds(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        return header < 0 ? [] : [.. Gta6Skeleton.Read(resource, header).Bones.Select(b => b.Id)];
    }

    /// <summary>
    /// Where on an aircraft a donor lamp bone belongs (see MoveAircraftLights): "left" or "right" (a wing tip), "fin left" or
    /// "fin right" (a fin's top, above the wing tips at <paramref name="tipHeight"/>), on the middle at the very rear
    /// (behind <paramref name="rear"/>) "tail", unless it is the highest lamp there (<paramref name="rearTop"/>) and above
    /// <paramref name="middle"/> ("top": polmav's strobelight_4 at its boom's end is its tail light, siren3 above it on the
    /// fin its top one), elsewhere "top" above <paramref name="middle"/> or "belly"; null for a bone that is no navigation
    /// light, strobe or beacon (or is a lamp's glass). <paramref name="at"/> is the bone's place, <paramref name="half"/> the
    /// donor's half width.
    /// </summary>
    internal static string? LampAnchor(string bone, Vector3 at, float half, float? tipHeight, float middle, float rear = float.MinValue, float rearTop = float.MinValue)
    {
        string name = bone.ToLowerInvariant();
        if (name.EndsWith("_glass", StringComparison.Ordinal))
            return null;
        if (name.StartsWith("navlight_ls", StringComparison.Ordinal))
            return "left";
        if (name.StartsWith("navlight_rs", StringComparison.Ordinal))
            return "right";
        if (name.StartsWith("navlight_top", StringComparison.Ordinal))
            return "top";
        if (name.StartsWith("navlight", StringComparison.Ordinal))
            return "tail";
        if (!name.StartsWith("strobe", StringComparison.Ordinal) && !name.StartsWith("siren", StringComparison.Ordinal) && !name.StartsWith("beacon", StringComparison.Ordinal))
            return null;
        if (MathF.Abs(at.X) > 0.3f * half)
            return tipHeight is { } height && at.Z > height + 0.5f ? (at.X < 0 ? "fin left" : "fin right") : at.X < 0 ? "left" : "right";
        if (at.Y < rear)
            return at.Z > middle && at.Z >= rearTop - 0.5f ? "top" : "tail";
        return at.Z > middle ? "top" : "belly";
    }

    // An aircraft's lamps on the model's (2026-12-17): the game lights a plane's or helicopter's navigation lights, strobes
    // and beacons at the donor's lamp bones, which stayed where the donor has them: on the F-22 lazer's red and green lights
    // at its intakes and a strobe 2.4 m off a fin, none on the wing tips; the Cessna 182's at mammatus's tips, 2 m past its
    // own. Each moves (with its glass) to where the model has that lamp: navlight_ls (red) to the model's left wing tip,
    // navlight_rs (green) the right, navlight_bs and navlight (white) its tail; a strobe or beacon (strobelight_*, siren*:
    // GTA V and GTA VI give their wing-tip, tail and belly lamps these names) by where the donor has it: on a wing tip to the
    // model's of that side, on a fin top (above the tips) to the model's highest point on that side, on the middle above to
    // its top, below to its belly; a headlight or landing light (headlight_*, landinglight_*) to the model's bone of its
    // name. The model's places: its lamp geometry and lamp bones (navlight*, strobelight*, siren*, beacon*, wingtip_*: the
    // Cessna 182 draws its tip and tail lights on one bone, navlights, at the vehicle's origin), else its body's extremes.
    static void MoveAircraftLights(Gta6Resource resource, byte[] patch, long bones, long inverse, long locals, Gta6Skeleton skeleton, Skeleton global,
        IReadOnlyList<Gta6VehiclePart> parts, IReadOnlyDictionary<string, Vector3> modelBones, Gta6VehicleFit? fit,
        List<(List<Gta6Bone> Roots, Vector3 Delta)> result, List<string> notes)
    {
        static string Head(string bone) => bone.Split('.')[0].ToLowerInvariant();
        static bool Running(string bone) => bone.StartsWith("wheel", StringComparison.Ordinal) || bone.Contains("gear", StringComparison.Ordinal) || bone.StartsWith("steer", StringComparison.Ordinal)
            || bone.StartsWith("landing", StringComparison.Ordinal) || bone.StartsWith("landgear", StringComparison.Ordinal) || bone.StartsWith("rotor_", StringComparison.Ordinal)
            || bone.StartsWith("prop_", StringComparison.Ordinal) || bone.StartsWith("susp", StringComparison.Ordinal) || bone.StartsWith("strut", StringComparison.Ordinal)
            || bone.StartsWith("skid", StringComparison.Ordinal) || bone.StartsWith("weapon", StringComparison.Ordinal);
        static bool LampName(string bone) => bone.StartsWith("navlight", StringComparison.Ordinal) || bone.StartsWith("strobe", StringComparison.Ordinal)
            || bone.StartsWith("siren", StringComparison.Ordinal) || bone.StartsWith("beacon", StringComparison.Ordinal);
        var body = parts.Where(p => p.Category is not (Gta6VehiclePart.Glass or Gta6VehiclePart.Decal) && !Running(Head(p.Bone))).SelectMany(p => p.Positions).ToList();
        if (body.Count == 0)
            return;
        float half = body.Max(p => MathF.Abs(p.X));
        // (Lamps by name only: the Cessna 182's cabin lights, glowing parts too, took mammatus's belly beacon into its cabin.)
        var candidates = parts.Where(p => LampName(Head(p.Bone))).SelectMany(p => p.Positions)
            .Concat(modelBones.Where(b => LampName(b.Key.ToLowerInvariant()) || b.Key.StartsWith("wingtip_", StringComparison.OrdinalIgnoreCase))
                .Select(b => fit?.Apply(b.Value) ?? b.Value).Where(p => p.LengthSquared() > 0.01f)).ToList();
        // The middle of the points within 30 cm of the extreme one, of the candidates passing the test, else of the body's.
        Vector3? Extreme(Func<Vector3, bool> where, Func<Vector3, float> by, bool fromBody = false)
        {
            var pool = (fromBody ? body : candidates).Where(where).ToList();
            if (pool.Count == 0)
                return fromBody ? null : Extreme(where, by, true);
            float best = pool.Max(by);
            var near = pool.Where(p => best - by(p) < 0.3f).ToList();
            return near.Aggregate(Vector3.Zero, (sum, p) => sum + p) / near.Count;
        }
        // (The middle line: within 3% of the half span, at least 30 cm; with 15%, the 747's belly beacons went to a gear
        // fairing 0.8 m off the middle, 2026-12-17.)
        float centre = Math.Max(0.3f, 0.03f * half);
        // A top or belly lamp of the model's, unless the body reaches more than half a metre past it (the 747 has no lamp on
        // its fin's top, where jet2 has its tail beacon: the body's top there).
        static Vector3? Outermost(Vector3? lamp, Vector3? body, int up) => lamp is { } l && body is { } b && (b.Z - l.Z) * up > 0.5f ? body : lamp ?? body;
        // (A top or belly lamp near its own place along the length: mammatus's belly beacon, under its cabin, went to the
        // Cessna 182's nose leg, the lowest point on its middle.)
        float reach = 0.15f * (body.Max(p => p.Y) - body.Min(p => p.Y));
        // (A top lamp among the model's lamps above its middle, a belly one below: the 747's belly beacon was the one lamp
        // on its middle near jet2's top beacon, 2026-12-17.)
        float modelMiddle = body.Average(p => p.Z);
        Vector3? Place(string anchor, float along) => anchor switch
        {
            "left" => Extreme(p => p.X < -0.6f * half, p => -p.X),
            "right" => Extreme(p => p.X > 0.6f * half, p => p.X),
            "tail" => Extreme(p => MathF.Abs(p.X) < centre, p => -p.Y),
            "top" => Outermost(Extreme(p => MathF.Abs(p.X) < centre && MathF.Abs(p.Y - along) < reach && p.Z > modelMiddle, p => p.Z),
                Extreme(p => MathF.Abs(p.X) < centre && MathF.Abs(p.Y - along) < reach, p => p.Z, true), 1),
            "belly" => Outermost(Extreme(p => MathF.Abs(p.X) < centre && MathF.Abs(p.Y - along) < reach && p.Z < modelMiddle, p => -p.Z),
                Extreme(p => MathF.Abs(p.X) < centre && MathF.Abs(p.Y - along) < reach, p => -p.Z, true), -1),
            "fin left" => Extreme(p => p.X < -centre, p => p.Z, true),
            "fin right" => Extreme(p => p.X > centre, p => p.Z, true),
            _ => null,
        };
        // How wide the donor is, where its wing tips are (their height, for a lamp above them on a fin) and its middle height.
        var donorPlaces = skeleton.Bones.Select(b => global.Bones[b.Index].Global.Translation).ToList();
        float donorHalf = donorPlaces.Max(p => MathF.Abs(p.X));
        var tips = skeleton.Bones.Where(b => b.Name.StartsWith("wingtip_", StringComparison.OrdinalIgnoreCase)).Select(b => global.Bones[b.Index].Global.Translation).ToList();
        float? tipHeight = tips.Count > 0 ? tips.Average(t => t.Z) : null;
        // (Its body's middle height: between its wing tips and its pilot's seat, else its bones' middle. jet2's tail fin
        // reaches 10.9 m, and by its bones' middle its top beacon on the cabin, at 3.2 m, was a belly one, 2026-12-17.)
        var donorSeat = skeleton.Bones.FirstOrDefault(b => b.Name.Equals("seat_dside_f", StringComparison.OrdinalIgnoreCase)) is { } seatBone ? global.Bones[seatBone.Index].Global.Translation.Z : (float?)null;
        float donorMiddle = tipHeight is { } tipZ && donorSeat is { } seatZ ? (tipZ + seatZ) / 2 : (donorPlaces.Min(p => p.Z) + donorPlaces.Max(p => p.Z)) / 2;
        float donorRear = donorPlaces.Min(p => p.Y) + 0.05f * (donorPlaces.Max(p => p.Y) - donorPlaces.Min(p => p.Y));
        float rearTop = skeleton.Bones.Where(b => b.Name.StartsWith("strobe", StringComparison.OrdinalIgnoreCase) || b.Name.StartsWith("siren", StringComparison.OrdinalIgnoreCase)
                || b.Name.StartsWith("beacon", StringComparison.OrdinalIgnoreCase) || b.Name.StartsWith("navlight", StringComparison.OrdinalIgnoreCase))
            .Select(b => global.Bones[b.Index].Global.Translation).Where(p => p.Y < donorRear && MathF.Abs(p.X) < 0.3f * donorHalf).Select(p => p.Z).DefaultIfEmpty(float.MinValue).Max();
        var movedLamps = new List<string>();
        foreach (var bone in skeleton.Bones)
        {
            string name = bone.Name.ToLowerInvariant();
            // (Moved with a part already, as lazer's headlight_l on its nose gear door: from where that left it.)
            var before = result.Where(r => r.Roots.Any(root => IsUnder(skeleton, bone.Index, root.Index))).Aggregate(Vector3.Zero, (sum, r) => sum + r.Delta);
            var at = global.Bones[bone.Index].Global.Translation + before;
            bool lamp = (name.StartsWith("headlight", StringComparison.Ordinal) || name.StartsWith("landinglight", StringComparison.Ordinal)
                || name.StartsWith("taxilight", StringComparison.Ordinal)) && !name.EndsWith("_glass", StringComparison.Ordinal);
            // (A lamp of the model's own of its name first: the AS350 has polmav's siren1..4, its siren4 the nose's. Then the
            // middle of the model's lamps put on it: the 747's extralight_1..4 on jet2's landinglight_l and _r.)
            var anchor = LampAnchor(bone.Name, at, donorHalf, tipHeight, donorMiddle, donorRear, rearTop);
            var onIt = parts.Where(p => p.Category == Gta6VehiclePart.Light && Head(p.Bone) == name).SelectMany(p => p.Positions).ToList();
            Vector3? wanted = !(lamp || anchor != null) ? null
                : modelBones.TryGetValue(bone.Name, out var own) && own.LengthSquared() > 0.01f ? fit?.Apply(own) ?? own
                : onIt.Count > 0 ? onIt.Aggregate(Vector3.Zero, (sum, p) => sum + p) / onIt.Count
                : anchor != null ? Place(anchor, at.Y) : null;
            if (wanted is not { } to || bone.Parent < 0 || global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
                continue;
            var delta = to - at;
            if (delta.Length() < 0.05f)
                continue;
            var roots = new List<Gta6Bone> { bone };
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta, before);
            result.Add((roots, delta));
            movedLamps.Add(FormattableString.Invariant($"{bone.Name} {delta.Length() * 100:0} cm (to {to.X:0.00}, {to.Y:0.00}, {to.Z:0.00}; {copies} copies)"));
        }
        if (movedLamps.Count > 0)
            notes.Add($"Aircraft lamps moved to the model's: {string.Join(", ", movedLamps)}.");
    }

    // A ground vehicle's lamps on the model's (2026-12-20): the game lights each lamp at the donor's lamp bone, which stayed
    // where the donor has it while the model's lamp faces went onto it (see LampOf): kim4's front indicators blinked on its
    // bonnet, 27 cm behind and 10 cm above its lenses, at fr36's; its tail and reversing lights were 14 to 18 cm off. Each
    // lamp bone (with its glass, under it) moves to the middle of the model's lamp faces on it, else to the model's bone of
    // its name (kim4's rear indicators, drawn within its tail lamps), from wherever a hinge already left it. The plate's
    // lamps go with the plate (see PlatesOnBones). The lamps' glow points, in the class registry, move with their bones at
    // install (see Gta6VehicleRegistry.MoveLights).
    static void MoveLamps(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton, IReadOnlyDictionary<string, Vector3> targets,
        List<(List<Gta6Bone> Roots, Vector3 Delta)> hinges, List<string> notes)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        var global = skeleton.ToSkeleton();
        var moved = new List<string>();
        var stayed = new List<string>();
        foreach (var bone in skeleton.Bones)
        {
            if (!targets.TryGetValue(bone.Name, out var to) || bone.Parent < 0 || global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f)
                continue;
            var before = hinges.Where(h => h.Roots.Any(r => IsUnder(skeleton, bone.Index, r.Index))).Aggregate(Vector3.Zero, (sum, h) => sum + h.Delta);
            var delta = to - global.Bones[bone.Index].Global.Translation - before;
            if (delta.Length() < 0.01f)
                continue;
            if (delta.Length() > LampReach)
            {
                stayed.Add(FormattableString.Invariant($"{bone.Name} ({delta.Length() * 100:0} cm)"));
                continue;
            }
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, [bone], delta, before);
            hinges.Add(([bone], delta));
            moved.Add(FormattableString.Invariant($"{bone.Name} {delta.Length() * 100:0} cm (to {to.X:0.00}, {to.Y:0.00}, {to.Z:0.00}; {copies} copies)"));
        }
        if (moved.Count > 0)
            notes.Add($"Lamps moved to the model's: {string.Join(", ", moved)}.");
        if (stayed.Count > 0)
            notes.Add($"Lamps left at the donor's (the model's more than {LampReach * 100:0} cm away): {string.Join(", ", stayed)}.");
    }

    /// <summary>
    /// Where each donor lamp bone (of <paramref name="donorBones"/>; not a lamp's glass, not a plate lamp) belongs on the model:
    /// the middle of the model's lamp parts on it, else the model's bone of its name (through <paramref name="fit"/>); a side
    /// brake or reversing lamp with neither, its side's tail lamp's place.
    /// </summary>
    internal static Dictionary<string, Vector3> LampTargets(IEnumerable<Gta6VehiclePart> parts, IEnumerable<string> donorBones,
        IReadOnlyDictionary<string, Vector3>? modelBones, Func<Vector3, Vector3> fit)
    {
        var onBones = parts.Where(p => p.Category == Gta6VehiclePart.Light && p.Positions.Length > 0)
            .GroupBy(p => p.Bone.Split('.')[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Positions).ToList(), StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, Vector3>();
        foreach (string bone in donorBones)
        {
            string name = bone.ToLowerInvariant();
            if (!IsLampName(name) || name.Contains("glass", StringComparison.Ordinal) || name.StartsWith("platelight", StringComparison.Ordinal))
                continue;
            if (onBones.TryGetValue(bone, out var points))
                targets[bone] = points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / points.Count;
            else if (modelBones != null && modelBones.FirstOrDefault(b => string.Equals(b.Key, bone, StringComparison.OrdinalIgnoreCase)) is { Key: not null } own
                && own.Value.LengthSquared() > 0.01f)
                targets[bone] = fit(own.Value);
        }
        // (A side brake or reversing lamp the model draws in its tail lamp: buffalo6's brake strips, 12 points each across
        // its boot lid, glowed along 2015polstang's spoiler, 2026-12-20.)
        foreach (string bone in donorBones.Where(b => !targets.ContainsKey(b)))
        {
            string name = bone.ToLowerInvariant();
            if (!IsLampName(name) || name.Contains("glass", StringComparison.Ordinal) || !(name.StartsWith("brakelight_", StringComparison.Ordinal) || name.StartsWith("reversinglight_", StringComparison.Ordinal)))
                continue;
            char side = name.Length > name.IndexOf('_') + 1 ? name[name.IndexOf('_') + 1] : 'm';
            if (side is 'l' or 'r' && targets.FirstOrDefault(t => string.Equals(t.Key, "taillight_" + side, StringComparison.OrdinalIgnoreCase)) is { Key: not null } tail)
                targets[bone] = tail.Value;
        }
        return targets;
    }

    // How far a ground vehicle's lamp bone may be moved to the model's lamp: kim4's third brake light, at the top of its rear
    // window, is a metre from fr36's on its boot lid (which the light would leave as the lid opens).
    const float LampReach = 0.5f;

    // How far a door turned to the model's hinge axis may have its hinge moved: the 300 SL's gullwing hinge, at the roof
    // over the cabin's middle, is 1.53 m from comet7's at its A-pillar's foot.
    const float TurnedHingeReach = 2f;

    // How far a rotor may be moved to the model's hub.
    const float RotorReach = 2f;

    // How far an exhaust's emitter may be moved to the model's exhaust.
    const float ExhaustReach = 3f;

    static bool IsExhaustName(string name) => name.Equals("exhaust", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("exhaust_", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(8), out _);

    // How far a plane's control surface, propeller, landing gear leg or gear door may be moved to the model's hinge line or
    // hub: 1.5 m, or the share of the plane's half span when that is more.
    const float SurfaceReach = 1.5f;
    const float SurfaceReachShare = 0.12f;

    // How far from the donor's gear door of its name a model's may be and still take it (see PlanePartsOnDonor).
    const float GearDoorReach = 3f;

    // How far a plane's cockpit may be moved to the model's pilot's seat.
    const float CabinReach = 2.5f;

    // An occupant's seat bone (seat_dside_f, seat_pside_r1...), not a seat's own parts (seat_base_lf, seat_back_lf): the C2
    // bus's driver's seat climbed no further than itself, its mover (bus2's seat_base_lf_mover) holding seat_base_lf too, and
    // its driver stayed on the hood (2026-12-17).
    static bool IsOccupantSeat(string name) => name.StartsWith("seat_dside", StringComparison.OrdinalIgnoreCase) || name.StartsWith("seat_pside", StringComparison.OrdinalIgnoreCase);

    // Whether a panel's hinge (at, off the model's by delta) is moved to the model's: a plane's within its cabin's reach,
    // another vehicle's bonnet and boot within half a metre, its doors within DoorReach on their own side. The C2 bus's
    // front doors, 2.5 m behind bus2's, opened in the air ahead of its bumper (2026-12-22); its stop sign, which its model
    // has as a door on the left where bus2 has one on the right, is no door of bus2's. A door known to turn the model's way
    // (turnsAlike) moves however far: its rear door, 5.6 m.
    internal static bool HingeMoves(string panel, Vector3 at, Vector3 delta, float? planeReach, bool turnsAlike = false) =>
        planeReach is { } plane ? delta.Length() <= plane
        : panel.StartsWith("door_", StringComparison.Ordinal) ? delta.Length() <= 0.5f || (turnsAlike || delta.Length() <= DoorReach) && at.X * (at.X + delta.X) > 0
        : delta.Length() <= 0.5f;

    const float DoorReach = 3f;

    // How far a ground vehicle's driver's seat or steering wheel must be from the model's to be moved there.
    internal const float DriverReach = 0.4f;

    // A plane's cockpit bone: a seat, yoke, throttle or pedal (or its mover), not the dials, lights or glass.
    static bool CockpitBone(string bone) => new[] { "seat_", "yoke_", "throttle", "brake_", "stick", "pedal" }
        .Any(prefix => bone.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    // How far a boat's propeller, rudder, seat or steering may be moved to the model's.
    const float BoatReach = 3f;

    // A boat's propellers and rudders, seats and steering on the model's (2026-12-17). The game spins a propeller about its
    // bone (static_prop, static_prop2) and swings a rudder about its own (rudder, rudder2), and the model's blades and
    // rudder blades, drawn on those bones, turn about them wherever they are: the fit puts the hull on the donor's, not its
    // stern gear (the Tecnomar's propellers are 1.3 m out from its middle, calder's 2.9 m). It sits the driver and
    // passengers on the seat bones and puts the driver's hands on the steering wheel or handlebars, which the model's wheel
    // turns about. So each of those donor bones with one of the model's name moves to the model's (with its parent when it
    // sits at the parent's place: calder's static_prop under static_prop_parent, steeringwheel under steer_parent), and the
    // throttle and drive levers beside the wheel (the hands' targets: throttle_boat_mover, drive_selector_mover) with it.
    static void MoveBoatBones(Gta6Resource resource, byte[] patch, long bones, long inverse, long locals, Gta6Skeleton skeleton, Skeleton global,
        IReadOnlyDictionary<string, Vector3> modelBones, Gta6VehicleFit? fit, List<string> notes, List<(List<Gta6Bone> Roots, Vector3 Delta)> result, List<string> moved, float boatReach, Vector3? seatAt)
    {
        var done = new List<Gta6Bone>();
        Vector3? steered = null;
        bool Move(Gta6Bone root, Vector3 delta, string what)
        {
            if (delta.Length() > boatReach || root.Parent >= 0 && global.Bones[root.Parent].Global.GetRotationIdentityError() > 1e-4f)
            {
                notes.Add(FormattableString.Invariant($"Boat: {what} is {delta.Length() * 100:0} cm from the model's: left as the donor's."));
                return false;
            }
            var roots = new List<Gta6Bone> { root };
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, roots, delta);
            done.Add(root);
            result.Add((roots, delta));
            moved.Add(FormattableString.Invariant($"{what} {delta.Length() * 100:0} cm (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; {root.Name}, {copies} copies)"));
            return true;
        }
        foreach (var bone in skeleton.Bones.Where(b => Gta6VehicleDonors.IsBoatDriveBone(b.Name) || b.Name.StartsWith("seat_", StringComparison.OrdinalIgnoreCase)
            || b.Name.Equals("steeringwheel", StringComparison.OrdinalIgnoreCase) || b.Name.Equals("handlebars", StringComparison.OrdinalIgnoreCase)))
        {
            if (!modelBones.TryGetValue(bone.Name, out var wanted))
                continue;
            var root = bone.Translation == Vector3.Zero && bone.Parent > 0 ? skeleton.Bones[bone.Parent] : bone;
            if (done.Any(d => IsUnder(skeleton, root.Index, d.Index)))
                continue;
            // (The driver's seat bone where the donor's clips have it, for a driver moved by a seat record: see Gta6VehicleSeats.Reach.)
            var delta = (seatAt is { } clipSeat && bone.Name.Equals("seat_dside_f", StringComparison.OrdinalIgnoreCase) ? clipSeat : fit?.Apply(wanted) ?? wanted)
                - global.Bones[bone.Index].Global.Translation;
            bool steering = bone.Name.Equals("steeringwheel", StringComparison.OrdinalIgnoreCase) || bone.Name.Equals("handlebars", StringComparison.OrdinalIgnoreCase);
            if (delta.Length() >= 0.01f && Move(root, delta, bone.Name.ToLowerInvariant()) && steering)
                steered = delta;
        }
        if (steered is not { } lever)
            return;
        foreach (var bone in skeleton.Bones.Where(b => b.Parent == 0 && (b.Name.StartsWith("throttle", StringComparison.OrdinalIgnoreCase)
            || b.Name.StartsWith("drive_selector", StringComparison.OrdinalIgnoreCase)) && !done.Any(d => IsUnder(skeleton, b.Index, d.Index))))
            Move(bone, lever, bone.Name.ToLowerInvariant());
    }

    // The axis of its bone a plane's moving part turns about (0 x, 1 y, 2 z), or -1 for any other bone.
    static int PlaneAxis(string bone) => bone.ToLowerInvariant() switch
    {
        "aileron_l" or "aileron_r" or "elevator_l" or "elevator_r" or "flap_l" or "flap_r" or "airbrake_l" or "airbrake_r" => 0,
        "rudder" or "rudder_2" => 2,
        var name when Gta6VehicleDonors.Propellers([name]) == 1 => 1,
        _ => -1,
    };

    // A door the model (or the donor) opens its own way (2026-12-16). Both games turn a door about its bone's own z axis,
    // within the rotation limit the drawable keeps for it (GTA VI: drawable +90, see JointLimits; a car door's z from -72
    // to 0 degrees on the driver's side, 0 to 72 on the other), so the way a door opens is its bone's orientation. GTA V mods
    // turn the bone (the 300 SL's door_dside_f lies with its z along the car at the roof: a gullwing; the AMG One's leans
    // its z along the A-pillar: butterfly doors), and so does Rockstar: vitello's scissor doors are door bones turned 30
    // degrees off lying across the car (z (0.87, 0, 0.5) on the driver's side), with the limits and flags of any car's
    // doors and nothing else in the fragment holding the axis; their doorcard, handle, mirror and window bones are turned
    // back the other way, square in the vehicle. Every other GTA VI car door stands square, z up (all door, bonnet and boot
    // bones of levels.rpf's vehicles): the model's gullwing and butterfly doors have no donor of their kind.
    //
    // So the donor's door bone is turned as vitello's are: its axis (signed by the way its limit opens) onto the model's
    // (signed the same way) by the least turn, at the model's hinge. The hinge (the door bone, or its droop parent when the
    // door sits on it) moves there, and with it the bones sitting on the hinge (doorcard); everything else under the door
    // (handle, mirror, window, lamps) stays where it is in the vehicle, its local transform rewritten against the turned
    // door as vitello's are. Written: the bone records (+00 rotation, +10 translation) and local matrices (3x3 and
    // translation; the rows' fourth lanes kept) of those bones, the inverse binds of the bones that moved, every copy of the
    // hinge's place outside the skeleton (as MoveBones), and the door's rotation in the fragment's {place, w; rotation;
    // u16 at +22 the bone index} records (vitello +0x156C0). The collision pieces keep their matrices: a piece's frame
    // needn't be its bone's (comet7's door piece isn't at its hinge).
    static string TurnDoor(Gta6Resource resource, byte[] patch, long bones, long inverse, long locals, Gta6Skeleton skeleton, Skeleton global,
        Gta6Bone door, Gta6Bone hinge, Vector3 delta, Vector3 donorAxis, Vector3 modelAxis, bool aboutUpright)
    {
        void Write(long at, float value) => BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at), value);
        var oldPose = global.Bones[door.Index].Global;
        var from = oldPose.Translation;
        var to = from + delta;
        // The least turn taking the donor's signed axis onto the model's reversed (half a turn about the door's own x when
        // opposite): the GTA V model's axis, signed by its limit as Sollumz reads it, opens the other way round in GTA VI.
        // Onto the model's axis as it was, the 300 SL's gullwings opened downward under the sill (2026-12-16). (Written
        // conjugated instead, which for that quarter turn about x is the same, the AMG One's slanted butterfly doors took
        // axes 55 degrees off, the vertical part reversed, and the right one stood open at spawn.)
        // That holds for a door turning about its bone's z. A jet's canopy turns about its bone's x, which both games open the
        // same way (lazer's 0 to 55 degrees about +x at its rear: up; the F-22's the same): reversed, lazer's bone went half
        // round and the F-22's canopy opened down into the jet and was lost (2026-12-21).
        var turn = DoorTurn(oldPose, donorAxis, modelAxis, aboutUpright, out bool donorUpright);
        var doorPose = oldPose;
        doorPose.Translation = Vector3.Zero;
        doorPose *= Matrix4x4.CreateFromQuaternion(turn);
        // Twisted about the new axis so the door's forward (y) still points as far forward as it can, as vitello's turned
        // doors keep theirs (y (0, 1, 0), z tilted across): by the least turn the AMG One's slanted butterfly doors took y
        // pointing down and sideways, and its right door stood open at spawn (only it turned: open; neither: both shut,
        // 2026-12-17). A door whose axis lies along the car (the 300 SL's gullwings) keeps the least turn, and so does one
        // that doesn't turn about its z.
        if (donorUpright)
        {
            var z = Vector3.Normalize(new Vector3(doorPose.M31, doorPose.M32, doorPose.M33));
            var forward = Vector3.Normalize(new Vector3(oldPose.M21, oldPose.M22, oldPose.M23));
            var y = forward - Vector3.Dot(forward, z) * z;
            if (y.Length() > 0.3f)
            {
                y = Vector3.Normalize(y);
                var x = Vector3.Cross(y, z);
                doorPose = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            }
        }
        doorPose.Translation = to;
        var news = new Dictionary<int, Matrix4x4> { [door.Index] = doorPose };
        foreach (var bone in skeleton.Bones.Where(b => b.Index != door.Index && (b.Index == hinge.Index
            || IsUnder(skeleton, b.Index, door.Index) && Vector3.DistanceSquared(global.Bones[b.Index].Global.Translation, from) < 1e-8f)))
        {
            var pose = global.Bones[bone.Index].Global;
            pose.Translation = to;
            news[bone.Index] = pose;
        }
        Matrix4x4 Pose(int index) => news.TryGetValue(index, out var pose) ? pose : global.Bones[index].Global;
        // Each bone that moved or hangs from one: its local transform against its parent's new pose.
        foreach (var bone in skeleton.Bones.Where(b => news.ContainsKey(b.Index) || b.Parent >= 0 && news.ContainsKey(b.Parent)))
        {
            var local = Pose(bone.Index);
            if (bone.Parent >= 0 && Matrix4x4.Invert(Pose(bone.Parent), out var parent))
                local *= parent;
            if (!Matrix4x4.Decompose(local, out _, out var rotation, out var translation))
                continue;
            long record = bones + bone.Index * 0x50L, matrix = locals + bone.Index * 64L;
            Write(record, rotation.X);
            Write(record + 4, rotation.Y);
            Write(record + 8, rotation.Z);
            Write(record + 12, rotation.W);
            Write(record + 0x10, translation.X);
            Write(record + 0x14, translation.Y);
            Write(record + 0x18, translation.Z);
            var square = Matrix4x4.CreateFromQuaternion(rotation);
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    Write(matrix + row * 16 + column * 4, square[row, column]);
            Write(matrix + 48, translation.X);
            Write(matrix + 52, translation.Y);
            Write(matrix + 56, translation.Z);
        }
        foreach (var (index, pose) in news)
        {
            if (!Matrix4x4.Invert(pose, out var inverted))
                continue;
            long matrix = inverse + index * 64L;
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    Write(matrix + row * 16 + column * 4, inverted[row, column]);
            Write(matrix + 48, inverted.M41);
            Write(matrix + 52, inverted.M42);
            Write(matrix + 56, inverted.M43);
        }
        // The fragment's copies of the hinge's place, and of the door's rotation beside them.
        var oldTurn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(oldPose));
        var newTurn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(doorPose));
        long skeletonStart = Math.Min(bones, Math.Min(inverse, locals)), skeletonEnd = Math.Max(bones + skeleton.Bones.Count * 0x50L, Math.Max(inverse, locals) + skeleton.Bones.Count * 64L);
        int places = 0, turned = 0;
        for (long at = 0; at + 12 <= resource.SystemSize; at += 4)
        {
            if (at >= skeletonStart && at < skeletonEnd || from.LengthSquared() < 1e-6f)
                continue;
            // (Written as a distance below: NaN, which much of the fragment holds, is never near.)
            if (!(Vector3.DistanceSquared(new Vector3(resource.F32(at), resource.F32(at + 4), resource.F32(at + 8)), from) < 1e-9f))
                continue;
            Write(at, to.X);
            Write(at + 4, to.Y);
            Write(at + 8, to.Z);
            places++;
            if (at + 0x24 > resource.SystemSize || resource.U16(at + 0x22) != door.Index)
                continue;
            var copy = new Quaternion(resource.F32(at + 16), resource.F32(at + 20), resource.F32(at + 24), resource.F32(at + 28));
            float match = Quaternion.Dot(copy, oldTurn);
            if (!(MathF.Abs(MathF.Abs(match) - 1) < 1e-3f))
                continue;
            var written = match < 0 ? Quaternion.Negate(newTurn) : newTurn;
            Write(at + 16, written.X);
            Write(at + 20, written.Y);
            Write(at + 24, written.Z);
            Write(at + 28, written.W);
            turned++;
        }
        var newAxis = Vector3.Normalize(new Vector3(doorPose.M31, doorPose.M32, doorPose.M33));
        float off = MathF.Acos(Math.Clamp(Vector3.Dot(donorAxis, modelAxis), -1, 1)) * 180 / MathF.PI;
        return FormattableString.Invariant($"{door.Name} turned to open as the model's ({Gta6DoorAxes.Name(donorAxis)} to {Gta6DoorAxes.Name(modelAxis)}, {off:0} degrees: ")
            + FormattableString.Invariant($"its z now ({newAxis.X:0.00}, {newAxis.Y:0.00}, {newAxis.Z:0.00})) and its hinge moved {delta.Length() * 100:0} cm ")
            + FormattableString.Invariant($"(x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}; ")
            + $"{string.Join("+", news.Keys.Order().Select(i => skeleton.Bones[i].Name))} moved, "
            + $"{skeleton.Bones.Count(b => b.Parent >= 0 && news.ContainsKey(b.Parent) && !news.ContainsKey(b.Index))} bones under it kept in place, "
            + $"{places} copies of its place, {turned} of its turn)";
    }

    // The doors TurnDoor turned, and the window bones under such a panel (2026-12-20): kept where they were in the vehicle,
    // their local transforms rewritten against the turned door, but the donor's rig still drives its window movers from the donor's
    // own: the 300 SL's gullwing door windows, on window_lf and window_rf, hung in the air tens of
    // metres from the car, translucent panels with the glass's tint bands. A door counts as turned when its bone record's
    // rotation is no longer the donor's.
    static List<Gta6Bone> TurnedDoors(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton)
    {
        long header = resource.PointerAt(drawable + 0x18);
        long bones = header < 0 ? -1 : resource.PointerAt(header + 0x28);
        return bones < 0 ? [] : [.. skeleton.Bones.Where(b => b.Name.StartsWith("door_", StringComparison.OrdinalIgnoreCase)
            && !resource.Slice(bones + b.Index * 0x50L, 16).SequenceEqual(patch.AsSpan((int)(bones + b.Index * 0x50L), 16)))];
    }

    static HashSet<int> WindowsUnder(Gta6Skeleton skeleton, IReadOnlyList<Gta6Bone> panels) =>
        [.. skeleton.Bones.Where(b => b.Name.StartsWith("window_", StringComparison.OrdinalIgnoreCase) && panels.Any(p => IsUnder(skeleton, b.Index, p.Index))).Select(b => b.Index)];

    // The model's parts on those window bones go on their door: the glass moves with the door, as it opens, and keeps its
    // window's values (TransferGlass leaves it off the window bone).
    static List<Gta6VehiclePart> DoorGlassOnDoors(List<Gta6VehiclePart> parts, Gta6Skeleton skeleton, HashSet<int> stillWindows, List<string> notes)
    {
        if (stillWindows.Count == 0)
            return parts;
        var moved = new SortedSet<string>();
        var result = parts.Select(part =>
        {
            int bone = BoneIndex(skeleton, part.Bone);
            if (!stillWindows.Contains(bone))
                return part;
            var door = skeleton.Bones[bone];
            while (door.Parent >= 0 && !door.Name.StartsWith("door_", StringComparison.OrdinalIgnoreCase))
                door = skeleton.Bones[door.Parent];
            moved.Add($"{part.Bone} -> {door.Name}");
            return part with { Bone = door.Name };
        }).ToList();
        if (moved.Count > 0)
            notes.Add($"Windows of doors turned to open the model's way, on their doors (the donor's rig drives the window bones from its own doors): {string.Join(", ", moved)}.");
        return result;
    }

    // How far a panel may be off its place in the far body unseen: a line of a 1440-line picture 50 degrees high at 125 m,
    // where the game changes to that body.
    const float FarOff = 0.08f;

    // The panels (doors, bonnet, boot) of the far body that can't stay on their own bone (2026-12-23). From there on the
    // donor's far rig (VehicleController_<donor>_LOD3, in pipelined@source.zrd) puts them at places of its own, the donor's
    // hinges, whatever the body's skeleton says: the school bus's front door, its hinge moved 2.33 m to the model's, hung
    // that far ahead of the bus at 150 m, and stood right at 100. So one whose hinge was moved further than shows there, or
    // that was turned to open its own way, is drawn as part of the hull: it doesn't open that far away.
    // The whole solution would be a far rig of the addon's own, with its hinges; the donors' are all in one shared file.
    internal static List<Gta6Bone> FarFixedPanels(Gta6Skeleton skeleton, IReadOnlyList<(List<Gta6Bone> Roots, Vector3 Delta)> hingeMoves, IReadOnlyList<Gta6Bone> turnedDoors) =>
        [.. skeleton.Bones.Where(b => FarPanels.Contains(b.Name.ToLowerInvariant())
            && (hingeMoves.Any(m => m.Delta.Length() > FarOff && m.Roots.Any(r => IsUnder(skeleton, b.Index, r.Index))) || turnedDoors.Any(d => d.Index == b.Index)))];

    static readonly string[] FarPanels = ["door_dside_f", "door_dside_r", "door_pside_f", "door_pside_r", "bonnet", "boot"];

    // The model's parts on those panels go on the bone the panel hangs from (past its hinge's own bones). Its lamps stay on
    // theirs, which light them.
    internal static List<Gta6VehiclePart> PanelsOnHull(List<Gta6VehiclePart> parts, Gta6Skeleton skeleton, IReadOnlyList<Gta6Bone> panels, List<string> notes)
    {
        if (panels.Count == 0)
            return parts;
        var moved = new SortedSet<string>();
        var lamps = new SortedSet<string>();
        var result = parts.Select(part =>
        {
            int bone = BoneIndex(skeleton, part.Bone);
            if (bone < 0 || panels.FirstOrDefault(p => IsUnder(skeleton, bone, p.Index)) is not { } panel)
                return part;
            if (part.Category is Gta6VehiclePart.Light or Gta6VehiclePart.Lens)
            {
                lamps.Add(part.Bone);
                return part;
            }
            var hull = panel;
            while (hull.Parent >= 0 && new[] { "door_", "bonnet", "boot" }.Any(p => hull.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                hull = skeleton.Bones[hull.Parent];
            moved.Add($"{panel.Name} -> {hull.Name}");
            return part with { Bone = hull.Name };
        }).ToList();
        if (moved.Count > 0)
            notes.Add($"Far body: panels away from the donor's are part of the hull and don't open that far away (the donor's far rig would put them at its own hinges): {string.Join(", ", moved)}."
                + (lamps.Count > 0 ? $" Lamps left on them: {string.Join(", ", lamps)}." : ""));
        return result;
    }

    // Whether a model's door turns about its bone's z (`own`: the bone's axes), as every car's does; so taken when unknown.
    internal static bool AboutUpright(Vector3 axis, Vector3[]? own) =>
        own is not { Length: 3 } || MathF.Abs(Vector3.Dot(Vector3.Normalize(axis), own[2])) > 0.7f;

    // The turn of a donor's door (standing as `pose`) that opens it as the model's: see TurnDoor.
    internal static Quaternion DoorTurn(Matrix4x4 pose, Vector3 donorAxis, Vector3 modelAxis, bool aboutUpright, out bool donorUpright)
    {
        var x = Vector3.Normalize(new Vector3(pose.M11, pose.M12, pose.M13));
        var z = Vector3.Normalize(new Vector3(pose.M31, pose.M32, pose.M33));
        donorUpright = MathF.Abs(Vector3.Dot(donorAxis, z)) > 0.7f;
        return LeastTurn(donorAxis, aboutUpright ? -modelAxis : modelAxis, donorUpright ? x : z);
    }

    // The least rotation taking unit vector from onto unit vector to; half a turn about across when they are opposite.
    internal static Quaternion LeastTurn(Vector3 from, Vector3 to, Vector3 across)
    {
        float dot = Math.Clamp(Vector3.Dot(from, to), -1, 1);
        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-10f)
            return dot > 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(across, MathF.PI);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }

    // A GTA VI body's rotation limits by bone id (joaat of the name): the drawable's +90 (+28 u32 count, +2C capacity, +30
    // the limits, 0x60 each: +00 the least x, y, z angles (radians; w -pi), +10 the most (w pi), +20 u32 the bone's id).
    // comet7: bonnet x -72..0, boot x 0..72, door_dside_f z -72..0, door_droop_dside_f x 0..5 degrees.
    internal static Dictionary<uint, (Vector3 Min, Vector3 Max)> JointLimits(Gta6Resource resource, long drawable)
    {
        var result = new Dictionary<uint, (Vector3 Min, Vector3 Max)>();
        long joints = resource.PointerAt(drawable + 0x90);
        if (joints < 0)
            return result;
        uint count = resource.U32(joints + 0x28);
        long limits = count == 0 || count > resource.U32(joints + 0x2C) ? -1 : resource.PointerAt(joints + 0x30);
        for (long i = 0; limits >= 0 && i < count; i++)
        {
            long at = limits + i * 0x60;
            result.TryAdd(resource.U32(at + 0x20), (new Vector3(resource.F32(at), resource.F32(at + 4), resource.F32(at + 8)),
                new Vector3(resource.F32(at + 16), resource.F32(at + 20), resource.F32(at + 24))));
        }
        return result;
    }

    // The axis a donor's door bone turns about as it opens, in the vehicle's space, signed so it opens turning positively
    // about it: the axis its limit opens widest about (a door's z), else its z signed as a car's (negative on the driver's side).
    static Vector3 DoorAxis(Gta6Resource resource, long drawable, Skeleton global, Gta6Bone door, Dictionary<uint, (Vector3 Min, Vector3 Max)>? limits = null)
    {
        var pose = global.Bones[door.Index].Global;
        Vector3 Row(int k) => Vector3.Normalize(k switch { 0 => new(pose.M11, pose.M12, pose.M13), 1 => new(pose.M21, pose.M22, pose.M23), _ => new(pose.M31, pose.M32, pose.M33) });
        if (!(limits ?? JointLimits(resource, drawable)).TryGetValue(door.Id, out var limit) || Vector3.Distance(limit.Min, limit.Max) < 1e-3f)
            return Row(2) * (door.Name.Contains("_dside", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
        int k = Enumerable.Range(0, 3).MaxBy(i => limit.Max[i] - limit.Min[i]);
        return Row(k) * (MathF.Abs(limit.Max[k]) >= MathF.Abs(limit.Min[k]) ? 1 : -1);
    }

    /// <summary>Research: each door, bonnet or boot bone's rotation limits (degrees) and its global pose's axes (rows).</summary>
    public static IEnumerable<string> DescribeJoints(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (header < 0)
            yield break;
        var skeleton = Gta6Skeleton.Read(resource, header);
        var global = skeleton.ToSkeleton();
        var limits = JointLimits(resource, drawable);
        static string V(Vector3 v) => FormattableString.Invariant($"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})");
        static Vector3 Deg(Vector3 v) => v * (180 / MathF.PI);
        {
            long joints = resource.PointerAt(drawable + 0x90);
            uint count = joints < 0 ? 0 : resource.U32(joints + 0x28);
            long at = joints < 0 ? -1 : resource.PointerAt(joints + 0x30);
            for (long i = 0; at >= 0 && i < count; i++)
            {
                long record = at + i * 0x60;
                uint id = resource.U32(record + 0x20);
                string name = skeleton.Bones.FirstOrDefault(b => b.Id == id)?.Name ?? $"id {id:X8}";
                yield return $"limit record {i}: {name} min {V(Deg(new(resource.F32(record), resource.F32(record + 4), resource.F32(record + 8))))} max {V(Deg(new(resource.F32(record + 16), resource.F32(record + 20), resource.F32(record + 24))))} +24..+5F {Convert.ToHexString(resource.Slice(record + 0x24, 0x3C))}";
            }
        }
        foreach (var bone in skeleton.Bones.Where(b => b.Name.StartsWith("door", StringComparison.OrdinalIgnoreCase) || b.Name is "bonnet" or "boot"))
        {
            var pose = global.Bones[bone.Index].Global;
            string limit = limits.TryGetValue(bone.Id, out var l) ? $"min {V(Deg(l.Min))} max {V(Deg(l.Max))}" : "no limit";
            yield return $"{bone.Name} parent {(bone.Parent >= 0 ? skeleton.Bones[bone.Parent].Name : "-")} {limit} x {V(new(pose.M11, pose.M12, pose.M13))} y {V(new(pose.M21, pose.M22, pose.M23))} z {V(new(pose.M31, pose.M32, pose.M33))} local rotation {bone.Rotation}";
        }
    }

    /// <summary>
    /// The donor body's door bones (door_dside_f, door_pside_r... not their droop bones) and the axis each turns about as it
    /// opens, in the vehicle's space, signed so the door opens turning positively about it (see TurnDoor).
    /// </summary>
    public static IReadOnlyDictionary<string, Vector3> DoorAxes(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        var result = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (header < 0)
            return result;
        var skeleton = Gta6Skeleton.Read(resource, header);
        var global = skeleton.ToSkeleton();
        var limits = JointLimits(resource, drawable);
        foreach (var bone in skeleton.Bones.Where(b => Gta6DoorAxes.IsDoor(b.Name)))
            result.TryAdd(bone.Name, DoorAxis(resource, drawable, global, bone, limits));
        return result;
    }

    /// <summary>
    /// Whether a donor body's landing gear retracts: a gear leg bone (see <see cref="Gta6VehicleDonors.IsGear"/>) with a
    /// rotation limit (lazer's gear_f x -120..0 degrees; mammatus's fixed gear has none, 2026-12-16).
    /// </summary>
    public static bool RetractingGear(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return false;
        var limits = JointLimits(resource, drawable);
        return Gta6Skeleton.Read(resource, header).Bones.Any(b => Gta6VehicleDonors.IsGear(b.Name)
            && limits.TryGetValue(b.Id, out var limit) && Vector3.Distance(limit.Min, limit.Max) > 1e-3f);
    }

    /// <summary>
    /// A finished body with the movers of its front seats at rest where the donor's rig holds them, for those
    /// <see cref="DriverReach"/> or more from there; everything under them stays. The rig gives each mover its place from its
    /// parent as the donor ships it (<paramref name="donorPlaces"/>), whatever the body's says: the 747's pilot's seat, on a
    /// jet2 made 1.52 times as big, came 15.6 m behind its cockpit (2026-12-23: at 12.982 m, the mover's 29.758 from an
    /// interior the size had moved to -16.779), and the first-person camera with it.
    /// </summary>
    internal static byte[] HoldSeats(byte[] data, ulong flags, uint kind, IReadOnlyDictionary<string, Vector3> donorPlaces, List<string>? notes = null)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return data;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return data;
        var skeleton = Gta6Skeleton.Read(resource, header);
        var global = skeleton.ToSkeleton();
        byte[]? result = null;
        foreach (var mover in skeleton.Bones.Where(b => IsSeatMover(b.Name) && b.Parent >= 0))
        {
            if (!donorPlaces.TryGetValue(mover.Name, out var place) || Vector3.Distance(place, mover.Translation) < DriverReach)
                continue;
            var by = Vector3.TransformNormal(place - mover.Translation, global.Bones[mover.Parent].Global);
            result ??= (byte[])data.Clone();
            MoveBones(resource, result, bones, inverse, locals, skeleton, global, [mover], by);
            foreach (var under in skeleton.Bones.Where(b => b.Parent == mover.Index))
                MoveBones(resource, result, bones, inverse, locals, skeleton, global, [under], -by, by);
            notes?.Add(FormattableString.Invariant($"Seats: {mover.Name} rests where the donor's rig holds it, {by.Length():F2} m from its seat, which stays."));
        }
        return result ?? data;
    }

    internal static bool IsSeatMover(string bone) => bone.StartsWith("seat_", StringComparison.OrdinalIgnoreCase) && bone.EndsWith("_mover", StringComparison.OrdinalIgnoreCase);

    // Moves bones (and everything under them) by delta in the vehicle's space: their translation (+10 of the bone record and
    // the local matrix, in their parent's space), every moved bone's inverse bind, and the fragment's other copies of their
    // global positions. Returns how many such copies moved.
    static int MoveBones(Gta6Resource resource, byte[] patch, long bones, long inverse, long locals, Gta6Skeleton skeleton, Skeleton global,
        List<Gta6Bone> roots, Vector3 delta, Vector3 movedBefore = default)
    {
        void Add(long at, Vector3 v)
        {
            for (int k = 0; k < 3; k++)
                BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)(at + k * 4)), BinaryPrimitives.ReadSingleLittleEndian(patch.AsSpan((int)(at + k * 4))) + v[k]);
        }
        bool Moved(int index) => roots.Any(r => IsUnder(skeleton, index, r.Index));
        foreach (var root in roots)
        {
            // In the parent's space (the same as the vehicle's for the hinges, whose parents are never turned).
            var local = delta;
            if (root.Parent >= 0 && Matrix4x4.Invert(global.Bones[root.Parent].Global, out var parent))
                local = Vector3.TransformNormal(delta, parent);
            Add(bones + root.Index * 0x50L + 0x10, local);
            Add(locals + root.Index * 64L + 48, local);
        }
        // Each moved bone's inverse bind: the inverse of its global bind pose with the hinge moved.
        foreach (var under in skeleton.Bones.Where(b => Moved(b.Index)))
        {
            var pose = global.Bones[under.Index].Global;
            pose.Translation += movedBefore + delta;
            if (!Matrix4x4.Invert(pose, out var inverted))
                continue;
            long at = inverse + under.Index * 64L + 48;
            BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at), inverted.M41);
            BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at + 4), inverted.M42);
            BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at + 8), inverted.M43);
        }
        // The fragment keeps each bone's global position in more tables than the skeleton (a second bone list of
        // {position, rotation, indices} records and global matrix arrays, contender: 0x1C620, 0x49350; contender_hi:
        // 0x1F120, 0x1F9A0): the door's physics hangs from those. Left at the donor's they disagreed with the moved
        // skeleton, and the doors sprang open at the first knock (sierra25, 2026-12-13). Every copy of a moved bone's
        // global position outside the skeleton's own arrays moves with it.
        ReadOnlySpan<byte> templateBytes(long at) => resource.Slice(at, 4);
        long skeletonEnd = Math.Max(bones + skeleton.Bones.Count * 0x50L, Math.Max(inverse, locals) + skeleton.Bones.Count * 64L);
        var copies = new HashSet<long>();
        foreach (var under in skeleton.Bones.Where(b => Moved(b.Index)))
        {
            var old = global.Bones[under.Index].Global.Translation;
            for (long at = 0; at + 12 <= resource.SystemSize; at += 4)
            {
                if (at >= Math.Min(bones, Math.Min(inverse, locals)) && at < skeletonEnd)
                    continue;
                var value = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at)), BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at + 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(templateBytes(at + 8)));
                if (Vector3.DistanceSquared(value, old) < 1e-9f && old.LengthSquared() > 1e-6f)
                    copies.Add(at);
            }
        }
        foreach (long at in copies)
            Add(at, delta);
        return copies.Count;
    }

    // GTA VI draws a vehicle's number plates as parts of their own, hung from the body's plate bones (plate_f under bumper_f,
    // plate_r under bumper_r; the zorrusso's body has no plate geometry at all, only those bones and the platelight above
    // plate_r, and the vehicle archives hold plate parts made to hang there: *_platemount_f, tulip_platedirt_f/_r,
    // *_nplate_derby_01, 2026-12-15). GTA V draws its plates as the body's own faces (vehicle_licenseplate.sps), which the
    // port baked into the colour map as a still picture: no plate text, and the game's plate hangs at the donor's place,
    // inside or off the model's bodywork (the AMG One's rear plate is 23 cm from the zorrusso's plate_r, mostly higher).
    // Only moved, not turned: the zorrusso's plate_r faces 14 degrees down, the AMG One's plate 14 up. So each plate bone
    // the model has plate faces nearest to at its end moves to their middle, and those faces are left out (the game's plate
    // takes their place; drawn as well, two plates would fight for one depth). A bone without any moves only when the plate
    // would hang in the air (PlateOnSurface): c2bus's front plate hung 1.3 m ahead of its nose, and its rear one below the
    // bumper, the model's own faces being a little over a metre from bus2's bone (2026-12-24).
    //
    // What the game hangs there (common_vehicle's part recipes, attached at plate_r or a fitted part's mod_plate_r; their
    // drawables in vehicles_no_category, 2026-12-16): a bike draws veh_bike_plate_01 (19.2 x 10.6 cm, two layers 1 and 6 mm
    // out along the bone's y), and its preset adds veh_bike_plateframe_01 one spawn in five (strips above and below the
    // plate, 0.5 to 6.8 mm out) or veh_bike_platemount_01 (a 1 cm bolt) the other four; a car draws veh_plate_1 (29.2 x
    // 14.6 cm) and veh_plateframe_1 / veh_platemount_1 alike. Every one is centred on its bone across and up. So the bone
    // goes on the plate faces' middle itself: placed so the donor's plate collision's middle landed there (carbonrs's sits
    // 1.9 cm above its bone, the car donors' on theirs), the R6's game plate hung 1.9 cm low, out below its holder.
    // Rockstar's own boards behind a plate sit 2 to 8 mm behind the bone (carbonrs's rear fairings).
    //
    // The R6's own plate holder (misc_f/plate_us1_diff: a board 21 x 10 cm with a rim 6 mm proud of its plate) lay in the
    // very slab the game's plate and frame are drawn in, 5.6 degrees off their tilt: the two fought for depth as the view
    // moved, the holder and the game's plate and frame popping through each other (r6 on carbonrs, 2026-12-16; steady in
    // a still view). So a part lying mostly (two thirds of its area) inside the game's plate and frame (their outline 1 cm
    // round, 2 cm either side of the plate faces) and reaching 3 mm or more out of the plate faces (a rim round the plate,
    // which would poke through the game's) is the model's own plate holder or frame: left out, the game's take its place.
    // A flat board only behind the plate stays. Lamps, lenses and glass stay. Then the bone goes out along its facing (1 cm
    // at most) as little as clears the model's remaining surfaces lying as the plate does inside its outline from the slab
    // it's drawn in, 2 mm behind the bone (once lifted off what they lie on) to 2 mm in front of the plate. A model's plate
    // turned off the donor's (the AMG One's 28 degrees, the V 250's 10; the bone isn't turned) crosses the game's at a
    // slant: what can't be cleared that way is said in the notes.
    static List<Gta6VehiclePart> PlatesOnBones(List<Gta6VehiclePart> parts, Gta6Skeleton skeleton, List<(Gta6Bone Bone, Vector3 Delta)> moves, List<string> notes)
    {
        var plateBones = skeleton.Bones.Where(b => b.Name.Equals("plate_f", StringComparison.OrdinalIgnoreCase) || b.Name.Equals("plate_r", StringComparison.OrdinalIgnoreCase)).ToList();
        static bool IsPlate(Gta6VehiclePart part) => part.Shader.StartsWith("vehicle_licenseplate", StringComparison.OrdinalIgnoreCase) && part.Positions.Length > 0;
        var plates = parts.Where(IsPlate).ToList();
        if (plateBones.Count == 0)
            return parts;
        // The game's plate and frame in their bone's space (x across, y out of the plate, z up it): a bike's when the donor
        // has no right wheels.
        bool bike = !skeleton.Bones.Any(b => b.Name.Equals("wheel_rf", StringComparison.OrdinalIgnoreCase) || b.Name.Equals("wheel_rr", StringComparison.OrdinalIgnoreCase));
        var (plateLow, plateHigh) = bike ? (new Vector2(-0.096f, -0.053f), new Vector2(0.096f, 0.053f)) : (new Vector2(-0.146f, -0.073f), new Vector2(0.146f, 0.073f));
        var (frameLow, frameHigh) = bike ? (new Vector2(-0.096f, -0.066f), new Vector2(0.096f, 0.055f)) : (new Vector2(-0.146f, -0.090f), new Vector2(0.147f, 0.073f));
        // (Clearance: 2 mm, plus the 2 mm a surface lying on another is lifted later, see the layered surfaces.)
        const float Margin = 0.01f, Slab = 0.02f, RimOut = 0.003f, Clearance = 0.002f + Lift, PlateFace = 0.007f, MostPush = 0.01f, Level = 0.985f;
        var global = skeleton.ToSkeleton();
        Vector3 At(Gta6Bone bone) => global.Bones[bone.Index].Global.Translation;
        Vector3 Middle(IEnumerable<Vector3> points) => (points.Aggregate(Vector3.Min) + points.Aggregate(Vector3.Max)) / 2;
        var dropped = new HashSet<Gta6VehiclePart>(ReferenceEqualityComparer.Instance);
        static bool Front(Gta6Bone bone) => bone.Name.Equals("plate_f", StringComparison.OrdinalIgnoreCase);
        var ends = parts.Where(p => p.Positions.Length > 0).Select(p => (Low: p.Positions.Min(v => v.Y), High: p.Positions.Max(v => v.Y))).ToList();
        float centre = ends.Count == 0 ? 0 : (ends.Min(e => e.Low) + ends.Max(e => e.High)) / 2;
        // The plate's lamps beside it (platelight, platelight1: the plate bone's siblings, not its children) move with
        // it: left behind, the V-Class's lit its tailgate 30 cm from the plate, a pink glow beside it (2026-12-16).
        void Move(Gta6Bone plate, Vector3 delta)
        {
            moves.Add((plate, delta));
            foreach (var lamp in skeleton.Bones.Where(b => b.Name.StartsWith("platelight", StringComparison.OrdinalIgnoreCase)
                && !b.Name.Contains("glass", StringComparison.OrdinalIgnoreCase) && b.Parent == plate.Parent
                && Vector3.Distance(At(b), At(plate)) < 0.7f))
                moves.Add((lamp, delta));
        }
        var atEnd = plates.Select(part => (Part: part, Bone: plateBones.Where(bone => Front(bone) == Middle(part.Positions).Y > centre).MinBy(bone => Vector3.Distance(At(bone), Middle(part.Positions)))))
            .Where(p => p.Bone != null).ToList();
        foreach (var bone in plateBones.Where(bone => atEnd.All(p => p.Bone != bone)))
        {
            if (PlateOnSurface(parts, At(bone), Front(bone) ? 1 : -1, (plateHigh - plateLow) / 2) is not { } place)
                continue;
            var delta = place - At(bone);
            Move(bone, delta);
            notes.Add(FormattableString.Invariant($"Plate: {bone.Name} moved {delta.Length() * 100:0} cm onto the model's surface (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}): the model has no plate there, the game's hung in the air."));
        }
        foreach (var group in atEnd.GroupBy(p => p.Bone!, p => p.Part))
        {
            var middle = Middle(group.SelectMany(part => part.Positions));
            foreach (var part in group)
                dropped.Add(part);
            var m = global.Bones[group.Key.Index].Global;
            var (across, facing, up) = (Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13)), Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23)),
                Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33)));
            Vector3 Local(Vector3 p) => new(Vector3.Dot(p - middle, across), Vector3.Dot(p - middle, facing), Vector3.Dot(p - middle, up));
            static bool Within(Vector3 q, Vector2 low, Vector2 high, float margin, float slab) =>
                q.X >= low.X - margin && q.X <= high.X + margin && q.Z >= low.Y - margin && q.Z <= high.Y + margin && MathF.Abs(q.Y) <= slab;
            // The model's own holder or frame: parts mostly inside the game's plate and frame.
            var holders = new List<string>();
            var still = new List<Gta6VehiclePart>();
            foreach (var part in parts)
            {
                if (dropped.Contains(part) || part.Indices.Length == 0)
                    continue;
                var local = part.Positions.Select(Local).ToArray();
                if (!local.Any(q => Within(q, frameLow, frameHigh, Margin, Slab)))
                    continue;
                if (part.Category is Gta6VehiclePart.Light or Gta6VehiclePart.Glass or Gta6VehiclePart.Lens || IsLampName(part.Bone.Split('.')[0].ToLowerInvariant()))
                {
                    still.Add(part);
                    continue;
                }
                float all = 0, inside = 0, outmost = float.NegativeInfinity;
                for (int t = 0; t + 2 < part.Indices.Length; t += 3)
                {
                    var (a, b, c) = (part.Indices[t], part.Indices[t + 1], part.Indices[t + 2]);
                    float area = Vector3.Cross(part.Positions[b] - part.Positions[a], part.Positions[c] - part.Positions[a]).Length() / 2;
                    all += area;
                    if (Within(local[a], frameLow, frameHigh, Margin, Slab) && Within(local[b], frameLow, frameHigh, Margin, Slab) && Within(local[c], frameLow, frameHigh, Margin, Slab))
                    {
                        inside += area;
                        outmost = MathF.Max(outmost, MathF.Max(local[a].Y, MathF.Max(local[b].Y, local[c].Y)));
                    }
                }
                if (all > 0 && inside >= all * 2 / 3 && outmost >= RimOut)
                {
                    dropped.Add(part);
                    holders.Add(FormattableString.Invariant($"{part.Bone}/{part.Material} {part.Indices.Length / 3}"));
                }
                else
                    still.Add(part);
            }
            // Out along the facing, as little as clears what's left lying (within 10 degrees) as the plate does inside its
            // outline from the slab the game draws in: from Clearance behind the bone to 2 mm in front of the plate's face.
            // Half-millimetre steps, 1 cm at most; when that can't clear it, the bone stays on the plate faces. (Surfaces at
            // a slant cross the plate along a line, they don't fight it for depth.)
            var spans = new List<(float Low, float High, float Area)>();
            foreach (var part in still)
            {
                var local = part.Positions.Select(Local).ToArray();
                for (int t = 0; t + 2 < part.Indices.Length; t += 3)
                {
                    var (a, b, c) = (part.Indices[t], part.Indices[t + 1], part.Indices[t + 2]);
                    var normal = Vector3.Cross(local[b] - local[a], local[c] - local[a]);
                    if (normal.LengthSquared() < 1e-14f || MathF.Abs(normal.Y) < Level * normal.Length()
                        || !Within(local[a], plateLow, plateHigh, 0, Slab) || !Within(local[b], plateLow, plateHigh, 0, Slab) || !Within(local[c], plateLow, plateHigh, 0, Slab))
                        continue;
                    spans.Add((MathF.Min(local[a].Y, MathF.Min(local[b].Y, local[c].Y)), MathF.Max(local[a].Y, MathF.Max(local[b].Y, local[c].Y)), normal.Length() / 2));
                }
            }
            float InSlab(float at) => spans.Where(f => f.High > at - Clearance && f.Low < at + PlateFace + 0.002f).Sum(f => f.Area);
            float push = 0, left = InSlab(0);
            for (float at = 0.0005f; at <= MostPush + 1e-6f && left > 0; at += 0.0005f)
                if (InSlab(at) == 0)
                    (push, left) = (at, 0);
            var delta = middle + facing * push - At(group.Key);
            Move(group.Key, delta);
            notes.Add(FormattableString.Invariant($"Plate: {group.Key.Name} moved {delta.Length() * 100:0} cm to the model's plate (x {delta.X * 100:+0.0;-0.0} y {delta.Y * 100:+0.0;-0.0} z {delta.Z * 100:+0.0;-0.0}")
                + FormattableString.Invariant($"{(push > 0 ? $", {push * 1000:0.0} mm out of its faces, clear of the model's surfaces" : "")}); ")
                + $"its baked plate faces left out ({string.Join(", ", group.Select(p => $"{p.Bone}/{p.Material} {p.Indices.Length / 3}"))})"
                + (holders.Count > 0 ? $"; the model's own plate holder or frame left out, the game's plate and frame are drawn there ({string.Join(", ", holders)})" : "")
                + (left > 0 ? FormattableString.Invariant($"; {left * 1e4:0.0} cm2 of the model's surfaces still cross the plate's slab facing as it does: the game's plate is not turned to the model's, they may fight it for depth") : "")
                + ".");
        }
        return dropped.Count == 0 ? parts : [.. parts.Where(part => !dropped.Contains(part))];
    }

    /// <summary>
    /// Where a plate hanging in the air belongs: on the nearest spot of the model's end (<paramref name="side"/>: 1 the front,
    /// -1 the rear) as large as the plate (<paramref name="half"/> its size across and up) with most of it as flat, just clear of
    /// it: c2bus's nose has openings for its grille and a bent bumper.
    /// Null when the plate isn't in the air (its place is on the model, or inside it, where nothing shows) or no spot will do.
    /// </summary>
    internal static Vector3? PlateOnSurface(IReadOnlyList<Gta6VehiclePart> parts, Vector3 plate, int side, Vector2 half)
    {
        // The model's outermost surface seen from that end, on a grid round the plate.
        const float Cell = 0.02f, Reach = 1.5f, Farthest = 2.5f, InAir = 0.03f, Flat = 0.03f, Touching = 0.8f, Clear = 0.003f;
        const int Cells = (int)(2 * Reach / Cell) + 1;
        var surface = new float[Cells, Cells];
        for (int i = 0; i < Cells; i++)
            for (int k = 0; k < Cells; k++)
                surface[i, k] = float.NegativeInfinity;
        foreach (var part in parts.Where(p => p.Category != Gta6VehiclePart.Glass))
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 On(int index) => part.Positions[part.Indices[index]] - plate;
                var (a, b, c) = (On(t), On(t + 1), On(t + 2));
                float area = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
                if (MathF.Abs(area) < 1e-9f)
                    continue;
                int First(float low) => Math.Max(0, (int)MathF.Ceiling((low + Reach) / Cell));
                int Last(float high) => Math.Min(Cells - 1, (int)MathF.Floor((high + Reach) / Cell));
                for (int i = First(MathF.Min(a.X, MathF.Min(b.X, c.X))); i <= Last(MathF.Max(a.X, MathF.Max(b.X, c.X))); i++)
                    for (int k = First(MathF.Min(a.Z, MathF.Min(b.Z, c.Z))); k <= Last(MathF.Max(a.Z, MathF.Max(b.Z, c.Z))); k++)
                    {
                        var (x, z) = (i * Cell - Reach, k * Cell - Reach);
                        float u = ((x - a.X) * (c.Z - a.Z) - (z - a.Z) * (c.X - a.X)) / area, v = ((b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X)) / area;
                        if (u >= 0 && v >= 0 && u + v <= 1)
                            surface[i, k] = MathF.Max(surface[i, k], side * (a.Y + u * (b.Y - a.Y) + v * (c.Y - a.Y)));
                    }
            }
        int wide = (int)MathF.Ceiling(half.X / Cell), high = (int)MathF.Ceiling(half.Y / Cell), middle = Cells / 2;
        float Under(int i, int k)
        {
            float top = float.NegativeInfinity;
            for (int x = i - wide; x <= i + wide; x++)
                for (int z = k - high; z <= k + high; z++)
                    top = MathF.Max(top, surface[x, z]);
            return top;
        }
        bool Carries(int i, int k, float top)
        {
            int touching = 0;
            for (int x = i - wide; x <= i + wide; x++)
                for (int z = k - high; z <= k + high; z++)
                    if (float.IsNegativeInfinity(surface[x, z]))
                        return false;
                    else if (surface[x, z] >= top - Flat)
                        touching++;
            return touching >= Touching * (2 * wide + 1) * (2 * high + 1);
        }
        if (Under(middle, middle) >= -InAir)
            return null;
        Vector3? best = null;
        for (int i = wide; i < Cells - wide; i++)
            for (int k = high; k < Cells - high; k++)
            {
                if (float.IsNegativeInfinity(surface[i, k]) || Under(i, k) is var top && !Carries(i, k, top))
                    continue;
                var delta = new Vector3((i - middle) * Cell, side * (top + Clear), (k - middle) * Cell);
                if (delta.Length() <= Farthest && (best == null || delta.LengthSquared() < best.Value.LengthSquared()))
                    best = delta;
            }
        return plate + best;
    }

    // The plate bones PlatesOnBones chose, moved (see MoveBones), less what a hinge they hang under already moved them: a
    // rear plate often hangs from the boot (granger3600lx's plate_r), which MoveHinges moved first. Moved by its whole
    // delta again, the V-Class's plate and its collision piece went 9 cm into the tailgate and 13 cm above the model's
    // plate, deep in the donor's cargo_volume piece (2026-12-16).
    static void MovePlates(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton, List<(Gta6Bone Bone, Vector3 Delta)> moves,
        List<(List<Gta6Bone> Roots, Vector3 Delta)> hinges, List<string> notes)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (moves.Count == 0 || header < 0)
            return;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        var global = skeleton.ToSkeleton();
        foreach (var (bone, delta) in moves)
        {
            var before = hinges.Where(h => h.Roots.Any(r => IsUnder(skeleton, bone.Index, r.Index))).Aggregate(Vector3.Zero, (sum, h) => sum + h.Delta);
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, [bone], delta - before, before);
            notes.Add(before == Vector3.Zero ? $"Plate: {bone.Name} and {copies} copies of its place moved."
                : FormattableString.Invariant($"Plate: {bone.Name} and {copies} copies of its place moved (less the {before.Length() * 100:0} cm its hinge moved it)."));
        }
    }

    // Bones a fitted part hangs from, moved to a place in the vehicle's space and turned square (see Gta6SirenPlan: the
    // light bar's mount hangs from one instead of the chassis). Only a bone hanging from the root with nothing under it: its
    // translation (MoveBones, with the fragment's copies of its place), then its rotation (bone +00, the local matrix's 3x3)
    // and its inverse bind (the inverse of a square pose at its new place).
    static void MoveAnchors(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton, IReadOnlyList<(string Bone, Vector3 To)>? anchors,
        List<string> notes)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (anchors is not { Count: > 0 } || header < 0)
            return;
        long bones = resource.PointerAt(header + 0x28), inverse = resource.PointerAt(header + 0x30), locals = resource.PointerAt(header + 0x38);
        if (bones < 0 || inverse < 0 || locals < 0)
            return;
        var global = skeleton.ToSkeleton();
        void Write(long at, float value) => BinaryPrimitives.WriteSingleLittleEndian(patch.AsSpan((int)at), value);
        foreach (var (name, to) in anchors)
        {
            var bone = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            if (bone == null || bone.Parent < 0 || skeleton.Bones[bone.Parent].Parent >= 0 || skeleton.Bones.Any(b => b.Parent == bone.Index)
                || global.Bones[bone.Parent].Global.GetRotationIdentityError() > 1e-4f || global.Bones[bone.Parent].Global.Translation.LengthSquared() > 1e-8f)
            {
                notes.Add($"Light bar: {name} isn't a bone hanging from the root alone in this body; the mount stays at the chassis.");
                continue;
            }
            var delta = to - global.Bones[bone.Index].Global.Translation;
            int copies = MoveBones(resource, patch, bones, inverse, locals, skeleton, global, [bone], delta);
            // Square: identity rotation, in its parent's (the root's, square at the origin) space as in the vehicle's.
            long record = bones + bone.Index * 0x50L;
            Write(record, 0);
            Write(record + 4, 0);
            Write(record + 8, 0);
            Write(record + 12, 1);
            // (The rows' fourth lanes hold data of their own, 4 and -3 on most bones: kept.)
            foreach (long matrix in new[] { locals + bone.Index * 64L, inverse + bone.Index * 64L })
                for (int row = 0; row < 3; row++)
                    for (int column = 0; column < 3; column++)
                        Write(matrix + row * 16 + column * 4, row == column ? 1 : 0);
            long inverseAt = inverse + bone.Index * 64L + 48;
            Write(inverseAt, -to.X);
            Write(inverseAt + 4, -to.Y);
            Write(inverseAt + 8, -to.Z);
            // The fragment's other list of the bones' places ({position, w; rotation} records, buffalo6 +0x1FD90): its
            // rotation too.
            int turned = 0;
            var old = bone.Rotation;
            long skeletonStart = Math.Min(bones, Math.Min(inverse, locals)), skeletonEnd = Math.Max(bones + skeleton.Bones.Count * 0x50L, Math.Max(inverse, locals) + skeleton.Bones.Count * 64L);
            float Read(long at) => BinaryPrimitives.ReadSingleLittleEndian(patch.AsSpan((int)at));
            for (long at = 0; at + 32 <= resource.SystemSize; at += 4)
            {
                if (at >= skeletonStart && at < skeletonEnd)
                    continue;
                if (MathF.Abs(Read(at) - to.X) < 1e-5f && MathF.Abs(Read(at + 4) - to.Y) < 1e-5f && MathF.Abs(Read(at + 8) - to.Z) < 1e-5f
                    && MathF.Abs(Read(at + 16) - old.X) < 1e-4f && MathF.Abs(Read(at + 20) - old.Y) < 1e-4f && MathF.Abs(Read(at + 24) - old.Z) < 1e-4f
                    && MathF.Abs(Read(at + 28) - old.W) < 1e-4f)
                {
                    Write(at + 16, 0);
                    Write(at + 20, 0);
                    Write(at + 24, 0);
                    Write(at + 28, 1);
                    turned++;
                }
            }
            notes.Add(FormattableString.Invariant($"Light bar: {bone.Name} moved {delta.Length() * 100:0} cm to ({to.X:0.000}, {to.Y:0.000}, {to.Z:0.000}) and turned square ({copies} copies of its place moved, {turned} turned)."));
        }
    }

    // A bone the port's geometry, lamps and plate must not hang from once the donor's parts are stripped: a part socket
    // (frag_*: the part fitted there, a fragment of its own, drives what hangs under it) or a sprung bone (*spring*: the
    // game swings it). carbonrs's tail lamps and plate bone hang from spring_fender_body under frag_fairing, where its
    // rear fairing part (carbonrs_fairing_r_sprtbk_*, with indicator_lr_mod, mod_plate_r, platelight_mod, taillight_l_mod
    // of its own) is fitted; the body's own geometry there is five-vertex stubs. With the part stripped, the R6's rear
    // indicators, tail light and the game's plate on those bones jumped sideways from frame to frame, now left, now right
    // (2026-12-16). Its front reflector hangs from frag_mudguard the same way; the Contender's tow rings from
    // d_ring_*_springX (no lamp nor geometry of a port there so far).
    static bool Unsteady(string name) => name.StartsWith("frag_", StringComparison.OrdinalIgnoreCase) || name.Contains("spring", StringComparison.OrdinalIgnoreCase);

    // Every bone under an unsteady one (see Unsteady) that carries the port's geometry, a lamp or a plate (or has a
    // descendant that does) goes up to the nearest steady ancestor, with its subtree: parent (+46 and the parents array at
    // skeleton +40) and next-sibling links (+44, each parent's children in index order, as every donor has them). Only
    // where nothing else changes: the bones skipped over neither turn nor move it in the bind pose (carbonrs's
    // frag_fairing and spring_fender_body sit at the origin, unturned), so its local and bind matrices and every copy of
    // its place stay as they are; the fragment already hangs those groups from the chassis group. The donors' skeletons
    // are in depth-first order (each subtree a run of indices); a socket's bones after a moved one go up too (carbonrs's
    // spring_fender_body_skinbone) to keep it so, else nothing moves.
    // Returns the bones it moved, with everything under them (they no longer move with the socket or spring).
    static HashSet<int> SteadyBones(Gta6Resource resource, byte[] patch, long drawable, Gta6Skeleton skeleton, IEnumerable<Gta6VehiclePart> parts, List<string> notes)
    {
        long header = resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return [];
        long bones = resource.PointerAt(header + 0x28), parentsAt = resource.PointerAt(header + 0x40);
        int count = skeleton.Bones.Count;
        if (bones < 0 || count == 0)
            return [];
        var global = skeleton.ToSkeleton();
        var used = parts.Select(p => p.Bone.Split('.')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parent = skeleton.Bones.Select(b => b.Parent).ToArray();
        bool Carries(int bone) => used.Contains(skeleton.Bones[bone].Name) || IsLampName(skeleton.Bones[bone].Name)
            || skeleton.Bones[bone].Name.StartsWith("plate", StringComparison.OrdinalIgnoreCase)
            || Enumerable.Range(bone + 1, count - bone - 1).Any(b => skeleton.Bones[b].Parent == bone && Carries(b));
        // Whether going from old to new parent leaves a child's place as it is (the bones between neither turn nor move).
        bool Same(int from, int to)
        {
            if (!Matrix4x4.Invert(global.Bones[to].Global, out var inverse))
                return false;
            var relative = global.Bones[from].Global * inverse;
            return relative.GetRotationIdentityError() < 1e-4f && relative.Translation.Length() < 1e-4f;
        }
        int Steady(int bone)
        {
            int p = parent[bone];
            while (p >= 0 && Unsteady(skeleton.Bones[p].Name))
                p = parent[p];
            return p;
        }
        var moved = new List<int>();
        var skipped = new List<string>();
        foreach (var bone in skeleton.Bones)
        {
            if (Unsteady(bone.Name) || bone.Parent < 0 || !Unsteady(skeleton.Bones[bone.Parent].Name) || !Carries(bone.Index))
                continue;
            int to = Steady(bone.Index);
            if (to < 0 || !Same(bone.Parent, to))
            {
                skipped.Add(bone.Name);
                continue;
            }
            parent[bone.Index] = to;
            moved.Add(bone.Index);
        }
        if (moved.Count == 0)
        {
            if (skipped.Count > 0)
                notes.Add($"Bones under a part socket or spring left there (they would turn or move): {string.Join(", ", skipped)}.");
            return [];
        }
        // Depth-first order kept: a socket's (or spring's) remaining bones after a moved one go up as well.
        int[] Subtree(int root, int[] parents) => [.. Enumerable.Range(root + 1, count - root - 1).Where(b => { for (int p = parents[b]; p >= 0; p = parents[p]) if (p == root) return true; return false; })];
        foreach (int bone in moved.ToList())
            for (int p = skeleton.Bones[bone].Parent; p >= 0 && Unsteady(skeleton.Bones[p].Name); p = skeleton.Bones[p].Parent)
                foreach (int other in Subtree(p, parent).Where(o => o > bone && Unsteady(skeleton.Bones[parent[o]].Name) && !moved.Contains(o)))
                {
                    int to = Steady(other);
                    if (to >= 0 && Same(parent[other], to))
                    {
                        parent[other] = to;
                        moved.Add(other);
                    }
                }
        bool depthFirst = Enumerable.Range(0, count).All(b => Subtree(b, parent) is var sub && sub.SequenceEqual(Enumerable.Range(b + 1, sub.Length)));
        if (!depthFirst)
        {
            notes.Add($"Bones under a part socket or spring left there (moving them would break the skeleton's order): {string.Join(", ", moved.Select(b => skeleton.Bones[b].Name))}.");
            return [];
        }
        for (int b = 0; b < count; b++)
        {
            int next = Enumerable.Range(b + 1, count - b - 1).FirstOrDefault(o => parent[o] == parent[b], -1);
            BinaryPrimitives.WriteInt16LittleEndian(patch.AsSpan((int)(bones + b * 0x50L + 0x44)), (short)next);
            BinaryPrimitives.WriteInt16LittleEndian(patch.AsSpan((int)(bones + b * 0x50L + 0x46)), (short)parent[b]);
            if (parentsAt >= 0)
                BinaryPrimitives.WriteInt16LittleEndian(patch.AsSpan((int)(parentsAt + b * 2L)), (short)parent[b]);
        }
        notes.Add($"Bones off a part socket or spring (the donor's part there is stripped; they swung with it): " +
            string.Join(", ", moved.OrderBy(b => b).Select(b => $"{skeleton.Bones[b].Name} ({skeleton.Bones[skeleton.Bones[b].Parent].Name} -> {skeleton.Bones[parent[b]].Name})")) +
            (skipped.Count > 0 ? $"; left (they would turn or move): {string.Join(", ", skipped)}" : "") + ".");
        return [.. Enumerable.Range(0, count).Where(b => moved.Any(m => b == m || IsUnder(skeleton, b, m)))];
    }

    static float GetRotationIdentityError(this Matrix4x4 m) => Math.Abs(m.M11 - 1) + Math.Abs(m.M22 - 1) + Math.Abs(m.M33 - 1) + Math.Abs(m.M12) + Math.Abs(m.M13) + Math.Abs(m.M21) + Math.Abs(m.M23) + Math.Abs(m.M31) + Math.Abs(m.M32);

    // Whether bone index is the bone ancestor or one of its descendants.
    static bool IsUnder(Gta6Skeleton skeleton, int index, int ancestor)
    {
        for (int i = index; i >= 0; i = skeleton.Bones[i].Parent)
            if (i == ancestor)
                return true;
        return false;
    }

    // Glass parts lying on another glass part of the same bone (a model's tint or shade layer on its pane): both drawn in
    // the glass pass, which writes no depth, swap places from frame to frame (sierra25's rear window, blk_glass and
    // blk_glass.001: 1,237 cm2 on one plane, flickered). The one mostly on the other (more than half its area within 4 mm
    // of its plane) is left out.
    static List<Gta6VehiclePart> DropStackedGlass(List<Gta6VehiclePart> parts, List<string> notes)
    {
        var glass = parts.Where(p => p.Category == Gta6VehiclePart.Glass && p.Indices.Length >= 3).ToList();
        var dropped = new HashSet<Gta6VehiclePart>();
        static (Vector3 Centre, Vector3 Normal, float Area)[] Faces(Gta6VehiclePart part) =>
            [.. Enumerable.Range(0, part.Indices.Length / 3).Select(t =>
            {
                Vector3 a = part.Positions[part.Indices[t * 3]], b = part.Positions[part.Indices[t * 3 + 1]], c = part.Positions[part.Indices[t * 3 + 2]];
                var n = Vector3.Cross(b - a, c - a);
                float length = n.Length();
                return ((a + b + c) / 3, length > 0 ? n / length : Vector3.Zero, length / 2);
            })];
        static (int, int, int) Cell(Vector3 v) => ((int)MathF.Floor(v.X / 0.05f), (int)MathF.Floor(v.Y / 0.05f), (int)MathF.Floor(v.Z / 0.05f));
        // The layer kept is the one seen from outside: GTA V's inner tint layer (vehicle_vehglass_inner, facing the cabin)
        // drawn alone, one-sided, left the S500's windows empty from outside (2026-12-16). So outward-facing layers first
        // (by shader, then by their faces facing away from the vehicle's middle), then the larger.
        var all = parts.SelectMany(p => p.Positions).ToList();
        var middle = all.Count == 0 ? Vector3.Zero : (all.Aggregate(Vector3.Min) + all.Aggregate(Vector3.Max)) / 2;
        bool Inward(Gta6VehiclePart part) => part.Shader.Contains("_inner", StringComparison.OrdinalIgnoreCase)
            || Faces(part).Sum(f => f.Area * MathF.Sign(Vector3.Dot(f.Normal, f.Centre - middle))) < 0;
        foreach (var group in glass.GroupBy(p => p.Bone.Split('.')[0].ToLowerInvariant()))
        {
            var members = group.OrderBy(Inward).ThenByDescending(p => Faces(p).Sum(f => f.Area)).ToList();
            for (int i = 0; i < members.Count; i++)
            {
                if (dropped.Contains(members[i]))
                    continue;
                var grid = new Dictionary<(int, int, int), List<(Vector3 Centre, Vector3 Normal)>>();
                foreach (var f in Faces(members[i]))
                {
                    if (!grid.TryGetValue(Cell(f.Centre), out var list))
                        grid[Cell(f.Centre)] = list = [];
                    list.Add((f.Centre, f.Normal));
                }
                for (int k = i + 1; k < members.Count; k++)
                {
                    var faces = Faces(members[k]);
                    float total = faces.Sum(f => f.Area), on = 0;
                    foreach (var f in faces)
                    {
                        var (x, y, z) = Cell(f.Centre);
                        bool covered = false;
                        for (int dx = -1; dx <= 1 && !covered; dx++)
                            for (int dy = -1; dy <= 1 && !covered; dy++)
                                for (int dz = -1; dz <= 1 && !covered; dz++)
                                    if (grid.TryGetValue((x + dx, y + dy, z + dz), out var near))
                                        covered = near.Any(g => MathF.Abs(Vector3.Dot(g.Normal, f.Normal)) > 0.98f && MathF.Abs(Vector3.Dot(f.Centre - g.Centre, g.Normal)) < 0.004f);
                        if (covered)
                            on += f.Area;
                    }
                    if (total > 0 && on > total / 2)
                        dropped.Add(members[k]);
                }
            }
        }
        if (dropped.Count > 0)
            notes.Add($"Glass layers left out (they lie on another pane of their bone and would flicker): {string.Join(", ", dropped.Select(p => $"{p.Bone}/{p.Material}"))}.");
        // And a layer off the window bones lying on a window's pane (2026-12-20): kim4's quarter windows' inner tint layer is
        // a piece of a glass part of its chassis (with its tail lamps' inner lenses), 1.8 mm inside the window_lr and
        // window_rr panes; given windscreen_r's window ID it drew a light patch in their rear corners. Each connected piece
        // of such a part mostly on a window bone's pane is left out: the pane breaks and tints as its window.
        var paneGrid = new Dictionary<(int, int, int), List<(Vector3 Centre, Vector3 Normal)>>();
        foreach (var pane in glass.Where(p => !dropped.Contains(p) && IsWindowBone(p.Bone.Split('.')[0].ToLowerInvariant())))
            foreach (var f in Faces(pane))
                (paneGrid.TryGetValue(Cell(f.Centre), out var list) ? list : paneGrid[Cell(f.Centre)] = []).Add((f.Centre, f.Normal));
        var trimmed = new Dictionary<Gta6VehiclePart, Gta6VehiclePart>();
        int layers = 0;
        foreach (var part in glass.Where(p => !dropped.Contains(p) && !IsWindowBone(p.Bone.Split('.')[0].ToLowerInvariant())))
        {
            if (paneGrid.Count == 0)
                break;
            var piece = GlassPieces(part);
            var faces = Faces(part);
            var onPane = faces.Select(f =>
            {
                var (x, y, z) = Cell(f.Centre);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dz = -1; dz <= 1; dz++)
                            if (paneGrid.TryGetValue((x + dx, y + dy, z + dz), out var near)
                                && near.Any(g => MathF.Abs(Vector3.Dot(g.Normal, f.Normal)) > 0.98f && MathF.Abs(Vector3.Dot(f.Centre - g.Centre, g.Normal)) < 0.004f))
                                return true;
                return false;
            }).ToArray();
            var layered = Enumerable.Range(0, faces.Length).GroupBy(f => piece[part.Indices[f * 3]])
                .Where(g => g.Where(f => onPane[f]).Sum(f => faces[f].Area) > g.Sum(f => faces[f].Area) / 2).Select(g => g.Key).ToHashSet();
            if (layered.Count == 0)
                continue;
            layers += layered.Count;
            trimmed[part] = Triangles(part, f => !layered.Contains(piece[part.Indices[f * 3]]));
        }
        if (layers > 0)
            notes.Add($"Glass layers off the window bones left out (they lie on a window's pane and would flicker): {layers} pieces of {string.Join(", ", trimmed.Keys.Select(p => $"{p.Bone}/{p.Material}"))}.");
        return [.. parts.Where(p => !dropped.Contains(p)).Select(p => trimmed.TryGetValue(p, out var kept) ? kept : p).Where(p => p.Indices.Length > 0)];
    }

    // Surfaces lying on another surface (trim, badges, a chrome strip over black plastic, a reflector's chrome over its
    // housing, a duplicate face): GTA V drew such layers in their own order; here they share one depth and fight for it, so
    // they flicker as the camera moves (sierra25's rear bumper and grille, 2026-12-13). Each connected surface (a part's
    // faces joined by shared corners, seams welded) lying on another one facing the same way (a face's centre or a corner
    // within 3 mm above one of its faces) is the upper layer when it is the smaller (paint is always below), and sits one
    // layer above the highest it lies on: its corners move out along their normals by Lift per layer. Lifting every
    // overlay by the same Lift (as it once was) left a stack's second and third layers on one depth: the tail lights'
    // reflectors and the mirrors still flickered (2026-12-13). A see-through decal is always the upper layer, whatever its
    // size (a decal sheet larger than the trim piece under it would otherwise go below it, and its drawn pixels with it;
    // 2026-12-15).
    const float Lift = 0.002f, VertexReach = 0.002f, Reach = 0.003f, Margin = 0.0005f, Back = 0.001f, BackReach = 0.001f;
    const int MaxLayers = 6;
    // Two corners at one place whose normals' cosine is below this belong to two sheets back to back.
    const float FacingAway = -0.5f;

    /// <summary>
    /// A simplified level's parts (<paramref name="level"/>, as <paramref name="whole"/> before) with the paint under each
    /// livery made of the livery's own simplified faces, a Lift below them. Simplified each on its own, the 747's flat-sided
    /// fuselage came through its livery in patches metres long at jet2's far level (2026-12-21); of one mesh they can't cross.
    /// </summary>
    internal static List<Gta6VehiclePart> PaintUnderLiveries(IReadOnlyList<Gta6VehiclePart> whole, IReadOnlyList<Gta6VehiclePart> level, out int shared)
    {
        var result = level.ToList();
        shared = 0;
        for (int i = 0; i < whole.Count; i++)
        {
            var livery = whole[i];
            if (!livery.IsLivery || level[i].Indices.Length == livery.Indices.Length)
                continue;
            // (Its paint: the part of the same mesh and material with as many faces.)
            var under = Enumerable.Range(0, whole.Count).Where(p => whole[p].Category == Gta6VehiclePart.Paint && whole[p].Bone == livery.Bone
                && whole[p].Object == livery.Object && whole[p].Material == livery.Material && whole[p].Indices.Length == livery.Indices.Length).ToList();
            if (under.Count != 1)
                continue;
            result[under[0]] = level[under[0]] with
            {
                Positions = [.. level[i].Positions.Select((p, v) => level[i].Normals[v].LengthSquared() > 0 ? p - Vector3.Normalize(level[i].Normals[v]) * Lift : p)],
                Normals = level[i].Normals, TexCoords = level[i].TexCoords, Indices = level[i].Indices,
            };
            shared++;
        }
        return result;
    }

    internal static List<Gta6VehiclePart> LiftOverlays(List<Gta6VehiclePart> parts, List<string> notes)
    {
        // Connected surfaces: per part, vertices joined by faces and by position (0.1 mm).
        var surfaceOf = new int[parts.Count][];
        var surfaceArea = new List<float>();
        var surfacePart = new List<int>();
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            var root = Enumerable.Range(0, part.Positions.Length).ToArray();
            int Find(int v)
            {
                while (root[v] != v)
                    v = root[v] = root[root[v]];
                return v;
            }
            void Join(int a, int b)
            {
                a = Find(a);
                b = Find(b);
                if (a != b)
                    root[Math.Max(a, b)] = Math.Min(a, b);
            }
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Join(part.Indices[t], part.Indices[t + 1]);
                Join(part.Indices[t], part.Indices[t + 2]);
            }
            var welded = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < part.Positions.Length; v++)
            {
                var at = part.Positions[v] * 10000;
                var key = ((int)MathF.Round(at.X), (int)MathF.Round(at.Y), (int)MathF.Round(at.Z));
                if (welded.TryGetValue(key, out int other))
                    Join(v, other);
                else
                    welded[key] = v;
            }
            var numbers = new Dictionary<int, int>();
            surfaceOf[p] = new int[part.Positions.Length];
            for (int v = 0; v < part.Positions.Length; v++)
            {
                int r = Find(v);
                if (!numbers.TryGetValue(r, out int n))
                {
                    numbers[r] = n = surfaceArea.Count;
                    surfaceArea.Add(0);
                    surfacePart.Add(p);
                }
                surfaceOf[p][v] = n;
            }
        }

        var faces = new List<(int Surface, Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, Vector3 Centre)>();
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 a = part.Positions[part.Indices[t]], b = part.Positions[part.Indices[t + 1]], c = part.Positions[part.Indices[t + 2]];
                var n = Vector3.Cross(b - a, c - a);
                float length = n.Length();
                if (length < 1e-9f)
                    continue;
                int surface = surfaceOf[p][part.Indices[t]];
                surfaceArea[surface] += length / 2;
                faces.Add((surface, a, b, c, n / length, (a + b + c) / 3));
            }
        }
        // The faces by the cells they reach into, each in the finest grid it takes at most 64 cells of: 3 cm cells, then ever
        // four times as wide. A single 3 cm grid left larger faces out, so nothing was found to lie on them: the 747's
        // rudder, faces of metres, kept its livery on the paint's own depth, and the two flickered (2026-12-22).
        const float Cell = 0.03f, Wider = 4;
        const long MostCells = 64;
        static (int, int, int) Key(Vector3 v, float cell) => ((int)MathF.Floor(v.X / cell), (int)MathF.Floor(v.Y / cell), (int)MathF.Floor(v.Z / cell));
        var grids = new SortedDictionary<float, Dictionary<(int, int, int), List<int>>>();
        for (int f = 0; f < faces.Count; f++)
        {
            var (_, a, b, c, _, _) = faces[f];
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
            float cell = Cell;
            var (from, to) = (Key(low, cell), Key(high, cell));
            while ((long)(to.Item1 - from.Item1 + 1) * (to.Item2 - from.Item2 + 1) * (to.Item3 - from.Item3 + 1) > MostCells)
                (from, to) = (Key(low, cell *= Wider), Key(high, cell));
            if (!grids.TryGetValue(cell, out var grid))
                grids[cell] = grid = [];
            for (int x = from.Item1; x <= to.Item1; x++)
                for (int y = from.Item2; y <= to.Item2; y++)
                    for (int z = from.Item3; z <= to.Item3; z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var list))
                            grid[(x, y, z)] = list = [];
                        list.Add(f);
                    }
        }
        IEnumerable<int> Near(Vector3 at)
        {
            foreach (var (cell, grid) in grids)
                if (grid.TryGetValue(Key(at, cell), out var list))
                    foreach (int f in list)
                        yield return f;
        }
        static bool Inside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n) =>
            Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= -1e-7f && Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= -1e-7f
            && Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= -1e-7f;
        // Inside by at least Margin from every edge (a corner on a neighbouring tile's edge doesn't lie on it).
        static bool WellInside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n)
        {
            static bool Side(Vector3 p, Vector3 from, Vector3 to, Vector3 n)
            {
                var edge = to - from;
                float length = edge.Length();
                return length > 0 && Vector3.Dot(Vector3.Cross(edge, p - from), n) / length >= Margin;
            }
            return Side(p, a, b, n) && Side(p, b, c, n) && Side(p, c, a, n);
        }
        // A livery (Gta6VehiclePart.IsLivery: the painted faces again, drawn over them) lies right on the paint, below
        // everything else: trim, badges and decals on the paint go over it.
        int Rank(int surface) => parts[surfacePart[surface]] switch
        {
            { Category: Gta6VehiclePart.Paint } => 2,
            { IsLivery: true } => 1,
            { Category: Gta6VehiclePart.Decal } => -1,
            _ => 0,
        };
        // Whether surface s sits above surface o (the base is paint, then a livery, a decal on top, else the larger below,
        // else the earlier). Paint never lies on paint: two panels meeting edge to edge (a door against its fender) aren't
        // layers, and lifting one put the AMG One's paint 2 mm off itself in places (2026-12-15). Nor a livery on a livery
        // (they are the paint's panels again).
        bool Above(int s, int o) => Rank(s) >= 1 && Rank(o) == Rank(s) ? false : Rank(s) != Rank(o) ? Rank(o) > Rank(s)
            : surfaceArea[s] != surfaceArea[o] ? surfaceArea[s] < surfaceArea[o] : s > o;

        var below = new Dictionary<int, HashSet<int>>();
        bool Known(int s, int o) => below.TryGetValue(s, out var set) && set.Contains(o);
        void Lies(int s, int o)
        {
            if (!below.TryGetValue(s, out var set))
                below[s] = set = [];
            set.Add(o);
        }
        // Face centres on another surface's face.
        foreach (var (s, _, _, _, n, centre) in faces)
        {
            foreach (int g in Near(centre))
            {
                var (o, a2, b2, c2, n2, _) = faces[g];
                if (o == s || Known(s, o) || !Above(s, o) || Vector3.Dot(n, n2) < 0.97f)
                    continue;
                float height = Vector3.Dot(centre - a2, n2);
                if (MathF.Abs(height) <= Reach && Inside(centre - n2 * height, a2, b2, c2, n2))
                    Lies(s, o);
            }
        }
        // Corners on another surface's face (two layers' meshes are rarely triangulated alike, so a face's centre can miss
        // the other layer's faces while its corners lie on them: sierra25's chrome rear bumper over its black plastic).
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int v = 0; v < part.Positions.Length; v++)
            {
                int s = surfaceOf[p][v];
                var position = part.Positions[v];
                foreach (int g in Near(position))
                {
                    var (o, a2, b2, c2, n2, _) = faces[g];
                    if (o == s || Known(s, o) || !Above(s, o) || Vector3.Dot(part.Normals[v], n2) < 0.9f)
                        continue;
                    float height = Vector3.Dot(position - a2, n2);
                    if (height >= -0.001f && height <= VertexReach && WellInside(position - n2 * height, a2, b2, c2, n2))
                        Lies(s, o);
                }
            }
        }

        // Back-to-back faces: a face with one facing the other way under it (a thin part modelled as two sheets on one
        // surface, 43,405 such pairs on sierra25: mirror chrome, tail light reflectors, the cab, the hubs). The game draws
        // both, so the sheets fought for one depth and showed one side's colour, then the other's. Each moves out along its
        // own normal by Back, so the side facing the camera is always the nearer.
        var backed = parts.Select(part => new bool[part.Positions.Length]).ToArray();
        int backFaces = 0;
        for (int p = 0, f = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 a = part.Positions[part.Indices[t]], b = part.Positions[part.Indices[t + 1]], c = part.Positions[part.Indices[t + 2]];
                if (Vector3.Cross(b - a, c - a).Length() < 1e-9f)
                    continue;
                var (_, _, _, _, n, centre) = faces[f++];
                foreach (int g in Near(centre))
                {
                    var (_, a2, b2, c2, n2, _) = faces[g];
                    if (Vector3.Dot(n, n2) > -0.97f)
                        continue;
                    float height = Vector3.Dot(centre - a2, n2);
                    if (MathF.Abs(height) > BackReach || !Inside(centre - n2 * height, a2, b2, c2, n2))
                        continue;
                    for (int k = 0; k < 3; k++)
                        backed[p][part.Indices[t + k]] = true;
                    backFaces++;
                    break;
                }
            }
        }

        // Layers: one above the highest surface it lies on (Above orders every pair, so nothing lies on itself in a loop).
        var layer = new int[surfaceArea.Count];
        var done = new bool[surfaceArea.Count];
        int LayerOf(int s)
        {
            if (done[s])
                return layer[s];
            done[s] = true;
            int top = 0;
            if (below.TryGetValue(s, out var set))
                foreach (int o in set)
                    top = Math.Max(top, LayerOf(o) + 1);
            return layer[s] = Math.Min(top, MaxLayers);
        }
        // Each vertex's move: out along its normal by its layers' Lift and Back. The corners at one place (a part's copies at a
        // hard edge or a texture seam, each with its own normal, and the corners of the surfaces meeting there, but not of a
        // surface and one it lies on) all take one move, the largest out along their normals' middle (each its own where it
        // faces away from that middle: the two sheets of a back-to-back pair), so the edge stays closed. Moved apart along
        // their own normals, a panel's fold opened into a slit as wide as the move: kim4's engine bay, boot lid and splitter
        // edges showed thin white lines of sky through them (10,714 places pulled apart, up to 10 mm, 2026-12-20).
        // A corner facing the other way doesn't pull along unless corners between them do (a fold): the police Mustang's bonnet
        // has its underside on the same places, some layers up, and its paint and the livery over it both took that move, so
        // on 40% of the bonnet the two lay on one depth and the paint showed through in splinters (2026-12-23). And whatever
        // the corners at a place take, a layer stays its Lift above each surface it lies on.
        Vector3 Unit(Vector3 n) => n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.Zero;
        var offsets = parts.Select(part => new Vector3[part.Positions.Length]).ToArray();
        var places = new Dictionary<(float, float, float), List<(int Part, int Vertex, float Amount)>>();
        for (int p = 0; p < parts.Count; p++)
            for (int v = 0; v < parts[p].Positions.Length; v++)
            {
                var at = parts[p].Positions[v];
                var key = (MathF.Round(at.X * 10000), MathF.Round(at.Y * 10000), MathF.Round(at.Z * 10000));
                if (!places.TryGetValue(key, out var list))
                    places[key] = list = [];
                list.Add((p, v, Lift * LayerOf(surfaceOf[p][v]) + (backed[p][v] ? Back : 0)));
            }
        bool Layered(int s, int o) => below.TryGetValue(s, out var under) && under.Contains(o) || below.TryGetValue(o, out var over) && over.Contains(s);
        foreach (var place in places.Values)
        {
            if (place.All(c => c.Amount == 0))
                continue;
            var normals = place.Select(c => Unit(parts[c.Part].Normals[c.Vertex])).ToArray();
            var surfaces = place.Select(c => surfaceOf[c.Part][c.Vertex]).ToArray();
            var most = new float[place.Count];
            var middle = new Vector3[place.Count];
            for (int i = 0; i < place.Count; i++)
            {
                var joined = new List<int> { i };
                for (int next = 0; next < joined.Count; next++)
                    for (int c = 0; c < place.Count; c++)
                        if (!joined.Contains(c) && !Layered(surfaces[i], surfaces[c]) && Vector3.Dot(normals[joined[next]], normals[c]) > FacingAway)
                            joined.Add(c);
                most[i] = joined.Max(c => place[c].Amount);
                middle[i] = Unit(joined.Aggregate(Vector3.Zero, (sum, c) => sum + normals[c]));
            }
            foreach (int i in Enumerable.Range(0, place.Count).OrderBy(i => LayerOf(surfaces[i])).ToList())
                if (below.TryGetValue(surfaces[i], out var under))
                    for (int c = 0; c < place.Count; c++)
                        if (under.Contains(surfaces[c]))
                            most[i] = MathF.Max(most[i], most[c] + Lift * (LayerOf(surfaces[i]) - LayerOf(surfaces[c])));
            for (int i = 0; i < place.Count; i++)
                offsets[place[i].Part][place[i].Vertex] = (Vector3.Dot(normals[i], middle[i]) > 0.3f ? middle[i] : normals[i]) * most[i];
        }
        var moved = new List<string>();
        var result = new List<Gta6VehiclePart>(parts.Count);
        int deepest = 0;
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            var layers = Enumerable.Range(0, part.Positions.Length).Select(v => LayerOf(surfaceOf[p][v])).ToArray();
            int count = offsets[p].Count(o => o != Vector3.Zero);
            if (count == 0)
            {
                result.Add(part);
                continue;
            }
            deepest = Math.Max(deepest, layers.Max());
            var positions = new Vector3[part.Positions.Length];
            for (int v = 0; v < positions.Length; v++)
                positions[v] = part.Positions[v] + offsets[p][v];
            result.Add(part with { Positions = positions });
            moved.Add($"{part.Bone}/{part.Material} {count}");
        }
        if (backFaces > 0)
            notes.Add($"Back-to-back faces moved apart ({Back * 2000:0} mm): {backFaces:N0}.");
        if (moved.Count > 0)
            notes.Add($"Layered surfaces lifted {Lift * 1000:0} mm per layer (surfaces per layer: {string.Join(" ", Enumerable.Range(1, MaxLayers).Select(l => layer.Count(x => x == l)))}) off the surfaces they lie on (they flickered): {string.Join(", ", moved)}.");
        return result;
    }

    // A livery faces the way it was lifted (its vertices' normals, see LiftOverlays): a model's faces don't all wind as their
    // normals point (the police Mustang's left rear quarter, 542 faces, winds inward with its normals out). The paint program
    // draws both sides; the decal program, drawn over it, should not depend on doing so too.
    internal static List<Gta6VehiclePart> LiveriesFacingOut(List<Gta6VehiclePart> parts, List<string> notes)
    {
        int turned = 0;
        var result = parts.Select(part =>
        {
            if (!part.IsLivery)
                return part;
            int[]? indices = null;
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                int i0 = part.Indices[t], i1 = part.Indices[t + 1], i2 = part.Indices[t + 2];
                var face = Vector3.Cross(part.Positions[i1] - part.Positions[i0], part.Positions[i2] - part.Positions[i0]);
                if (Vector3.Dot(face, part.Normals[i0] + part.Normals[i1] + part.Normals[i2]) >= 0)
                    continue;
                indices ??= (int[])part.Indices.Clone();
                (indices[t + 1], indices[t + 2]) = (i2, i1);
                turned++;
            }
            return indices == null ? part : part with { Indices = indices };
        }).ToList();
        if (turned > 0)
            notes.Add($"Livery: {turned:N0} faces turned to face the way their normals point (the paint draws both sides; the decal shader may not).");
        return result;
    }

    /// <summary>
    /// The opaque-pass programs of a vehicle body that take a colour, a normal and a specular map but that the body only
    /// draws on geometry without bone indices: <see cref="FindSkinnedLayouts"/> finds layouts of them with bone indices.
    /// </summary>
    public static HashSet<uint> UnskinnedTexturePrograms(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var records = ShaderRecords(resource, drawable);
        var file = Gta6DrawableFile.Load(data, flags, kind);
        var template = file.Drawables[0];
        var skinned = new HashSet<int>();
        var used = new HashSet<int>();
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            if (models < 0)
                continue;
            int index = 0;
            foreach (long model in resource.PointerArray(models))
                foreach (long geometry in resource.PointerArray(model + 0x08))
                {
                    int shader = template.Model.Lods[lod][index++].ShaderIndex;
                    used.Add(shader);
                    if (Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometry + 0x08), resource.PointerAt(geometry + 0x40)).Find(Gta6GeometryWriter.IndexSlot) != null)
                        skinned.Add(shader);
                }
        }
        var programs = new HashSet<uint>();
        foreach (int i in used.Where(i => i < records.Length && !skinned.Contains(i) && Bucket(resource, records[i]) == 0))
        {
            var parameters = TextureSlots(resource, records[i]).Select(slot => slot.Parameter).ToHashSet();
            if (parameters.Contains(DiffuseParameter) && parameters.Contains(BumpParameter) && parameters.Contains(SpecularParameter))
                programs.Add(template.Shaders[i].NameHash);
        }
        return programs;
    }

    /// <summary>
    /// A layout with bone indices for each of <paramref name="programs"/>, from the first vehicle bodies (fragments) of
    /// levels.rpf's vehicle classes that draw the program, in the opaque pass, on geometry with 8- or 16-bit bone indices.
    /// </summary>
    public static Dictionary<uint, Gta6GeometryWriter.Layout> FindSkinnedLayouts(Archives.Rpf9.Rpf9Archive levels, IReadOnlyCollection<uint> programs,
        Action<string>? progress = null)
    {
        var found = new Dictionary<uint, Gta6GeometryWriter.Layout>();
        if (programs.Count == 0)
            return found;
        foreach (string vehicleClass in Gta6VehicleDonors.Classes(levels))
        {
            progress?.Invoke(vehicleClass);
            ulong hash = Archives.Rpf9.Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass));
            var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash);
            if (nested == null)
                continue;
            using var archive = levels.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && !e.IsEncrypted && e.Size > 1_000_000))
            {
                try
                {
                    var data = archive.Extract(entry);
                    var resource = new Gta6Resource(data, entry.ResourceFlags!.Value);
                    long drawable = resource.PointerAt(0x18);
                    var records = ShaderRecords(resource, drawable);
                    var file = Gta6DrawableFile.Load(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                    var shaders = file.Drawables[0].Shaders;
                    long models = resource.PointerAt(drawable + 0x50);
                    if (models < 0)
                        continue;
                    int index = 0;
                    foreach (long model in resource.PointerArray(models))
                        foreach (long geometry in resource.PointerArray(model + 0x08))
                        {
                            int shader = file.Drawables[0].Model.Lods[0][index++].ShaderIndex;
                            uint program = shaders[shader].NameHash;
                            if (!programs.Contains(program) || found.ContainsKey(program) || Bucket(resource, records[shader]) != 0)
                                continue;
                            var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometry + 0x08), resource.PointerAt(geometry + 0x40));
                            if (layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R8Uint or Gta6GeometryWriter.R16Uint })
                                found[program] = layout;
                        }
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException or ArgumentException)
                {
                }
                if (found.Count == programs.Count)
                    return found;
            }
        }
        return found;
    }

    /// <summary>
    /// A shader record of GTA VI's decal program (412DA645, in its later pass, taking a colour map) and a layout of it with
    /// bone indices, from the first vehicle body (fragment) of levels.rpf's vehicle classes that draws it so (16-bit bone
    /// indices before 8-bit ones), for donors without one: see <see cref="Build"/>, which copies the record into one the
    /// donor body spares. Null when no body has one.
    /// </summary>
    public static Gta6BorrowedShader? FindDecalShader(Archives.Rpf9.Rpf9Archive levels, Action<string>? progress = null)
    {
        Gta6BorrowedShader? narrow = null;
        foreach (string vehicleClass in Gta6VehicleDonors.Classes(levels))
        {
            progress?.Invoke(vehicleClass);
            ulong hash = Archives.Rpf9.Rpf9Names.Hash(Gta6VehiclePort.NestedPath(vehicleClass));
            var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash);
            if (nested == null)
                continue;
            using var archive = levels.OpenNested(nested);
            foreach (var entry in archive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && !e.IsEncrypted && e.Size > 1_000_000))
            {
                try
                {
                    var data = archive.Extract(entry);
                    var resource = new Gta6Resource(data, entry.ResourceFlags!.Value);
                    long drawable = resource.PointerAt(0x18);
                    var records = ShaderRecords(resource, drawable);
                    var file = Gta6DrawableFile.Load(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                    var shaders = file.Drawables[0].Shaders;
                    long models = resource.PointerAt(drawable + 0x50);
                    if (models < 0 || !shaders.Any(s => s.NameHash == DecalProgram))
                        continue;
                    int index = 0;
                    foreach (long model in resource.PointerArray(models))
                        foreach (long geometry in resource.PointerArray(model + 0x08))
                        {
                            int shader = file.Drawables[0].Model.Lods[0][index++].ShaderIndex;
                            if (shaders[shader].NameHash != DecalProgram || Bucket(resource, records[shader]) != 3 || !CanClone(resource, records[shader])
                                || !TextureSlots(resource, records[shader]).Any(slot => slot.Parameter == DiffuseParameter))
                                continue;
                            var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometry + 0x08), resource.PointerAt(geometry + 0x40));
                            var found = new Gta6BorrowedShader(entry.Path, data, entry.ResourceFlags!.Value, records[shader], layout)
                            {
                                Values = CommonValues(resource, geometry, layout, file.Drawables[0].Model.Lods[0][index - 1].VertexCount),
                            };
                            if (layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R16Uint })
                                return found;
                            if (layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R8Uint })
                                narrow ??= found;
                        }
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException or ArgumentException)
                {
                }
            }
        }
        return narrow;
    }

    // A geometry's commonest value of each element the writer doesn't compute (see Gta6GeometryWriter.IsComputed).
    static Dictionary<int, byte[]> CommonValues(Gta6Resource resource, long geometry, Gta6GeometryWriter.Layout layout, int vertices)
    {
        long vertexBuffer = resource.PointerAt(geometry + 0x08);
        var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
        var buffer = resource.Slice(vertexBuffer, 0x48);
        var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
        var values = new Dictionary<int, byte[]>();
        foreach (var element in layout.Elements.Where(e => !Gta6GeometryWriter.IsComputed(e)))
        {
            var at = declared.FirstOrDefault(d => d.Slot == element.Slot);
            if (at.Stride != element.Stride || at.Stride == 0)
                continue;
            values[element.Slot] = Enumerable.Range(0, vertices).Where(v => at.Offset + (v + 1) * at.Stride <= data.Length).Select(v => data.AsSpan(at.Offset + v * at.Stride, at.Stride).ToArray())
                .GroupBy(Convert.ToHexString).OrderByDescending(g => g.Count()).Select(g => g.First()).FirstOrDefault() ?? new byte[at.Stride];
        }
        return values;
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

    static float Median(float[] values)
    {
        Array.Sort(values);
        return values.Length == 0 ? 0 : values[values.Length / 2];
    }

    static bool IsWheelPart(Gta6VehiclePart part) => part.Bone.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase) || part.Bone.StartsWith("hub_", StringComparison.OrdinalIgnoreCase);

    // Wheel wells: GTA V models often leave the inside of a wheel arch open, or close it only with the outside of the
    // body's own skin, which GTA VI draws one-sided (from the wheel, through the Sierra's rear wells one saw the ground and
    // the cars behind, and over its front tyres a gap, 2026-12-15); the donor's own liners went with its body. Each donor
    // wheel gets a liner of its own where, from the wheel, the model shows no surface facing it: an arch over the tyre (at
    // each angle from the front over the top to the rear, 2 cm inside the model's nearest surface along the ray from the
    // wheel's middle), across the tyre from 1 cm inside its outer face to 6 cm past its inner one, and, when the model has
    // nothing behind the tyre (looking in from outside sees through), an inner wall closing it. The arch spans only the
    // angles the model's arch reaches (a first build hung a lip WellReach above the tyre wherever it reached none, before and
    // behind the wheel), and none is made when all those surfaces face the wheel (the AMG One's own liners). It ends under the
    // model's skin: as wide as the donor's tyre, comet7's stuck out of the Supra's wings and bumper by up to 5 cm, a dark
    // slit behind each front wheel (issue 4, 2027-01-01). Black trim, on the body.
    const float WellReach = 0.30f;
    const float WellUnderSkin = 0.02f;

    internal static List<Gta6VehiclePart> WheelWells(IReadOnlyList<Gta6VehiclePart> parts, Gta6Skeleton skeleton, CollisionBound? composite, List<string> notes)
    {
        var result = new List<Gta6VehiclePart>();
        var global = skeleton.ToSkeleton();
        var made = new List<string>();
        var triangles = parts.Where(p => !IsWheelPart(p) && p.Category != Gta6VehiclePart.Glass && p.Category != Gta6VehiclePart.Lens)
            .SelectMany(p => Enumerable.Range(0, p.Indices.Length / 3).Select(t => (A: p.Positions[p.Indices[t * 3]], B: p.Positions[p.Indices[t * 3 + 1]], C: p.Positions[p.Indices[t * 3 + 2]],
                N: p.Normals[p.Indices[t * 3]] + p.Normals[p.Indices[t * 3 + 1]] + p.Normals[p.Indices[t * 3 + 2]],
                Panel: p.Bone.StartsWith("bumper_", StringComparison.OrdinalIgnoreCase) || p.Bone.StartsWith("wing_", StringComparison.OrdinalIgnoreCase)))).ToList();
        // The tyres: the composite's discs (the biggest near each wheel bone).
        var discs = composite?.Children.Where(c => c.Bound.Type == CollisionBoundType.Disc && c.Bound.AxialShape is not null)
            .Select(c => (Centre: c.Transform.Translation, Radius: c.Bound.AxialShape!.Value.Radius, Width: c.Bound.AxialShape!.Value.Height)).ToList() ?? [];
        foreach (var bone in skeleton.Bones.Where(b => IsWheelBone(b.Name.ToLowerInvariant())))
        {
            var centre = global.Bones[bone.Index].Global.Translation;
            // (A bike's wheels, on its middle line, have no wells.)
            if (MathF.Abs(centre.X) < 0.1f)
                continue;
            var tyre = discs.Where(d => Vector3.Distance(d.Centre, centre) < 0.35f).OrderByDescending(d => d.Radius).Select(d => ((float, float)?)(d.Radius, d.Width)).FirstOrDefault();
            var (radius, width) = tyre ?? (0.35f, 0.25f);
            float side = MathF.Sign(centre.X) is var sign && sign != 0 ? sign : 1;
            float outer = centre.X + side * (width / 2 - 0.01f), inner = centre.X - side * (width / 2 + 0.06f);
            float cap = radius + WellReach;
            var near = triangles.Where(t => MathF.Min(MathF.Min(MathF.Abs(t.A.Y - centre.Y), MathF.Abs(t.B.Y - centre.Y)), MathF.Abs(t.C.Y - centre.Y)) < cap + 0.1f
                && MathF.Min(MathF.Min(MathF.Abs(t.A.Z - centre.Z), MathF.Abs(t.B.Z - centre.Z)), MathF.Abs(t.C.Z - centre.Z)) < cap + 0.1f
                && MathF.Min(MathF.Min(MathF.Abs(t.A.X - centre.X), MathF.Abs(t.B.X - centre.X)), MathF.Abs(t.C.X - centre.X)) < width + 0.3f).ToList();
            // The nearest surface along a ray, and whether it faces back along it.
            (float Distance, bool Facing)? Hit(Vector3 origin, Vector3 direction, float from, float to)
            {
                (float Distance, bool Facing)? best = null;
                foreach (var (a, b, c, n, _) in near)
                    if (RayHit(origin, direction, a, b, c) is float t && t >= from && t <= to && (best == null || t < best.Value.Distance))
                        best = (t, Vector3.Dot(n, direction) < 0);
                return best;
            }
            // The arch, front (0 degrees, ahead) over the top to the rear, a little below level at each end.
            var angles = Enumerable.Range(0, 29).Select(i => (-15 + i * 7.5f) * MathF.PI / 180).ToArray();
            var reach = new float?[angles.Length];
            var facing = new bool[angles.Length];
            for (int i = 0; i < angles.Length; i++)
            {
                var direction = new Vector3(0, MathF.Cos(angles[i]), MathF.Sin(angles[i]));
                foreach (float x in new[] { outer, (outer + inner) / 2, inner })
                    if (Hit(new Vector3(x, centre.Y, centre.Z), direction, radius + 0.03f, cap) is { } hit && (reach[i] == null || hit.Distance - 0.02f < reach[i]))
                        (reach[i], facing[i]) = (hit.Distance - 0.02f, hit.Facing);
            }
            // Looking in from outside through the well, past the tyre: open when most such lines meet nothing.
            int open = 0, looks = 0;
            for (int i = 2; i < angles.Length - 2; i += 3)
            {
                var direction = new Vector3(0, MathF.Cos(angles[i]), MathF.Sin(angles[i]));
                var from = new Vector3(outer, centre.Y, centre.Z) + direction * (radius + 0.06f);
                looks++;
                if (Hit(from, new Vector3(-side, 0, 0), 0.01f, width + 0.6f) == null)
                    open++;
            }
            bool wall = open * 2 > looks;
            // The angles the model's arch reaches (0 to 180 degrees, WellReach above the tyre, when it reaches none); a
            // gap between them takes its neighbours' reach.
            int first = Array.FindIndex(reach, r => r != null), last = Array.FindLastIndex(reach, r => r != null);
            if (first < 0)
                (first, last) = (2, angles.Length - 3);
            int hidden = 0;
            for (int i = first; i <= last; i++)
            {
                if (reach[i] == null || !facing[i])
                    hidden++;
                if (reach[i] == null)
                {
                    int before = Array.FindLastIndex(reach, i, r => r != null), after = Array.FindIndex(reach, i, r => r != null);
                    reach[i] = before < 0 || after < 0 ? cap : reach[before] + (reach[after] - reach[before]) * (i - before) / (after - before);
                }
            }
            if (hidden == 0 && !wall)
                continue;
            // How far out the arch may come at each angle: under the outermost skin that covers it there, seen from outside, also
            // half way to the next angles, and as far as its neighbours may at most (the strip between them is straight). Further
            // in than the tyre's middle only a bumper or wing is skin (the Supra's bumper curves in so far): the rest there is
            // suspension and walls, seen through the open arch.
            float Under(float angle, float distance)
            {
                const float Beyond = 0.5f;
                var from = new Vector3(centre.X + side * Beyond, centre.Y + MathF.Cos(angle) * distance, centre.Z + MathF.Sin(angle) * distance);
                var inwards = new Vector3(-side, 0, 0);
                (float Distance, bool Panel) skin = (float.MaxValue, false);
                foreach (var (a, b, c, n, panel) in near)
                    if (Vector3.Dot(n, inwards) < 0 && RayHit(from, inwards, a, b, c) is float t && t < skin.Distance)
                        skin = (t, panel);
                return skin.Distance < (skin.Panel ? Beyond + width / 2 : Beyond) ? Beyond - skin.Distance - WellUnderSkin : float.MaxValue;
            }
            var under = new float[angles.Length];
            Array.Fill(under, float.MaxValue);
            for (int i = first; i <= last; i++)
            {
                under[i] = MathF.Min(under[i], Under(angles[i], reach[i]!.Value));
                if (i == last)
                    break;
                float between = Under((angles[i] + angles[i + 1]) / 2, (reach[i]!.Value + reach[i + 1]!.Value) / 2);
                (under[i], under[i + 1]) = (MathF.Min(under[i], between), MathF.Min(under[i + 1], between));
            }
            float Outer(int i) => centre.X + side * MathF.Max(0.01f - MathF.Abs(inner - centre.X), MathF.Min(MathF.Abs(outer - centre.X),
                MathF.Min(under[i], MathF.Min(i > first ? under[i - 1] : float.MaxValue, i < last ? under[i + 1] : float.MaxValue))));
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var indices = new List<int>();
            for (int i = first; i <= last; i++)
            {
                var direction = new Vector3(0, MathF.Cos(angles[i]), MathF.Sin(angles[i]));
                foreach (float x in new[] { Outer(i), inner })
                {
                    positions.Add(new Vector3(x, centre.Y, centre.Z) + direction * reach[i]!.Value);
                    normals.Add(-direction);
                }
            }
            // (Faces wound to face the wheel: seen from it, as the arch is.)
            for (int i = 0; i < last - first; i++)
            {
                int a = i * 2, b = a + 1, c = a + 2, d = a + 3;
                if (side > 0)
                    indices.AddRange([a, c, b, b, c, d]);
                else
                    indices.AddRange([a, b, c, b, d, c]);
            }
            if (wall)
            {
                int middle = positions.Count;
                positions.Add(new Vector3(inner, centre.Y, centre.Z));
                normals.Add(new Vector3(side, 0, 0));
                int start = positions.Count;
                for (int i = first; i <= last; i++)
                {
                    var direction = new Vector3(0, MathF.Cos(angles[i]), MathF.Sin(angles[i]));
                    positions.Add(new Vector3(inner, centre.Y, centre.Z) + direction * reach[i]!.Value);
                    normals.Add(new Vector3(side, 0, 0));
                }
                for (int i = 0; i < last - first; i++)
                    indices.AddRange(side > 0 ? [middle, start + i + 1, start + i] : [middle, start + i, start + i + 1]);
            }
            result.Add(new Gta6VehiclePart("bodyshell", $"wheelwell_{bone.Name}", "wheelwell", "", "", [.. positions], [.. normals],
                new Vector2[positions.Count], [.. indices], Gta6VehiclePart.Trim));
            made.Add(FormattableString.Invariant($"{bone.Name} (arch {angles[first] * 180 / MathF.PI:0} to {angles[last] * 180 / MathF.PI:0} degrees, {hidden} of {last - first + 1} angles open or facing away{(wall ? ", inner wall" : "")})"));
        }
        if (made.Count > 0)
            notes.Add($"Wheel wells made where the model leaves them open: {string.Join(", ", made)}.");
        return result;
    }

    // The distance along a ray (direction of unit length) to a triangle, or null.
    static float? RayHit(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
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
        float t = Vector3.Dot(e2, q) / det;
        return t > 0 ? t : null;
    }

    // A GTA V bonnet or boot goes on the donor's lid at the same end of the vehicle, whatever the two call it: a mid- or
    // rear-engined GTA VI car calls its rear engine lid the bonnet and its front trunk the boot (the zorrusso), where a GTA V
    // model may call its rear engine cover the boot (the AMG One's): on the front trunk's bone it never opened, and the
    // game opened an empty front trunk instead (2026-12-15).
    static (List<Gta6VehiclePart> Parts, IReadOnlyDictionary<string, Vector3>? ModelBones) PanelsByEnd(List<Gta6VehiclePart> parts,
        IReadOnlyDictionary<string, Vector3>? modelBones, Gta6Skeleton skeleton, Gta6VehicleFit? fit, List<string> notes)
    {
        string[] lids = ["bonnet", "boot"];
        if (modelBones == null)
            return (parts, modelBones);
        var global = skeleton.ToSkeleton();
        var donor = lids.Select(n => skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase)))
            .Where(b => b != null).ToDictionary(b => b!.Name.ToLowerInvariant(), b => global.Bones[b!.Index].Global.Translation.Y);
        if (donor.Count < 2)
            return (parts, modelBones);
        var rename = new Dictionary<string, string>();
        foreach (string lid in lids)
            if (modelBones.TryGetValue(lid, out var at))
            {
                float y = (fit?.Apply(at) ?? at).Y;
                string nearest = donor.MinBy(d => MathF.Abs(d.Value - y)).Key;
                if (nearest != lid)
                    rename[lid] = nearest;
            }
        // Only a swap, or one lid onto the other's free bone: never two onto one.
        if (rename.Count == 0 || rename.Values.Distinct().Count() < rename.Count || rename.Values.Any(t => modelBones.ContainsKey(t) && !rename.ContainsKey(t)))
            return (parts, modelBones);
        string Renamed(string bone)
        {
            int dot = bone.IndexOf('.');
            string head = (dot < 0 ? bone : bone[..dot]).ToLowerInvariant();
            return rename.TryGetValue(head, out var to) ? to + (dot < 0 ? "" : bone[dot..]) : bone;
        }
        var bones = modelBones.ToDictionary(e => rename.TryGetValue(e.Key.ToLowerInvariant(), out var to) ? to : e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
        notes.Add($"Lids by the end they are at: {string.Join(", ", rename.Select(r => $"the model's {r.Key} on the donor's {r.Value}"))}.");
        return ([.. parts.Select(part => Renamed(part.Bone) is var to && to != part.Bone ? part with { Bone = to } : part)], bones);
    }

    // A plane's parts on the donor's bones that do their work, where the two name them apart (2026-12-16). Landing gear by
    // the leg's place, as GTA V and GTA VI name the main legs three ways (the F-22's gear_lm1 and gear_rm1, lazer's gear_rl
    // and gear_rr, mammatus's gear_lr and gear_rr, its nose leg gear_lf): the model's legs the donor has no bone of go on the
    // donor's nearest leg (after the fit) on the same side, or on the middle for a nose or tail leg (within 30 cm of it),
    // that no leg of the model's own name takes. On the body they stood still as the donor's gear retracted. And the flaps:
    // the F-22's wingflap_l and wingflap_r on a donor's flap_l and flap_r, the Cessna 182's tail on its tail_fin (which
    // breaks off with the rudder). Then any other part whose bone the donor lacks
    // follows the nearest of its bone's ancestors (in the model's skeleton) the donor has, the body's root bones aside, as
    // the model moves it with that one (a gear door with its leg, the F-22's canopy glass, window_lf, with its canopy
    // door_dside_f); a window there on the donor's window under that bone the model leaves empty (lazer's windscreen, under
    // its canopy), for the glass to be drawn as a window.
    static (List<Gta6VehiclePart> Parts, IReadOnlyDictionary<string, Vector3>? ModelBones) PlanePartsOnDonor(List<Gta6VehiclePart> parts,
        IReadOnlyDictionary<string, Vector3>? modelBones, IReadOnlyDictionary<string, string>? modelParents, Gta6Skeleton skeleton, Gta6VehicleFit? fit, List<string> notes, float reach)
    {
        var global = skeleton.ToSkeleton();
        var donorBones = skeleton.Bones.GroupBy(b => b.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => global.Bones[g.First().Index].Global.Translation);
        var rename = new Dictionary<string, string>();
        foreach (var (from, to) in new[] { ("wingflap_l", "flap_l"), ("wingflap_r", "flap_r"), ("tail", "tail_fin") })
            if (!donorBones.ContainsKey(from) && donorBones.ContainsKey(to) && modelBones?.ContainsKey(to) != true)
                rename[from] = to;
        static int Side(Vector3 at) => MathF.Abs(at.X) < 0.3f ? 0 : MathF.Sign(at.X);
        var modelLegs = modelBones?.Where(b => Gta6VehicleDonors.IsGear(b.Key)).ToDictionary(b => b.Key.ToLowerInvariant(), b => fit?.Apply(b.Value) ?? b.Value) ?? [];
        var donorLegs = donorBones.Where(b => Gta6VehicleDonors.IsGear(b.Key) && !modelLegs.ContainsKey(b.Key)).ToList();
        foreach (var (leg, at) in modelLegs.Where(l => !donorBones.ContainsKey(l.Key)).OrderBy(l => l.Key))
        {
            var free = donorLegs.Where(d => Side(d.Value) == Side(at) && !rename.ContainsValue(d.Key)).ToList();
            if (free.Count > 0)
                rename[leg] = free.MinBy(d => Vector3.DistanceSquared(d.Value, at)).Key;
        }
        var byName = skeleton.Bones.GroupBy(b => b.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        // A gear door far from the donor's of its name (more than GearDoorReach) would swing about the donor's hinge, out
        // of the plane (the 747's gear_door_rr1, 17.6 m from jet2's at its nose): it goes as a part the donor lacks would.
        foreach (var (door, at) in modelBones?.Where(b => b.Key.StartsWith("gear_door", StringComparison.OrdinalIgnoreCase) && byName.ContainsKey(b.Key.ToLowerInvariant())) ?? [])
            if (Vector3.Distance(fit?.Apply(at) ?? at, donorBones[door.ToLowerInvariant()]) > GearDoorReach * reach)
                byName.Remove(door.ToLowerInvariant());
        var filled = parts.Select(p => p.Bone.Split('.')[0].ToLowerInvariant()).Where(byName.ContainsKey).ToHashSet();
        // (Not a lamp: it goes on the donor's lamp of its function, where it lights (see LampOf); the 747's extralight_1..4,
        // its landing lights, went on jet2's wings, 2026-12-17.)
        foreach (string bone in parts.Select(p => p.Bone.Split('.')[0].ToLowerInvariant()).Distinct().Where(b => !byName.ContainsKey(b) && !rename.ContainsKey(b)
            && !(b.IndexOf('_') is > 0 and var cut && LampFamily(b[..cut]) != null)).Order())
        {
            string? ancestor = null;
            for (string? up = bone; modelParents != null && up != null && ancestor == null; up = modelParents.TryGetValue(up, out var parent) ? parent.ToLowerInvariant() : null)
                if (up != bone && (byName.ContainsKey(up) || rename.ContainsKey(up)))
                    ancestor = rename.GetValueOrDefault(up, up);
            if (ancestor == null || byName[ancestor].Parent < 0 || ancestor is "bodyshell" or "chassis")
            {
                if (donorBones.ContainsKey(bone))
                    rename[bone] = "bodyshell";
                continue;
            }
            var window = IsWindowBone(bone) ? skeleton.Bones.FirstOrDefault(b => IsWindowBone(b.Name.ToLowerInvariant()) && !filled.Contains(b.Name.ToLowerInvariant())
                && !rename.ContainsValue(b.Name.ToLowerInvariant()) && IsUnder(skeleton, b.Index, byName[ancestor].Index)) : null;
            rename[bone] = window?.Name.ToLowerInvariant() ?? ancestor;
        }
        if (rename.Count == 0)
            return (parts, modelBones);
        var used = new SortedSet<string>();
        var result = parts.Select(part =>
        {
            int dot = part.Bone.IndexOf('.');
            string head = (dot < 0 ? part.Bone : part.Bone[..dot]).ToLowerInvariant();
            if (!rename.TryGetValue(head, out var to))
                return part;
            used.Add(modelBones != null && modelBones.TryGetValue(head, out var at)
                ? FormattableString.Invariant($"{head} -> {to} ({Vector3.Distance(fit?.Apply(at) ?? at, donorBones[to]) * 100:0} cm apart)") : $"{head} -> {to}");
            return part with { Bone = to + (dot < 0 ? "" : part.Bone[dot..]) };
        }).ToList();
        if (used.Count > 0)
            notes.Add($"Plane parts on the donor's bones that work them: {string.Join(", ", used)}.");
        // (The model's bones under the donor's names too, for its hinges: see MoveHinges.)
        var bones = modelBones?.ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in rename)
            if (bones != null && bones.TryGetValue(from, out var at))
                bones.TryAdd(to, at);
        return (result, bones);
    }

    // A model part whose bone the donor lacks goes on the donor's <bone>_mesh, which carries that bone's geometry and moves
    // as it would: carbonrs has forks_l_mesh and swingarm_mesh, no forks_l or swingarm, and the R6's lower forks and swingarm
    // went on the body, still under a steering, sprung front end (2026-12-16).
    static List<Gta6VehiclePart> OnMeshBones(List<Gta6VehiclePart> parts, Gta6Skeleton skeleton, List<string> notes)
    {
        var names = skeleton.Bones.Select(b => b.Name.ToLowerInvariant()).ToHashSet();
        var moved = new SortedSet<string>();
        var result = parts.Select(part =>
        {
            int dot = part.Bone.IndexOf('.');
            string head = (dot < 0 ? part.Bone : part.Bone[..dot]).ToLowerInvariant();
            if (names.Contains(head) || !names.Contains(head + "_mesh"))
                return part;
            moved.Add($"{head} -> {head}_mesh");
            return part with { Bone = head + "_mesh" + (dot < 0 ? "" : part.Bone[dot..]) };
        }).ToList();
        if (moved.Count > 0)
            notes.Add($"Parts on the donor's mesh bones (it has no bone of their own name): {string.Join(", ", moved)}.");
        return result;
    }

    // A model part on a bone this level of the donor draws nothing on goes on the bone under it, at the same place, that
    // the donor draws on there: polmav_hi draws its skids on skid_lf and skid_rf, children of suspension_lf and
    // suspension_rf at their very places (its lowest level draws them on the suspension bones themselves), and the AS350's
    // skids, on its suspension bones, were not drawn at all (2026-12-16). Never the root's (a donor drawing nothing on its
    // chassis bone still moves it as the body). On a plane, a moving part on a bone this body draws nothing on, nor under it, goes
    // on the nearest bone above it that it draws on: mammatus_mid draws its ailerons on its wings (they stand still beyond
    // 15 m), and the Cessna 182's there, on aileron_l with no patch of their own, took the wing's damage patch and would
    // part from it as they moved (2026-12-16).
    static List<Gta6VehiclePart> OnDrawnBones(List<Gta6VehiclePart> parts, Gta6Drawable template, Gta6Skeleton skeleton, List<string> notes, bool upward = false)
    {
        var drawn = new Dictionary<int, int>();
        foreach (var geometry in template.Model.Lods.SelectMany(l => l))
            foreach (int b in VertexBones(geometry))
                if (b >= 0)
                    drawn[b] = drawn.GetValueOrDefault(b) + 1;
        if (drawn.Count == 0)
            return parts;
        var global = skeleton.ToSkeleton();
        var byName = skeleton.Bones.Where(b => b.Name.Length > 0).GroupBy(b => b.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        var moved = new SortedSet<string>();
        var result = parts.Select(part =>
        {
            int dot = part.Bone.IndexOf('.');
            string head = (dot < 0 ? part.Bone : part.Bone[..dot]).ToLowerInvariant();
            if (!byName.TryGetValue(head, out var bone) || bone.Parent < 0 || drawn.ContainsKey(bone.Index))
                return part;
            var at = global.Bones[bone.Index].Global.Translation;
            var under = skeleton.Bones.Where(b => b.Index != bone.Index && drawn.ContainsKey(b.Index) && IsUnder(skeleton, b.Index, bone.Index)
                && Vector3.Distance(global.Bones[b.Index].Global.Translation, at) < 0.01f).MaxBy(b => drawn[b.Index]);
            if (under == null && upward && IsMovingBone(skeleton, bone.Index) && !skeleton.Bones.Any(b => drawn.ContainsKey(b.Index) && IsUnder(skeleton, b.Index, bone.Index)))
            {
                int above = bone.Parent;
                while (above > 0 && !drawn.ContainsKey(above))
                    above = skeleton.Bones[above].Parent;
                under = above > 0 ? skeleton.Bones[above] : null;
            }
            if (under == null)
                return part;
            moved.Add($"{head} -> {under.Name}");
            return part with { Bone = under.Name + (dot < 0 ? "" : part.Bone[dot..]) };
        }).ToList();
        if (moved.Count > 0)
            notes.Add($"Parts on the bones the donor draws on there (it draws nothing on their own): {string.Join(", ", moved)}.");
        return result;
    }

    // Bones that move on the body (and what hangs on them): doors, lids, the steering wheel, wipers. Their vertices keep
    // their own bone's damage patches.
    static bool IsMovingBone(Gta6Skeleton skeleton, int index)
    {
        for (int b = index; b >= 0 && b < skeleton.Bones.Count; b = skeleton.Bones[b].Parent)
        {
            string name = skeleton.Bones[b].Name.ToLowerInvariant();
            if (name.StartsWith("door_", StringComparison.Ordinal) || name is "bonnet" or "boot" or "steeringwheel" or "tailgate" or "hatch" or "handlebars"
                || name.StartsWith("wiper", StringComparison.Ordinal) || name.StartsWith("forks_", StringComparison.Ordinal) || name.StartsWith("swingarm", StringComparison.Ordinal))
                return true;
            // Bones the game moves by itself: springs and the sockets of detachable parts (a bike's sprung plate hanger,
            // spring_fender_body under frag_fairing), suspension, wheels and what turns with them. A still part on their
            // patches bounced as the R6 was ridden (2026-12-16).
            if (name.Contains("spring", StringComparison.Ordinal) || name.StartsWith("frag_", StringComparison.Ordinal)
                || name.Contains("shock", StringComparison.Ordinal) || name.Contains("damper", StringComparison.Ordinal)
                || name.Contains("strut", StringComparison.Ordinal) || name.Contains("suspension", StringComparison.Ordinal)
                || IsWheelBone(name) || name.StartsWith("wheel_", StringComparison.Ordinal) || name.StartsWith("hub_", StringComparison.Ordinal)
                || name.Contains("disc", StringComparison.Ordinal) || name.StartsWith("caliper", StringComparison.Ordinal)
                || name.StartsWith("chain", StringComparison.Ordinal) || name.StartsWith("sprocket", StringComparison.Ordinal)
                || name.StartsWith("kickstand", StringComparison.Ordinal) || name.Contains("driveshaft", StringComparison.Ordinal)
                || name.StartsWith("rotor_", StringComparison.Ordinal) || name.StartsWith("prop_", StringComparison.Ordinal))
                return true;
            // A plane's control surfaces, landing gear and its doors (2026-12-16).
            if (name.StartsWith("aileron_", StringComparison.Ordinal) || name.StartsWith("elevator_", StringComparison.Ordinal)
                || name.StartsWith("rudder", StringComparison.Ordinal) || name.StartsWith("flap_", StringComparison.Ordinal)
                || name.StartsWith("airbrake_", StringComparison.Ordinal) || name.StartsWith("gear_", StringComparison.Ordinal)
                || name.StartsWith("landing_gear", StringComparison.Ordinal) || name.StartsWith("landgear", StringComparison.Ordinal))
                return true;
            // A boat's propellers (its rudders are above), which keep their own bone's patch: tao_hi's blades are on
            // 0x8000 + static_prop (its rudder on 0x8000 + rudder), and the Tecnomar's, 1.7 m off a donor's once its stern
            // gear moves to the model's (see MoveBoatBones), took the hull's nearest patches instead, all 3,486 vertices of
            // each, which hold still with the hull (2026-12-17).
            if (name.StartsWith("static_prop", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    // The model's own wheels, on every wheel bone of the donor (wheel_lf, wheel_rf, wheel_lr, wheel_rr, wheel_lm1 ...): the
    // game turns and steers those bones, and a body's geometry on them turns with them (the donor's far body draws its
    // wheels so). Wheels and hubs (hub_lf ...: GTA V's brake discs and hub caps) are placed apart, as models often have
    // hubs on every corner and the wheel only on the left: each takes the model's of the same corner, else of the same
    // axle, else the front left one, moved from its own bone onto the donor's wheel bone (not stretched with the body),
    // turned half round when it comes from the other side (GTA V draws its right wheels so: the rim's face stays outside).
    static IEnumerable<Gta6VehiclePart> PlaceWheels(List<Gta6VehiclePart> wheels, IReadOnlyDictionary<string, Vector3>? modelBones,
        Skeleton skeleton, List<string> notes)
    {
        if (wheels.Count == 0 || modelBones == null)
            return [];
        var bySource = wheels.GroupBy(part => part.Bone.Split('.')[0].ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList());
        // The model's tyres stay out: GTA VI fits a tyre of its own on every wheel (sized by the class registry's vehicle
        // record; it steers, turns and deforms with the wheel), and a model's tyre drawn as well stood crosswise in it as the
        // wheel steered (sierra25, 2026-12-13). A tyre is the part in the wheel's outer ring: its median distance from the
        // axle more than 3/4 of the wheel's radius (GTA V draws rim and tyre with one shader, so only the shape tells).
        int tyres = 0;
        foreach (var (source, list) in bySource.ToList())
        {
            if (!source.StartsWith("wheel_", StringComparison.Ordinal) || !modelBones.TryGetValue(source, out var axle))
                continue;
            float Radial(Vector3 p) => MathF.Sqrt((p.Y - axle.Y) * (p.Y - axle.Y) + (p.Z - axle.Z) * (p.Z - axle.Z));
            float outer = list.SelectMany(p => p.Positions).Select(Radial).DefaultIfEmpty(0).Max();
            var kept = list.Where(p => p.Positions.Length == 0 || Median([.. p.Positions.Select(Radial)]) <= 0.75f * outer).ToList();
            tyres += list.Count - kept.Count;
            bySource[source] = kept;
        }
        if (tyres > 0)
            notes.Add($"Wheels: the model's tyres ({tyres} parts) left out; the game fits its own around the model's rims.");
        // GTA VI draws every wheel as a part of its own (rim and tyre) that it spins itself; the skeleton's wheel bones only
        // steer (wheel_lf under camber_lf). The model's rims on them stood still inside the game's turning rim: two rims
        // on every wheel (sierra25, 2026-12-13). Until the model's rim is built as the wheel part, the game's wheel is drawn.
        if (!OwnRims)
        {
            notes.Add("Wheels: the model's rims left out; GTA VI draws and spins a wheel of its own (rim and tyre).");
            return [];
        }
        var placed = new List<Gta6VehiclePart>();
        var targets = skeleton.Bones.Select(bone => bone.Name.ToLowerInvariant())
            .Where(name => name.Length >= 8 && name.StartsWith("wheel_", StringComparison.Ordinal) && name[6] is 'l' or 'r' && !name[6..].Contains('_')).ToList();
        int hubs = 0;
        foreach (string target in targets)
        {
            if (skeleton.FindByName(target) is not { } bone)
                continue;
            string corner = target[6..], axle = target[7..];
            bool rim = false;
            foreach (string family in new[] { "wheel_", "hub_" })
            {
                string? source = new[] { corner, "l" + axle, "r" + axle, "lf", "rf" }.Select(c => family + c)
                    .FirstOrDefault(name => bySource.ContainsKey(name) && modelBones.ContainsKey(name) && bySource[name].Count > 0);
                if (source == null)
                    continue;
                // A model's hub holds what stays on the axle when its wheel comes off (sierra25's: a second rim, 11 cm
                // inside the wheel's): drawn with the wheel's rim as well, its spokes showed through the rim's (two rims on
                // every wheel, 2026-12-13). The hub is used only when the wheel has no rim of its own.
                if (family == "hub_" && rim)
                {
                    hubs++;
                    continue;
                }
                rim = true;
                var from = modelBones[source];
                var to = bone.Global.Translation;
                bool turn = source[family.Length] != corner[0];
                Vector3 Turn(Vector3 v) => turn ? new Vector3(-v.X, -v.Y, v.Z) : v;
                foreach (var part in bySource[source])
                    placed.Add(part with
                    {
                        Bone = target,
                        Positions = [.. part.Positions.Select(p => Turn(p - from) + to)],
                        Normals = [.. part.Normals.Select(Turn)],
                    });
            }
        }
        if (placed.Count > 0)
            notes.Add($"Wheels: the model's own, on {string.Join(", ", placed.Select(p => p.Bone).Distinct())}" +
                (hubs > 0 ? $" (its hubs left out on {hubs}: the wheels have rims of their own)." : "."));
        return placed;
    }

    /// <summary>The donor bone a GTA V part moves with: the same name, else the body.</summary>
    static int BoneIndex(Gta6Skeleton skeleton, string bone)
    {
        string name = bone.Split('.')[0];
        int found = skeleton.Bones.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
        if (found >= 0)
            return found;
        return skeleton.Bones.FirstOrDefault(b => b.Name == "bodyshell")?.Index ?? skeleton.Bones.FirstOrDefault(b => b.Name == "chassis")?.Index ?? 0;
    }

    // Role: the part's kind (Gta6VehiclePart.Category), or Kept for the donor's own geometry kept in the body. Source and
    // SourceVertices: a piece of the donor's geometry (its vertex i the donor geometry's vertex SourceVertices[i]) that keeps
    // every vertex value of the donor's exactly, wherever it is put.
    // Uniform: every vertex takes the values found at the piece's middle (the port's own wheel wells).
    // Livery: a livery over the paint (Gta6VehiclePart.IsLivery), drawn before the other decals (see Pack).
    // ColourId: the material ID of a plain colour (Gta6VehiclePart.ColourId), drawn as the main paint is.
    // PlainOf: the kind whose model of the body the piece goes to, where that isn't its role's (Gta6VehiclePart.PlainOf).
    sealed record Piece(int[] Indices, Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, int Bone, string Role = "",
        Slot? Source = null, int[]? SourceVertices = null, bool Uniform = false, bool Secondary = false, bool CabinTrim = false, bool Livery = false, int ColourId = -1, string? PlainOf = null,
        Gta6VehicleLampLenses.Look Tint = Gta6VehicleLampLenses.Look.Clear);

    const string Kept = "kept";
    // A geometry the port put nothing in: it keeps one empty triangle at the origin.
    const string Empty = "empty";

    // The instrument cluster. GTA VI draws it on the body as geometry of its own beside the dashglow bone (an emissive
    // program, 5A693BBE, without bone indices): an opaque face with a still picture of the dials (zorrusso_hi shader 8,
    // contender_hi 10: each vehicle's own texture, the zorrusso's a sheet of every dash of its make) and over it, 1 mm
    // nearer the driver and in a later pass, the live gauges (zorrusso_hi 11, contender_hi 17). Those sample texture
    // A800AFCCF01AA36B, the same on both and in no texture database: the game's own dials render target, as GTA V's
    // script_rt_dials (2026-12-15). Emptied as the rest of the donor's geometry, the port had no live gauges, only the
    // GTA V model's dial faces baked as a still picture. So the donor's cluster stays, every vertex value its own, moved
    // rigidly onto the model's live dial faces (GTA V's vehicle_dash_emissive.sps / script_rt_dials_*, which are then
    // left out); the model's dial backing (vehicle_dash_emissive_opaque) stays behind it.
    // The cluster: triangles of the donor's emissive-map shaders within DashReach of dashglow (its middle, on both donors
    // within 4 cm of the bone; the contender's centre screen, 46 cm away, is no part of it), or on the dials bone.
    const float DashReach = 0.2f;

    static Vector3? DashPlace(Gta6Skeleton skeleton)
    {
        var global = skeleton.ToSkeleton();
        foreach (string name in new[] { "dashglow", "dials" })
            if (skeleton.Bones.FirstOrDefault(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } bone
                && global.Bones[bone.Index].Global.Translation is var at && at.LengthSquared() > 1e-4f)
                return at;
        return null;
    }

    // Each geometry's triangles (first index of each) that belong to the donor's instrument cluster.
    static Dictionary<Slot, List<int>> DashTriangles(List<Slot> slots, Gta6Resource resource, long[] records, Gta6Skeleton skeleton, Vector3 place)
    {
        var result = new Dictionary<Slot, List<int>>();
        foreach (var slot in slots)
        {
            int shader = slot.Template.ShaderIndex;
            if (shader >= records.Length || !TextureSlots(resource, records[shader]).Any(s => s.Parameter == EmissiveParameter))
                continue;
            var positions = slot.Template.Positions();
            var bones = VertexBones(slot.Template);
            var indices = slot.Template.Indices;
            var found = new List<int>();
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int bone = bones[indices[t]];
                string name = bone >= 0 && bone < skeleton.Bones.Count ? skeleton.Bones[bone].Name.ToLowerInvariant() : "";
                var centre = (positions[indices[t]] + positions[indices[t + 1]] + positions[indices[t + 2]]) / 3;
                if (name == "dials" || Vector3.Distance(centre, place) <= DashReach && !IsLampName(name))
                    found.Add(t);
            }
            if (found.Count > 0)
                result[slot] = found;
        }
        return result;
    }

    // The model's live dial faces (GTA V draws its dials' render target on them) as one group: the object holding most of
    // their area (the AMG One's "dials" cluster, not "dials.001", its steering wheel's 4 mm shift-light strip).
    static List<Gta6VehiclePart>? LiveDials(IEnumerable<Gta6VehiclePart> parts)
    {
        static bool Live(Gta6VehiclePart part) => part.Material.StartsWith("script_rt_dials", StringComparison.OrdinalIgnoreCase)
            || part.Shader.StartsWith("vehicle_dash_emissive", StringComparison.OrdinalIgnoreCase) && !part.Shader.Contains("opaque", StringComparison.OrdinalIgnoreCase);
        static float Area(Gta6VehiclePart part) => Enumerable.Range(0, part.Indices.Length / 3).Sum(t => Vector3.Cross(part.Positions[part.Indices[t * 3 + 1]] - part.Positions[part.Indices[t * 3]],
            part.Positions[part.Indices[t * 3 + 2]] - part.Positions[part.Indices[t * 3]]).Length() / 2);
        return parts.Where(part => Live(part) && part.Indices.Length >= 3).GroupBy(part => part.Object)
            .MaxBy(group => group.Sum(Area))?.ToList();
    }

    // The donor's cluster triangles as pieces (by bone; the root for geometry without bone indices), moved by offset.
    static List<Piece> DashPieces(Slot slot, List<int> triangles, Vector3 offset)
    {
        var geometry = slot.Template;
        var bones = VertexBones(geometry);
        var positions = geometry.Positions();
        var normals = geometry.Normals() ?? new Vector3[positions.Length];
        var uvs = geometry.TexCoords() ?? new Vector2[positions.Length];
        var pieces = new List<Piece>();
        foreach (var group in triangles.GroupBy(t => bones[geometry.Indices[t]]))
        {
            var map = new Dictionary<int, int>();
            var indices = new List<int>();
            foreach (int t in group)
                for (int k = 0; k < 3; k++)
                {
                    int v = geometry.Indices[t + k];
                    if (!map.TryGetValue(v, out int local))
                        map[v] = local = map.Count;
                    indices.Add(local);
                }
            int[] order = [.. map.OrderBy(e => e.Value).Select(e => e.Key)];
            pieces.Add(new Piece([.. indices], [.. order.Select(v => positions[v] + offset)], [.. order.Select(v => normals[v])], [.. order.Select(v => uvs[v])],
                Math.Max(group.Key, 0), Kept, slot, order));
        }
        return pieces;
    }

    // The parts of a vehicle's inside (cab, engine bay, suspension), by the model's names for them (its object or bone:
    // GTA V's "int", "seat_*", "dials" and the like, and what mods call their engine and running gear). Far bodies leave
    // them out: the zorrusso's far body has no cab or engine of its own, and with them the AMG One's far body came to
    // 52,000 triangles where the donor's has 4,000 (2026-12-15).
    static readonly string[] InsideNames = ["int", "interior", "seat", "steeringwheel", "steeringcolumn", "steering", "dials", "speedo", "dash", "shifter",
        "pedal", "sunvisor", "rollcage", "eng", "engine", "eng_bay", "block", "pots", "struts", "strut", "shock", "pushrod", "driveshaft", "gearbox", "suspension"];

    // A part's single-skinned pieces (paint, trim and textured; the connected faces with an open edge) drawn from both
    // sides: each face again with its corners turned round and its normals reversed, on vertices of its own. GTA VI draws a
    // face from its front only, and GTA V models leave the backs of their panels in view (the Sierra's wheel arches showed
    // the ground through them, 2026-12-15). Closed pieces are seen only from outside and are left as they are.
    internal static Gta6VehiclePart DoubleSided(Gta6VehiclePart part)
    {
        if (part.Category is not (Gta6VehiclePart.Paint or Gta6VehiclePart.Trim or Gta6VehiclePart.Textured) || part.Indices.Length < 3)
            return part;
        const float WeldCell = 1e-4f;
        var weld = new Dictionary<(int, int, int), int>();
        var welded = new int[part.Positions.Length];
        for (int v = 0; v < welded.Length; v++)
        {
            var q = part.Positions[v] / WeldCell;
            var key = ((int)MathF.Round(q.X), (int)MathF.Round(q.Y), (int)MathF.Round(q.Z));
            if (!weld.TryGetValue(key, out int w))
                weld[key] = w = weld.Count;
            welded[v] = w;
        }
        int faces = part.Indices.Length / 3;
        var edges = new Dictionary<(int, int), int>();
        for (int f = 0; f < faces; f++)
            for (int k = 0; k < 3; k++)
            {
                int u = welded[part.Indices[f * 3 + k]], v = welded[part.Indices[f * 3 + (k + 1) % 3]];
                if (u != v)
                    edges[(Math.Min(u, v), Math.Max(u, v))] = edges.GetValueOrDefault((Math.Min(u, v), Math.Max(u, v))) + 1;
            }
        // Pieces: faces joined at welded corners.
        var root = Enumerable.Range(0, weld.Count).ToArray();
        int Find(int x)
        {
            while (root[x] != x)
                x = root[x] = root[root[x]];
            return x;
        }
        for (int f = 0; f < faces; f++)
        {
            int a = Find(welded[part.Indices[f * 3]]);
            root[Find(welded[part.Indices[f * 3 + 1]])] = a;
            root[Find(welded[part.Indices[f * 3 + 2]])] = a;
        }
        var open = new HashSet<int>();
        foreach (var ((u, _), count) in edges)
            if (count == 1)
                open.Add(Find(u));
        if (open.Count == 0)
            return part;
        var map = new Dictionary<int, int>();
        var positions = new List<Vector3>(part.Positions);
        var normals = new List<Vector3>(part.Normals);
        var uvs = new List<Vector2>(part.TexCoords);
        var indices = new List<int>(part.Indices);
        int Copy(int v)
        {
            if (!map.TryGetValue(v, out int n))
            {
                map[v] = n = positions.Count;
                positions.Add(part.Positions[v]);
                normals.Add(-part.Normals[v]);
                uvs.Add(part.TexCoords[v]);
            }
            return n;
        }
        for (int f = 0; f < faces; f++)
            if (open.Contains(Find(welded[part.Indices[f * 3]])))
                indices.AddRange([Copy(part.Indices[f * 3]), Copy(part.Indices[f * 3 + 2]), Copy(part.Indices[f * 3 + 1])]);
        return part with { Positions = [.. positions], Normals = [.. normals], TexCoords = [.. uvs], Indices = [.. indices] };
    }

    internal static bool IsInsidePart(Gta6VehiclePart part)
    {
        static bool Named(string name) => InsideNames.Any(n => name.StartsWith(n, StringComparison.Ordinal) && (name.Length == n.Length || !char.IsLetter(name[n.Length])));
        return part.Category is not (Gta6VehiclePart.Paint or Gta6VehiclePart.Glass or Gta6VehiclePart.Light or Gta6VehiclePart.Lens)
            && (Named(part.Object.ToLowerInvariant()) || Named(part.Bone.Split('.')[0].ToLowerInvariant()));
    }

    static bool IsWheelBone(string name) => name.Length >= 8 && name.StartsWith("wheel_", StringComparison.Ordinal) && !name[6..].Contains('_');

    // The running gear a body draws behind its wheels (suspension arms, shocks, driveshafts, hubs, brakes, arch liners).
    // (The Contender spells its arch liners "arcliner_lf"; missed, its wheel wells showed the ground behind the Sierra's front
    // wheels, 2026-12-15.)
    static readonly string[] RunningGearNames = ["cmn_suspension", "suspension", "archliner", "arcliner", "brake", "driveshaft", "drive_shaft", "hub", "link", "pushrod",
        "shock", "spacer", "strut", "steer", "wishbone", "axle", "upright", "knuckle", "tierod", "damper", "spring"];

    static bool IsRunningGear(string name) => !IsLampName(name)
        && RunningGearNames.Any(n => name.StartsWith(n, StringComparison.Ordinal) && (name.Length == n.Length || !char.IsLetter(name[n.Length])));

    // The donor's running gear its body keeps where the model has none: not a lid's gas struts. GTA VI names those strut_*
    // too: a pair per side, strut_female_<side> under the lid and strut_male_<side> on the body, each aiming at a target on
    // the other (granger3600lx: boot struts strut_*_lr/rr, bonnet struts strut_*_lf/rf; the contender's and zorrusso's
    // bonnet or engine-lid struts likewise). Kept, granger's boot struts stood outside the V-Class's tailgate, at its
    // window's sides, and swung out from the body once the tailgate moved (2026-12-16): they are the donor's lid's, fitted
    // to its opening, and the model's lid is another shape.
    static bool IsKeptGear(Gta6Skeleton skeleton, int bone)
    {
        string name = skeleton.Bones[bone].Name.ToLowerInvariant();
        return IsRunningGear(name) && !IsLidStrut(skeleton, bone);
    }

    static bool IsLidStrut(Gta6Skeleton skeleton, int bone)
    {
        string name = skeleton.Bones[bone].Name.ToLowerInvariant();
        if (!name.StartsWith("strut", StringComparison.Ordinal) || name.LastIndexOf('_') is var cut && cut < 0)
            return false;
        string side = name[cut..];
        static bool IsLid(string n) => n is "bonnet" or "boot" or "tailgate" or "hatch" or "hood" or "trunk" || n.StartsWith("door_", StringComparison.Ordinal);
        bool UnderLid(int index)
        {
            for (int b = index; b >= 0 && b < skeleton.Bones.Count; b = skeleton.Bones[b].Parent)
                if (IsLid(skeleton.Bones[b].Name.ToLowerInvariant()))
                    return true;
            return false;
        }
        return skeleton.Bones.Any(b => b.Name.StartsWith("strut", StringComparison.OrdinalIgnoreCase)
            && b.Name.EndsWith(side, StringComparison.OrdinalIgnoreCase) && UnderLid(b.Index));
    }

    // The donor's own triangles on the bones kept at a level, as pieces of their geometry's shader: its wheels where it
    // draws them (its far body: without them the car showed wheelless in the distance), and its running gear where the
    // model has nothing in its place (emptied, the AMG One's wheel wells showed through the game's rims, 2026-12-15).
    static Dictionary<int, List<Piece>> DonorPieces(List<Slot> slots, Gta6Skeleton skeleton, Func<int, bool> keep)
    {
        var result = new Dictionary<int, List<Piece>>();
        foreach (var slot in slots)
        {
            var geometry = slot.Template;
            var bones = VertexBones(geometry);
            var rigid = RigidVertices(geometry);
            var positions = geometry.Positions();
            var normals = geometry.Normals() ?? new Vector3[positions.Length];
            var uvs = geometry.TexCoords() ?? new Vector2[positions.Length];
            // Only triangles wholly on one bone: a piece blended between two (a shock or link between its lookat bones) kept
            // on one swung about that bone's pivot (a rod hanging from the Sierra's rear bumper to the ground, 2026-12-15).
            foreach (var group in Enumerable.Range(0, geometry.Indices.Length / 3)
                .Where(t => bones[geometry.Indices[t * 3]] is int b && b >= 0 && b < skeleton.Bones.Count && keep(b)
                    && bones[geometry.Indices[t * 3 + 1]] == b && bones[geometry.Indices[t * 3 + 2]] == b
                    && rigid[geometry.Indices[t * 3]] && rigid[geometry.Indices[t * 3 + 1]] && rigid[geometry.Indices[t * 3 + 2]])
                .GroupBy(t => bones[geometry.Indices[t * 3]]))
            {
                var part = new Gta6VehiclePart(skeleton.Bones[group.Key].Name, "donor", "", "", "", positions, normals, uvs,
                    [.. group.SelectMany(t => new[] { geometry.Indices[t * 3], geometry.Indices[t * 3 + 1], geometry.Indices[t * 3 + 2] })], Kept);
                var subset = Subset(part, _ => true)!;
                (result.TryGetValue(geometry.ShaderIndex, out var list) ? list : result[geometry.ShaderIndex] = [])
                    .AddRange(Pieces(subset, group.Key).Select(piece => piece with { Role = Kept }));
            }
        }
        return result;
    }

    // Each vertex in the ranges takes every copied element (material IDs, damage data...) from the donor's nearest vertex
    // on the same bone (any bone when the donor has none there, or for ranges that ask so), of the donor geometries given.
    // Lamps so get their own lamp's material IDs (lens, reflector, bulb where the donor's are; the one most common value of
    // the shader made every headlight a tail light's red), the donor's kept wheels their own values, and solid trim on a far
    // body's material shader the look of the donor's surface it replaces (rubber, grille, lamps) instead of body paint.
    static void TransferNearest(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Vector3[] positions, ushort[] bones,
        List<(int From, int To, bool SameBone)> ranges, IEnumerable<Slot> donors, Dictionary<int, byte[]> raw)
    {
        if (ranges.Count == 0 || raw.Count == 0)
            return;
        var elements = raw.Keys.Select(slot => layout.Find(slot)!.Value).ToList();
        var sources = donors.Where(s => elements.All(e => s.Layout.Find(e.Slot) == e)).ToList();
        if (sources.Count == 0)
            return;
        var points = new List<Vector3>();
        var pointBones = new List<int>();
        var origins = new List<(int Source, int Vertex)>();
        var streams = new List<(byte[] Data, Dictionary<int, int> Offsets)>();
        foreach (var donor in sources)
        {
            long vertexBuffer = resource.PointerAt(donor.Offset + 0x08);
            var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            streams.Add((resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray(), declared.ToDictionary(e => e.Slot, e => e.Offset)));
            var donorPositions = donor.Template.Positions();
            var donorBones = VertexBones(donor.Template);
            for (int v = 0; v < donorPositions.Length; v++)
            {
                points.Add(donorPositions[v]);
                pointBones.Add(donorBones[v]);
                origins.Add((streams.Count - 1, v));
            }
        }
        var all = new Gta6PedPartConverter.NearestGrid([.. points]);
        var byBone = new Dictionary<int, (Gta6PedPartConverter.NearestGrid Grid, int[] Index)>();
        foreach (var group in Enumerable.Range(0, points.Count).GroupBy(i => pointBones[i]))
        {
            int[] index = [.. group];
            byBone[group.Key] = (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
        }
        foreach (var (from, to, sameBone) in ranges)
            for (int v = from; v < to; v++)
            {
                int nearest = sameBone && byBone.TryGetValue(bones[v * 8], out var own) ? own.Index[own.Grid.Nearest(positions[v])] : all.Nearest(positions[v]);
                var (source, vertex) = origins[nearest];
                var (data, offsets) = streams[source];
                foreach (var element in elements)
                    data.AsSpan(offsets[element.Slot] + vertex * element.Stride, element.Stride).CopyTo(raw[element.Slot].AsSpan(v * element.Stride));
            }
    }

    // The weights of the point of triangle a b c nearest p (each 0 to 1, summing to 1).
    static Vector3 Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return new(1, 0, 0);
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return new(0, 1, 0);
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            float t = d1 / (d1 - d3);
            return new(1 - t, t, 0);
        }
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return new(0, 0, 1);
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            float t = d2 / (d2 - d6);
            return new(1 - t, 0, t);
        }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            float t = (d4 - d3) / (d4 - d3 + (d5 - d6));
            return new(0, 1 - t, t);
        }
        float scale = 1 / (va + vb + vc);
        float v = vb * scale, w = vc * scale;
        return new(1 - v - w, v, w);
    }

    // A lamp's texture coordinates (2026-12-20): GTA VI's lamp program reads a reflector's relief through them (its colour
    // is the lens's over it, see Gta6VehicleLampLenses: the lamp's own maps have none), and the model's lamp faces kept
    // their coordinates in the model's own colour map. Each vertex takes those of the
    // donor's nearest vertex of its lamp bone, at its place within the donor's lamp (lookups, see InDonorLamp), as its
    // other values are; a lamp the donor draws nothing on keeps its own.
    static void LampTexCoords(Vector3[] lookups, ushort[] bones, List<(int From, int To)> ranges, IEnumerable<Slot> donors, Vector2[] uvs)
    {
        var byBone = new Dictionary<int, (List<Vector3> Points, List<Vector2> TexCoords)>();
        foreach (var donor in donors)
        {
            if (donor.Template.TexCoords() is not { } texCoords)
                continue;
            var donorPositions = donor.Template.Positions();
            var donorBones = VertexBones(donor.Template);
            for (int v = 0; v < donorPositions.Length && v < texCoords.Length && v < donorBones.Length; v++)
            {
                if (!byBone.TryGetValue(donorBones[v], out var list))
                    byBone[donorBones[v]] = list = ([], []);
                list.Points.Add(donorPositions[v]);
                list.TexCoords.Add(texCoords[v]);
            }
        }
        var grids = new Dictionary<int, Gta6PedPartConverter.NearestGrid>();
        foreach (var (from, to) in ranges)
            for (int v = from; v < to; v++)
            {
                int bone = bones[v * 8];
                if (!byBone.TryGetValue(bone, out var own))
                    continue;
                if (!grids.TryGetValue(bone, out var grid))
                    grids[bone] = grid = new Gta6PedPartConverter.NearestGrid([.. own.Points]);
                uvs[v] = own.TexCoords[grid.Nearest(lookups[v])];
            }
    }

    // The window glass's vertex values, as the donor's glass geometry has them (granger3600lx_hi, shader FA9CC069, 2026-12-16):
    // slot 24 byte 0 is the window's ID (5D/5E the windscreen's left/right half, 61/62 the rear screen's, 65 window_lf,
    // 67 window_lr, 69 window_rf, 6B window_rr, 40/6C the quarter windows), byte 1 a coordinate down the pane; slot 25
    // byte 3 which face of the pane a vertex is on (each window has two faces 4 mm apart: 0 facing out, 1 facing the cabin;
    // 2 and 3 its rim); slot 26 byte 3 the window's group (00 windscreen, 01 front side windows, 02 rear screen, 03 rear
    // side windows); slots 29-31 three projections of the vertex's place (affine in it, constant on the rim). The level's
    // common value (window ID 00, slot 25 = 0080803F) the panes took before drew no glass at all: no tint, no reflection,
    // the cabin as if open (v250 on granger3600lx, 2026-12-16). Copied per vertex from the nearest donor glass vertex of
    // any window and either face, a triangle's corners took different windows' IDs and faces and blended them, which the
    // donor never does (none of granger3600lx_hi's 3,488 glass triangles spans two IDs or its two faces): most likely the
    // red bands of 2026-12-11 (contender).
    // So each pane piece takes its values from one donor window (the donor's glass on its own bone when it lies near it,
    // else the window most of its vertices are nearest), each vertex from that window's nearest vertex facing its way (a model pane made of
    // both faces, as the Sierra's are, takes the donor's outward and cabin-side values face by face; taken by the
    // piece's mean facing, both its faces took one, the rim's); and one window ID for the whole piece (the commonest it
    // got), so no triangle blends two IDs (the model's windscreen, one piece, takes one of the donor's two halves), and
    // one face for each surface. Returns, per piece, its bone, the donor window (-1 - window when the piece stays on its
    // own bone) and that window's ID; nothing when the donor has no glass of this layout.
    static List<(int Bone, int Window, byte Id)> TransferGlass(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Vector3[] positions,
        Vector3[] normals, ushort[] bones, ushort[] indices, List<(int From, int To)> pieces, IEnumerable<Slot> donors, Dictionary<int, byte[]> raw,
        IReadOnlySet<int>? stillWindows = null)
    {
        var result = new List<(int, int, byte)>();
        var elements = raw.Keys.Select(slot => layout.Find(slot)!.Value).ToList();
        var sources = donors.Where(s => elements.All(e => s.Layout.Find(e.Slot) == e)).ToList();
        if (sources.Count == 0 || elements.Count == 0)
            return result;
        var points = new List<(Vector3 Position, Vector3 Normal, int Bone, int Source, int Vertex)>();
        var trianglesByBone = new Dictionary<int, List<(int A, int B, int C)>>();
        var streams = new List<(byte[] Data, Dictionary<int, int> Offsets)>();
        foreach (var donor in sources)
        {
            long vertexBuffer = resource.PointerAt(donor.Offset + 0x08);
            var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            streams.Add((resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray(), declared.ToDictionary(e => e.Slot, e => e.Offset)));
            var donorPositions = donor.Template.Positions();
            var donorNormals = donor.Template.Normals();
            var donorBones = VertexBones(donor.Template);
            int first = points.Count;
            for (int v = 0; v < donorPositions.Length; v++)
                points.Add((donorPositions[v], donorNormals?[v] ?? Vector3.Zero, donorBones[v], streams.Count - 1, v));
            var donorIndices = donor.Template.Indices;
            for (int t = 0; t + 2 < donorIndices.Length; t += 3)
                if (donorBones[donorIndices[t]] == donorBones[donorIndices[t + 1]] && donorBones[donorIndices[t]] == donorBones[donorIndices[t + 2]])
                    (trianglesByBone.TryGetValue(donorBones[donorIndices[t]], out var list) ? list : trianglesByBone[donorBones[donorIndices[t]]] = [])
                        .Add((first + donorIndices[t], first + donorIndices[t + 1], first + donorIndices[t + 2]));
        }
        // The donor vertex nearest a vertex among those of a window facing within 60 degrees of its normal (a pane's outward
        // face takes the donor's outward face, a cabin-side face the cabin side, a rim the rim), else the one facing most
        // its way. (A few thousand vertices: walked through.)
        var byBone = points.GroupBy(p => p.Bone).ToDictionary(g => g.Key, g => g.ToList());
        (Vector3 Position, Vector3 Normal, int Bone, int Source, int Vertex) Nearest(int bone, Vector3 position, Vector3 normal)
        {
            var list = byBone[bone];
            var unit = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.Zero;
            int best = -1, most = 0;
            float distance = float.MaxValue, facing = float.MinValue;
            for (int i = 0; i < list.Count; i++)
            {
                float d = Vector3.DistanceSquared(list[i].Position, position), dot = Vector3.Dot(list[i].Normal, unit);
                if (dot > 0.5f && d < distance)
                    (best, distance) = (i, d);
                if (dot > facing)
                    (most, facing) = (i, dot);
            }
            return list[best >= 0 ? best : most];
        }
        var all = new Gta6PedPartConverter.NearestGrid([.. points.Select(p => p.Position)]);
        var material = layout.Find(MaterialSlot);
        // The pane's gradients (2026-12-20): slot 24 byte 1 (the coordinate down the pane), slot 26 byte 0 and slots 29-31
        // (two 16-bit projections of the place each) vary smoothly over the donor's panes, its triangles blend them, and the
        // glass program shades by them (the tint band, the rim). Taken from each vertex's nearest donor vertex they were
        // patches of one value: kim4's windscreen showed a ghost of fr36's vertex layout and its rear screen a frame and a
        // blue band. Each vertex takes them as the window's nearest triangle facing its way blends them at its place (beyond
        // the window's edge, as at the edge). (Laid over the window's box, the panes took the values of one end of it: the
        // window's bone holds more of the donor's glass than the window.)
        void SmoothGlass(int from, int to, int window)
        {
            if (!trianglesByBone.TryGetValue(window, out var triangles) || to - from < 3)
                return;
            var smooth = elements.Where(e => e.Slot is 24 or 26 && e.Stride == 4 || e.Slot is 29 or 30 or 31 && e.Stride == 4).ToList();
            if (smooth.Count == 0)
                return;
            for (int v = from; v < to; v++)
            {
                var at = positions[v];
                var unit = normals[v].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[v]) : Vector3.Zero;
                (int A, int B, int C, Vector3 Weights)? best = null;
                float distance = float.MaxValue;
                foreach (var (a, b, c) in triangles)
                {
                    if (Vector3.Dot(points[a].Normal + points[b].Normal + points[c].Normal, unit) <= 0)
                        continue;
                    var weights = Barycentric(at, points[a].Position, points[b].Position, points[c].Position);
                    var on = weights.X * points[a].Position + weights.Y * points[b].Position + weights.Z * points[c].Position;
                    if (Vector3.DistanceSquared(on, at) < distance)
                        (best, distance) = ((a, b, c, weights), Vector3.DistanceSquared(on, at));
                }
                if (best is not var (ia, ib, ic, w))
                    continue;
                var near = new[] { points[ia], points[ib], points[ic] };
                var mix = new[] { w.X, w.Y, w.Z };
                foreach (var element in smooth)
                {
                    var target = raw[element.Slot].AsSpan(v * element.Stride, element.Stride);
                    float Mix(Func<byte[], int, float> read) => near.Select((p, i) => mix[i] * read(streams[p.Source].Data, streams[p.Source].Offsets[element.Slot] + p.Vertex * element.Stride)).Sum();
                    if (element.Slot == 24)
                        target[1] = (byte)Math.Clamp(MathF.Round(Mix((d, o) => d[o + 1])), 0, 255);
                    else if (element.Slot == 26)
                        target[0] = (byte)Math.Clamp(MathF.Round(Mix((d, o) => d[o])), 0, 255);
                    else
                        for (int k = 0; k < 2; k++)
                            BinaryPrimitives.WriteUInt16LittleEndian(target[(k * 2)..], (ushort)Math.Clamp(MathF.Round(Mix((d, o) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + k * 2)))), 0, 65535));
                }
            }
        }
        // The donor windows the model has panes of its own on.
        var claimed = pieces.Where(p => p.To > p.From).Select(p => (int)bones[p.From * 8]).Where(byBone.ContainsKey).ToHashSet();
        // (Windows taken by a pane moved onto them, by the bone it came from: the other pieces of its part follow it.)
        var movedFrom = new Dictionary<int, int>();
        foreach (var (from, to) in pieces)
        {
            if (to <= from)
                continue;
            // The piece's window: its own bone's donor glass when it lies near it (half its vertices within 30 cm); else, of
            // the windows it lies near, the one most of its vertices are nearest (by place alone: a rim facing a piece's way
            // took the Sierra's rear centre glass to the front door window), a window no other pane of the model has before
            // one that has; near none, its own bone's (else the nearest). (By name alone yfe458s1's windscreen_r, the pane
            // behind its seats, took italirsx's windscreen_r, the engine cover's glass 70 cm behind it, on a bone hung from
            // that cover; it lies 22 cm before italirsx's windscreen_rm, which no pane of the 458 has. By the vote alone,
            // the V-Class's coarsest driver's window went onto the donor's coarse windscreen, and the 458's coarsest
            // windscreen_r onto window_lf.)
            int bone = bones[from * 8];
            int count = to - from;
            bool Near(int candidate) =>
                Enumerable.Range(from, count).Count(v => byBone[candidate].Any(p => Vector3.DistanceSquared(p.Position, positions[v]) < 0.09f)) * 2 >= count;
            int window;
            bool moves = false;
            if (byBone.ContainsKey(bone) && Near(bone))
                window = bone;
            else if (byBone.Keys.Where(Near).ToList() is { Count: > 0 } near)
            {
                var free = near.Where(w => !claimed.Contains(w) || movedFrom.GetValueOrDefault(w, -1) == bone).ToList();
                var pool = (free.Count > 0 ? free : near).SelectMany(w => byBone[w]).ToList();
                window = Enumerable.Range(from, count).GroupBy(v => pool.MinBy(p => Vector3.DistanceSquared(p.Position, positions[v])).Bone).MaxBy(g => g.Count())!.Key;
                moves = free.Contains(window) && stillWindows?.Contains(window) != true;
            }
            else
                window = byBone.ContainsKey(bone) ? bone
                    : Enumerable.Range(from, count).GroupBy(v => points[all.Nearest(positions[v])].Bone).MaxBy(g => g.Count())!.Key;
            for (int v = from; v < to; v++)
            {
                var (_, _, _, source, vertex) = Nearest(window, positions[v], normals[v]);
                var (data, offsets) = streams[source];
                foreach (var element in elements)
                    data.AsSpan(offsets[element.Slot] + vertex * element.Stride, element.Stride).CopyTo(raw[element.Slot].AsSpan(v * element.Stride));
            }
            SmoothGlass(from, to, window);
            byte id = 0;
            if (material is { } m && raw.TryGetValue(MaterialSlot, out var ids))
            {
                id = Enumerable.Range(from, to - from).GroupBy(v => ids[v * m.Stride]).MaxBy(g => g.Count())!.Key;
                for (int v = from; v < to; v++)
                    ids[v * m.Stride] = id;
            }
            // A pane taking a window no other pane of the model has, near it (the V-Class's rear quarter panes on bodyshell,
            // over granger3600lx's window_quarter_lf/rf; the 458's windscreen_r, before italirsx's windscreen_rm), goes on
            // that window's bone, as the donor's own pane is (the V-Class's, on bodyshell with the level's common values,
            // was the one pane drawn red in game, 2026-12-16), so it breaks with that window and doesn't hang from another's
            // bone.
            if (window != bone)
            {
                // (Never onto no bone: jet2_hi's cockpit glass, unskinned, voted the 747's pane onto bone -1, and it was written
                // as 65535 into 8-bit indices, 2026-12-17.)
                if (moves && window >= 0 && (window <= 255 || layout.Find(Gta6GeometryWriter.IndexSlot) is not { Format: Gta6GeometryWriter.R8Uint }))
                {
                    for (int v = from; v < to; v++)
                        bones[v * 8] = (ushort)window;
                    claimed.Add(window);
                    movedFrom[window] = bone;
                }
                else
                    window = -1 - window;
            }
            result.Add((bone, window, id));
        }
        // Which face a vertex is on (slot 25), one for each surface (vertices joined by triangles): the donor's triangles
        // never span its two faces, nor its regions of byte 2 FF and 00 (only the rim's two edges); the model's taken vertex
        // by vertex did where their normals turned (the V-Class's rear screen's lower edge, its faces' 0 and 1 blended on 48
        // triangles). Each surface takes the commonest.
        if (layout.Find(FaceSlot) is { } faceElement && raw.TryGetValue(FaceSlot, out var faces))
        {
            var parent = Enumerable.Range(0, positions.Length).ToArray();
            int Root(int v)
            {
                while (parent[v] != v)
                    v = parent[v] = parent[parent[v]];
                return v;
            }
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                parent[Root(indices[t + 1])] = Root(indices[t]);
                parent[Root(indices[t + 2])] = Root(indices[t]);
            }
            int stride = faceElement.Stride;
            foreach (var surface in pieces.SelectMany(p => Enumerable.Range(p.From, p.To - p.From)).GroupBy(Root))
            {
                var common = surface.GroupBy(v => Convert.ToHexString(faces, v * stride, stride)).MaxBy(g => g.Count())!.First();
                foreach (int v in surface)
                    faces.AsSpan(common * stride, stride).CopyTo(faces.AsSpan(v * stride));
            }
        }
        return result;
    }

    // A part split into pieces of at most MaxVertices vertices (by triangles, in order).
    static IEnumerable<Piece> Pieces(Gta6VehiclePart part, int bone)
    {
        for (int first = 0; first < part.Indices.Length;)
        {
            var map = new Dictionary<int, int>();
            var indices = new List<int>();
            int t = first;
            for (; t < part.Indices.Length; t += 3)
            {
                int fresh = 0;
                for (int k = 0; k < 3; k++)
                    if (!map.ContainsKey(part.Indices[t + k]))
                        fresh++;
                if (map.Count + fresh > MaxVertices || indices.Count / 3 >= MaxTriangles)
                    break;
                for (int k = 0; k < 3; k++)
                {
                    if (!map.TryGetValue(part.Indices[t + k], out int local))
                        map[part.Indices[t + k]] = local = map.Count;
                    indices.Add(local);
                }
            }
            var used = map.OrderBy(entry => entry.Value).Select(entry => entry.Key).ToArray();
            yield return new Piece([.. indices], [.. used.Select(v => part.Positions[v])], [.. used.Select(v => part.Normals[v])],
                [.. used.Select(v => part.TexCoords[v])], bone, part.Category, Uniform: part.Object.StartsWith("wheelwell_", StringComparison.Ordinal),
                Secondary: part.Layer == "SECONDARY", CabinTrim: part.Layer == "SECONDARY" && !part.Shader.StartsWith("vehicle_paint", StringComparison.OrdinalIgnoreCase),
                Livery: part.IsLivery, ColourId: part.ColourId, PlainOf: part.PlainOf, Tint: part.Tint);
            first = t;
        }
    }

    // Pieces packed into geometries of at most MaxVertices vertices, those moving with bones past 255 apart (many of the
    // donor's geometries have 8-bit blend indices).
    static List<List<Piece>> Pack(IEnumerable<Piece> pieces)
    {
        var bins = new List<List<Piece>>();
        // (A livery first: the decal program doesn't write depth, so of a livery and a badge lying on it, the one drawn
        // later shows; a geometry draws its triangles in order.)
        foreach (var piece in pieces.OrderBy(p => p.Bone > 255).ThenByDescending(p => p.Livery).ThenByDescending(p => p.Positions.Length))
        {
            var bin = bins.FirstOrDefault(b => (b[0].Bone > 255) == (piece.Bone > 255) && b.Sum(p => p.Positions.Length) + piece.Positions.Length <= MaxVertices
                && b.Sum(p => p.Indices.Length / 3) + piece.Indices.Length / 3 <= MaxTriangles);
            if (bin == null)
                bins.Add(bin = []);
            bin.Add(piece);
        }
        return bins;
    }

    // A geometry's vertex layout, as far as a shader cares: the declared elements and the stream header's input codes.
    static string Signature(Gta6GeometryWriter.Layout layout)
    {
        var codes = new List<byte>();
        for (int entry = 0; entry < 0x5C / 4; entry++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(layout.StreamHeader.AsSpan(entry * 4)) is var value and not 0)
                codes.Add((byte)value);
        return Convert.ToHexString(layout.Declaration.AsSpan(Gta6GeometryWriter.DeclarationStrides, Gta6GeometryWriter.DeclarationCount - Gta6GeometryWriter.DeclarationStrides))
            + ":" + Convert.ToHexString([.. codes]);
    }

    // Whether a geometry's blend indices can address a bone: 8-bit ones reach bone 255 only.
    static bool Fits(Gta6GeometryWriter.Layout layout, int bone) => layout.Find(Gta6GeometryWriter.IndexSlot) switch
    {
        null => false,
        { Format: Gta6GeometryWriter.R8Uint } or { Format: Gta6GeometryWriter.Rgba8Uint } => bone <= 255,
        _ => true,
    };

    /// <summary>
    /// The geometries (by index) of each of a level's models, all that draw something in the model given for them
    /// (<paramref name="home"/>, see HomePart), in place of its empty ones where it has them; none is left without a geometry.
    /// The game switches a body's models from the close body to the middle one one by one, the last first: what sat in
    /// different models in the two was drawn twice or not at all for some metres (the flatbed's tanks and stack, the
    /// Mustang's and the 747's liveries; the game's own bodies have 90 to 99 % of their surface in the same model in both,
    /// 2026-12-23).
    /// </summary>
    internal static List<int>[] SortIntoParts(IReadOnlyList<int> model, IReadOnlyList<bool> drawn, IReadOnlyList<int> home, int models)
    {
        var result = new List<int>[models];
        for (int m = 0; m < models; m++)
            result[m] = [.. Enumerable.Range(0, model.Count).Where(g => model[g] == m)];
        for (int m = 0; m < models; m++)
            foreach (int geometry in result[m].Where(g => drawn[g] && home[g] != m).ToList())
            {
                var into = result[home[geometry]];
                int at = result[m].IndexOf(geometry), empty = into.FindIndex(g => !drawn[g]);
                if (empty >= 0)
                    (into[empty], result[m][at]) = (geometry, into[empty]);
                else if (result[m].Count > 1)
                {
                    result[m].RemoveAt(at);
                    into.Add(geometry);
                }
            }
        return result;
    }

    /// <summary>
    /// The model a role's geometries go to in every body and level: textured surfaces to the last, trim to the second, the
    /// rest to the first (the game draws glass, lamps and decals from no other in 34 of its bodies).
    /// </summary>
    internal static int HomePart(string role, int models) => role switch
    {
        Gta6VehiclePart.Textured => models - 1,
        Gta6VehiclePart.Trim => Math.Min(1, models - 1),
        _ => 0,
    };

    /// <summary>
    /// The model of each role that a close body draws (<paramref name="triangles"/>: how many each has): HomePart's, or for an
    /// aircraft (<paramref name="breakable"/>: its models of breakable parts) the first, textured surfaces in
    /// <paramref name="donorTextured"/>. A model left with nothing gets the largest of the opaque roles that share theirs
    /// (a model without trim: the F-350, 2026-12-23).
    /// </summary>
    internal static Dictionary<string, int> RoleHomes(IReadOnlyDictionary<string, int> triangles, int models, IReadOnlySet<int> breakable, int donorTextured)
    {
        var homes = triangles.Keys.ToDictionary(role => role, role => breakable.Count == 0 ? HomePart(role, models) : role == Gta6VehiclePart.Textured ? donorTextured : 0);
        for (int model = 0; model < models; model++)
        {
            if (breakable.Contains(model) || homes.ContainsValue(model))
                continue;
            string? moved = OpaqueRoles.Where(role => homes.TryGetValue(role, out int home) && homes.Values.Count(h => h == home) > 1).MaxBy(role => triangles[role]);
            if (moved != null)
                homes[moved] = model;
        }
        return homes;
    }

    // The roles that may move to another model: opaque ones, and the donor's own geometry kept in the body.
    static readonly string[] OpaqueRoles = [Kept, Gta6VehiclePart.Paint, Gta6VehiclePart.Tiled, Gta6VehiclePart.Trim, Gta6VehiclePart.Textured];

    /// <summary>
    /// The homes with no model above the game's fullest, where that can be had: one with more <paramref name="geometries"/>
    /// (how many each role has) gives the opaque role with the fewest that is enough to the model with the most room (the Sierra's 18, of
    /// shaders that can't be joined, 2026-12-23).
    /// </summary>
    internal static Dictionary<string, int> Relieved(IReadOnlyDictionary<string, int> roleHomes, IReadOnlyDictionary<string, int> geometries, int models, IReadOnlySet<int> breakable)
    {
        var homes = roleHomes.ToDictionary();
        int Count(int model) => homes.Where(h => h.Value == model).Sum(h => geometries.GetValueOrDefault(h.Key));
        for (int model = 0; model < models; model++)
        {
            int over = Count(model) - StockGeometries;
            var others = Enumerable.Range(0, models).Where(m => m != model && !breakable.Contains(m)).ToList();
            if (over <= 0 || others.Count == 0)
                continue;
            int into = others.MinBy(Count);
            string? moved = OpaqueRoles.Where(role => homes.TryGetValue(role, out int home) && home == model && geometries.GetValueOrDefault(role) >= over
                && geometries[role] + Count(into) <= StockGeometries).MinBy(role => geometries[role]);
            if (moved != null)
                homes[moved] = into;
        }
        return homes;
    }

    /// <summary>The model each geometry of a body's level is in, in the order the drawable lists them.</summary>
    internal static int[] PartsOf(byte[] data, ulong flags, uint kind, int lod)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long models = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x50 + lod * 8);
        return models < 0 ? [] : [.. resource.PointerArray(models).SelectMany((model, part) => Enumerable.Repeat(part, resource.U16(model + 0x10)))];
    }

    // The most geometries one of the game's vehicle models was seen with (italirsx_hi's first), of 36 bodies; a port stays below.
    internal const int StockGeometries = 17;

    /// <summary>The two geometries of one kind that are smallest together and fit one geometry (null kinds take no part); null when none do.</summary>
    internal static (int Into, int From)? Smallest(IReadOnlyList<(string? Kind, int Vertices, int Triangles)> geometries)
    {
        (int, int)? best = null;
        int least = int.MaxValue;
        for (int a = 0; a < geometries.Count; a++)
            for (int b = a + 1; b < geometries.Count; b++)
                if (geometries[a].Kind != null && geometries[a].Kind == geometries[b].Kind && geometries[a].Triangles + geometries[b].Triangles <= MaxTriangles
                    && geometries[a].Vertices + geometries[b].Vertices is var sum && sum <= MaxVertices && sum < least)
                    (best, least) = ((a, b), sum);
        return best;
    }

    // A model's geometries (their offsets, in order): +08 their pointers, +10 and +12 how many, +18 bounds (the union first when
    // there are several; w repeats x), +20 their shaders, +28 their bone records (see BoneRecord), +36 how many again. In place
    // where they fit, else in new arrays.
    internal static void WriteModel(Gta6Resource resource, byte[] patch, List<(byte[] Bytes, Action<long> Placed)> appended, long model,
        IReadOnlyList<long> geometries, IReadOnlyDictionary<long, ushort> shaders, IReadOnlyDictionary<long, (Vector3, Vector3)> boxes, IReadOnlyList<byte[]> boneRecords)
    {
        int count = geometries.Count, before = resource.U16(model + 0x10);
        var pointers = new byte[count * 8];
        var shaderIndices = new byte[count * 2];
        for (int g = 0; g < count; g++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(pointers.AsSpan(g * 8), System(geometries[g]));
            BinaryPrimitives.WriteUInt16LittleEndian(shaderIndices.AsSpan(g * 2), shaders[geometries[g]]);
        }
        var list = geometries.Select(g => boxes[g]).ToList();
        var union = (list.Select(b => b.Item1).Aggregate(Vector3.Min), list.Select(b => b.Item2).Aggregate(Vector3.Max));
        List<(Vector3, Vector3)> all = count > 1 ? [union, .. list] : list;
        var bounds = new byte[all.Count * 0x20];
        for (int i = 0; i < all.Count; i++)
        {
            Gta6PedPartConverter.WriteBox(bounds.AsSpan(i * 0x20), all[i].Item1);
            Gta6PedPartConverter.WriteBox(bounds.AsSpan(i * 0x20 + 0x10), all[i].Item2);
        }
        foreach (var (field, bytes) in new[] { (0x08, pointers), (0x18, bounds), (0x20, shaderIndices), (0x28, [.. boneRecords.SelectMany(r => r)]) })
        {
            long at = resource.PointerAt(model + field);
            if (at < 0)
                continue;
            if (count <= before)
                bytes.CopyTo(patch.AsSpan((int)at));
            else
                appended.Add((bytes, placed => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)model + field), System(placed))));
        }
        if (count == before)
            return;
        foreach (int field in new[] { 0x10, 0x12, 0x36 })
            BinaryPrimitives.WriteUInt16LittleEndian(patch.AsSpan((int)model + field), (ushort)count);
    }

    sealed record Slot(int Lod, long Model, int InModel, long Offset, DrawableGeometry Template, Gta6GeometryWriter.Layout Layout, string Signature);

    // Vertex slot 33 places each vertex on the vehicle's damage patches: u16 patch (each patch belongs to one bone:
    // contender_hi bodyshell 19-44, door_dside_f 220-225, door_pside_f 250-254 ...) and three u16, its place in that patch's
    // box (see Gta6VehicleDamageCage). One value for every vertex put a whole geometry on one spot of one patch: once the car
    // was dented, or a door moved, its paint panels vanished and the rest went dark (sierra25 on contender, 2026-12-13). Each
    // vertex takes the patch of the donor's nearest vertex on its bone (on any bone when the donor has none there), or of
    // the same panel's box that holds it, and its own place in it.
    const int DamageSlot = 33;
    // Vertex slot 24: the material ID the body and lamp shaders colour a vertex by (paint, leather, lens, reflector...).
    const int MaterialSlot = 24;
    // Vertex slot 25 on the window glass: which face of its pane a vertex is on (see TransferGlass); on a lamp's lens the
    // colour of its glass (see Gta6VehicleLampLenses.TintAll).
    const int FaceSlot = 25;

    // Copies into raw every element the source geometry has in the same format, for the vertices from first on (vertex
    // first + i taking the source's vertex sources[i]); with all, the elements the writer computes too (but positions and
    // blend data), raw then holding them for every one of the count vertices.
    static void CopyVertexValues(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Slot source, int[] sources, int first, int count,
        Dictionary<int, byte[]> raw, bool all)
    {
        if (all)
            foreach (var element in layout.Elements.Where(e => e.Slot is not (Gta6GeometryWriter.PositionSlot or Gta6GeometryWriter.WeightSlot
                or Gta6GeometryWriter.WeightSlot + 1 or Gta6GeometryWriter.IndexSlot or Gta6GeometryWriter.IndexSlot + 1)))
                raw.TryAdd(element.Slot, new byte[element.Stride * count]);
        long vertexBuffer = resource.PointerAt(source.Offset + 0x08);
        var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
        var buffer = resource.Slice(vertexBuffer, 0x48);
        var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
        var offsets = declared.ToDictionary(e => e.Slot, e => e.Offset);
        foreach (var (slot, bytes) in raw)
        {
            var element = layout.Find(slot)!.Value;
            if (source.Layout.Find(slot) != element || !offsets.TryGetValue(slot, out int offset))
                continue;
            for (int i = 0; i < sources.Length; i++)
                data.Slice(offset + sources[i] * element.Stride, element.Stride).CopyTo(bytes.AsSpan((first + i) * element.Stride));
        }
    }

    // The damage values of donor vertices put at other places than their own (from first on): each in its own box, or another
    // of theirs, at its new place.
    static void SeatInCage(Gta6VehicleDamageCage? cage, Gta6GeometryWriter.Layout layout, Vector3[] positions, int first, int count, Dictionary<int, byte[]> raw)
    {
        if (layout.Find(DamageSlot) is not { Stride: Gta6VehicleDamageCage.ValueSize } || !raw.TryGetValue(DamageSlot, out var bytes))
            return;
        Span<byte> Value(int v) => bytes.AsSpan(v * Gta6VehicleDamageCage.ValueSize, Gta6VehicleDamageCage.ValueSize);
        var boxes = new HashSet<int>();
        for (int v = first; cage != null && v < first + count; v++)
            if (BinaryPrimitives.ReadUInt16LittleEndian(Value(v)) is var box && box < cage.Count)
                boxes.Add(box);
        for (int v = first; v < first + count; v++)
            if (BinaryPrimitives.ReadUInt16LittleEndian(Value(v)) >= Gta6VehicleDamageCage.Undented)
                Gta6VehicleDamageCage.SeatUndented(Value(v), positions[v]);
            else if (boxes.Count > 0)
                cage!.Seat(Value(v), positions[v], boxes, _ => 0);
    }

    static void TransferDamage(Gta6Resource resource, Gta6GeometryWriter.Layout layout, Vector3[] positions, ushort[] bones,
        IEnumerable<Slot> donors, Dictionary<int, byte[]> raw, int shell = -1, int chassis = -1, IReadOnlyDictionary<int, int[]>? moving = null,
        IReadOnlyDictionary<int, int[]>? assemblies = null, bool[]? skin = null, Func<Slot, bool>? skinDonor = null, long model = -1, Gta6Skeleton? skeleton = null,
        Gta6VehicleDamageCage? cage = null)
    {
        var element = layout.Find(DamageSlot)!.Value;
        // The patches the donor's own geometry in this geometry's model uses, and the bones it draws there. A patch of bones
        // the donor draws only in another model, on a bone it draws only there too, isn't drawn in this one: polmav_hi draws its tail and skids (patches 57-71)
        // in its model 1 alone, and the AS350's, in model 2's geometry with those patches, were not drawn at all (with the
        // body's patches they were drawn on the body; moved into model 1 itself, nothing there was drawn). Such a vertex takes
        // the value the donor gives a part that doesn't dent, 0x8000 + its bone (lamps, wipers, rotors, gearbox: drawn in
        // any model, 2026-12-16). Only on a helicopter (model is then its geometry's model): cars drew whole with thousands of
        // body, bumper, door, seat and lamp vertices so (the Sierra, S500, V250, police Mustang); a helicopter's tail boom and
        // landing gear, which the game breaks off, are another matter.
        var usable = new HashSet<ushort>();
        var drawnHere = new HashSet<int>();
        // The bones the donor gives that value at all: only those are drawn on their bones. 0x8000 + the tail's bone, which
        // polmav never uses, drew the AS350's tail boom whirling about the main rotor's mast (2026-12-16).
        var rigidBones = new HashSet<int>();
        var points = new List<Vector3>();
        var values = new List<byte[]>();
        var pointBones = new List<int>();
        var pointSkin = new List<bool>();
        foreach (var donor in donors.Where(s => s.Layout.Find(DamageSlot) == element))
        {
            bool onSkin = skinDonor?.Invoke(donor) == true;
            long vertexBuffer = resource.PointerAt(donor.Offset + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var data = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
            int offset = elements.First(e => e.Slot == DamageSlot).Offset;
            if (donor.Model == model)
            {
                for (int v = 0; v < donor.Template.VertexCount; v++)
                    usable.Add(BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + v * element.Stride)..]));
                drawnHere.UnionWith(VertexBones(donor.Template));
            }
            for (int v = 0; v < donor.Template.VertexCount; v++)
                if (BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + v * element.Stride)..]) is var value and >= 0x8000)
                    rigidBones.Add(value - 0x8000);
            var donorPositions = donor.Template.Positions();
            var donorBones = VertexBones(donor.Template);
            for (int v = 0; v < donorPositions.Length; v++)
            {
                points.Add(donorPositions[v]);
                values.Add(data.Slice(offset + v * element.Stride, element.Stride).ToArray());
                pointBones.Add(donorBones[v]);
                pointSkin.Add(onSkin);
            }
        }
        if (points.Count == 0)
            return;
        // A donor with no damage data (every vertex on patch 0 at coordinates 0: GTA VI's boats, calder_hi and
        // seashark_hi, don't dent, 2026-12-17) gives the model none either: its values stay zero, as the donor's are.
        // Carried from the donor's vertices they came out zero all the same, under warnings of carries up to 2.9 m.
        if (values.All(v => v.All(b => b == 0)))
        {
            undamaged = true;
            return;
        }
        var all = new Gta6PedPartConverter.NearestGrid([.. points]);
        var byBone = new Dictionary<int, (Gta6PedPartConverter.NearestGrid Grid, int[] Index)>();
        foreach (var group in Enumerable.Range(0, points.Count).GroupBy(i => pointBones[i]))
        {
            int[] index = [.. group];
            byBone[group.Key] = (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
        }
        // A vertex farther than Far from every donor vertex on its bone takes the donor's nearest vertex on its body (its
        // shell and chassis bones, any patch), else the nearest of all. Nearest on its own bone at any distance, the Sierra's
        // rear bumper took the values of the Contender's few body-shell vertices up to 2 m away (most of its body is on its
        // chassis bone), and was drawn in its bed (2026-12-15).
        const float Far = 0.10f;
        (Gta6PedPartConverter.NearestGrid Grid, int[] Index)? main = null, still = null;
        {
            int[] index = [.. Enumerable.Range(0, points.Count).Where(i => pointBones[i] == shell || pointBones[i] == chassis)];
            if (index.Length > 0)
                main = (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
            // Every donor vertex on a bone that doesn't move.
            int[] steady = [.. Enumerable.Range(0, points.Count).Where(i => moving == null || !moving.ContainsKey(pointBones[i]))];
            if (steady.Length > 0)
                still = (new Gta6PedPartConverter.NearestGrid([.. steady.Select(i => points[i])]), steady);
        }
        // The donor's painted skin on bones that don't move (its paint shader's vertices: shell, fenders, bumpers, sills...),
        // for the model's paint far from its own bone's donor vertices. On the body's nearest (shell or chassis) instead, the
        // 458 Spider's front fenders and arch lips, on italirsx's bodyshell bone where the donor's own fenders are wing_lf and
        // wing_rf, took the patches of its chassis inside the wheel arch and under the cabin (22, 23, 28: the suspension
        // mounts, the footwell) and drew pale and dull along the arches (2026-12-16): the dirt and wear the game lays on a
        // patch are that patch's. Only where the skin is about as near as the body (within Far more): the Sierra's bed
        // sides, which the Contender's paint doesn't reach (its bed is a part of its own), took skin up to 2 m away.
        (Gta6PedPartConverter.NearestGrid Grid, int[] Index)? painted = null;
        if (skin != null)
        {
            int[] index = [.. Enumerable.Range(0, points.Count).Where(i => pointSkin[i] && (moving == null || !moving.ContainsKey(pointBones[i])))];
            if (index.Length > 0)
                painted = (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
        }
        var bytes = raw[DamageSlot];
        var families = new Dictionary<int, (Gta6PedPartConverter.NearestGrid Grid, int[] Index)?>();
        (Gta6PedPartConverter.NearestGrid Grid, int[] Index)? Family(int bone, int[] members)
        {
            if (families.TryGetValue(bone, out var known))
                return known;
            int[] index = [.. Enumerable.Range(0, points.Count).Where(i => members.Contains(pointBones[i]))];
            return families[bone] = index.Length == 0 ? null : (new Gta6PedPartConverter.NearestGrid([.. index.Select(i => points[i])]), index);
        }
        var patchBones = new Dictionary<ushort, HashSet<int>>();
        for (int i = 0; i < points.Count; i++)
        {
            ushort patch = BinaryPrimitives.ReadUInt16LittleEndian(values[i]);
            (patchBones.TryGetValue(patch, out var set) ? set : patchBones[patch] = []).Add(pointBones[i]);
        }
        // Each box's bone (the one most of its donor vertices are on: a bonnet's boxes hold a few of the body's too), and the
        // boxes a bone's vertices may be in: a moving part's those the donor's vertices on it are in (or, with none, its
        // assembly's: a door shares its boxes with its card and trim), the rest's those of no moving part.
        var boxBones = Enumerable.Range(0, points.Count).Select(i => (Box: BinaryPrimitives.ReadUInt16LittleEndian(values[i]), Bone: pointBones[i]))
            .Where(p => cage != null && p.Box < cage.Count).GroupBy(p => p.Box).ToDictionary(g => (int)g.Key, g => g.CountBy(p => p.Bone).MaxBy(b => b.Value).Key);
        var boxes = new Dictionary<int, (int[] Boxes, Func<int, int> Bone)>();
        (int[] Boxes, Func<int, int> Bone) BoxesOf(int bone)
        {
            if (boxes.TryGetValue(bone, out var known))
                return known;
            int[] On(int[]? members) => members == null ? [] : [.. boxBones.Keys.Where(b => patchBones[(ushort)b].Overlaps(members) && (model < 0 || usable.Contains((ushort)b))).Order()];
            int[] own = On(moving?.GetValueOrDefault(bone));
            if (own.Length == 0 && moving?.ContainsKey(bone) == true)
                own = On(assemblies?.GetValueOrDefault(bone));
            if (own.Length > 0)
                return boxes[bone] = (own, _ => bone);
            return boxes[bone] = ([.. boxBones.Where(b => moving?.ContainsKey(b.Value) != true && (model < 0 || usable.Contains((ushort)b.Key))).Select(b => b.Key).Order()],
                box => boxBones.GetValueOrDefault(box, -1));
        }
        // Where the cage isn't known: two of the three numbers carried on from the nearest donor vertex to this vertex's own
        // place, along the slope the donor's own values have about it (its patch's vertices within 12 cm, wrapped differences,
        // least squares). Copied as they were, a model shaped unlike the donor gave neighbouring vertices the coordinates of donor
        // vertices far apart: the AMG One's panels crumpled like foil at the first knock (2026-12-15).
        var slopes = new Dictionary<int, (Vector3 First, Vector3 Second)?>();
        // Each patch's vertices on a grid of SlopeReach cells: searched whole, a patch of thousands of vertices for each vertex
        // made the Sierra's port take 24 minutes on one core (2026-12-15).
        const float SlopeReach = 0.12f;
        static (int, int, int) SlopeCell(Vector3 p) => ((int)MathF.Floor(p.X / SlopeReach), (int)MathF.Floor(p.Y / SlopeReach), (int)MathF.Floor(p.Z / SlopeReach));
        var byCell = new Dictionary<(ushort Patch, (int, int, int) Cell), List<int>>();
        for (int i = 0; i < points.Count; i++)
        {
            var key = (BinaryPrimitives.ReadUInt16LittleEndian(values[i]), SlopeCell(points[i]));
            (byCell.TryGetValue(key, out var list) ? list : byCell[key] = []).Add(i);
        }
        (Vector3 First, Vector3 Second)? Slope(int n)
        {
            if (slopes.TryGetValue(n, out var known))
                return known;
            ushort patch = BinaryPrimitives.ReadUInt16LittleEndian(values[n]);
            var near = new List<int>();
            var (cx, cy, cz) = SlopeCell(points[n]);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (byCell.TryGetValue((patch, (cx + dx, cy + dy, cz + dz)), out var cell))
                            foreach (int j in cell)
                                if (j != n && Vector3.DistanceSquared(points[j], points[n]) < SlopeReach * SlopeReach)
                                    near.Add(j);
            // (In the patch's order, as the whole-patch search found them: the sums below add up alike.)
            near.Sort();
            (Vector3 First, Vector3 Second)? slope = null;
            if (near.Count >= 4)
            {
                // Normal equations (with a little ridge: a patch is near flat, so the slope across it is unknown and taken 0).
                var m = new Matrix4x4();
                Vector3 b1 = Vector3.Zero, b2 = Vector3.Zero;
                foreach (int j in near)
                {
                    var d = points[j] - points[n];
                    m.M11 += d.X * d.X; m.M12 += d.X * d.Y; m.M13 += d.X * d.Z;
                    m.M22 += d.Y * d.Y; m.M23 += d.Y * d.Z; m.M33 += d.Z * d.Z;
                    float c1 = (short)(BinaryPrimitives.ReadUInt16LittleEndian(values[j].AsSpan(2)) - BinaryPrimitives.ReadUInt16LittleEndian(values[n].AsSpan(2)));
                    float c2 = (short)(BinaryPrimitives.ReadUInt16LittleEndian(values[j].AsSpan(4)) - BinaryPrimitives.ReadUInt16LittleEndian(values[n].AsSpan(4)));
                    b1 += d * c1;
                    b2 += d * c2;
                }
                float ridge = 1e-3f * (m.M11 + m.M22 + m.M33) + 1e-9f;
                m.M21 = m.M12; m.M31 = m.M13; m.M32 = m.M23;
                m.M11 += ridge; m.M22 += ridge; m.M33 += ridge; m.M44 = 1;
                if (Matrix4x4.Invert(m, out var inverse))
                {
                    slope = (Vector3.Transform(b1, inverse), Vector3.Transform(b2, inverse));
                    (slopeLog.TryGetValue(patch, out var log) ? log : slopeLog[patch] = []).Add(slope.Value);
                    foreach (int j in near)
                    {
                        var d = points[j] - points[n];
                        float c1 = (short)(BinaryPrimitives.ReadUInt16LittleEndian(values[j].AsSpan(2)) - BinaryPrimitives.ReadUInt16LittleEndian(values[n].AsSpan(2)));
                        fitError += MathF.Abs(c1 - Vector3.Dot(slope.Value.First, d));
                        fitCount++;
                    }
                }
            }
            return slopes[n] = slope;
        }
        // The donor bone whose undented value a vertex of this bone takes: its own when the donor uses it; else the nearest
        // the donor uses that hangs still under it (polmav's gearbox and stabilisers under its tail); else, for a part that
        // doesn't open or turn (the skids, seats), the nearest the donor uses that is still on the body (its engine, exhausts,
        // lamps). A door keeps its own (polmav uses none on its doors; the AS350's drew in place with their own).
        var globalBones = skeleton?.ToSkeleton();
        var rigidFor = new Dictionary<(int, (int, int, int)), int>();
        int RigidFor(int bone, Vector3 at)
        {
            if (skeleton == null || globalBones == null || rigidBones.Contains(bone) || bone >= skeleton.Bones.Count)
                return bone;
            var cell = ((int)MathF.Floor(at.X / 0.25f), (int)MathF.Floor(at.Y / 0.25f), (int)MathF.Floor(at.Z / 0.25f));
            if (rigidFor.TryGetValue((bone, cell), out int known))
                return known;
            bool opens = false;
            for (int b = bone; b >= 0 && b < skeleton.Bones.Count; b = skeleton.Bones[b].Parent)
                opens |= skeleton.Bones[b].Name.ToLowerInvariant() is var n && (n.StartsWith("door_", StringComparison.Ordinal) || n is "bonnet" or "boot" or "tailgate" or "hatch"
                    or "steeringwheel" || n.StartsWith("wiper", StringComparison.Ordinal) || n.StartsWith("rotor_", StringComparison.Ordinal) || n.StartsWith("prop_", StringComparison.Ordinal)
                    || n.StartsWith("static_prop", StringComparison.Ordinal));
            // (Never a control's linkage: polmav's collective and cyclic movers and pedals move with the pilot's controls, and
            // took the AS350's seats.)
            static bool Linkage(string name) => new[] { "mover", "pedal", "lever", "actuator", "collective", "cyclic", "antidrive", "ik_", "swash", "flap", "flex", "pitch" }
                .Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
            var still = rigidBones.Where(r => r < skeleton.Bones.Count && !IsMovingBone(skeleton, r) && !Linkage(skeleton.Bones[r].Name)).ToList();
            var under = still.Where(r => IsUnder(skeleton, r, bone)).ToList();
            var pool = under.Count > 0 || opens ? under : still;
            int pick = pool.Count == 0 ? bone : pool.MinBy(r => Vector3.DistanceSquared(globalBones.Bones[r].Global.Translation, at));
            return rigidFor[(bone, cell)] = pick;
        }
        for (int v = 0; v < positions.Length; v++)
        {
            int nearest = byBone.TryGetValue(bones[v * 8], out var own) ? own.Index[own.Grid.Nearest(positions[v])] : all.Nearest(positions[v]);
            // Its own bone's nearest stays when it is nearer than where the fallbacks below would carry it: a part on a bone
            // of its own wider than the donor's (the AS350's tail fins and stabiliser, up to 80 cm out from polmav's narrow
            // tail) took the patches of the body's back 4 m away and was drawn there, the tail's fin against the cabin (the
            // damage coordinates place a vertex: see carried, 2026-12-16).
            int ownNearest = own.Index != null ? nearest : -1;
            // A part that moves (a door, a lid, the steering wheel...) keeps its own bone's patch at any distance (its bone's
            // or the *_mesh child's that holds the donor's panel): the game moves a patch with its bone, and the Sierra's doors
            // and bonnet, whose vertices took the body's patches (4,473 of its left door's 6,978, its hinges 10-18 cm from the
            // Contender's), tore open like tents (2026-12-15). Lamps and the rest on the body keep the body's nearest.
            // A moving part with no donor vertex of its own bone takes its assembly's (the forks, wheel and brake disc
            // under the handlebars...). A part that doesn't move, far from its own bone's donor vertices, takes the body's
            // nearest at any distance, else the nearest of any bone that doesn't move: never a moving part's, which the game
            // moves with its bone (the R6's tail on its swingarm's and wheels' patches jumped about as its suspension
            // worked, 2026-12-16).
            var family = moving != null && moving.TryGetValue(bones[v * 8], out var f) ? Family(bones[v * 8], f) : null;
            if (family == null && assemblies != null && assemblies.TryGetValue(bones[v * 8], out var kin))
                family = Family(-1 - bones[v * 8], kin);
            if (family is { } mine)
                nearest = mine.Index[mine.Grid.Nearest(positions[v])];
            else if (moving != null && moving.ContainsKey(bones[v * 8]))
            {
            }
            else if ((Vector3.Distance(points[nearest], positions[v]) > Far || moving != null && moving.ContainsKey(pointBones[nearest]))
                && skin != null && skin[v] && painted is { } paint && paint.Index[paint.Grid.Nearest(positions[v])] is int onSkin
                && Vector3.Distance(points[onSkin], positions[v]) <= (main is { } shellAndChassis
                    ? Vector3.Distance(points[shellAndChassis.Index[shellAndChassis.Grid.Nearest(positions[v])]], positions[v]) + Far : float.MaxValue))
            {
                nearest = NearerOwn(onSkin);
            }
            else if (Vector3.Distance(points[nearest], positions[v]) > Far || moving != null && moving.ContainsKey(pointBones[nearest]))
            {
                int onBody = main is { } body ? body.Index[body.Grid.Nearest(positions[v])] : -1;
                nearest = NearerOwn(onBody >= 0 && (Vector3.Distance(points[onBody], positions[v]) <= Far || still == null || moving != null)
                    ? onBody : still is { } steady ? steady.Index[steady.Grid.Nearest(positions[v])] : all.Nearest(positions[v]));
            }
            int NearerOwn(int fallback)
            {
                if (ownNearest >= 0 && Vector3.Distance(points[ownNearest], positions[v]) < Vector3.Distance(points[fallback], positions[v]))
                    return ownNearest;
                fellBack[bones[v * 8]] = fellBack.GetValueOrDefault(bones[v * 8]) + 1;
                return fallback;
            }
            values[nearest].CopyTo(bytes, v * element.Stride);
            if (model >= 0 && BinaryPrimitives.ReadUInt16LittleEndian(values[nearest]) is var taken && taken < 0x8000 && !usable.Contains(taken) && bones[v * 8] < 0x8000
                && !drawnHere.Contains(bones[v * 8]) && !patchBones[taken].Overlaps(drawnHere))
            {
                int on = RigidFor(bones[v * 8], positions[v]);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(v * element.Stride), (ushort)(0x8000 | on));
                rigid[(bones[v * 8], on)] = rigid.GetValueOrDefault((bones[v * 8], on)) + 1;
            }
            // Research (OPENSIX_DAMAGE_DIAGNOSTIC=still, helicopters): every vertex on the nearest still body bone's undented
            // value, to see whether the whole shape draws, and whether a part moves with its blend bone or its value's.
            if (model >= 0 && DamageDiagnostic && skeleton != null && globalBones != null)
            {
                int tailBone = skeleton.Bones.FirstOrDefault(b => b.Name.Equals("tail", StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
                var body = rigidBones.Where(r => r < skeleton.Bones.Count && !IsMovingBone(skeleton, r) && (tailBone < 0 || !IsUnder(skeleton, r, tailBone))
                    && !new[] { "mover", "pedal", "lever", "actuator", "collective", "cyclic" }.Any(w => skeleton.Bones[r].Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
                if (body.Count > 0)
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(v * element.Stride),
                        (ushort)(0x8000 | body.MinBy(r => Vector3.DistanceSquared(globalBones.Bones[r].Global.Translation, positions[v]))));
            }
            var patchOwners = patchBones[BinaryPrimitives.ReadUInt16LittleEndian(values[nearest])];
            if (moving != null && moving.TryGetValue(bones[v * 8], out var members)
                    ? !patchOwners.Overlaps(members) && !(assemblies != null && assemblies.TryGetValue(bones[v * 8], out var kinBones) && patchOwners.Overlaps(kinBones))
                    : moving != null && patchOwners.All(moving.ContainsKey))
                foreignPatch[bones[v * 8]] = foreignPatch.GetValueOrDefault(bones[v * 8]) + 1;
            (carried.TryGetValue(bones[v * 8], out var distances) ? distances : carried[bones[v * 8]] = []).Add(Vector3.Distance(points[nearest], positions[v]));
            if (element.Stride == Gta6VehicleDamageCage.ValueSize)
            {
                var value = bytes.AsSpan(v * element.Stride, element.Stride);
                bool undented = BinaryPrimitives.ReadUInt16LittleEndian(value) >= Gta6VehicleDamageCage.Undented;
                if (undented)
                    Gta6VehicleDamageCage.SeatUndented(value, positions[v]);
                else if (cage != null)
                {
                    var (within, boxBone) = BoxesOf(bones[v * 8]);
                    (seated.TryGetValue(bones[v * 8], out var offs) ? offs : seated[bones[v * 8]] = []).Add(cage.Seat(value, positions[v], within, boxBone));
                }
                if (undented || cage != null)
                    continue;
            }
            if (element.Stride < 6 || Slope(nearest) is not { } slope)
                continue;
            var offset = positions[v] - points[nearest];
            for (int k = 0; k < 2; k++)
            {
                int at = v * element.Stride + 2 + k * 2;
                int value = BinaryPrimitives.ReadUInt16LittleEndian(values[nearest].AsSpan(2 + k * 2)) + (int)MathF.Round(Vector3.Dot(k == 0 ? slope.First : slope.Second, offset));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)(value & 0xFFFF));
            }
        }
    }

    /// <summary>
    /// Research: each geometry's damage data (vertex slot 33) by bone, one line per (LOD, model, geometry, shader, bone,
    /// patch): how many vertices, their coordinates' ranges and their places' box.
    /// </summary>
    public static IEnumerable<string> DescribeDamage(byte[] data, ulong flags, uint kind, ISet<string>? onlyBones = null)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var file = Gta6DrawableFile.Load(data, flags, kind);
        var template = file.Drawables[0];
        var skeleton = template.Skeleton!;
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            if (models < 0)
                continue;
            int index = 0;
            var geometries = template.Model.Lods[lod];
            var modelOffsets = resource.PointerArray(models);
            for (int m = 0; m < modelOffsets.Length; m++)
            {
                var offsets = resource.PointerArray(modelOffsets[m] + 0x08);
                long maskAt = resource.PointerAt(modelOffsets[m] + 0x28);
                var masked = maskAt < 0 ? "" : string.Join(",", skeleton.Bones.Where(b => (onlyBones == null || onlyBones.Contains(b.Name))
                    && (resource.U8(maskAt + b.Index / 8) & (1 << (b.Index % 8))) != 0).Select(b => b.Name));
                yield return $"lod {lod} model {m}: {Convert.ToHexString(resource.Slice(modelOffsets[m], 0x38))} mask has {masked}";
                for (int i = 0; i < offsets.Length; i++, index++)
                {
                    var geometry = geometries[index];
                    long vertexBuffer = resource.PointerAt(offsets[i] + 0x08);
                    {
                        long boundsAt = resource.PointerAt(modelOffsets[m] + 0x18);
                        int box = offsets.Length > 1 ? i + 1 : i;
                        var gp = geometry.Positions();
                        var lo = gp.Length > 0 ? gp.Aggregate(Vector3.Min) : Vector3.Zero;
                        var hi = gp.Length > 0 ? gp.Aggregate(Vector3.Max) : Vector3.Zero;
                        string Box(long at) => at < 0 ? "-" : FormattableString.Invariant($"{resource.F32(at):0.00},{resource.F32(at + 4):0.00},{resource.F32(at + 8):0.00}..{resource.F32(at + 16):0.00},{resource.F32(at + 20):0.00},{resource.F32(at + 24):0.00}");
                        yield return FormattableString.Invariant($"lod {lod} model {m} geometry {i} shader {geometry.ShaderIndex} header: vertices {geometry.VertexCount} indices {geometry.Indices.Length} ") +
                            FormattableString.Invariant($"box {Box(boundsAt < 0 ? -1 : boundsAt + box * 0x20L)} (model union {Box(boundsAt)}) vertices span {lo.X:0.00},{lo.Y:0.00},{lo.Z:0.00}..{hi.X:0.00},{hi.Y:0.00},{hi.Z:0.00} ") +
                            $"geometry+00..+50 {Convert.ToHexString(resource.Slice(offsets[i], 0x50))}";
                    }
                    var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
                    var buffer = resource.Slice(vertexBuffer, 0x48);
                    var layout = Gta6GeometryWriter.Layout.Read(resource, vertexBuffer, resource.PointerAt(offsets[i] + 0x40));
                    int stride = layout.Find(DamageSlot)?.Stride ?? 0;
                    var vertices = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
                    var element = elements.Where(e => e.Slot == DamageSlot).Select(e => (int?)e.Offset).FirstOrDefault();
                    var positions = geometry.Positions();
                    var bones = VertexBones(geometry);
                    var groups = new SortedDictionary<(string, int), (int Count, int A0, int A1, int B0, int B1, Vector3 Low, Vector3 High, string Tail)>();
                    for (int v = 0; v < positions.Length; v++)
                    {
                        string bone = bones[v] >= 0 && bones[v] < skeleton.Bones.Count ? skeleton.Bones[bones[v]].Name : "?";
                        if (onlyBones != null && !onlyBones.Contains(bone))
                            continue;
                        int patch = -1, a = 0, b = 0;
                        string rest = "";
                        if (element is int at)
                        {
                            var value = vertices.Slice(at + v * stride, stride);
                            patch = BinaryPrimitives.ReadUInt16LittleEndian(value);
                            a = BinaryPrimitives.ReadUInt16LittleEndian(value[2..]);
                            b = BinaryPrimitives.ReadUInt16LittleEndian(value[4..]);
                            rest = value.Length >= 8 ? Convert.ToHexString(value[6..8]) : "";
                        }
                        var key = (bone, patch);
                        var g = groups.TryGetValue(key, out var e) ? e : (0, int.MaxValue, int.MinValue, int.MaxValue, int.MinValue, new Vector3(float.MaxValue), new Vector3(float.MinValue), "");
                        groups[key] = (g.Item1 + 1, Math.Min(g.Item2, a), Math.Max(g.Item3, a), Math.Min(g.Item4, b), Math.Max(g.Item5, b),
                            Vector3.Min(g.Item6, positions[v]), Vector3.Max(g.Item7, positions[v]), g.Item8.Length < 30 && !g.Item8.Contains(rest) ? g.Item8 + " " + rest : g.Item8);
                    }
                    foreach (var ((bone, patch), g) in groups)
                        yield return FormattableString.Invariant($"lod {lod} model {m} geometry {i} shader {geometry.ShaderIndex} {bone} patch {patch}: {g.Count} a {g.A0}..{g.A1} b {g.B0}..{g.B1} rest{g.Tail} box {g.Low.X:0.00},{g.Low.Y:0.00},{g.Low.Z:0.00}..{g.High.X:0.00},{g.High.Y:0.00},{g.High.Z:0.00}");
                }
            }
        }
    }

    // How well the donor's damage coordinates follow straight lines about each vertex (mean absolute misfit, in units of the
    // u16; ~70,000 a metre), for the notes.
    [ThreadStatic] static double fitError;
    [ThreadStatic] static long fitCount;
    static bool IsDoorBone(Gta6Skeleton skeleton, int bone)
    {
        for (int b = bone; b >= 0 && b < skeleton.Bones.Count; b = skeleton.Bones[b].Parent)
            if (skeleton.Bones[b].Name.StartsWith("door_", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
    static readonly bool DamageDiagnostic = Environment.GetEnvironmentVariable("OPENSIX_DAMAGE_DIAGNOSTIC") == "still";
    // Vertices given a part's undented value (their patch not their geometry's model's), by bone, for the notes.
    [ThreadStatic] static Dictionary<(int Bone, int On), int>? rigidField;
    static Dictionary<(int Bone, int On), int> rigid => rigidField ??= [];
    // Vertices that took the body's own patch (farther than Far from their bone's donor vertices), by bone, for the notes.
    [ThreadStatic] static Dictionary<int, int>? fellBackField;
    static Dictionary<int, int> fellBack => fellBackField ??= [];
    // Vertices of a moving part (not the shell or chassis) on a damage patch none of its bone's donor vertices have, by bone:
    // the game moves a patch with its own bone, so such vertices stay behind when the part opens or turns (2026-12-15).
    [ThreadStatic] static Dictionary<int, int>? foreignPatchField;
    static Dictionary<int, int> foreignPatch => foreignPatchField ??= [];
    // The slopes found per patch (research: whether the coordinates map positions alike on every patch), for the audit.
    [ThreadStatic] static Dictionary<int, List<(Vector3 First, Vector3 Second)>>? slopeLogField;
    static Dictionary<int, List<(Vector3 First, Vector3 Second)>> slopeLog => slopeLogField ??= [];
    // How far each vertex's damage values were carried from the donor vertex they came from, by bone: the straight lines
    // they follow hold near the donor's vertices; carried far (a model reaching where the donor's body has nothing) they
    // may not, and the parts land elsewhere in game (the Sierra's rear bumper drawn in its bed, 2026-12-15).
    [ThreadStatic] static Dictionary<int, List<float>>? carriedField;
    static Dictionary<int, List<float>> carried => carriedField ??= [];
    // How far off its place the damage cage puts each vertex, by bone: outside every box of its panel (a bonnet longer than
    // the donor's) it is held at the nearest face, and the panel's edge is drawn there once it is dented.
    [ThreadStatic] static Dictionary<int, List<float>>? seatedField;
    static Dictionary<int, List<float>> seated => seatedField ??= [];
    // Whether a geometry's donor had no damage data to carry (see TransferDamage), for the notes.
    [ThreadStatic] static bool undamaged;

    // Research (OPENSIX_TIMING=1, 2026-12-15): how long each stage of a body takes, on standard error. The Sierra took 24
    // minutes on one core.
    static readonly bool Timing = Environment.GetEnvironmentVariable("OPENSIX_TIMING") == "1";
    [ThreadStatic] static global::System.Diagnostics.Stopwatch? lapClock;
    [ThreadStatic] static double lapTemplate, lapNearest, lapDamage;
    internal static void Lap(string what)
    {
        if (!Timing)
            return;
        lapClock ??= global::System.Diagnostics.Stopwatch.StartNew();
        Console.Error.WriteLine(FormattableString.Invariant($"TIMING {lapClock.Elapsed.TotalSeconds,7:F1} s  {what}"));
        lapClock.Restart();
    }

    /// <summary>
    /// The donor body's bones that slide rather than turn: bone flags (+40 of a bone record, GTA V's) with translation
    /// limits (0x80) and no rotation limits (0x08). minivan's door_dside_r and door_pside_r and shifter's door_pside_m are
    /// 0x7D0F7; a hinged door (granger3600lx's, every car's) 0x7D07F.
    /// </summary>
    public static IReadOnlyList<string> SlidingBones(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        long header = drawable < 0 ? -1 : resource.PointerAt(drawable + 0x18);
        if (header < 0)
            return [];
        long bones = resource.PointerAt(header + 0x28);
        return [.. Gta6Skeleton.Read(resource, header).Bones.Where(b => b.Name.Length > 0 && (resource.U32(bones + b.Index * 0x50L + 0x40) & 0x88) == 0x80).Select(b => b.Name)];
    }

    public static Gta6VehicleBodyResult Build(byte[] templateData, ulong templateFlags, uint templateKind, IReadOnlyList<Gta6VehiclePart> parts,
        Gta6VehicleFit? fit = null, Gta6VehicleTextures? textures = null, IReadOnlyDictionary<string, Vector3>? modelBones = null,
        IReadOnlyDictionary<uint, Gta6GeometryWriter.Layout>? skinnedLayouts = null, List<string>? audit = null,
        IReadOnlyList<Gta6CollisionMesh>? collision = null, byte[]? primaryMaterial = null, Gta6VehicleMaterialTable? materialTable = null,
        IReadOnlyList<(string Bone, Vector3 To)>? anchors = null, Gta6BorrowedShader? decalDonor = null, IReadOnlyDictionary<string, Vector3>? modelHinges = null,
        IReadOnlyDictionary<string, Vector3[]>? modelAxes = null, IReadOnlyDictionary<string, string>? modelParents = null,
        IReadOnlyDictionary<string, Vector3>? lampTargets = null, float size = 1, Vector3? seatAt = null, Gta6VehicleColours? colours = null, bool isFarBody = false,
        IReadOnlyDictionary<string, int>? breakableParts = null, IReadOnlyDictionary<string, int>? roleParts = null, IReadOnlySet<uint>? closeLamps = null,
        Gta6VehicleDamageCage? cage = null)
    {
        cage ??= Gta6VehicleDamageCage.Read(templateData, templateFlags, templateKind);
        parts = UnlitMirrorLamps(parts, modelBones);
        var glow = textures?.Glow(parts);
        (fitError, fitCount) = (0, 0);
        fellBack.Clear();
        rigid.Clear();
        foreignPatch.Clear();
        carried.Clear();
        seated.Clear();
        undamaged = false;
        slopeLog.Clear();
        var wheels = parts.Where(IsWheelPart).ToList();
        parts = [.. parts.Where(part => !IsWheelPart(part)).Select(part => fit?.Apply(part) ?? part)];
        var notes = new List<string>();
        var resource = new Gta6Resource(templateData, templateFlags);
        long drawable = templateKind switch
        {
            Gta6DrawableFile.FragmentKind => resource.PointerAt(0x18),
            Gta6DrawableFile.DrawableKind => 0,
            _ => throw new InvalidDataException($"GTA VI resource type {templateKind} is not a vehicle body."),
        };
        var file = Gta6DrawableFile.Load(templateData, templateFlags, templateKind);
        var template = file.Drawables[0];
        if (template.StreamedClusters.Count > 0)
            throw new NotSupportedException("Donor bodies with streamed geometry are not supported.");
        var skeleton = template.Skeleton ?? throw new InvalidDataException("The donor body has no skeleton.");
        Lap("start");
        bool helicopter = skeleton.Bones.Any(b => b.Name.Equals("rotor_main", StringComparison.OrdinalIgnoreCase))
            && skeleton.Bones.Any(b => b.Name.Equals("rotor_rear", StringComparison.OrdinalIgnoreCase));
        bool plane = !helicopter && skeleton.Bones.Any(b => b.Name.Equals("aileron_l", StringComparison.OrdinalIgnoreCase));
        bool boat = modelBones != null && Gta6VehicleDonors.IsBoat(modelBones);
        (parts, modelBones) = PanelsByEnd([.. parts], modelBones, skeleton, fit, notes);
        if (plane)
            (parts, modelBones) = PlanePartsOnDonor([.. parts], modelBones, modelParents, skeleton, fit, notes, Math.Max(1, size));
        parts = OnMeshBones([.. parts], skeleton, notes);
        parts = OnDrawnBones([.. parts], template, skeleton, notes, plane);
        // GTA V draws a helicopter's blades on two bones of its rotor, rotor_main_slow (the blades) and rotor_main_fast (a
        // blur disc, at speed). A GTA VI helicopter has neither: it blurs its own. So the blur discs are left out, and the
        // blades go on the rotor itself, which turns. On the body they hung still over the AS350; left out with the discs,
        // it flew with no blades (2026-12-16).
        // A plane's propellers alike (prop_1_slow, prop_1_fast), but GTA VI's planes keep both bones and draw on both
        // (mammatus_hi: 2,505 vertices on prop_1_slow, 1,599 on prop_1_fast, 2026-12-16), so on such a donor they stay
        // as they are. A blur disc with no bone of its own or its propeller's (a jet donor's) is left out too: on the body
        // it would stand as a still disc.
        bool HasBone(string name) => skeleton.Bones.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        var blur = new List<string>();
        var blades = new List<string>();
        parts = [.. parts.Select(p =>
        {
            int dot = p.Bone.IndexOf('.');
            string head = (dot < 0 ? p.Bone : p.Bone[..dot]).ToLowerInvariant();
            // (A propeller's blur disc even when the donor has its bone: a see-through texture, it can only go into an opaque
            // shader of the donor's model that draws it (see breakable), and the Cessna's drew as a solid square at speed.)
            if (head.StartsWith("prop_", StringComparison.Ordinal) && head.EndsWith("_fast", StringComparison.Ordinal) && HasBone(head))
            {
                blur.Add(head);
                return null;
            }
            if (!head.StartsWith("rotor_", StringComparison.Ordinal) && !head.StartsWith("prop_", StringComparison.Ordinal) || HasBone(head))
                return p;
            if (head.EndsWith("_fast", StringComparison.Ordinal))
            {
                blur.Add(head);
                return null;
            }
            if (head.EndsWith("_slow", StringComparison.Ordinal) && HasBone(head[..^5]))
            {
                blades.Add(head);
                return p with { Bone = head[..^5] + (dot < 0 ? "" : p.Bone[dot..]) };
            }
            return p;
        }).Where(p => p != null).Select(p => p!)];
        if (blur.Count > 0)
            notes.Add($"Rotor and propeller blur discs left out (no bone for them, or no see-through shader where they'd be drawn): {string.Join(", ", blur.Distinct())}.");
        // The blades again on a propeller's blur bone where the donor has one: the game draws that bone instead of the
        // blades' at speed, and with its disc left out the Cessna flew with no propeller at all (2026-12-17).
        var bladeCopies = new List<string>();
        parts = [.. parts, .. parts.Where(p => p.Bone.Split('.')[0].ToLowerInvariant() is var head && head.StartsWith("prop_", StringComparison.Ordinal)
                && head.EndsWith("_slow", StringComparison.Ordinal) && HasBone(head[..^5] + "_fast"))
            .Select(p =>
            {
                int dot = p.Bone.IndexOf('.');
                string fast = p.Bone.Split('.')[0].ToLowerInvariant()[..^5] + "_fast";
                bladeCopies.Add(fast);
                return p with { Bone = fast + (dot < 0 ? "" : p.Bone[dot..]) };
            })];
        if (bladeCopies.Count > 0)
            notes.Add($"Propeller blades also on the donor's blur bones (drawn at speed): {string.Join(", ", bladeCopies.Distinct())}.");
        if (blades.Count > 0)
            notes.Add($"Rotor and propeller blades on their rotors (the donor has no slow-blade bones): {string.Join(", ", blades.Distinct().Select(b => $"{b} -> {b[..^5]}"))}.");
        parts = [.. parts, .. PlaceWheels(wheels, modelBones, skeleton.ToSkeleton(), notes)];
        // (Only round the model's own wheels: a helicopter's donor has landing wheels the model hasn't, 2026-12-16. Never a
        // plane's: its wheels hang under the body and wings on their legs, with no arch over them.)
        if (Environment.GetEnvironmentVariable("OPENSIX_WELLS") != "off" && wheels.Count > 0 && !plane)
            parts = [.. parts, .. WheelWells(parts, skeleton, templateKind == Gta6DrawableFile.FragmentKind ? Gta6VehicleCollision.Read(templateData, templateFlags) : null, notes)];
        var places = BonePlaces(template, skeleton);
        var plateMoves = new List<(Gta6Bone Bone, Vector3 Delta)>();
        parts = PlatesOnBones([.. parts], skeleton, plateMoves, notes);
        Lap("wheels, wells, plates");
        if (audit != null)
            foreach (var (bone, delta) in plateMoves)
                audit.Add(FormattableString.Invariant($"PLATE	{bone.Name}	moved	{delta.X:0.000}	{delta.Y:0.000}	{delta.Z:0.000}"));
        var lampNotes = new List<string>();
        var unlit = new List<string>();
        parts = [.. parts.Select(part =>
        {
            if (LampOf(part, skeleton, places) is not { } lamp)
            {
                string bone = part.Bone.Split('.')[0].ToLowerInvariant();
                if (part.Category != Gta6VehiclePart.Glass && bone.IndexOf('_') is > 0 and var cut && LampFamily(bone[..cut]) != null)
                    unlit.Add(part.Bone.Split('.')[0]);
                return part;
            }
            // A lamp's glass is its lens, on the lamp's glass bone when the donor has one (it breaks with the lamp).
            if (part.Category == Gta6VehiclePart.Glass || Gta6VehicleLampLenses.IsPaintedGlass(part))
            {
                string glass = skeleton.Bones.FirstOrDefault(b => b.Name.Contains("_glass", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(b.Name.Replace("_glass", "", StringComparison.OrdinalIgnoreCase), lamp, StringComparison.OrdinalIgnoreCase))?.Name ?? lamp;
                lampNotes.Add($"{part.Bone} glass -> {glass}");
                return part with { Bone = glass, Kind = Gta6VehiclePart.Lens };
            }
            if (!string.Equals(lamp, part.Bone.Split('.')[0], StringComparison.OrdinalIgnoreCase))
                lampNotes.Add($"{part.Bone} -> {lamp}");
            return part with { Bone = lamp, Kind = Gta6VehiclePart.Light };
        })];
        if (lampNotes.Count > 0)
            notes.Add($"Lamps on the donor's lamp of their function: {string.Join(", ", lampNotes.Distinct())}.");
        if (unlit.Count > 0)
            notes.Add($"No donor lamp of their function, so they never light (drawn as they look): {string.Join(", ", unlit.Distinct())}.");
        parts = WindowsByPlace([.. parts], skeleton, places, notes);
        Lap("WindowsByPlace");
        parts = DropStackedGlass([.. parts], notes);
        Lap("DropStackedGlass");
        parts = SortGlass([.. parts], notes);
        Lap("SortGlass");
        parts = LiftOverlays([.. parts], notes);
        parts = LiveriesFacingOut([.. parts], notes);
        Lap("LiftOverlays");
        parts = AssignByPosition([.. parts], template, skeleton, notes);
        Lap("AssignByPosition");
        parts = Gta6VehicleLampLenses.ClearAtFront([.. parts], IsLampName, textures);
        parts = Gta6VehicleLampLenses.Add([.. parts], [.. template.Model.Lods.First(l => l.Count > 0).SelectMany(VertexBones).Where(b => b >= 0 && b < skeleton.Bones.Count).Distinct()
            .Select(b => skeleton.Bones[b].Name).Where(n => n.Contains("_glass", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)], textures, notes);
        if (Gta6PedPartConverter.HasEmbeddedTextures(resource, drawable))
            notes.Add("The donor body embeds textures; they stay.");
        var records = ShaderRecords(resource, drawable);
        bool Opaque(int shader) => shader < records.Length && Bucket(resource, records[shader]) is 0 or -1;
        var roles = new Dictionary<string, int>(ShaderRoles(template, notes, Opaque));
        if (audit != null)
        {
            foreach (var part in parts)
            {
                string bone = part.Bone.Split('.')[0];
                bool known = skeleton.Bones.Any(b => string.Equals(b.Name, bone, StringComparison.OrdinalIgnoreCase));
                audit.Add($"PART	{part.Bone}	{part.Object}	{part.Material}	{part.Shader}	{part.Layer}	{part.Category}	{part.Indices.Length / 3}	{(known ? bone : "BODY")}");
            }
            // The donor's own geometry by bone (most detailed level): what each bone carries, with which shader.
            foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
                foreach (var group in VertexBones(geometry).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b))
                {
                    string name = skeleton.Bones[group.Key].Name;
                    bool ours = parts.Any(part => string.Equals(part.Bone.Split('.')[0], name, StringComparison.OrdinalIgnoreCase));
                    audit.Add($"DONOR	{name}	{geometry.ShaderIndex}	{template.Shaders[geometry.ShaderIndex].NameHash:X8}	{Bucket(resource, records[geometry.ShaderIndex])}	{group.Count()}	{(ours ? "ours" : "-")}");
                }
            // Geometry without bone indices (the instrument cluster, badges...), by its place in the level (the donor
            // OBJ's _g<n>).
            var detailedGeometries = template.Model.Lods.First(l => l.Count > 0);
            for (int g = 0; g < detailedGeometries.Count; g++)
                if (VertexBones(detailedGeometries[g]).All(b => b < 0))
                    audit.Add($"DONOR	unskinned:g{g}	{detailedGeometries[g].ShaderIndex}	{template.Shaders[detailedGeometries[g].ShaderIndex].NameHash:X8}	{Bucket(resource, records[detailedGeometries[g].ShaderIndex])}	{detailedGeometries[g].VertexCount}	-");
            foreach (var (role, shader) in roles)
                audit.Add($"ROLE	{role}	{shader}	{template.Shaders[shader].NameHash:X8}	{Bucket(resource, records[shader])}");
        }

        var unmatched = parts.Select(p => p.Bone.Split('.')[0]).Distinct()
            .Where(b => !skeleton.Bones.Any(s => string.Equals(s.Name, b, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unmatched.Count > 0)
            notes.Add($"Moving with the body (no donor bone of that name): {string.Join(", ", unmatched)}.");

        var patch = templateData.AsSpan(0, (int)resource.SystemSize).ToArray();
        var hingeMoves = MoveHinges(resource, patch, drawable, skeleton, modelBones, fit, notes, modelHinges, plane || helicopter ? (parts, modelAxes, plane) : null, boat, Math.Max(1, size), modelAxes, seatAt);
        // (An aircraft's lamps moved with its hinges, by their own rules: see MoveAircraftLights.) The places given are the
        // most detailed body's: a farther body's coarser donor lamps take fewer of the model's lamp faces (see
        // AssignByPosition), and on fr36's far body kim4's tail lights would have lit 25 cm from its close body's.
        lampTargets ??= LampTargets(parts, skeleton.Bones.Select(b => b.Name), modelBones, p => fit?.Apply(p) ?? p);
        if (!plane && !helicopter)
            MoveLamps(resource, patch, drawable, skeleton, lampTargets, hingeMoves, notes);
        MovePlates(resource, patch, drawable, skeleton, plateMoves, hingeMoves, notes);
        // How far a bone went with the hinges, cab and seats moved to the model's. (Not in the far body, whose bones the
        // donor's far rig puts at the donor's own places.)
        Vector3 BoneShift(int bone) => isFarBody ? Vector3.Zero
            : hingeMoves.Where(h => h.Roots.Any(r => IsUnder(skeleton, bone, r.Index))).Aggregate(Vector3.Zero, (sum, h) => sum + h.Delta);
        // How far each lamp bone went: a plate lamp with its plate (that move holds its hinge's), any other with what moved it.
        var lampMoves = new Dictionary<string, Vector3>();
        foreach (var bone in skeleton.Bones.Where(b => HasGlowPoints(b.Name.ToLowerInvariant())))
        {
            var moved = plateMoves.Where(m => m.Bone.Index == bone.Index).Select(m => m.Delta).DefaultIfEmpty(
                hingeMoves.Where(h => h.Roots.Any(r => IsUnder(skeleton, bone.Index, r.Index))).Aggregate(Vector3.Zero, (sum, h) => sum + h.Delta)).First();
            if (moved.Length() >= 0.001f)
                lampMoves[bone.Name] = moved;
        }
        MoveAnchors(resource, patch, drawable, skeleton, anchors, notes);
        var steadied = SteadyBones(resource, patch, drawable, skeleton, parts, notes);
        var turnedDoors = TurnedDoors(resource, patch, drawable, skeleton);
        // (The far body's fixed panels take their windows with them.)
        var fixedPanels = isFarBody ? FarFixedPanels(skeleton, hingeMoves, turnedDoors) : [];
        var stillWindows = WindowsUnder(skeleton, [.. turnedDoors, .. fixedPanels]);
        parts = DoorGlassOnDoors([.. parts], skeleton, stillWindows, notes);
        parts = PanelsOnHull([.. parts], skeleton, fixedPanels, notes);
        Lap("shaders, hinges, plates");
        // The collision, after the hinges (a door's piece hangs from its hinge, which MoveHinges moved): the model's own
        // (OPENSIX_COLLISION=shape leaves the donor's inertia, volumes and centres of gravity; =off keeps the donor's
        // collision). The first builds with it damaged themselves from spawn (windscreens and engine covers gone): the
        // deformable pieces' rest copies were left as the donor's; rewritten with them (Gta6VehicleCollision.WriteGeometry),
        // the Sierra stood 30 s untouched and crashed as a stock car does (2026-12-15).
        string collisionMode = Environment.GetEnvironmentVariable("OPENSIX_COLLISION") ?? "on";
        // (New system data, after the old: the collision's added shells first, see Gta6VehicleCollision.Shells.)
        var appended = new List<(byte[] Bytes, Action<long> Placed)>();
        if (collision != null && templateKind == Gta6DrawableFile.FragmentKind && collisionMode is "on" or "shape")
            Gta6VehicleCollision.Rebuild(resource, patch, [.. collision.Select(mesh => mesh with { Positions = [.. mesh.Positions.Select(p => fit?.Apply(p) ?? p)] })], notes,
                physics: collisionMode == "on", appended: appended, bigger: Math.Max(1, size));
        else if (collision != null && templateKind == Gta6DrawableFile.FragmentKind)
            notes.Add("Collision: the donor's, as it is (OPENSIX_COLLISION=off).");
        var graphics = new List<(byte[] Bytes, Action<long> Placed)>();
        var replacedPointers = new HashSet<long>();
        var declarationUses = new Dictionary<long, int>();
        var lodModels = new long[4][];
        for (int lod = 0; lod < 4; lod++)
        {
            long models = resource.PointerAt(drawable + 0x50 + lod * 8);
            lodModels[lod] = models < 0 ? [] : resource.PointerArray(models);
            foreach (long model in lodModels[lod])
                foreach (long geometry in resource.PointerArray(model + 0x08))
                {
                    long vertexBuffer = resource.PointerAt(geometry + 0x08);
                    long declaration = resource.PointerAt(vertexBuffer + 0x40);
                    declarationUses[declaration] = declarationUses.GetValueOrDefault(declaration) + 1;
                    replacedPointers.Add(vertexBuffer + 0x18);
                    replacedPointers.Add(resource.PointerAt(resource.PointerAt(geometry + 0x40)) + 0x18);
                }
        }
        // The parts it breaks into, written too (see WriteBrokenParts).
        long broken = Gta6VehicleResize.Drawables(resource, drawable, templateKind).Skip(1).FirstOrDefault(-1);
        for (int lod = 0; broken >= 0 && lod < 4; lod++)
            foreach (long geometry in BrokenModels(resource, broken, lod).SelectMany(m => m.Geometries))
            {
                long vertexBuffer = resource.PointerAt(geometry + 0x08);
                long declaration = resource.PointerAt(vertexBuffer + 0x40);
                declarationUses[declaration] = declarationUses.GetValueOrDefault(declaration) + 1;
                replacedPointers.Add(vertexBuffer + 0x18);
                replacedPointers.Add(resource.PointerAt(resource.PointerAt(geometry + 0x40)) + 0x18);
            }

        // Each shader's layouts (from every level that has it).
        var partBones = parts.Select(part => BoneIndex(skeleton, part.Bone)).ToArray();
        // Where the model has geometry (4 cm cells, its inside included): the donor's running gear is kept only where the
        // model leaves room for it (a model's own suspension, as the AMG One's "struts", stays alone).
        const float GearCell = 0.04f;
        static (int, int, int) GearKey(Vector3 v) => ((int)MathF.Floor(v.X / GearCell), (int)MathF.Floor(v.Y / GearCell), (int)MathF.Floor(v.Z / GearCell));
        // The model's outer skin (its body paint faces) by cell, each face's middle and outward normal. A point is outside the
        // model when it lies more than 5 mm on the outer side of the nearest skin face within 12 cm. (Marching outward from
        // the vehicle's middle instead crossed the open wheel well under a liner and dropped the very liners kept to close it.)
        var skin = new Dictionary<(int, int, int), List<(Vector3 Middle, Vector3 Normal)>>();
        foreach (var part in parts.Where(part => part.Category == Gta6VehiclePart.Paint))
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                Vector3 a = part.Positions[part.Indices[t]], b = part.Positions[part.Indices[t + 1]], c = part.Positions[part.Indices[t + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-14f)
                    continue;
                // (The face's winding, checked against its vertices' own normals: exports don't all wind alike.)
                normal = Vector3.Normalize(normal);
                if (Vector3.Dot(normal, part.Normals[part.Indices[t]] + part.Normals[part.Indices[t + 1]] + part.Normals[part.Indices[t + 2]]) < 0)
                    normal = -normal;
                var middle = (a + b + c) / 3;
                (skin.TryGetValue(GearKey(middle), out var list) ? list : skin[GearKey(middle)] = []).Add((middle, normal));
            }
        bool OutsideModel(Vector3 p)
        {
            var (x, y, z) = GearKey(p);
            (Vector3 Middle, Vector3 Normal)? nearest = null;
            float best = 0.12f * 0.12f;
            for (int dx = -3; dx <= 3; dx++)
                for (int dy = -3; dy <= 3; dy++)
                    for (int dz = -3; dz <= 3; dz++)
                        if (skin.TryGetValue((x + dx, y + dy, z + dz), out var faces))
                            foreach (var face in faces)
                                if (Vector3.DistanceSquared(face.Middle, p) < best)
                                    (nearest, best) = (face, Vector3.DistanceSquared(face.Middle, p));
            return nearest is { } f && Vector3.Dot(p - f.Middle, f.Normal) > 0.005f;
        }
        // The running-gear bones of a level most of whose vertices lie within a cell of the level's model geometry, with the
        // model part nearest most of them.
        Dictionary<int, string> OccupiedGear(List<Slot> levelSlots, List<Gta6VehiclePart> levelParts)
        {
            var modelCells = new Dictionary<(int, int, int), string>();
            foreach (var part in levelParts)
                foreach (var p in part.Positions)
                    modelCells.TryAdd(GearKey(p), $"{part.Bone.Split('.')[0]}/{part.Object}/{part.Material}");
            var counts = new Dictionary<int, (int Near, int All)>();
            var coverers = new Dictionary<int, Dictionary<string, int>>();
            foreach (var slot in levelSlots)
            {
                var positions = slot.Template.Positions();
                var vertexBones = VertexBones(slot.Template);
                for (int v = 0; v < positions.Length && v < vertexBones.Length; v++)
                {
                    int bone = vertexBones[v];
                    if (bone < 0 || bone >= skeleton.Bones.Count || !IsKeptGear(skeleton, bone))
                        continue;
                    var (x, y, z) = GearKey(positions[v]);
                    string? by = null;
                    for (int dx = -1; dx <= 1 && by == null; dx++)
                        for (int dy = -1; dy <= 1 && by == null; dy++)
                            for (int dz = -1; dz <= 1 && by == null; dz++)
                                modelCells.TryGetValue((x + dx, y + dy, z + dz), out by);
                    var (n, all) = counts.GetValueOrDefault(bone);
                    counts[bone] = (n + (by != null ? 1 : 0), all + 1);
                    if (by != null)
                    {
                        var tally = coverers.TryGetValue(bone, out var t) ? t : coverers[bone] = [];
                        tally[by] = tally.GetValueOrDefault(by) + 1;
                    }
                }
            }
            // A sheet (an arch liner) needs nearly all of it covered: geometry merely near it (the fender's skin, the engine
            // bay) left the Sierra's front wheel wells open to the ground at 84% (2026-12-15).
            static bool Sheet(string name) => name.Contains("liner", StringComparison.OrdinalIgnoreCase);
            return counts.Where(c => Sheet(skeleton.Bones[c.Key].Name) ? c.Value.Near >= c.Value.All * 0.95 : c.Value.Near * 2 > c.Value.All).ToDictionary(c => c.Key,
                c => $"{coverers[c.Key].MaxBy(t => t.Value).Key} {c.Value.Near}/{c.Value.All}");
        }
        int modelTriangles = parts.Sum(part => part.Indices.Length / 3);
        var slotsByLod = new List<Slot>[4];
        var shaderSignatures = new Dictionary<int, HashSet<string>>();
        for (int lod = 0; lod < 4; lod++)
        {
            slotsByLod[lod] = [];
            var templateGeometries = template.Model.Lods[lod];
            int index = 0;
            foreach (long model in lodModels[lod])
            {
                var geometryOffsets = resource.PointerArray(model + 0x08);
                for (int i = 0; i < geometryOffsets.Length; i++, index++)
                {
                    if (index >= templateGeometries.Count)
                        throw new InvalidDataException($"LOD {lod} of the donor body does not read completely.");
                    var layout = Gta6GeometryWriter.Layout.Read(resource, resource.PointerAt(geometryOffsets[i] + 0x08), resource.PointerAt(geometryOffsets[i] + 0x40));
                    var slot = new Slot(lod, model, i, geometryOffsets[i], templateGeometries[index], layout, Signature(layout));
                    slotsByLod[lod].Add(slot);
                    shaderSignatures.TryAdd(slot.Template.ShaderIndex, []);
                    shaderSignatures[slot.Template.ShaderIndex].Add(slot.Signature);
                }
            }
        }

        // The donor's instrument cluster at each level (see DashTriangles), and the shaders it is drawn with.
        var dashPlace = DashPlace(skeleton);
        // The donor's arch liners' middles (where the port's own wells take their values).
        var linerPlaces = skeleton.Bones.Where(b => b.Name.Contains("liner", StringComparison.OrdinalIgnoreCase) && places.ContainsKey(b.Index))
            .Select(b => places[b.Index]).ToList();
        // The middles of the wheel wells the port made (their donor liners are left out).
        var wellMiddles = parts.Where(p => p.Object.StartsWith("wheelwell_", StringComparison.Ordinal) && p.Positions.Length > 0)
            .Select(p => p.Positions.Aggregate(Vector3.Zero, (sum, q) => sum + q) / p.Positions.Length).ToList();
        // The bones that move, each with the bones whose donor vertices count as its own (itself and its *_mesh child).
        // (Bones taken off a socket or spring above are still: they hang from the body now.)
        var movingBones = skeleton.Bones.Where(b => IsMovingBone(skeleton, b.Index) && !steadied.Contains(b.Index)).ToDictionary(b => b.Index,
            b => skeleton.Bones.Where(c => c.Index == b.Index || c.Parent == b.Index && c.Name.Equals(b.Name + "_mesh", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Index).ToArray());
        // Each moving bone's assembly: everything under its topmost moving ancestor (a door and its window and mirror; the
        // handlebars, forks, front wheel and its disc).
        var movingAssemblies = movingBones.Keys.ToDictionary(b => b, b =>
        {
            int root = b;
            while (skeleton.Bones[root].Parent >= 0 && movingBones.ContainsKey(skeleton.Bones[root].Parent))
                root = skeleton.Bones[root].Parent;
            return skeleton.Bones.Where(c => IsUnder(skeleton, c.Index, root)).Select(c => c.Index).ToArray();
        });
        Lap("slots and layouts");
        var dashByLod = slotsByLod.Select(slots => dashPlace is { } place ? DashTriangles(slots, resource, records, skeleton, place) : new Dictionary<Slot, List<int>>()).ToArray();
        var dashShaders = dashByLod.SelectMany(d => d.Keys).Select(slot => slot.Template.ShaderIndex).ToHashSet();
        bool liveDials = LiveDials(parts) != null;

        // The textured parts' shader (it gets the model's colour map): one that draws its colour map as it is, i.e. takes a
        // colour, a normal and a specular map. (The body material, with its long slot list, colours each vertex from a
        // material table by the ID in its s24 value and leaves the map aside: chrome and badges came out as brown leather.)
        // Of those: one whose geometries carry bone indices (doors, steering wheel move), not on glass or lamp bones, in the
        // opaque pass already, then the most of it on the cab's inside, then on the body. One drawn in a later pass is moved
        // to the opaque one (see MakeOpaque): solid parts must write depth or the cab shows through them.
        // A shader of the opaque pass always wins: a program made for a later pass (412DA645, the decal-like one) still
        // drew without holding its depth once moved, and overlapping parts (a chrome strip over black plastic, 0.2 to 6 mm
        // apart) flickered in turn (sierra25's rear bumper, grille, bed and cab, 2026-12-13). When the donor draws that
        // opaque program only on geometry without bone indices, a layout of it with bone indices comes from another vehicle
        // (skinnedLayouts, by program: GTA VI's own textured vehicle program 5A693BBE takes 8-bit indices, e.g. devanity).
        // That program is also the instrument cluster's: of the opaque candidates, a shader the cluster is drawn with comes
        // last, as the model's colour map would replace its dials' picture (the contender's 10 is its dials, 11 its centre
        // screen; the zorrusso has only its dials' 8, which then goes to the textured parts and its cluster keeps only the
        // live gauges, 2026-12-15).
        // (Never a shader of glass or lenses for a solid part: calder_mid has no other with a colour map, and the Tecnomar's
        // hull was drawn with its lenses' 389206D1, 2026-12-22.)
        int texturedShader = -1;
        bool plainColours = colours != null && textures != null && roles.ContainsKey(Gta6VehiclePart.Paint);
        if (textures != null && parts.Any(part => part.Category == Gta6VehiclePart.Textured))
        {
            var detailed = slotsByLod.First(slots => slots.Count > 0);
            // Never the paint or glass shader: those parts keep their own texture coordinates, not the colour map's.
            var taken = new[] { Gta6VehiclePart.Paint, Gta6VehiclePart.Glass }.Where(roles.ContainsKey).Select(role => roles[role]).ToHashSet();
            string BoneName(int bone) => bone >= 0 && bone < skeleton.Bones.Count ? skeleton.Bones[bone].Name.ToLowerInvariant() : "";
            var candidates = Enumerable.Range(0, records.Length)
                .Where(i => shaderSignatures.ContainsKey(i) && !taken.Contains(i))
                .Select(i =>
                {
                    var mine = slotsByLod.SelectMany(l => l).Where(slot => slot.Template.ShaderIndex == i).ToList();
                    var bones = detailed.Where(slot => slot.Template.ShaderIndex == i).SelectMany(slot => VertexBones(slot.Template)).Select(BoneName).ToList();
                    var parameters = TextureSlots(resource, records[i]).Select(slot => slot.Parameter).ToHashSet();
                    return (Shader: i,
                        Maps: parameters.Contains(DiffuseParameter) && parameters.Contains(BumpParameter) && parameters.Contains(SpecularParameter),
                        Skinned: mine.Any(slot => slot.Layout.Find(Gta6GeometryWriter.IndexSlot) != null),
                        Opaque: Opaque(i),
                        Lens: bones.Count(name => name.Length > 0 && (BoneRole(name) is "glass" or "light" || name.Contains("light", StringComparison.Ordinal))),
                        Inside: bones.Count(IsInteriorBone),
                        Body: bones.Count(name => name.Length > 0 && BoneRole(name) is "body" or "interior" or "panel" && !name.Contains("light", StringComparison.Ordinal)));
                })
                .Where(c => c.Maps && (c.Opaque || !SeeThroughPrograms.Contains(template.Shaders[c.Shader].NameHash)) && (c.Skinned || skinnedLayouts?.ContainsKey(template.Shaders[c.Shader].NameHash) == true)
                    && (c.Body > c.Lens || !c.Skinned && c.Opaque && c.Lens == 0))
                .Select(c => new TexturedCandidate(c.Shader, template.Shaders[c.Shader].NameHash, c.Opaque, liveDials && dashShaders.Contains(c.Shader), c.Inside, c.Body));
            texturedShader = BestTextured(candidates, isFarBody);
            if (texturedShader >= 0)
            {
                roles[Gta6VehiclePart.Textured] = texturedShader;
                int bucket = Bucket(resource, records[texturedShader]);
                notes.Add($"Textured parts: the donor's shader {texturedShader} ({template.Shaders[texturedShader].NameHash:X8}) with the model's own textures" +
                    (bucket > 0 ? $", moved from render bucket {bucket} to the opaque pass." : "."));
                if (!isFarBody && template.Shaders[texturedShader].NameHash != TexturedProgram)
                    notes.Add($"WARNING: the donor has no free shader of the game's own textured program ({TexturedProgram:X8}): textured parts can be missing at some distances. Another donor may do better.");
            }
            else
                notes.Add(("The donor has no shader drawing a colour map as it is (colour, normal and specular maps) on bone-indexed geometry: textured parts are drawn " +
                    (plainColours ? "in plain colours, one a triangle. " : "as trim. ") + LostLook(parts, IsTextured, plainColours)).TrimEnd());
        }
        if (texturedShader < 0)
            parts = [.. parts.Select(part => !IsTextured(part) ? part : !plainColours ? part with { Kind = Gta6VehiclePart.Trim, PlainOf = part.Category }
                : Gta6VehicleColours.InPlain(part, textures!) with { PlainOf = part.Category })];
        // Glowing textured parts (GTA V's emissive shaders off the lamps: badges, dials, screens, light strips) glow through
        // the textured shader's emissive map (see Gta6VehicleGlow); drawn from the colour map alone they lost their glow.
        var glowingParts = texturedShader < 0 || glow?.Bgra == null ? [] : parts.Where(p => p.Category == Gta6VehiclePart.Textured && Gta6VehicleGlow.Glows(p)).ToList();
        if (glowingParts.Count > 0)
        {
            if (TextureSlots(resource, records[texturedShader]).Any(slot => slot.Parameter == EmissiveParameter))
            {
                parts = [.. parts.Select(part => part.Category == Gta6VehiclePart.Textured ? glow!.Apply(part) : part)];
                notes.Add($"Glowing parts through shader {texturedShader}'s emissive map: {glowingParts.Count} parts, {glowingParts.Sum(p => p.Indices.Length / 3):N0} triangles " +
                    $"({string.Join(", ", glowingParts.Select(p => p.Material).Distinct())})" +
                    (glow!.Shared > 0 ? $"; {glow.Shared - glow.Unplaced} flat colours they shared with unlit faces copied to swatches of their own" : "") +
                    (glow.Unplaced > 0 ? $"; {glow.Unplaced} found no free cell in the colour map and stay unlit" : "") + ".");
                if (audit != null)
                    foreach (var part in glowingParts)
                        audit.Add($"GLOW	{part.Bone}	{part.Object}	{part.Material}	{part.Shader}	{part.Indices.Length / 3}");
            }
            else
                notes.Add($"Glowing parts ({glowingParts.Count}) drawn unlit: the textured shader {texturedShader} takes no emissive map.");
        }
        // The geometry new textured geometries are made like: the shader's, one with 16-bit bone indices first (any bone),
        // then 8-bit ones, then one without (everything moves with the body).
        int IndexWidth(Gta6GeometryWriter.Layout layout) => layout.Find(Gta6GeometryWriter.IndexSlot) switch
        {
            null => 0,
            { Format: Gta6GeometryWriter.R8Uint } or { Format: Gta6GeometryWriter.Rgba8Uint } => 1,
            _ => 2,
        };
        var texturedBase = texturedShader < 0 ? null : slotsByLod.SelectMany(l => l).Where(s => s.Template.ShaderIndex == texturedShader)
            .OrderByDescending(s => IndexWidth(s.Layout)).FirstOrDefault();
        if (texturedBase != null && IndexWidth(texturedBase.Layout) == 0
            && skinnedLayouts?.TryGetValue(template.Shaders[texturedShader].NameHash, out var skinned) == true)
        {
            texturedBase = texturedBase with { Layout = skinned, Signature = Signature(skinned) };
            notes.Add($"Textured parts: bone indices through a layout of program {template.Shaders[texturedShader].NameHash:X8} from another vehicle.");
        }

        // The see-through decals (export_vehicle.py's "decal" parts: GTA V's badges, decals and cutouts, their look and
        // alpha in the model's decal map) get GTA VI's own decal program, 412DA645, in its later pass (bucket 3). The game
        // draws it so on 256 of its vehicle bodies, always with a sheet of labels or logos on clear ground (zorrusso_hi
        // shader 16, contender_hi 13: texture 758E5F199A59E7BF, the AIRBAG and START labels, 66% of its pixels clear; 343
        // of the 365 such records whose map is in the texture databases have clear pixels, 2026-12-15). It doesn't hold its
        // depth: given every textured part it showed the cab through them and they flickered in turn (see above), but a
        // decal lying on a surface wants just that, as GTA V's own decal pass. (5A693BBE in bucket 3 is no decal program:
        // that is the live gauges, see DashTriangles.) Its geometry must carry bone indices: decals on the doors and bonnet
        // move with them. A donor without one leaves the decals out: baked into the opaque colour map they were a black
        // square around the AMG One's Mercedes star, a red smear on its bonnet vent and dotted "AMG" lettering on its
        // grille. The game's own far bodies have none (zorrusso_mid, contender_mid; the donor leaves its own labels out of
        // them), and there the decals were left out.
        // A donor without one borrows it (decalDonor, see FindDecalShader): the program's record from another vehicle,
        // copied into a shader record the donor spares (as the repeating materials' copies, below), its geometry in that
        // vehicle's layout of it (buffalo6's bodies have no 412DA645, and the police Mustang's grille decals and its livery
        // were left out, 2026-12-16; zorrusso_mid and contender_mid now draw the AMG One's and the Sierra's decals too).
        // With no record to spare (the far bodies: buffalo6 has four records, all in use), the decals are left out.
        // The liveries (Gta6VehiclePart.IsLivery) are decals too: the painted faces again, the livery baked into the decal
        // map, drawn over the paint (see LiftOverlays) and before the other decals (see Pack).
        int decalShader = -1;
        Slot? decalBase = null;
        bool decalBorrowed = false;
        var decalParts = parts.Where(part => part.Category == Gta6VehiclePart.Decal).ToList();
        string DecalParts(IEnumerable<Gta6VehiclePart> some) => string.Join(", ", some.Select(p => p.IsLivery ? $"{p.Material} (livery {p.Livery})" : p.Material).Distinct());
        // The decals drawn with decalShader (what it is, for the notes).
        void UseDecals(string shaderNote)
        {
            roles[Gta6VehiclePart.Decal] = decalShader;
            // A decal's triangles clear all over in the decal map (a sheet's unused corners) only cost the later pass.
            var map = textures!.Decals!.Value;
            int before = decalParts.Sum(part => part.Indices.Length / 3);
            var visible = new Dictionary<Gta6VehiclePart, Gta6VehiclePart>(ReferenceEqualityComparer.Instance);
            foreach (var part in decalParts)
                visible[part] = WithoutClearTriangles(part, map);
            parts = [.. parts.Select(part => visible.GetValueOrDefault(part, part)).Where(part => part.Category != Gta6VehiclePart.Decal || part.Indices.Length > 0)];
            int after = visible.Values.Sum(part => part.Indices.Length / 3);
            int clear = 0;
            for (int p = 3; p < map.Bgra.Length; p += 4)
                if (map.Bgra[p] < ClearAlpha)
                    clear++;
            notes.Add($"Decals (see-through): {decalParts.Count} parts ({DecalParts(decalParts)}) with {shaderNote} and the model's decal map ({map.Width}x{map.Height}, " +
                $"{100.0 * clear / Math.Max(1, map.Bgra.Length / 4):0}% clear); {before - after:N0} of {before:N0} triangles clear all over left out.");
            if (decalParts.Any(part => part.IsLivery))
                notes.Add($"Livery: {string.Join(", ", decalParts.Where(part => part.IsLivery).Select(part => part.Livery).Distinct())} over the paint " +
                    $"({decalParts.Where(part => part.IsLivery).Sum(part => visible[part].Indices.Length / 3):N0} triangles on " +
                    $"{string.Join(", ", decalParts.Where(part => part.IsLivery && visible[part].Indices.Length > 0).Select(part => part.Bone).Distinct())}), drawn with the decal shader.");
            if (audit != null)
                foreach (var part in decalParts)
                    audit.Add($"DECAL	{part.Bone}	{part.Object}	{part.Material}{(part.IsLivery ? $" livery {part.Livery}" : "")}	{part.Shader}	{part.Indices.Length / 3}	{visible[part].Indices.Length / 3}	" +
                        $"{decalShader}	{DecalProgram:X8}	{(decalBorrowed ? 3 : Bucket(resource, records[decalShader]))}");
        }
        void DropDecals(string why)
        {
            string lost = LostLook(parts, part => part.IsLivery, plainColours);
            if (plainColours)
                parts = Gta6VehicleColours.PaintInLiveries(parts);
            parts = [.. parts.Where(part => part.Category != Gta6VehiclePart.Decal)];
            notes.Add($"Decals (see-through): {decalParts.Count} parts ({DecalParts(decalParts)}) left out: {why}. {lost}".TrimEnd());
            if (audit != null)
                foreach (var part in decalParts)
                    audit.Add($"DECAL	{part.Bone}	{part.Object}	{part.Material}{(part.IsLivery ? $" livery {part.Livery}" : "")}	{part.Shader}	{part.Indices.Length / 3}	0	-	-	-");
        }
        bool borrowDecal = false;
        if (decalParts.Count > 0)
        {
            var decalCandidate = textures?.Decals == null ? default : Enumerable.Range(0, records.Length)
                .Where(i => i != texturedShader && template.Shaders[i].NameHash == DecalProgram && !Opaque(i) && shaderSignatures.ContainsKey(i)
                    && TextureSlots(resource, records[i]).Any(slot => slot.Parameter == DiffuseParameter))
                .Select(i => (Shader: i, Base: slotsByLod.SelectMany(l => l).Where(s => s.Template.ShaderIndex == i).OrderByDescending(s => IndexWidth(s.Layout)).First()))
                .Where(c => IndexWidth(c.Base.Layout) > 0)
                .OrderByDescending(c => Bucket(resource, records[c.Shader]) == 3).ThenByDescending(c => IndexWidth(c.Base.Layout)).FirstOrDefault();
            if (decalCandidate.Base != null)
            {
                (decalShader, decalBase) = decalCandidate;
                UseDecals($"the donor's decal shader {decalShader} ({template.Shaders[decalShader].NameHash:X8}, render bucket {Bucket(resource, records[decalShader])})");
            }
            else if (textures?.Decals == null)
                DropDecals("no decal map was baked; export again");
            else if (decalDonor == null)
                DropDecals($"the donor has no decal shader ({DecalProgram:X8}, a later pass, on bone-indexed geometry) and no vehicle has one to borrow");
            else
                borrowDecal = true;
        }

        // Where the donor's instrument cluster goes: onto the model's live dial faces, its middle on theirs and its face (along
        // its own facing, towards the driver) Lift in front of theirs, so the live gauges draw over the model's dial backing
        // and not into it. One rigid offset for every level, so the levels' clusters lie as the donor's do. The model's live
        // dial faces are then left out (a still picture of GTA V's render target). A model without such faces leaves the
        // donor's cluster out, as before: there is no knowing where its dials are.
        var dashTarget = LiveDials(parts);
        var dashTargetSet = new HashSet<Gta6VehiclePart>(dashTarget ?? [], ReferenceEqualityComparer.Instance);
        Vector3 dashOffset = Vector3.Zero;
        bool dashMoves = false;
        if (dashByLod.FirstOrDefault(d => d.Count > 0) is { } dashDetailed)
        {
            var points = new List<Vector3>();
            var facing = Vector3.Zero;
            foreach (var (slot, triangles) in dashDetailed)
            {
                var positions = slot.Template.Positions();
                var normals = slot.Template.Normals();
                foreach (int t in triangles)
                    for (int k = 0; k < 3; k++)
                    {
                        points.Add(positions[slot.Template.Indices[t + k]]);
                        if (normals != null)
                            facing += normals[slot.Template.Indices[t + k]];
                    }
            }
            static Vector3 Middle(List<Vector3> list) => (list.Aggregate(Vector3.Min) + list.Aggregate(Vector3.Max)) / 2;
            if (dashTarget == null)
                notes.Add("Instrument cluster: the model has no live dial faces (script_rt_dials, vehicle_dash_emissive); the donor's is left out.");
            else
            {
                var modelPoints = dashTarget.SelectMany(part => part.Positions).ToList();
                dashOffset = Middle(modelPoints) - Middle(points);
                if (facing.LengthSquared() > 1e-6f)
                {
                    facing = Vector3.Normalize(facing);
                    float depth = modelPoints.Average(p => Vector3.Dot(p, facing)) - points.Average(p => Vector3.Dot(p, facing));
                    dashOffset += facing * (depth - Vector3.Dot(dashOffset, facing));
                    // Then every corner at least Lift in front of the model's dial plane: the two faces lean by a few degrees
                    // more or less (the zorrusso's 3 degrees more than the AMG One's), and level on their middles the
                    // cluster's top edge would sit about a millimetre behind the model's dial backing.
                    var modelFacing = dashTarget.SelectMany(part => part.Normals).Aggregate(Vector3.Zero, (sum, n) => sum + n);
                    if (modelFacing.LengthSquared() > 1e-6f && Vector3.Dot(Vector3.Normalize(modelFacing), facing) is var lean and > 0.5f)
                    {
                        modelFacing = Vector3.Normalize(modelFacing);
                        float dialPlane = modelPoints.Average(p => Vector3.Dot(p, modelFacing));
                        float behind = points.Max(p => (dialPlane - Vector3.Dot(p + dashOffset, modelFacing)) / lean);
                        dashOffset += facing * Math.Max(0, behind + Lift);
                    }
                    else
                        dashOffset += facing * Lift;
                }
                dashMoves = dashOffset.Length() <= 0.6f;
                notes.Add(dashMoves
                    ? FormattableString.Invariant($"Instrument cluster: the donor's (shaders {string.Join(", ", dashShaders.Order())}) moved {dashOffset.Length() * 100:0.0} cm onto the model's live dials ") +
                        FormattableString.Invariant($"(x {dashOffset.X * 100:+0.0;-0.0} y {dashOffset.Y * 100:+0.0;-0.0} z {dashOffset.Z * 100:+0.0;-0.0}; {string.Join(", ", dashTarget.Select(p => $"{p.Object}/{p.Material}").Distinct())}, left out).")
                    : FormattableString.Invariant($"Instrument cluster: the model's live dials are {dashOffset.Length() * 100:0} cm from the donor's; the donor's is left out."));
                if (dashMoves && dashShaders.Contains(texturedShader))
                    notes.Add($"Instrument cluster: its shader {texturedShader} draws the textured parts (the donor has no other for them); its dials' picture on it is left out, the live gauges stay.");
            }
        }

        // Lamps and lenses: the shader the donor draws their bone with (its lamps of the opaque pass, its lenses of a later
        // one), else the role's. A body has several: the zorrusso draws its front lamps with 03B27476 (shader 5) and its tail
        // lights with 29648098 (6), its lenses with three records of 389206D1 (13 headlights, 19 front and side lamps, 14 the
        // rear); one shader for every lamp drew the headlights as tail lights (2026-12-15).
        var boneShaders = new Dictionary<int, Dictionary<int, int>>();
        foreach (var geometry in template.Model.Lods.First(l => l.Count > 0))
            foreach (int bone in VertexBones(geometry))
            {
                if (!boneShaders.TryGetValue(bone, out var counts))
                    boneShaders[bone] = counts = [];
                counts[geometry.ShaderIndex] = counts.GetValueOrDefault(geometry.ShaderIndex) + 1;
            }
        // The repeating materials' shaders (material -> a spare donor shader record made a copy of the textured shader).
        var tiledShaders = new Dictionary<string, int>();
        int PartShader(Gta6VehiclePart part, int bone)
        {
            string role = part.Category;
            if (role == Gta6VehiclePart.Tiled)
                return tiledShaders.TryGetValue(part.Material, out int tiled) ? tiled : texturedShader;
            if (role is Gta6VehiclePart.Light or Gta6VehiclePart.Lens && bone >= 0 && bone < skeleton.Bones.Count
                && IsLampName(skeleton.Bones[bone].Name.ToLowerInvariant()) && boneShaders.TryGetValue(bone, out var counts))
            {
                // (A red or amber lamp's lens: a record that tints, when the lamp has one. The Ferrari's took italirsx's clear
                // cover's, 22, over the tinted lens's, 21, for its vertices: bare mirrors, 2026-12-24.)
                bool Tinted(int s) => template.Shaders[s].NameHash == LensProgram && IsTintedLens(resource, records[s]);
                bool tinted = role == Gta6VehiclePart.Lens && Gta6VehicleLampLenses.IsColoured(skeleton.Bones[bone].Name) && counts.Keys.Any(Tinted);
                var own = BestLamp(counts.Where(c => tinted ? Tinted(c.Key) : role == Gta6VehiclePart.Light
                        ? Opaque(c.Key) && c.Key != texturedShader && c.Key != roles.GetValueOrDefault(Gta6VehiclePart.Paint, -1) && c.Key != roles.GetValueOrDefault(Gta6VehiclePart.Trim, -1)
                        : !Opaque(c.Key) && c.Key != roles.GetValueOrDefault(Gta6VehiclePart.Glass, -1))
                    .Select(c => new LampCandidate(c.Key, template.Shaders[c.Key].NameHash, c.Value)), closeLamps);
                if (own >= 0)
                    return own;
            }
            return roles.GetValueOrDefault(role, roles[Gta6VehiclePart.Trim]);
        }
        // The repeating materials (see Gta6VehicleTile): each keeps its own colour map and coordinates, drawn with a copy of the
        // textured shader made in a donor shader record that nothing else uses (none of the parts' shaders, the cluster's,
        // or one of the donor's kept wheels or running gear). The copy is the textured shader's record with parameter
        // values, layout and texture pointers of its own (see CloneShader), so it draws in the same pass with the same
        // program; its colour map is the material's, repeated. Without a spare record (or textured shader) a tiled part
        // falls back to its material's swatch of the colour map, as before.
        var tiledParts = parts.Where(part => part.Category == Gta6VehiclePart.Tiled).ToList();
        var tileIndex = new Dictionary<string, int>();
        // The donor's shader records nothing is drawn with, for the borrowed decal shader and the repeating materials.
        var spare = new Queue<int>();
        var usedPrograms = new HashSet<uint>();
        if (tiledParts.Count > 0 && textures != null || borrowDecal)
        {
            var used = new HashSet<int>(roles.Values) { texturedShader, decalShader };
            used.UnionWith(dashShaders);
            foreach (var part in parts)
                if (part.Category != Gta6VehiclePart.Tiled)
                    used.Add(PartShader(part, BoneIndex(skeleton, part.Bone)));
            foreach (var slot in slotsByLod.SelectMany(l => l))
                if (VertexBones(slot.Template).Any(b => b >= 0 && b < skeleton.Bones.Count && skeleton.Bones[b].Name.ToLowerInvariant() is var name
                    && (IsWheelBone(name) || IsRunningGear(name))))
                    used.Add(slot.Template.ShaderIndex);
            // Records of the textured shader's own program first, then of programs nothing else is drawn with: the game may
            // reach a record by its program (the paint system its paint shaders, 4AA38282), and a copy in such a record
            // should not be one it reaches.
            usedPrograms = used.Where(i => i >= 0 && i < records.Length).Select(i => template.Shaders[i].NameHash).ToHashSet();
            // (Never a record of the paint or glass program: the game sets the vehicle's colours and window state on those.)
            var avoided = new[] { Gta6VehiclePart.Paint, Gta6VehiclePart.Glass }.Where(roles.ContainsKey).Select(role => template.Shaders[roles[role]].NameHash).ToHashSet();
            spare = new Queue<int>(Enumerable.Range(0, records.Length).Where(i => !used.Contains(i) && !avoided.Contains(template.Shaders[i].NameHash))
                .OrderByDescending(i => texturedShader >= 0 && template.Shaders[i].NameHash == template.Shaders[texturedShader].NameHash)
                .ThenBy(i => usedPrograms.Contains(template.Shaders[i].NameHash)));
        }
        // The borrowed decal shader takes its spare record first (the decals and a livery want it more than a repeating
        // material its own texture: that falls back to its swatch): one of a program nothing else is drawn with, not the
        // textured program's (the copies of the textured shader want those), and never one of a program any level draws
        // paint or glass with (buffalo6_mid's coarser level paints with 476AC73A where the finer one has 4AA38282; the
        // game may find the paint's records by program). Its texture references other than the maps EmbedTextures gives it
        // (colour, normal, specular, emissive) name engine textures (2A56E284D28087E1, C9490FAC736FFB5A ...): it is
        // taken only when this body names them too, so the game has them for it.
        Gta6Resource? decalForeign = null;
        if (borrowDecal)
        {
            decalForeign = new Gta6Resource(decalDonor!.Data, decalDonor.Flags);
            var known = new HashSet<ulong>();
            foreach (long shaderRecord in records)
                foreach (var (_, slot) in TextureSlots(resource, shaderRecord))
                    if (TextureHash(resource, slot) is ulong hash)
                        known.Add(hash);
            var unknown = TextureSlots(decalForeign, decalDonor.Record)
                .Where(slot => slot.Parameter != DiffuseParameter && slot.Parameter != BumpParameter && slot.Parameter != SpecularParameter && slot.Parameter != EmissiveParameter)
                .Select(slot => TextureHash(decalForeign, slot.Slot)).OfType<ulong>().Where(hash => !known.Contains(hash)).ToList();
            var paintPrograms = Enumerable.Range(0, 4).Where(lod => template.Model.Lods[lod].Count > 0)
                .SelectMany(lod => ShaderRoles(template, null, Opaque, lod).Where(r => r.Key is Gta6VehiclePart.Paint or Gta6VehiclePart.Glass))
                .Select(r => template.Shaders[r.Value].NameHash).ToHashSet();
            int record = unknown.Count > 0 ? -1 : spare.Where(i => !paintPrograms.Contains(template.Shaders[i].NameHash))
                .OrderBy(i => texturedShader >= 0 && template.Shaders[i].NameHash == template.Shaders[texturedShader].NameHash)
                .ThenBy(i => usedPrograms.Contains(template.Shaders[i].NameHash)).DefaultIfEmpty(-1).First();
            if (record >= 0)
            {
                spare = new Queue<int>(spare.Where(r => r != record));
                decalShader = record;
                decalBorrowed = true;
                decalBase = slotsByLod.SelectMany(l => l).OrderByDescending(s => s.Template.ShaderIndex == record).First()
                    with { Layout = decalDonor.Layout, Signature = Signature(decalDonor.Layout) };
                UseDecals($"a copy of {Path.GetFileNameWithoutExtension(decalDonor.From)}'s decal shader ({DecalProgram:X8}, render bucket 3, " +
                    $"{(IndexWidth(decalDonor.Layout) == 2 ? 16 : 8)}-bit bone indices) in the donor's spare shader record {record} (was {template.Shaders[record].NameHash:X8})");
            }
            else
                DropDecals(unknown.Count > 0
                    ? $"the decal shader found ({Path.GetFileNameWithoutExtension(decalDonor.From)}'s) names textures this body doesn't ({string.Join(", ", unknown.Select(h => h.ToString("X16")))})"
                    : $"the donor has no decal shader ({DecalProgram:X8}) and no shader record to spare for a copy of one");
        }
        if (tiledParts.Count > 0 && textures != null)
        {
            for (int i = 0; i < textures.Tiles.Count; i++)
                tileIndex[textures.Tiles[i].Material] = i;
            bool clonable = texturedShader >= 0 && texturedBase != null && CanClone(resource, records[texturedShader]);
            foreach (var material in tiledParts.Select(part => part.Material).Distinct().Where(tileIndex.ContainsKey)
                .OrderBy(material => tileIndex[material]))
                if (clonable && spare.TryDequeue(out int record))
                {
                    tiledShaders[material] = record;
                    roles[$"{Gta6VehiclePart.Tiled}:{material}"] = record;
                }
            int fellBack = 0;
            parts = [.. parts.Select(part =>
            {
                if (part.Category != Gta6VehiclePart.Tiled || tiledShaders.ContainsKey(part.Material))
                    return part;
                fellBack++;
                var swatch = tileIndex.TryGetValue(part.Material, out int t) ? textures.Tiles[t].Swatch : Vector2.Zero;
                return part with { Kind = Gta6VehiclePart.Textured, TexCoords = [.. part.TexCoords.Select(_ => swatch)] };
            })];
            if (tiledShaders.Count > 0)
                notes.Add($"Repeating materials with their own textures: {string.Join(", ", tiledShaders.Select(t =>
                    $"{t.Key} (shader record {t.Value}, was {template.Shaders[t.Value].NameHash:X8}, now a copy of shader {texturedShader}; " +
                    $"{textures.Tiles[tileIndex[t.Key]].Width}x{textures.Tiles[tileIndex[t.Key]].Height} map repeated {textures.Tiles[tileIndex[t.Key]].Repeat}x{textures.Tiles[tileIndex[t.Key]].Repeat})"))}.");
            if (fellBack > 0)
                notes.Add($"Repeating materials on their colour map swatch: {fellBack} parts ({(clonable ? "no donor shader record left to spare" : "no textured shader to copy")}).");
            if (audit != null)
                foreach (var part in tiledParts)
                    audit.Add($"TILED	{part.Bone}	{part.Object}	{part.Material}	{part.Shader}	{part.Indices.Length / 3}	" +
                        $"{(tiledShaders.TryGetValue(part.Material, out int shader) ? $"{shader}	copy of {texturedShader}" : "swatch	-")}");
        }
        var tiledShaderSet = tiledShaders.Values.ToHashSet();
        var tileOfShader = tiledShaders.ToDictionary(t => t.Value, t => textures!.Tiles[tileIndex[t.Key]]);
        if (audit != null)
            foreach (var (part, bone) in parts.Zip(partBones))
                if (part.Category is Gta6VehiclePart.Light or Gta6VehiclePart.Lens)
                    audit.Add($"LAMP	{part.Bone}	{part.Object}	{part.Category}	{(bone >= 0 && bone < skeleton.Bones.Count ? skeleton.Bones[bone].Name : "?")}	{PartShader(part, bone)}	{template.Shaders[PartShader(part, bone)].NameHash:X8}	{part.Indices.Length / 3}");

        // The material ID of the model's PRIMARY paint (see PrimaryPaintMaterial): the one given (the donor's most detailed
        // body's, for every body of the port), else this body's own.
        if ((primaryMaterial ??= PrimaryPaintMaterial(templateData, templateFlags, templateKind)) != null)
            notes.Add($"Primary paint: material ID {Convert.ToHexString(primaryMaterial)} (the donor's body shell's).");
        // SECONDARY parts' material IDs, from the donor's material table (Gta6VehicleMetadata.MaterialTable). GTA V tints a
        // part tagged SECONDARY with the vehicle's second colour; GTA VI has no such colour slot in the table, only paint
        // colours, which the spawn sets, and fixed materials. With the shell's ID 00 on italirsx (the commonest of its paint
        // shader, as every SECONDARY part had), the 458 Spider's grey leather interior took the body's champagne or red
        // (2026-12-16).
        // - SECONDARY on a GTA V shader that isn't paint (vehicle_mesh, vehicle_interior2, vehicle_dash_emissive: the 458's
        //   leather_grey and carpet_grey, the V 250's leath_white, the S500's dashboard) is the cabin's trim: each piece takes
        //   the donor's own cabin material where it lies (the commonest value of the nearest donor vertices whose ID is the
        //   cabin's and whose material is fixed: italirsx's leather 2E/2F/AD-AF, 0x2DDF822E, its plastics 0x5015ED7C).
        // - SECONDARY on a paint shader (a second body colour) takes the donor's body ID whose paint colour differs from
        //   the shell's, the commonest such colour, if it has one (italirsx's black of its roof 04 and rear deck 75, its
        //   shell 00 red), else the shell's.
        byte[]? secondaryMaterial = null;
        (Gta6PedPartConverter.NearestGrid Grid, byte[][] Values)? cabinMaterials = null;
        if (materialTable != null && roles.TryGetValue(Gta6VehiclePart.Paint, out int paintRole))
        {
            uint paintProgram = template.Shaders[paintRole].NameHash;
            var donorValues = DonorValues(resource, slotsByLod.First(l => l.Count > 0).Where(s => template.Shaders[s.Template.ShaderIndex].NameHash == paintProgram), MaterialSlot);
            int Id(byte[] value) => value[^1];
            var cabin = donorValues.Where(d => materialTable.Cabin[Id(d.Value)] && !materialTable.Paint[Id(d.Value)]).ToList();
            if (cabin.Count > 0)
                cabinMaterials = (new Gta6PedPartConverter.NearestGrid([.. cabin.Select(c => c.Position)]), [.. cabin.Select(c => c.Value)]);
            if (primaryMaterial != null)
            {
                uint primaryPaint = materialTable.Materials[Id(primaryMaterial)];
                // (The commonest such colour, then its commonest value: the bodies of a donor share its table, not their IDs.)
                secondaryMaterial = donorValues.Where(d => !materialTable.Cabin[Id(d.Value)] && materialTable.Paint[Id(d.Value)] && materialTable.Materials[Id(d.Value)] != primaryPaint)
                    .GroupBy(d => materialTable.Materials[Id(d.Value)]).OrderByDescending(g => g.Count())
                    .Select(g => g.GroupBy(d => Convert.ToHexString(d.Value)).OrderByDescending(v => v.Count()).First().First().Value).FirstOrDefault() ?? primaryMaterial;
            }
            notes.Add($"SECONDARY parts: cabin trim on the donor's cabin materials ({cabin.Count:N0} donor vertices), second paint material ID " +
                $"{(secondaryMaterial != null ? Convert.ToHexString(secondaryMaterial) : "-")}{(secondaryMaterial == primaryMaterial ? " (the shell's: the donor has one paint colour)" : "")}.");
        }

        int totalVertices = 0, totalTriangles = 0;
        var keptNames = new HashSet<string>();
        Dictionary<int, string>? occupied = null;
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (int lod = 0; lod < 4; lod++)
        {
            var slots = slotsByLod[lod];
            if (slots.Count == 0)
                continue;
            // As detailed as the donor's own level, give or take: a model with many more triangles is simplified (its
            // vertices merged on a grid, finer first) to at most twice the donor's count for the level.
            int budget = Math.Max(2000, 2 * slots.Sum(slot => slot.Template.Indices.Length / 3));
            // The donor's own material IDs on its lamps and wheels, beside what ours get (VALUES).
            if (audit != null)
                foreach (var slot in slots.Where(s => s.Layout.Find(MaterialSlot) != null))
                {
                    var element = slot.Layout.Find(MaterialSlot)!.Value;
                    long vertexBuffer = resource.PointerAt(slot.Offset + 0x08);
                    var (declared, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
                    var buffer = resource.Slice(vertexBuffer, 0x48);
                    var donorData = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
                    int offset = declared.First(e => e.Slot == MaterialSlot).Offset;
                    var donorBones = VertexBones(slot.Template);
                    foreach (var group in Enumerable.Range(0, donorBones.Length).Where(v => donorBones[v] >= 0 && donorBones[v] < skeleton.Bones.Count
                        && (IsLampName(skeleton.Bones[donorBones[v]].Name.ToLowerInvariant()) || IsWheelBone(skeleton.Bones[donorBones[v]].Name.ToLowerInvariant()))).GroupBy(v => donorBones[v]))
                        audit.Add($"DONORVALUES	{lod}	{skeleton.Bones[group.Key].Name}	{slot.Template.ShaderIndex}	" + string.Join(" ", group
                            .GroupBy(v => Convert.ToHexString(donorData, offset + v * element.Stride, element.Stride)).OrderByDescending(g => g.Count()).Take(4)
                            .Select(g => $"{g.Key}x{g.Count()}")));
                }
            var baseParts = parts;
            // A level far simpler than the model (the far body, the mid body's second level) leaves out the vehicle's inside:
            // it can't be seen from far, and kept it took most of the triangles the level has room for. What of it does show
            // from outside (an open boat's deck) stays, see Gta6VehicleFarBody.
            if (modelTriangles > 4 * budget)
            {
                var inside = parts.Where(IsInsidePart).ToList();
                if (inside.Count > 0)
                {
                    var shown = Gta6VehicleFarBody.SeenInside(parts, inside.ToHashSet());
                    baseParts = [.. parts.Where(part => !IsInsidePart(part)), .. shown];
                    if (shown.Count > 0)
                        notes.Add($"LOD {lod}: the vehicle is open: {shown.Sum(p => p.Indices.Length / 3):N0} triangles of its inside show from outside and stay.");
                    notes.Add($"LOD {lod}: the inside left out ({inside.Count} parts, {inside.Sum(p => p.Indices.Length / 3):N0} triangles: " +
                        $"{string.Join(", ", inside.Select(p => p.Object).Distinct())}).");
                }
            }
            // A level of a small share of the model's triangles draws only what shows from outside (see Gta6VehicleFarBody).
            if (modelTriangles > 10 * budget)
            {
                int whole = baseParts.Sum(part => part.Indices.Length / 3);
                baseParts = Gta6VehicleFarBody.OnlySeen([.. baseParts]);
                notes.Add($"LOD {lod}: {whole - baseParts.Sum(part => part.Indices.Length / 3):N0} of {whole:N0} triangles never show from outside and are left out.");
            }
            // Nor glass and lamps right behind its panels, on any level well below the model's triangles.
            if (modelTriangles > 2 * budget)
            {
                int whole = baseParts.Sum(part => part.Indices.Length / 3);
                baseParts = Gta6VehicleFarBody.WithoutCovered([.. baseParts]);
                if (whole - baseParts.Sum(part => part.Indices.Length / 3) is > 0 and var hidden)
                    notes.Add($"LOD {lod}: {hidden:N0} triangles of glass and lamps behind panels never show from outside and are left out.");
            }
            // The donor's instrument cluster where the level has one (not on the textured parts' shader, whose maps are the
            // model's now), and then not the model's live dial faces it replaces. Not where the level leaves the model's
            // inside out: there (the zorrusso_mid's second level, with the AMG One) its gauges hung in an empty cab.
            var dashKept = dashMoves && baseParts.Any(dashTargetSet.Contains) ? dashByLod[lod].Where(d => d.Key.Template.ShaderIndex != texturedShader).ToList() : [];
            if (dashKept.Count > 0)
                baseParts = [.. baseParts.Where(part => !dashTargetSet.Contains(part))];
            // Over the level's budget, every part reduced by the same share with Gta6MeshDecimator, which collapses onto existing
            // vertices: each kept vertex stays exactly on the model's surface. A 5 mm grid weld before it (kept from the first
            // ports) moved vertices off curved panels and merged the outer and inner skins of thin panels: half the AMG One's
            // door and rear fender paint sat 0.5-6 mm off its surface, and its paint looked crumpled in game (2026-12-15).
            // Parts that sample the model's own maps (textured, tiled, decals) keep their layout's seams (see Decimate).
            var levelParts = baseParts;
            int baseTriangles = baseParts.Sum(part => part.Indices.Length / 3);
            if (baseTriangles > budget)
            {
                double share = (double)budget / baseTriangles;
                levelParts = Gta6VehicleFarBody.SimplifyLevel(baseParts, budget, part => part.Category is Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled or Gta6VehiclePart.Decal, out string? limit);
                if (limit != null)
                    notes.Add($"LOD {lod}: {limit}");
                notes.Add($"LOD {lod}: simplified from {baseTriangles:N0} to {levelParts.Sum(part => part.Indices.Length / 3):N0} triangles (the donor's has {budget / 2:N0}).");
                float glassBefore = Gta6VehicleFarBody.ShareSeen(baseParts, Gta6VehicleFarBody.IsGlassOrLamp), glassAfter = Gta6VehicleFarBody.ShareSeen(levelParts, Gta6VehicleFarBody.IsGlassOrLamp);
                notes.Add(FormattableString.Invariant($"{(glassAfter > glassBefore + GlassThrough ? $"{Gta6VehicleSelfCheck.Warning}: " : "")}LOD {lod}: glass and lamps are {glassAfter:P1} of what shows from outside, {glassBefore:P1} before it was simplified."));
                levelParts = PaintUnderLiveries(baseParts, levelParts, out int shared);
                if (shared > 0)
                    notes.Add($"LOD {lod}: {shared} painted parts simplified as the livery over them is.");
                // Any other livery is simplified apart from the paint under it, its corners on other places of the surface, and
                // the paint came through it by up to 9 mm at buffalo6_mid's coarser level (5% of the paint's vertices; 0.3% at
                // its finer one, 2026-12-16): it is lifted further the more the level is simplified (two Lifts for each
                // halving, at most six: 1 mm more at that finer level, 8 mm at the coarser, where 2% still came through
                // with half that). The coarser levels are only seen from afar.
                float liveryLift = Lift * MathF.Min(6, MathF.Max(0, -2 * MathF.Log2((float)share)));
                if (liveryLift > 0 && levelParts.Any(part => part.IsLivery))
                {
                    levelParts = [.. levelParts.Select(part => !part.IsLivery ? part : part with
                    {
                        Positions = [.. part.Positions.Select((p, v) => part.Normals[v].LengthSquared() > 0 ? p + Vector3.Normalize(part.Normals[v]) * liveryLift : p)],
                    })];
                    notes.Add(FormattableString.Invariant($"LOD {lod}: the livery lifted {liveryLift * 1000:0.0} mm more off the simplified paint."));
                }
            }
            if (tiledShaders.Count > 0)
            {
                int over = 0;
                levelParts = [.. levelParts.Select(part => part.Category == Gta6VehiclePart.Tiled ? Gta6VehicleTile.Wrap(part, ref over) : part)];
                if (over > 0)
                    notes.Add($"LOD {lod}: {over:N0} triangles of repeating materials reach past 4 repeats of their texture (clamped there).");
            }
            if (plainColours && levelParts.Any(part => part.Plain != Gta6PlainColours.None))
            {
                levelParts = colours!.Split(levelParts, baseParts, textures!, budget / 2);
                notes.Add($"LOD {lod}: {levelParts.Where(part => part.ColourId >= 0).Sum(part => part.Indices.Length / 3):N0} triangles in " +
                    $"{levelParts.Where(part => part.ColourId >= 0).Select(part => part.ColourId).Distinct().Count()} plain colours.");
            }
            // Research (OPENSIX_TWOSIDED=on, 2026-12-15): single-skinned pieces drawn from both sides, after the level is
            // simplified (back-to-back faces would hide every open edge from the decimator). Far levels only within budget.
            // Off: it closed the Sierra's wells, but the textured and trim programs draw both sides already, and their copies
            // fought the originals for depth (its chrome rear bumper drew black, its grille flickered); the wells' liners
            // stay. If it returns: paint only, the copies set a little in along the normal.
            if (Environment.GetEnvironmentVariable("OPENSIX_TWOSIDED") == "on")
            {
                var doubled = levelParts.Select(DoubleSided).ToList();
                int before = levelParts.Sum(part => part.Indices.Length / 3), after = doubled.Sum(part => part.Indices.Length / 3);
                if (lod == 0 || after <= budget)
                {
                    levelParts = doubled;
                    notes.Add($"LOD {lod}: {after - before:N0} triangles added to draw single-skinned paint and trim from both sides ({before:N0} to {after:N0}).");
                }
                else
                    notes.Add($"LOD {lod}: not drawn from both sides ({after:N0} triangles would pass the level's {budget:N0}).");
            }
            // Each lamp's box, the model's (its light parts on the bone) and the donor's (its geometry on the bone at this
            // level): a lamp vertex takes its material ID from the donor vertex at the same place within the donor's lamp. Taken
            // as they lie, the model's lamp (in front of or around the donor's) found only the donor's outer lens: the Contender's
            // headlights are lens 0B, reflector 17 and bulb 07, the Sierra's came out all lens (2026-12-15).
            var modelLamps = levelParts.Where(part => part.Category == Gta6VehiclePart.Light && part.Positions.Length > 0)
                .GroupBy(part => BoneIndex(skeleton, part.Bone)).ToDictionary(g => g.Key, g => BoxOf(g.SelectMany(part => part.Positions)));
            var donorLamps = new Dictionary<int, (Vector3 Low, Vector3 High)>();
            foreach (var slot in slots)
            {
                var slotPositions = slot.Template.Positions();
                var slotBones = VertexBones(slot.Template);
                for (int v = 0; v < slotPositions.Length && v < slotBones.Length; v++)
                    if (modelLamps.ContainsKey(slotBones[v]))
                        donorLamps[slotBones[v]] = donorLamps.TryGetValue(slotBones[v], out var box)
                            ? (Vector3.Min(box.Low, slotPositions[v]), Vector3.Max(box.High, slotPositions[v])) : (slotPositions[v], slotPositions[v]);
            }
            Vector3 InDonorLamp(Vector3 p, int bone)
            {
                if (!modelLamps.TryGetValue(bone, out var mine) || !donorLamps.TryGetValue(bone, out var theirs))
                    return p;
                var size = Vector3.Max(mine.High - mine.Low, new Vector3(1e-4f));
                return theirs.Low + (p - mine.Low) / size * (theirs.High - theirs.Low);
            }
            Lap($"LOD {lod}: simplified, doubled, lamps");
            // A level drawn with shaders of its own (the mid body's coarser level: program 476AC73A where the finer one has
            // 4AA38282) has no geometry of the shaders found for each kind on the most detailed level: each kind takes the
            // level's own shader for it. Without, the S500's paint at pmp700_mid's coarser level took the first free geometry,
            // the lamps' (shader 29), and every vertex the lamps' lens ID 0B (2026-12-16).
            var levelShaders = slots.Select(s => s.Template.ShaderIndex).ToHashSet();
            var levelRoles = roles.Where(r => r.Key is Gta6VehiclePart.Paint or Gta6VehiclePart.Glass or Gta6VehiclePart.Trim or Gta6VehiclePart.Light or Gta6VehiclePart.Lens)
                .Any(r => !levelShaders.Contains(r.Value))
                // (Never a record the port made something else of: zorrusso_mid's lamps went to shader 6, the carbon tile's.)
                ? ShaderRoles(template, null, Opaque, lod, s => s != texturedShader && s != decalShader && !tiledShaderSet.Contains(s)) : roles;
            var movedRoles = new SortedSet<string>();
            int LevelShader(string role, int shader)
            {
                if (levelShaders.Contains(shader) || !levelRoles.TryGetValue(role, out int own) || !levelShaders.Contains(own))
                    return shader;
                movedRoles.Add($"{role} {shader} -> {own}");
                return own;
            }
            // A helicopter's breakable parts in the model that draws them, with that model's own shaders (2026-12-16). polmav_hi's
            // three models each name bones in their masks (+28): model 0 its doors, model 1 exactly its breakable parts (tail
            // boom, stabilisers, skids, frag pieces, slow blades), model 2 its chassis, body and interior. The AS350's tail boom,
            // fin, tail rotor and skids, in model 2's geometry (right palette, bounds and counts), were never drawn, the fin
            // popping in now and then; in a model-1 geometry rewritten to the textured shader nothing at all was drawn. In
            // model 1's own paint geometry they drew whole and steady. So a part on a bone (or under one) that only one model
            // names goes into a geometry of that model in one of its own shaders: paint for the model's paint (PRIMARY or
            // SECONDARY), trim for the rest, losing its own colour map. (A vehicle_paint3 part with a colour map of its own is
            // the mod's fixed colour, not the spawn's: as paint the AS350's tail and skids came out blue under a black cabin.)
            // Doors drew from the body's model and stay with the rest.
            // (Not a plane's: lazer_hi's and mammatus_hi's masks name the wings, ailerons, elevators, tail and rudders (and
            // mammatus's gear and propeller) in the body's model 1 along with the body; their other models name only lamps or
            // doors (model 0) and lazer's weapon pylons or mammatus's engine (model 2), 2026-12-16.)
            var breakable = new Dictionary<int, long>();
            // (A plane's too: lazer_hi draws its wings (wing_l_mesh, wing_r_mesh) in its model 1 alone; the F-22's, in model
            // 2's textured geometry, were not drawn, its right wing missing in flight, 2026-12-16.)
            // (Decided once, on the close body: lazer_mid names the wings in two models, and they would sit in another part than
            // the close body's, see SortIntoParts.)
            if (breakableParts != null)
            {
                for (int b = 0; b < skeleton.Bones.Count; b++)
                    if (breakableParts.TryGetValue(skeleton.Bones[b].Name, out int part) && part < lodModels[lod].Length)
                        breakable[b] = lodModels[lod][part];
            }
            else if ((helicopter || plane) && lodModels[lod].Length > 1)
            {
                var named = new Dictionary<int, List<long>>();
                // (Not the body's own model, the one holding the donor's textured geometry: polmav_hi's model 2, whose mask
                // names its interior, drew the AS350's seats and cabin.)
                var bodyModels = slots.Where(s => s.Template.ShaderIndex == texturedShader).Select(s => s.Model).ToHashSet();
                foreach (long model in lodModels[lod])
                {
                    long maskAt = resource.PointerAt(model + 0x28);
                    if (maskAt < 0 || resource.U16(model + 0x14) != skeleton.Bones.Count)
                        continue;
                    for (int b = 0; b < skeleton.Bones.Count; b++)
                        if ((resource.U8(maskAt + b / 8) & (1 << (b % 8))) != 0)
                            (named.TryGetValue(b, out var list) ? list : named[b] = []).Add(model);
                }
                for (int b = 0; b < skeleton.Bones.Count; b++)
                    for (int a = b; a >= 0; a = skeleton.Bones[a].Parent)
                        if (named.TryGetValue(a, out var models))
                        {
                            // (Nor the body's own bones: lazer names bodyshell in its model 1 alone, but the F-22's fuselage
                            // drew whole from model 2's textured geometry, and keeps its textures there.)
                            if (models.Count == 1 && !IsDoorBone(skeleton, b) && !bodyModels.Contains(models[0])
                                && !skeleton.Bones[a].Name.Equals("bodyshell", StringComparison.OrdinalIgnoreCase) && !skeleton.Bones[a].Name.Equals("chassis", StringComparison.OrdinalIgnoreCase))
                                breakable[b] = models[0];
                            break;
                        }
            }
            if (lodModels[lod].Length > 1)
                breakableParts ??= breakable.GroupBy(b => skeleton.Bones[b.Key].Name).ToDictionary(g => g.Key, g => Array.IndexOf(lodModels[lod], g.First().Value));
            long BreakableModel(int bone) => breakable.TryGetValue(bone, out long m) ? m : -1;
            var fixedTrim = new SortedSet<string>();
            var byRole = levelParts.Where(part => part.Indices.Length > 0).Select(part => (part, bone: BoneIndex(skeleton, part.Bone)))
                .Select(x => BreakableModel(x.bone) >= 0 && x.part.Category is Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled or Gta6VehiclePart.Trim or Gta6VehiclePart.Paint
                    ? (part: x.part with { Kind = x.part.Category == Gta6VehiclePart.Paint ? Gta6VehiclePart.Paint : Gta6VehiclePart.Trim }, x.bone) : x)
                .GroupBy(x => (x.part.Category, Shader: LevelShader(x.part.Category, PartShader(x.part, x.bone))))
                .ToDictionary(g => g.Key, g => (List<List<Piece>>)[.. g.SelectMany(x => Pieces(x.part, x.bone))
                    .GroupBy(piece => (BreakableModel(piece.Bone), lodModels[lod].Length > 1 ? piece.PlainOf : null)).SelectMany(Pack)]);
            if (movedRoles.Count > 0)
                notes.Add($"LOD {lod}: the level draws with shaders of its own; parts take its shader for their kind ({string.Join(", ", movedRoles)}).");
            // The donor's own wheels where the level draws them (the far body), and its running gear where the model has none.
            // Which donor gear the model covers is decided once, on the most detailed level with the whole model, and holds
            // for every level: decided per level, the mid's coarser second level kept hubs its first left out, and they
            // popped in at the switch, through the model's own uprights (sierra25, 2026-12-15).
            if (occupied == null)
            {
                occupied = OccupiedGear(slotsByLod.First(l => l.Count > 0), [.. parts]);
                if (occupied.Count > 0)
                    notes.Add($"The donor's running gear left out where the model has its own: {string.Join(", ", occupied.Select(o => $"{skeleton.Bones[o.Key].Name} ({o.Value})"))}.");
            }
            var covered = occupied;
            Lap($"LOD {lod}: roles packed");
            // (Not a plane's running gear: its struts and links are its own legs', which the model brings, and its brakes are
            // the cockpit's pedals; lazer's strut meshes stood beside the F-22's legs, 2026-12-16.)
            var keptPieces = DonorPieces(slots, skeleton, bone => IsWheelBone(skeleton.Bones[bone].Name.ToLowerInvariant())
                || !plane && IsKeptGear(skeleton, bone) && !covered.ContainsKey(bone));
            // They go with their bones: bus2's brake pedal, left at the donor's place when its bone went 2.33 m back with the C2
            // bus's driver, swung about that bone and floated beside the front bumper (2026-12-24).
            foreach (var shader in keptPieces.Keys.ToList())
                keptPieces[shader] = [.. keptPieces[shader].Select(piece => BoneShift(piece.Bone) is var shift && shift == Vector3.Zero ? piece
                    : piece with { Positions = [.. piece.Positions.Select(p => p + shift)] })];
            if (lod == 0)
                foreach (var piece in keptPieces.Values.SelectMany(p => p))
                    keptNames.Add(skeleton.Bones[piece.Bone].Name);
            // A kept sheet (an arch liner) loses the triangles that stick out of the model's skin: the donor's arch isn't the
            // model's, and a liner poking through a fender, or lying on it, would show. A vertex sticks out when nothing of
            // the model lies beyond it, outward from the vehicle's middle.
            // A liner is left out whole where the port made a wheel well of its own (both drawn, the trimmed donor liner's
            // jagged edge showed through the S500's front left well as a sawtooth, 2026-12-15), and where trimming would take
            // more than a tenth of it (what is left of it no longer lines the arch).
            int trimmed = 0, dropped = 0;
            foreach (var shader in keptPieces.Keys.ToList())
                keptPieces[shader] = [.. keptPieces[shader].Select(piece =>
                {
                    if (!skeleton.Bones[piece.Bone].Name.Contains("liner", StringComparison.OrdinalIgnoreCase))
                        return piece;
                    var middle = piece.Positions.Aggregate(Vector3.Zero, (sum, p) => sum + p) / Math.Max(1, piece.Positions.Length);
                    var outside = piece.Positions.Select(OutsideModel).ToArray();
                    var keep = Enumerable.Range(0, piece.Indices.Length / 3).Where(t => !outside[piece.Indices[t * 3]] && !outside[piece.Indices[t * 3 + 1]] && !outside[piece.Indices[t * 3 + 2]]).ToList();
                    if (wellMiddles.Any(w => Vector3.Distance(w, middle) < 0.8f) || keep.Count < piece.Indices.Length / 3 * 0.9)
                    {
                        dropped += piece.Indices.Length / 3;
                        return piece with { Indices = [] };
                    }
                    trimmed += piece.Indices.Length / 3 - keep.Count;
                    return piece with { Indices = [.. keep.SelectMany(t => new[] { piece.Indices[t * 3], piece.Indices[t * 3 + 1], piece.Indices[t * 3 + 2] })] };
                }).Where(piece => piece.Indices.Length > 0)];
            if (trimmed > 0)
                notes.Add($"LOD {lod}: {trimmed:N0} triangles of the donor's arch liners left out (outside the model's skin).");
            if (dropped > 0)
                notes.Add($"LOD {lod}: the donor's arch liners where the port made its own wells or would trim more than a tenth left out ({dropped:N0} triangles).");
            foreach (var (keptShader, pieces) in keptPieces)
                byRole[(Kept, keptShader)] = Pack(pieces);
            if (keptPieces.Count > 0)
            {
                var keptBones = keptPieces.Values.SelectMany(p => p).GroupBy(piece => skeleton.Bones[piece.Bone].Name).ToList();
                notes.Add($"LOD {lod}: the donor's own wheels and running gear kept ({keptPieces.Values.Sum(p => p.Sum(piece => piece.Indices.Length / 3)):N0} triangles on " +
                    $"{keptBones.Count} bones: {string.Join(", ", keptBones.Select(g => g.Key))}).");
            }

            var free = new List<Slot>(slots);
            var filled = new List<(Slot Slot, List<Piece> Pieces, int Shader)>();
            int shell = BoneIndex(skeleton, "bodyshell");
            // The instrument cluster in its own geometries (of its own layout, often without bone indices, which no part
            // could take): nothing else is put there.
            foreach (var (slot, triangles) in dashKept)
            {
                free.Remove(slot);
                filled.Add((slot, DashPieces(slot, triangles, dashOffset), slot.Template.ShaderIndex));
                if (lod == 0)
                    foreach (int bone in triangles.Select(t => VertexBones(slot.Template)[slot.Template.Indices[t]]).Distinct())
                        keptNames.Add(bone >= 0 && bone < skeleton.Bones.Count ? skeleton.Bones[bone].Name : $"unskinned:g{slots.IndexOf(slot)}");
            }
            if (audit != null)
                foreach (var (slot, triangles) in dashByLod[lod])
                    audit.Add(FormattableString.Invariant($"DASH	{lod}	{Array.IndexOf(lodModels[lod], slot.Model)}.{slot.InModel}	g{slots.IndexOf(slot)}	{slot.Template.ShaderIndex}	{template.Shaders[slot.Template.ShaderIndex].NameHash:X8}	") +
                        FormattableString.Invariant($"{Bucket(resource, records[slot.Template.ShaderIndex])}	{triangles.Count}	{(dashKept.Any(d => d.Key == slot) ? Kept : slot.Template.ShaderIndex == texturedShader ? "textured" : "-")}	{dashOffset.X:0.000}	{dashOffset.Y:0.000}	{dashOffset.Z:0.000}"));
            if (dashKept.Count > 0)
                notes.Add($"LOD {lod}: the donor's instrument cluster kept ({dashKept.Sum(d => d.Value.Count):N0} triangles of shaders {string.Join(", ", dashKept.Select(d => d.Key.Template.ShaderIndex))}).");
            // Window glass first, then paint, the model's textures, lamps and lenses, trim last: each takes its own shader's
            // geometries before another kind can. Grouped by lamp shader, the far body's lenses on bones past 255 took the
            // windows' geometry (of the same layout), and the windows went opaque (2026-12-15).
            static int Order(string role) => role switch
            {
                Gta6VehiclePart.Glass => 0, Gta6VehiclePart.Paint => 1, Gta6VehiclePart.Textured => 2, Gta6VehiclePart.Decal => 3,
                Gta6VehiclePart.Light => 4, Gta6VehiclePart.Lens => 5, Kept => 6, Gta6VehiclePart.Trim => 9, Gta6VehiclePart.Tiled => 10, _ => 8,
            };
            // First every group takes the donor's geometries of its own shader; only what is left over goes by layout (below).
            // Taking the first geometry of a fitting layout, the far body's windscreen took its paint geometry, its paint the
            // lenses', and its lenses were left the windows' shader (2026-12-15).
            var placed = new HashSet<List<Piece>>();
            foreach (var ((role, shader), bins) in byRole.OrderBy(r => Order(r.Key.Category)))
                if (role is not (Gta6VehiclePart.Textured or Gta6VehiclePart.Decal or Gta6VehiclePart.Tiled))
                    foreach (var bin in bins)
                        if (BreakableModel(bin[0].Bone) is var home && free.FirstOrDefault(s => s.Template.ShaderIndex == shader && Fits(s.Layout, bin.Max(piece => piece.Bone))
                            && (home < 0 || s.Model == home)) is { } own)
                        {
                            free.Remove(own);
                            filled.Add((own, bin, shader));
                            placed.Add(bin);
                        }
            // (A breakable model's geometries left over take nothing else: rewritten to another shader they aren't drawn.)
            var reserved = free.Where(s => breakable.ContainsValue(s.Model)).ToList();
            free.RemoveAll(reserved.Contains);
            foreach (var ((role, shader), bins) in byRole.OrderBy(r => Order(r.Key.Category)))
            {
                uint program = template.Shaders[shader].NameHash;
                foreach (var packed in bins.Where(bin => !placed.Contains(bin)))
                {
                    var bin = packed;
                    int Size(List<Piece> pieces) => pieces.Sum(piece => piece.Positions.Length);
                    int Triangles(List<Piece> pieces) => pieces.Sum(piece => piece.Indices.Length / 3);
                    // The model's own textures need their shader: a free geometry of it, else any free geometry rewritten in
                    // that shader's vertex layout (a geometry's declaration and stream header describe its layout; the
                    // shader reads its inputs through them). So do the decals, with theirs.
                    if ((role is Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled ? texturedBase : role == Gta6VehiclePart.Decal ? decalBase : null) is { } roleBase)
                    {
                        if (!Fits(roleBase.Layout, bin.Max(piece => piece.Bone)))
                            bin = [.. bin.Select(piece => piece.Bone > 255 ? piece with { Bone = shell } : piece)];
                        // (The borrowed decal shader never takes its record's own geometries, nor any of a record without
                        // texture slots: those were another program's, BD71BDBF's on buffalo6_hi, a skinned geometry with no
                        // maps at all, which need not be drawn as a surface; the police Mustang's livery went there, and
                        // only its part in another geometry showed, 2026-12-16.)
                        bool borrowed = role == Gta6VehiclePart.Decal && decalBorrowed;
                        bool Plain(Slot s) => !borrowed || s.Template.ShaderIndex != shader && TextureSlots(resource, records[s.Template.ShaderIndex]).Count > 0;
                        var own = (borrowed ? null : free.FirstOrDefault(s => s.Template.ShaderIndex == shader))
                            ?? free.Where(s => s.Template.Indices.Length > 3 && Plain(s)).OrderByDescending(s => s.Template.VertexCount).FirstOrDefault()
                            ?? free.FirstOrDefault(Plain) ?? free.FirstOrDefault();
                        // A repeating material with no geometry left (it goes last): its material's swatch, in a textured
                        // geometry with room.
                        if (own == null && role == Gta6VehiclePart.Tiled && tileOfShader.TryGetValue(shader, out var tile))
                        {
                            var swatched = bin.Select(piece => piece with { TexCoords = [.. piece.TexCoords.Select(_ => tile.Swatch)] }).ToList();
                            int room = filled.FindIndex(f => f.Shader == texturedShader && Size(f.Pieces) + Size(swatched) <= MaxVertices
                                && Triangles(f.Pieces) + Triangles(swatched) <= MaxTriangles);
                            if (room >= 0)
                            {
                                filled[room] = (filled[room].Slot, [.. filled[room].Pieces, .. swatched], texturedShader);
                                notes.Add($"LOD {lod}: {Size(bin):N0} vertices of {tile.Material} on its swatch (no geometry left for its own texture).");
                                continue;
                            }
                        }
                        if (own == null)
                        {
                            notes.Add($"LOD {lod}: {Size(bin):N0} vertices of {role} parts left out (no geometry left).");
                            continue;
                        }
                        free.Remove(own);
                        // (The shader's own geometry too, when its layout has narrower bone indices than the one found: the
                        // donor draws the program only without them, which is why one is borrowed, and kept as it was, part of
                        // the Sierra's rear bumper face and anything else in it lost its bones, 2026-12-15.)
                        // (Always the borrowed decal shader's layout: its record's own geometry was another program's.)
                        // (And always the textured layout for a repeating material: its shader is a copy in a spare record, whose own
                        // geometries were another program's. The Ferrari's seat belts went into italirsx_mid's BD71BDBF geometry without
                        // the inputs the textured program reads, 2026-12-24.)
                        if (own.Template.ShaderIndex != shader || IndexWidth(own.Layout) < IndexWidth(roleBase.Layout) || role == Gta6VehiclePart.Decal && decalBorrowed
                            || role == Gta6VehiclePart.Tiled)
                            own = own with { Layout = roleBase.Layout, Signature = roleBase.Signature };
                        filled.Add((own, bin, shader));
                        continue;
                    }
                    // In order: a free geometry the shader is used with (its own first), or of the same program (keeping its
                    // own shader: its own colours and textures); one of this kind already filled, with room; any free
                    // geometry (its own shader); any filled one with room. Bones past 255 move with the body where only
                    // 8-bit blend indices are left. Solid parts never take a shader of a later pass (see-through), and none
                    // takes the textured parts' shader (it samples the model's colour map with their coordinates).
                    // Lamps are solid too (every GTA VI lamp shader is of the opaque pass; merged into the far body's window
                    // geometry, lamps on bones past 255 drew see-through, 2026-12-15), and windows and lenses never take an
                    // opaque shader (they would draw as solid body).
                    bool solid = role is not (Gta6VehiclePart.Glass or Gta6VehiclePart.Lens);
                    bool Allowed(int other) => (solid ? Opaque(other) : !Opaque(other)) && other != texturedShader && other != decalShader && !tiledShaderSet.Contains(other);
                    (Slot? Slot, int Shader, int Merge) Pick(List<Piece> pieces, bool anyShader)
                    {
                        int top = pieces.Max(piece => piece.Bone);
                        var fitting = free.Where(s => Fits(s.Layout, top)).ToList();
                        if ((fitting.FirstOrDefault(s => s.Template.ShaderIndex == shader)
                             ?? fitting.FirstOrDefault(s => shaderSignatures[shader].Contains(s.Signature))) is { } own)
                            return (own, shader, -1);
                        // (Paint keeps its own shader record there, and with it the paint's values: the record's maps and
                        // the material IDs of its geometries. In another record's geometry of the program it took that
                        // record's: the S500's bonnet, boot, rear bumper top and the front of its roof, more paint than
                        // pmp700_hi's paint geometry holds, went to shader 7's (seats, door cards, dashboard), every
                        // vertex with its commonest material ID, 39 (the cabin's trim, not a body panel's: pmp700 gives
                        // its shell 00, bonnet 01, front bumper 02, rear bumper 03, roof 04, boot 05, doors 3B-40), and
                        // spawned with Upgrade they drew white or silver on a red or black car, 2026-12-16.)
                        if (fitting.FirstOrDefault(s => template.Shaders[s.Template.ShaderIndex].NameHash == program && Allowed(s.Template.ShaderIndex)) is { } same)
                            return (same, role == Gta6VehiclePart.Paint ? shader : same.Template.ShaderIndex, -1);
                        int merge = filled.FindIndex(f => f.Shader == shader && Fits(f.Slot.Layout, top) && Size(f.Pieces) + Size(pieces) <= MaxVertices && Triangles(f.Pieces) + Triangles(pieces) <= MaxTriangles);
                        if (merge >= 0 || !anyShader)
                            return (null, shader, merge);
                        if (fitting.FirstOrDefault(s => Allowed(s.Template.ShaderIndex)) is { } any)
                            return (any, any.Template.ShaderIndex, -1);
                        return (null, shader, filled.FindIndex(f => Allowed(f.Shader) && Fits(f.Slot.Layout, top) && Size(f.Pieces) + Size(pieces) <= MaxVertices && Triangles(f.Pieces) + Triangles(pieces) <= MaxTriangles));
                    }
                    var pick = Pick(bin, anyShader: false);
                    if (pick.Slot == null && pick.Merge < 0 && bin.Any(piece => piece.Bone > 255))
                    {
                        bin = [.. bin.Select(piece => piece.Bone > 255 ? piece with { Bone = shell } : piece)];
                        notes.Add($"LOD {lod}: {role} parts on bones past 255 move with the body (the {role} geometries have 8-bit blend indices).");
                        pick = Pick(bin, anyShader: false);
                    }
                    if (pick.Slot == null && pick.Merge < 0)
                        pick = Pick(bin, anyShader: true);
                    if (role == Gta6VehiclePart.Textured && pick.Shader != shader)
                        notes.Add($"LOD {lod}: {bin.Sum(piece => piece.Positions.Length):N0} vertices of textured parts without the model's textures (too few geometries of its layout).");
                    if (pick.Slot != null)
                    {
                        if (pick.Shader != shader)
                            notes.Add($"LOD {lod}: some {role} parts are drawn with the donor's shader {pick.Shader} (its own for {role}: {shader}).");
                        free.Remove(pick.Slot);
                        filled.Add((pick.Slot, bin, pick.Shader));
                    }
                    else if (pick.Merge >= 0)
                        filled[pick.Merge] = (filled[pick.Merge].Slot, [.. filled[pick.Merge].Pieces, .. bin], filled[pick.Merge].Shader);
                    else
                        notes.Add($"LOD {lod}: {Size(bin):N0} vertices of {role} parts left out (the level has too few geometries).");
                }
            }
            // The model a geometry goes to: that of its role (see HomePart); an aircraft's breakable parts to theirs, also those
            // that found no room in its own geometries, where it draws their shader (the 747's wings are more than one geometry
            // holds, and what overflowed differed between the levels, 2026-12-23). The close body decides for all (see RoleHomes).
            long HomeOf(List<Piece> pieces) => pieces.Select(piece => BreakableModel(piece.Bone)).Distinct().ToList() is [var one] ? one : -1;
            int BreakableHome(Slot slot, List<Piece> pieces, int shader) => breakable.ContainsValue(slot.Model) ? Array.IndexOf(lodModels[lod], slot.Model)
                : HomeOf(pieces) is >= 0 and var home && filled.Any(f => f.Slot.Model == home && f.Shader == shader && f.Pieces.Any(piece => piece.Role != Empty))
                    ? Array.IndexOf(lodModels[lod], home) : -1;
            // (Surfaces in plain colours for want of a shader go where the close body has them textured: together in the first
            // model, the yacht's middle body left the others empty, 2026-12-23.)
            static string RoleOf(List<Piece> pieces) => pieces.GroupBy(piece => piece.PlainOf ?? piece.Role).MaxBy(g => g.Sum(piece => piece.Indices.Length))!.Key;
            bool decides = roleParts == null && lodModels[lod].Length > 1;
            if (decides)
                roleParts = RoleHomes(filled.Where(f => BreakableHome(f.Slot, f.Pieces, f.Shader) < 0).GroupBy(f => RoleOf(f.Pieces))
                        .ToDictionary(g => g.Key, g => g.Sum(f => f.Pieces.Sum(p => p.Indices.Length / 3))),
                    lodModels[lod].Length, breakable.Values.Select(m => Array.IndexOf(lodModels[lod], m)).ToHashSet(),
                    Math.Max(0, Array.IndexOf(lodModels[lod], slots.FirstOrDefault(s => s.Template.ShaderIndex == texturedShader)?.Model ?? -1)));
            int HomeModel(Slot slot, List<Piece> pieces, int shader) => BreakableHome(slot, pieces, shader) is >= 0 and var part ? part
                : roleParts?.GetValueOrDefault(RoleOf(pieces)) is { } home && home < lodModels[lod].Length ? home : 0;
            // The smallest geometries of one shader record together, while a model has as many as the game's fullest.
            bool Joins(Slot slot) => !breakable.ContainsValue(slot.Model) && !dashKept.Any(d => d.Key.Offset == slot.Offset);
            for (int part = 0; lodModels[lod].Length > 1 && part < lodModels[lod].Length; part++)
                while (filled.Count(f => HomeModel(f.Slot, f.Pieces, f.Shader) == part) >= StockGeometries)
                {
                    var pair = Smallest([.. filled.Select(f => (Joins(f.Slot) && HomeModel(f.Slot, f.Pieces, f.Shader) == part ? $"{f.Shader} {f.Slot.Signature} {HomeOf(f.Pieces)}" : null,
                        f.Pieces.Sum(p => p.Positions.Length), f.Pieces.Sum(p => p.Indices.Length / 3)))]);
                    if (pair is not var (into, from))
                        break;
                    filled[into] = (filled[into].Slot, [.. filled[into].Pieces, .. filled[from].Pieces], filled[into].Shader);
                    free.Add(slots.First(s => s.Offset == filled[from].Slot.Offset));
                    filled.RemoveAt(from);
                }
            if (decides)
                roleParts = Relieved(roleParts!, filled.Where(f => BreakableHome(f.Slot, f.Pieces, f.Shader) < 0).GroupBy(f => RoleOf(f.Pieces)).ToDictionary(g => g.Key, g => g.Count()),
                    lodModels[lod].Length, breakable.Values.Select(m => Array.IndexOf(lodModels[lod], m)).ToHashSet());
            // Geometries left over keep one empty triangle.
            free.AddRange(reserved);
            foreach (var slot in free)
                filled.Add((slot, [new Piece([0, 1, 2], [Vector3.Zero, Vector3.Zero, Vector3.Zero], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                    [Vector2.Zero, Vector2.Zero, Vector2.Zero], shell, Empty)], slot.Template.ShaderIndex));

            // The geometries of each model as they are written.
            int HomeOfSlot(Slot slot)
            {
                var (_, pieces, shader) = filled.First(f => f.Slot.Offset == slot.Offset);
                return HomeModel(slot, pieces, shader);
            }
            var inModels = SortIntoParts([.. slots.Select(s => Array.IndexOf(lodModels[lod], s.Model))],
                [.. slots.Select(s => filled.First(f => f.Slot.Offset == s.Offset).Pieces.Any(piece => piece.Role != Empty))],
                [.. slots.Select(HomeOfSlot)], lodModels[lod].Length);
            var spots = new Dictionary<long, (int Part, int At)>();
            for (int part = 0; part < inModels.Length; part++)
                for (int at = 0; at < inModels[part].Count; at++)
                    spots[slots[inModels[part][at]].Offset] = (part, at);

            if (audit != null)
                foreach (var (slot, pieces, shader) in filled)
                {
                    string role = roles.FirstOrDefault(r => r.Value == shader).Key ?? "?";
                    var boneNames = pieces.Select(piece => piece.Bone).Distinct().Select(b => b >= 0 && b < skeleton.Bones.Count ? skeleton.Bones[b].Name : $"#{b}");
                    audit.Add($"SLOT	{lod}	{spots[slot.Offset].Part}.{spots[slot.Offset].At}	{slot.Template.ShaderIndex}	{shader}	{template.Shaders[shader].NameHash:X8}	{Bucket(resource, records[shader])}	{role}	" +
                        $"{pieces.Sum(piece => piece.Positions.Length)}	{pieces.Sum(piece => piece.Indices.Length / 3)}	{string.Join(",", boneNames)}");
                }
            var flatOffsets = slots.Select(s => s.Offset).ToArray();
            var flatLayouts = slots.Select(s => s.Layout).ToArray();
            var flatGeometries = slots.Select(s => s.Template).ToList();
            // Body paint's texture coordinates: the donor's own for its paint on the bone (the middle of its coordinates
            // there), else on any bone. The paint program samples maps made for each vehicle's own layout (zorrusso_hi's
            // shader 1 binds per-vehicle maps in five of its 19 slots, 6BB99F33, EB9E3FA8, 7FC7F5C0 ...): read through the
            // model's own coordinates (the AMG One's: 14% of its paint faces of no area) they smeared into crumpled-looking
            // bands, through a projection they tiled in a grid (2026-12-15). One texel of the donor's panel reads clean.
            // The model's PRIMARY paint all reads the donor's bonnet's texel (else its shell's): the donor's own panels may be
            // in another of its colours (the pmp700's doors and sides; the S500's, PRIMARY all over, spawned two-toned, black
            // sides under a silver roof, bonnet and boot, 2026-12-15). SECONDARY paint keeps its bone's. (That two-tone was
            // in fact the paint put in shader 7's geometry with its interior material ID, see Pick below; it stayed with this.)
            int primaryBone = new[] { "bonnet", "bodyshell" }.Select(n => skeleton.Bones.FirstOrDefault(b => b.Name == n)?.Index ?? -1).FirstOrDefault(b => b >= 0, -1);
            var paintUvs = new Dictionary<(int Shader, int Bone), Vector2?>();
            Vector2? DonorPaintUv(int paintShader, int bone)
            {
                if (paintUvs.TryGetValue((paintShader, bone), out var known))
                    return known;
                var byBone = new Dictionary<int, List<Vector2>>();
                foreach (var donorSlot in slots.Where(s => s.Template.ShaderIndex == paintShader))
                {
                    var texCoords = donorSlot.Template.TexCoords();
                    var vertexBones = VertexBones(donorSlot.Template);
                    if (texCoords == null)
                        continue;
                    for (int v = 0; v < texCoords.Length && v < vertexBones.Length; v++)
                        (byBone.TryGetValue(vertexBones[v], out var list) ? list : byBone[vertexBones[v]] = []).Add(texCoords[v]);
                }
                static Vector2 Middle(List<Vector2> list) => new(list.Select(t => t.X).Order().ElementAt(list.Count / 2), list.Select(t => t.Y).Order().ElementAt(list.Count / 2));
                Vector2? found = byBone.TryGetValue(bone, out var own) && own.Count > 0 ? Middle(own)
                    : byBone.Count > 0 ? Middle([.. byBone.Values.SelectMany(l => l)]) : null;
                return paintUvs[(paintShader, bone)] = found;
            }
            // The one look a helicopter's breakable trim takes in a shader (see below): the donor's commonest material that is
            // neither a paint colour nor the cabin's, and the middle of the texture coordinates the donor draws it with there.
            // (The cabin's take the interior colour the spawn picks: polmav's door cards' 68631CB6 drew the AS350's tail blue
            // one time, green the next. polmav's commonest other is B3F3793E, its black window frames and trim, 2026-12-16.)
            // (Research: each donor bone's commonest material value on the body program, with its table entry.)
            if (audit != null && materialTable != null && lod == 0 && roles.TryGetValue(Gta6VehiclePart.Paint, out int auditPaint))
                foreach (var donorSlot in slots.Where(s => template.Shaders[s.Template.ShaderIndex].NameHash == template.Shaders[auditPaint].NameHash))
                {
                    var values = DonorValues(resource, [donorSlot], MaterialSlot);
                    var vb = VertexBones(donorSlot.Template);
                    foreach (var g in Enumerable.Range(0, Math.Min(values.Count, vb.Length)).Where(v => vb[v] >= 0 && vb[v] < skeleton.Bones.Count).GroupBy(v => vb[v]))
                        audit.Add($"MATERIALS	{Array.IndexOf(lodModels[lod], donorSlot.Model)}.{donorSlot.InModel}	{skeleton.Bones[g.Key].Name}	" + string.Join(" ", g
                            .GroupBy(v => Convert.ToHexString(values[v].Value)).OrderByDescending(x => x.Count()).Take(4).Select(x =>
                            {
                                int id = values[x.First()].Value[^1];
                                return $"{x.Key}x{x.Count()}:{(id < materialTable.Materials.Length ? $"{materialTable.Materials[id]:X8}{(materialTable.Cabin[id] ? "c" : "")}{(materialTable.Paint[id] ? "p" : "")}" : "?")}";
                            })));
                }
            // The one donor vertex whose every value (material, colour channels, texture coordinates) a helicopter's
            // breakable trim takes in a shader (see below): one of the donor's machinery, which no colour or livery reaches
            // (its exhausts, else engine, gearbox, transmission, mast), its commonest material there. Three material IDs
            // picked from polmav's table (12, the cabin's 2C, its frames' 1E) all followed the spawn on the AS350's tail,
            // the other values still the tail's own nearest (teal, white or red as the spawn went, 2026-12-16).
            var fixedLooks = new Dictionary<int, (byte[] Value, Vector2 Uv, Slot Slot, int Vertex)?>();
            (byte[] Value, Vector2 Uv, Slot Slot, int Vertex)? FixedLook(int trimShader)
            {
                if (fixedLooks.TryGetValue(trimShader, out var known))
                    return known;
                (byte[] Value, Vector2 Uv, Slot Slot, int Vertex)? look = null;
                uint program = template.Shaders[trimShader].NameHash;
                foreach (string machinery in new[] { "exhaust", "engine", "gearbox", "transmission", "mast" })
                {
                    var found = new List<(byte[] Value, Vector2 Uv, Slot Slot, int Vertex)>();
                    foreach (var donorSlot in slots.Where(s => template.Shaders[s.Template.ShaderIndex].NameHash == program))
                        if (donorSlot.Template.TexCoords() is { } texCoords)
                        {
                            var values = DonorValues(resource, [donorSlot], MaterialSlot);
                            var vertexBones = VertexBones(donorSlot.Template);
                            for (int v = 0; v < values.Count && v < texCoords.Length && v < vertexBones.Length; v++)
                                if (vertexBones[v] >= 0 && vertexBones[v] < skeleton.Bones.Count && skeleton.Bones[vertexBones[v]].Name.Contains(machinery, StringComparison.OrdinalIgnoreCase))
                                    found.Add((values[v].Value, texCoords[v], donorSlot, v));
                        }
                    if (found.GroupBy(f => Convert.ToHexString(f.Value)).OrderByDescending(g => g.Count()).FirstOrDefault() is { } commonest)
                    {
                        look = commonest.First();
                        break;
                    }
                }
                return fixedLooks[trimShader] = look;
            }
            var boxes = new Dictionary<long, (Vector3, Vector3)>();
            var written = new List<Written>();
            var unaddressable = new SortedSet<string>();
            var glassWindows = new List<string>();
            // Each written geometry's bone record; the others keep the donor's.
            var boneRecords = new Dictionary<long, byte[]>();
            var drawsWith = new Dictionary<long, ushort>();
            int boneless = 0;
            foreach (var (slot, pieces, shader) in filled)
            {
                var positions = pieces.SelectMany(p => p.Positions).ToArray();
                var normals = pieces.SelectMany(p => p.Normals).ToArray();
                var uvs = pieces.SelectMany(p => p.TexCoords).ToArray();
                var indices = new List<ushort>();
                var bones = new ushort[positions.Length * 8];
                var weights = new byte[positions.Length * 8];
                int at = 0;
                var nearestRanges = new List<(int From, int To, bool SameBone)>();
                var pieceRanges = new List<(int From, int To)>();
                // Where each vertex looks up its copied values (a lamp's: its place within the donor's lamp).
                var lookups = (Vector3[])positions.Clone();
                foreach (var piece in pieces)
                {
                    // (Lenses too, from their lamp glass's own: a lens bone's colour is in its values, the brake lights' red one.)
                    if (piece.Role is Gta6VehiclePart.Light or Kept or Gta6VehiclePart.Trim or Gta6VehiclePart.Lens)
                        nearestRanges.Add((at, at + piece.Positions.Length, piece.Role != Gta6VehiclePart.Trim));
                    if (piece.Role == Gta6VehiclePart.Light)
                        for (int v = 0; v < piece.Positions.Length; v++)
                            lookups[at + v] = InDonorLamp(piece.Positions[v], piece.Bone);
                    // (A kept piece's: its place in the donor.)
                    if (piece.Role == Kept && BoneShift(piece.Bone) is var shift && shift != Vector3.Zero)
                        for (int v = 0; v < piece.Positions.Length; v++)
                            lookups[at + v] = piece.Positions[v] - shift;
                    // (The port's own wheel wells, all one material: by each vertex's nearest donor vertex, their outer edge
                    // took the body paint's IDs and their inner edge the trim's, and alternate triangles of the S500's front
                    // left well showed light and dark, a sawtooth round the arch, 2026-12-15.)
                    // They look up at the donor's nearest arch liner (its geometry's middle), else at their own middle.
                    if (piece.Uniform && piece.Positions.Length > 0)
                    {
                        var middle = piece.Positions.Aggregate(Vector3.Zero, (sum, q) => sum + q) / piece.Positions.Length;
                        Array.Fill(lookups, linerPlaces.Count > 0 ? linerPlaces.MinBy(l => Vector3.Distance(l, middle)) : middle, at, piece.Positions.Length);
                    }
                    if (piece.Role == Gta6VehiclePart.Paint && DonorPaintUv(shader, piece.Secondary ? piece.Bone : primaryBone) is { } paintUv)
                        Array.Fill(uvs, paintUv, at, piece.Positions.Length);
                    if (piece.Role == Gta6VehiclePart.Trim && breakable.ContainsKey(piece.Bone) && FixedLook(shader) is { } trimLook)
                        Array.Fill(uvs, trimLook.Uv, at, piece.Positions.Length);
                    indices.AddRange(piece.Indices.Select(i => checked((ushort)(i + at))));
                    pieceRanges.Add((at, at + piece.Positions.Length));
                    // (Last guard: a piece on no bone of the skeleton, or on one the geometry's blend indices can't address,
                    // moves with the body: a 747 part with no bone stopped the port with an overflow (bone -1 written as
                    // 65535 into 8-bit indices), 2026-12-17.)
                    int pieceBone = piece.Bone >= 0 && piece.Bone < skeleton.Bones.Count && Fits(slot.Layout, piece.Bone) ? piece.Bone : shell;
                    if (pieceBone != piece.Bone)
                        unaddressable.Add(piece.Bone >= 0 && piece.Bone < skeleton.Bones.Count ? skeleton.Bones[piece.Bone].Name : $"no bone ({piece.Bone})");
                    for (int v = 0; v < piece.Positions.Length; v++)
                    {
                        bones[(at + v) * 8] = (ushort)pieceBone;
                        weights[(at + v) * 8] = 255;
                    }
                    at += piece.Positions.Length;
                }
                // Guard: a model part written where the geometry has no bone indices doesn't move with its bone (the donor's own
                // kept pieces, some drawn so by the donor, aside).
                if (slot.Layout.Find(Gta6GeometryWriter.IndexSlot) == null)
                    boneless += pieces.Where(piece => piece.Role != Kept && piece.Indices.Length > 3).Sum(piece => piece.Positions.Length);
                if (slot.Layout.Find(Gta6GeometryWriter.IndexSlot) is { Format: Gta6GeometryWriter.R8Uint } && bones.Any(b => b > 255))
                    throw new NotSupportedException("A donor geometry addresses bones with 8-bit indices; a part's bone is past 255.");
                // The other vertex values (colours, further texture coordinates) as the donor's geometries of the same shader
                // have them: the body material keeps a material ID in them (paint, leather, plastic). Glass takes its own
                // window's, after (see TransferGlass).
                // (Any shader record of the glass program: yfe458s1's windscreen, drawn with italirsx's second glass record
                // (13, its windscreen_rm's), took that record's common value, windscreen_rm's window ID 3F, and vanished
                // with no shards when a reverse into a fence broke the small pane behind the seats, 2026-12-16.)
                bool isGlass = roles.TryGetValue(Gta6VehiclePart.Glass, out int glassShader)
                    && template.Shaders[shader].NameHash == template.Shaders[glassShader].NameHash;
                // (A repeating material's shader record was another's: its values come from the textured shader it copies.)
                int valueShader = tiledShaderSet.Contains(shader) ? texturedShader : shader;
                var sameShader = isGlass ? new List<Slot>() : slotsByLod.SelectMany(l => l).Where(s => s.Template.ShaderIndex == valueShader).ToList();
                // A lamp's or lens's texture coordinates from the donor's lamp, as its values are (see LampTexCoords).
                var lampRanges = new List<(int From, int To)>();
                for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                    if (pieces[p].Role is Gta6VehiclePart.Light or Gta6VehiclePart.Lens && pieces[p].Source == null)
                        lampRanges.Add((first, first + pieces[p].Positions.Length));
                if (lampRanges.Count > 0)
                    LampTexCoords(lookups, bones, lampRanges, slotsByLod.SelectMany(l => l).Where(s => template.Shaders[s.Template.ShaderIndex].NameHash == template.Shaders[shader].NameHash), uvs);
                long tick = global::System.Diagnostics.Stopwatch.GetTimestamp();
                var tangents = Tangents(positions, normals, uvs, [.. indices]);
                Dictionary<int, byte[]> raw;
                // The borrowed decal shader's geometries: the values the vehicle it came from gives its own decals. Its
                // record's own geometry was another program's, and with the values of the donor's flat geometries (the
                // body paint's material ID 00) the police Mustang's livery drew as body paint, white, and its front wings
                // black with white flecks (2026-12-16); the game's decal geometries all have FFFFFFFF there.
                bool borrowedValues = decalBorrowed && shader == decalShader;
                if (borrowedValues)
                {
                    raw = [];
                    foreach (var element in slot.Layout.Elements.Where(e => !Gta6GeometryWriter.IsComputed(e)))
                    {
                        var bytes = new byte[positions.Length * element.Stride];
                        if (decalDonor!.Values.TryGetValue(element.Slot, out var value) && value.Length == element.Stride)
                            for (int v = 0; v < positions.Length; v++)
                                value.CopyTo(bytes, v * element.Stride);
                        raw[element.Slot] = bytes;
                    }
                }
                else
                {
                    try
                    {
                        raw = sameShader.Count == 0 ? throw new InvalidDataException()
                            : Gta6PedPartConverter.TransferFromTemplate(resource, slot.Layout, positions, [.. sameShader.Select(s => s.Offset)],
                                [.. sameShader.Select(s => s.Layout)], [.. sameShader.Select(s => s.Template)], uniform: true);
                    }
                    catch (InvalidDataException)
                    {
                        raw = Gta6PedPartConverter.TransferFromTemplate(resource, slot.Layout, positions, flatOffsets, flatLayouts, flatGeometries, uniform: true);
                    }
                }
                lapTemplate += global::System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalSeconds;
                tick = global::System.Diagnostics.Stopwatch.GetTimestamp();
                if (borrowedValues)
                {
                    // (Kept as they are: the donor has no geometry of the program to take them from.)
                }
                else if (!isGlass)
                    TransferNearest(resource, slot.Layout, lookups, bones, nearestRanges,
                        slotsByLod.SelectMany(l => l).Where(s => template.Shaders[s.Template.ShaderIndex].NameHash == template.Shaders[valueShader].NameHash), raw);
                else
                {
                    bool Glassy(Slot s) => template.Shaders[s.Template.ShaderIndex].NameHash == template.Shaders[glassShader].NameHash;
                    var windows = TransferGlass(resource, slot.Layout, positions, normals, bones, [.. indices], pieceRanges,
                        slots.Any(Glassy) ? slots.Where(Glassy) : slotsByLod.SelectMany(l => l).Where(Glassy), raw, stillWindows);
                    if (windows.Count == 0)
                        notes.Add($"WARNING, LOD {lod}: no donor window glass shares the glass geometry's layout; its panes keep the level's common values (they may not show).");
                    foreach (var (pieceBone, window, id) in windows)
                    {
                        string onto = window >= 0 ? skeleton.Bones[window].Name + (window != pieceBone ? " (moved onto its bone)" : "")
                            : skeleton.Bones[-1 - window].Name + " (kept on its own bone, away from it)";
                        glassWindows.Add($"{skeleton.Bones[pieceBone].Name} -> {onto} ({id:X2})");
                        audit?.Add($"GLASS	{lod}	{skeleton.Bones[pieceBone].Name}	{onto}	{id:X2}");
                    }
                }
                if (FixedLook(shader) is { } machineLook)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        if (pieces[p] is { Role: Gta6VehiclePart.Trim, Source: null } breakablePiece && breakable.ContainsKey(breakablePiece.Bone))
                            CopyVertexValues(resource, slot.Layout, machineLook.Slot, Enumerable.Repeat(machineLook.Vertex, breakablePiece.Positions.Length).ToArray(),
                                first, positions.Length, raw, false);
                lapNearest += global::System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalSeconds;
                tick = global::System.Diagnostics.Stopwatch.GetTimestamp();
                if (raw.ContainsKey(DamageSlot))
                {
                    // (Which vertices are the body's painted skin: see TransferDamage.)
                    var painted = new bool[positions.Length];
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        if (pieces[p] is { Role: Gta6VehiclePart.Paint, CabinTrim: false, Source: null })
                            Array.Fill(painted, true, first, pieces[p].Positions.Length);
                    TransferDamage(resource, slot.Layout, positions, bones, slotsByLod.SelectMany(l => l), raw, shell, BoneIndex(skeleton, "chassis"), movingBones, movingAssemblies,
                        painted, roles.TryGetValue(Gta6VehiclePart.Paint, out int skinShader) ? s => s.Template.ShaderIndex == skinShader : null, helicopter ? slot.Model : -1, skeleton, cage);
                }
                lapDamage += global::System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalSeconds;
                // The donor's own pieces moved elsewhere (the instrument cluster) keep every value of their own vertices:
                // by the nearest vertex at their new place they took the values of whatever lay there. A geometry of
                // nothing else keeps its normals, tangents and texture coordinates as stored too (decoded and written
                // again, the cluster's 5 normals came out as 11).
                bool donorOnly = pieces.All(piece => piece.Source != null);
                for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                    if (pieces[p] is { Source: { } source, SourceVertices: { } sources })
                    {
                        CopyVertexValues(resource, slot.Layout, source, sources, first, positions.Length, raw, donorOnly);
                        SeatInCage(cage, slot.Layout, positions, first, pieces[p].Positions.Length, raw);
                    }
                // An empty geometry: material ID 00, no lamp's. With its program's commonest values a lamp's or lens's empty
                // triangle took that lamp's ID (fr36's tail lamp record 0B, its lenses 3FFF04FF), and the game lit it with
                // the lamps: every port had a red light at its origin, on the ground under the middle of the car and in its
                // cabin (kim4, s500w222, 2015polstang, mb300sl, 2026-12-20).
                if (pieces.All(piece => piece.Role == Empty) && raw.TryGetValue(MaterialSlot, out var emptyIds))
                    Array.Clear(emptyIds);
                // A red or amber lamp's lens is coloured all over (comet7's middle tail lens is clear in places, and the 300 SL's
                // took a quarter of its vertices from those, 2026-12-24).
                if (raw.TryGetValue(MaterialSlot, out var lensIds) && slot.Layout.Find(MaterialSlot)?.Stride == 4)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        if (pieces[p] is { Role: Gta6VehiclePart.Lens, Source: null } lens && lens.Bone >= 0 && lens.Bone < skeleton.Bones.Count)
                        {
                            var ofLens = lensIds.AsSpan(first * 4, lens.Positions.Length * 4);
                            if (Gta6VehicleLampLenses.IsColoured(skeleton.Bones[lens.Bone].Name))
                                Gta6VehicleLampLenses.ColourAll(ofLens);
                            if (lens.Tint == Gta6VehicleLampLenses.Look.White)
                                Gta6VehicleLampLenses.Relight(ofLens, skeleton.Bones[lens.Bone].Name, IsLampName(skeleton.Bones[lens.Bone].Name.ToLowerInvariant()));
                        }
                if (raw.TryGetValue(FaceSlot, out var tints) && slot.Layout.Find(FaceSlot)?.Stride == 4)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        if (pieces[p].Tint == Gta6VehicleLampLenses.Look.White)
                            Gta6VehicleLampLenses.ClearAll(tints.AsSpan(first * 4, pieces[p].Positions.Length * 4), positions.AsSpan(first, pieces[p].Positions.Length));
                        else
                            Gta6VehicleLampLenses.TintAll(tints.AsSpan(first * 4, pieces[p].Positions.Length * 4), pieces[p].Tint);
                // PRIMARY paint: the donor's shell's material ID (see primaryMaterial).
                if (primaryMaterial != null && raw.TryGetValue(MaterialSlot, out var ids) && slot.Layout.Find(MaterialSlot)?.Stride == primaryMaterial.Length)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        if (pieces[p] is { Role: Gta6VehiclePart.Paint, Secondary: false, Source: null })
                            for (int v = first; v < first + pieces[p].Positions.Length; v++)
                                primaryMaterial.CopyTo(ids, v * primaryMaterial.Length);
                if (raw.TryGetValue(MaterialSlot, out var plainIds) && slot.Layout.Find(MaterialSlot) is { Stride: > 0 } plainElement)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                        for (int v = first; pieces[p].ColourId >= 0 && v < first + pieces[p].Positions.Length; v++)
                            plainIds[(v + 1) * plainElement.Stride - 1] = (byte)pieces[p].ColourId;
                // SECONDARY parts (see secondaryMaterial): cabin trim on the donor's nearest cabin material, at any distance
                // (the V 250's steering wheel, half a metre from the shuttle's, took the second paint once and would have
                // shown a body colour), the rest the second paint.
                if (raw.TryGetValue(MaterialSlot, out var secondaryIds) && slot.Layout.Find(MaterialSlot) is { } idElement)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                    {
                        if (pieces[p] is not { Role: Gta6VehiclePart.Paint, Secondary: true, Source: null } piece)
                            continue;
                        byte[]? value = null;
                        if (piece.CabinTrim && cabinMaterials is { } cabin)
                        {
                            value = piece.Positions.Select(q => cabin.Values[cabin.Grid.Nearest(q)]).GroupBy(Convert.ToHexString)
                                .OrderByDescending(g => g.Count()).First().First();
                        }
                        value ??= secondaryMaterial;
                        if (value?.Length == idElement.Stride)
                            for (int v = first; v < first + piece.Positions.Length; v++)
                                value.CopyTo(secondaryIds, v * value.Length);
                    }
                // A helicopter's breakable parts drawn as trim (see breakable) take one fixed look, all alike: the donor's
                // commonest material that is neither paint nor the cabin's, read at one texel where the donor draws it (see
                // FixedLook). Each vertex's nearest value put polmav's livery stripes on the AS350's black tail in colours
                // each spawn picked; the commonest of their own non-paint values (12) still changed with the spawn, white
                // one time, black with yellow blocks the next, read through the model's own texture coordinates (the body
                // program samples the donor's own maps by them, see DonorPaintUv) (2026-12-16).
                if (FixedLook(shader) is { } look && raw.TryGetValue(MaterialSlot, out var trimIds) && slot.Layout.Find(MaterialSlot) is { } trimElement
                    && trimElement.Stride == look.Value.Length)
                    for (int p = 0, first = 0; p < pieces.Count; first += pieces[p++].Positions.Length)
                    {
                        if (pieces[p] is not { Role: Gta6VehiclePart.Trim, Source: null } piece || !breakable.ContainsKey(piece.Bone))
                            continue;
                        for (int v = first; v < first + piece.Positions.Length; v++)
                            look.Value.CopyTo(trimIds, v * look.Value.Length);
                        fixedTrim.Add(FormattableString.Invariant($"{skeleton.Bones[piece.Bone].Name} {Convert.ToHexString(look.Value)} at ({look.Uv.X:0.000}, {look.Uv.Y:0.000})"));
                    }
                // What each lamp got in its material slot (24): its own lamp's IDs, not another lamp's.
                if (audit != null && raw.TryGetValue(MaterialSlot, out var materials) && slot.Layout.Find(MaterialSlot) is { } materialElement)
                    foreach (var group in Enumerable.Range(0, positions.Length).Where(v => nearestRanges.Any(r => r.SameBone && v >= r.From && v < r.To)).GroupBy(v => bones[v * 8]))
                        audit.Add($"VALUES	{lod}	{skeleton.Bones[group.Key].Name}	{shader}	" + string.Join(" ", group
                            .GroupBy(v => Convert.ToHexString(materials, v * materialElement.Stride, materialElement.Stride)).OrderByDescending(g => g.Count()).Take(4)
                            .Select(g => $"{g.Key}x{g.Count()}")));
                var gLow = positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
                var gHigh = positions.Aggregate(new Vector3(float.MinValue), Vector3.Max);
                var mesh = new Gta6GeometryWriter.Mesh
                {
                    Positions = positions,
                    Normals = normals,
                    Tangents = tangents,
                    TexCoords = uvs,
                    Bones = bones,
                    Weights = weights,
                    Raw = raw,
                    Indices = [.. indices],
                };
                var encoded = Gta6GeometryWriter.Encode(slot.Layout, mesh, gLow, gHigh);
                if (slot.Layout.Find(Gta6GeometryWriter.IndexSlot) != null)
                    boneRecords[slot.Offset] = BoneRecord(Enumerable.Range(0, bones.Length).Where(i => weights[i] > 0).Select(i => (int)bones[i]).Distinct());
                if (broken >= 0)
                    written.Add(new Written(shader, slot.Layout, mesh, [.. pieces.SelectMany(piece => Enumerable.Repeat(piece.Role is Gta6VehiclePart.Glass
                        or Gta6VehiclePart.Lens or Gta6VehiclePart.Light or Gta6VehiclePart.Decal or Empty ? -1 : piece.Bone, piece.Positions.Length))]));
                int boneCount = resource.U16(slot.Offset + 0x2C);
                Gta6PedPartConverter.PatchGeometry(resource, patch, appended, graphics, declarationUses, slot.Offset, encoded, boneCount);
                drawsWith[slot.Offset] = (ushort)shader;
                boxes[slot.Offset] = (encoded.Minimum, encoded.Maximum);
                if (pieces.Count > 1 || pieces[0].Indices.Length > 3 || pieces[0].Positions[0] != Vector3.Zero)
                {
                    totalVertices += positions.Length;
                    totalTriangles += encoded.Triangles;
                    if (lod == 0)
                        (low, high) = (Vector3.Min(low, encoded.Minimum), Vector3.Max(high, encoded.Maximum));
                }
            }

            if (unaddressable.Count > 0)
                notes.Add($"LOD {lod}: parts on no bone, or on bones past their geometry's 8-bit blend indices, move with the body: {string.Join(", ", unaddressable)}.");
            if (fixedTrim.Count > 0)
                notes.Add($"LOD {lod}: breakable parts as trim of one fixed material (bone material): {string.Join(", ", fixedTrim)}.");
            if (glassWindows.Count > 0)
                notes.Add($"LOD {lod}: window glass on the donor's windows (pane bone -> donor window, its ID): {string.Join(", ", glassWindows.Distinct())}.");
            if (boneless > 0)
                notes.Add($"WARNING, LOD {lod}: {boneless:N0} vertices of the model's parts went into geometry without bone indices (they won't move with their bones).");
            for (int part = 0; part < inModels.Length; part++)
            {
                long model = lodModels[lod][part];
                byte[] Record(Slot slot) => boneRecords.TryGetValue(slot.Offset, out var own) ? own : BoneRecordOf(resource, slot.Model, slot.InModel);
                if (!lodModels[lod].All(m => KeepsBoneRecords(resource, m, skeleton.Bones.Count)))
                    throw new InvalidDataException($"LOD {lod}: the donor's models keep their geometries' bones in a form not seen before.");
                WriteModel(resource, patch, appended, model, [.. inModels[part].Select(g => slots[g].Offset)], drawsWith, boxes, [.. inModels[part].Select(g => Record(slots[g]))]);
            }
            if (broken >= 0)
                WriteBrokenParts(resource, patch, broken, lod, skeleton, written, appended, graphics, declarationUses, notes, cage);
        }
        if (low.X == float.MaxValue)
            throw new InvalidDataException("No geometry was written.");
        // The donor bones kept with their own geometry, marked so in the audit's DONOR rows.
        if (audit != null)
            for (int i = 0; i < audit.Count; i++)
                if (audit[i].StartsWith("DONOR	", StringComparison.Ordinal) && audit[i].EndsWith("	-", StringComparison.Ordinal) && keptNames.Contains(audit[i].Split('	')[1]))
                    audit[i] = audit[i][..^1] + Kept;

        // The drawable's bounds: +20 sphere centre, +2C radius, +30 minimum, +40 maximum.
        var root = patch.AsSpan((int)drawable);
        Gta6PedPartConverter.WriteVector(root[0x20..], (low + high) / 2);
        BinaryPrimitives.WriteSingleLittleEndian(root[0x2C..], Vector3.Distance(low, high) / 2);
        Gta6PedPartConverter.WriteVector(root[0x30..], low);
        Gta6PedPartConverter.WriteVector(root[0x40..], high);
        // Its levels' distances (+70 .. +7C; 9998 = no limit): the donor switches its close bodies away at 15 m (_hi) and
        // 30 m (_mid), scaled by a level-of-detail factor that follows the frame rate and the camera's zoom. The model's far
        // levels are much simpler than its close one (simplified, and textured parts drawn black where the donor's far body
        // has no shader for a colour map), so every switch showed as flicker: parts blinking black, a bumper's shadow of a
        // shape in the bed (sierra25, 2026-12-13; 4x farther still switched for a zoomed or overhead camera). Each body
        // keeps its most detailed level at every distance: none switches away.
        for (int level = 0; level < 4; level++)
        {
            float distance = BinaryPrimitives.ReadSingleLittleEndian(root[(0x70 + level * 4)..]);
            if (distance > 0 && distance < 9000)
                BinaryPrimitives.WriteSingleLittleEndian(root[(0x70 + level * 4)..], NoLimit);
        }

        if (undamaged)
            notes.Add("Damage data: the donor has none (every vertex on patch 0 at coordinates 0, a body that doesn't dent); the model's vertices take the same.");
        if (fitCount > 0)
            notes.Add(FormattableString.Invariant($"Damage data: coordinates carried along the donor's own slopes (their misfit about a vertex {fitError / fitCount:0} units, ~{fitError / fitCount / 700:0.0} cm)."));
        if (audit != null)
            foreach (var (patchId, list) in slopeLog.OrderBy(l => l.Key))
            {
                static Vector3 Median(IEnumerable<Vector3> v)
                {
                    var a = v.ToList();
                    float M(Func<Vector3, float> f) => a.Select(f).Order().ElementAt(a.Count / 2);
                    return new Vector3(M(x => x.X), M(x => x.Y), M(x => x.Z));
                }
                var first = Median(list.Select(l => l.First));
                var second = Median(list.Select(l => l.Second));
                audit.Add(FormattableString.Invariant($"DAMAGESLOPE	{patchId}	{list.Count}	{first.X:0} {first.Y:0} {first.Z:0}	{second.X:0} {second.Y:0} {second.Z:0}"));
            }
        if (carried.Count > 0)
        {
            static float P99(List<float> d) => d.Order().ElementAt(Math.Min(d.Count - 1, (int)(d.Count * 0.99)));
            var far = carried.Where(c => c.Value.Max() > 0.3f).OrderByDescending(c => c.Value.Max()).ToList();
            notes.Add(FormattableString.Invariant($"Damage data: carried at most {carried.Values.Max(d => d.Max()) * 100:0} cm (99% within {P99([.. carried.Values.SelectMany(d => d)]) * 100:0} cm) from the donor's vertices.") +
                (far.Count > 0 ? " WARNING, carried over 30 cm on: " + string.Join(", ", far.Select(c => FormattableString.Invariant(
                    $"{(c.Key < skeleton.Bones.Count ? skeleton.Bones[c.Key].Name : "#" + c.Key)} {c.Value.Count(d => d > 0.3f):N0} of {c.Value.Count:N0} vertices, max {c.Value.Max() * 100:0} cm p99 {P99(c.Value) * 100:0} cm"))) : ""));
        }
        if (seated.Count > 0)
        {
            var outside = seated.Where(s => s.Value.Max() > 0.02f).OrderByDescending(s => s.Value.Max()).ToList();
            notes.Add($"Damage data: {seated.Values.Sum(s => s.Count):N0} vertices placed in the donor's damage cage, {seated.Values.Sum(s => s.Count(off => off <= 0.02f)):N0} of them within 2 cm of their own places." +
                (outside.Count > 0 ? " Outside it, drawn at its edge once dented: " + string.Join(", ", outside.Select(s => FormattableString.Invariant(
                    $"{(s.Key < skeleton.Bones.Count ? skeleton.Bones[s.Key].Name : "#" + s.Key)} {s.Value.Count(off => off > 0.02f):N0} of {s.Value.Count:N0} (up to {s.Value.Max() * 100:0} cm)"))) + "." : ""));
        }
        if (fellBack.Count > 0)
            notes.Add($"Damage data: vertices farther than 10 cm from their bone's donor vertices, on the donor's nearest body (or any) vertex: " +
                string.Join(", ", fellBack.OrderByDescending(f => f.Value).Select(f => $"{(f.Key < skeleton.Bones.Count ? skeleton.Bones[f.Key].Name : "#" + f.Key)} {f.Value:N0}")) + ".");
        if (rigid.Count > 0)
            notes.Add("Damage data: vertices of bones (and on patches of bones) only another of the donor's models draws, drawn as parts that don't dent (0x8000 + bone): " +
                string.Join(", ", rigid.OrderByDescending(f => f.Value).Select(f => $"{skeleton.Bones[f.Key.Bone].Name} {f.Value:N0} on {skeleton.Bones[f.Key.On].Name}'s")) + ".");
        if (foreignPatch.Count > 0)
            notes.Add("WARNING, damage data: vertices on a patch of the wrong kind (a moving part on another's, or a still part on a moving one's: they part when it moves): " +
                string.Join(", ", foreignPatch.OrderByDescending(f => f.Value).Select(f => $"{(f.Key < skeleton.Bones.Count ? skeleton.Bones[f.Key].Name : "#" + f.Key)} {f.Value:N0}")) + ".");
        var pixels = new List<(byte[] Bytes, Action<long> Placed)>();
        var uses = new List<TextureUse>();
        if (texturedShader >= 0)
        {
            uses.Add(new TextureUse(texturedShader, textures!.Atlas()));
            MakeOpaque(patch, records[texturedShader]);
        }
        // (The copies' texture pointers, placed after every reference that writes into them: see CloneShader.)
        var late = new List<(byte[] Bytes, Action<long> Placed)>();
        // (The decal shader keeps its later pass. A borrowed one is copied into its record now, its slots the copy's.)
        if (decalShader >= 0)
            uses.Add(new TextureUse(decalShader, textures!.DecalMap()!,
                decalBorrowed ? CloneShader(resource, patch, decalDonor!.Record, records[decalShader], appended, late, decalForeign) : null));
        // The repeating materials' shaders: copies of the textured shader (made after it went opaque), with their maps.
        foreach (var (material, record) in tiledShaders)
        {
            var slots = CloneShader(resource, patch, records[texturedShader], records[record], appended, late);
            int tile = tileIndex[material];
            uses.Add(new TextureUse(record, textures!.TileColour(tile), slots, textures.TileSpec(tile)));
        }
        Lap(FormattableString.Invariant($"levels written (of which template values {lapTemplate:F1} s, nearest {lapNearest:F1} s, damage {lapDamage:F1} s)"));
        (lapTemplate, lapNearest, lapDamage) = (0, 0, 0);
        if (uses.Count > 0)
            EmbedTextures(resource, patch, drawable, uses, textures!, appended, pixels, notes);
        Lap("textures");
        // (The copies' texture pointers last: the references placed before them write into them.)
        appended.AddRange(late);

        // The graphics section holds the geometry's vertex and index data. When nothing else points into it, it is rebuilt
        // from the new data alone; otherwise (embedded textures, a fragment's other drawables) the new data goes after it.
        bool keepGraphics = false;
        for (long at = 0; at + 8 <= resource.SystemSize; at += 8)
            if (BinaryPrimitives.ReadUInt64LittleEndian(templateData.AsSpan((int)at)) >> 28 == 6 && !replacedPointers.Contains(at))
            {
                keepGraphics = true;
                break;
            }
        if (keepGraphics)
            notes.Add("Other data lives in the donor's graphics section; it is kept and the new geometry added after it.");
        var graphicsData = new List<byte>(keepGraphics ? templateData.AsSpan((int)resource.SystemSize).ToArray() : []);
        // Texture pixels on 4 KB boundaries (their tiles' size), first.
        foreach (var (bytes, placed) in pixels)
        {
            Gta6PedPartConverter.Pad(graphicsData, 0x1000);
            placed(graphicsData.Count);
            graphicsData.AddRange(bytes);
        }
        foreach (var (bytes, placed) in graphics.OrderByDescending(item => item.Bytes.Length))
        {
            Gta6PedPartConverter.Pad(graphicsData, 16);
            placed(graphicsData.Count);
            graphicsData.AddRange(bytes);
        }
        Gta6PedPartConverter.Pad(graphicsData, 16);
        if (graphicsData.Count > ChunkSize)
            Gta6PedPartConverter.Pad(graphicsData, (int)ChunkSize);

        // The bones moved (resized donors, seats, hinges, lamps): every port kept its donor's signature (2026-12-22).
        if (resource.PointerAt(drawable + 0x18) is var skeletonAt and >= 0)
            Gta6Skeleton.Sign(resource, patch, skeletonAt);

        // New system data (declaration copies) after the old, none of it across the boundary between the section's two
        // memory chunks (a multiple of 64 KB, then the rest).
        var systemData = new List<byte>(patch);
        var placements = PlaceAppended(patch.Length, appended.Select(a => a.Bytes.Length).ToList());
        for (int i = 0; i < appended.Count; i++)
        {
            while (systemData.Count < placements[i])
                systemData.Add(0);
            appended[i].Placed(placements[i]);
            systemData.AddRange(appended[i].Bytes);
        }
        Gta6PedPartConverter.Pad(systemData, 16);
        var systemBytes = systemData.ToArray();
        patch.CopyTo(systemBytes, 0);

        long pageMap = resource.PointerAt(0x08);
        if (pageMap >= 0)
        {
            systemBytes[pageMap + 8] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(systemBytes.Length).Count;
            systemBytes[pageMap + 9] = (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(graphicsData.Count).Count;
        }
        ulong flags = ((ulong)(uint)graphicsData.Count | (templateFlags >> 32 & 0xF)) << 32 | (ulong)(uint)systemBytes.Length | (templateFlags & 0xF);
        var data = new byte[systemBytes.Length + graphicsData.Count];
        systemBytes.CopyTo(data, 0);
        graphicsData.CopyTo(data, systemBytes.Length);
        if (BoneRecordFaults(data, flags, templateKind) is var (past, lacking) && past.Count + lacking.Count > 0)
            throw new InvalidDataException($"The body's bone records are wrong, the game would crash on it or miss parts of it: {string.Join("; ", past.Concat(lacking).Take(6))}.");
        notes.Insert(0, $"{totalVertices:N0} vertices and {totalTriangles:N0} triangles over {lodModels.Count(m => m.Length > 0)} levels of detail; " +
            $"system {systemBytes.Length:N0} bytes (was {resource.SystemSize:N0}), graphics {graphicsData.Count:N0}.");
        return new Gta6VehicleBodyResult(data, flags, totalVertices, totalTriangles, notes, lampTargets, lampMoves, breakableParts, roleParts,
            parts.Where(part => part.Category == Gta6VehiclePart.Light).Select(part => template.Shaders[PartShader(part, BoneIndex(skeleton, part.Bone))].NameHash).ToHashSet());
    }

    // GTA VI's programs of see-through surfaces (glass, lenses).
    internal const uint LensProgram = 0x389206D1;
    internal static readonly uint[] SeeThroughPrograms = [0xFA9CC069, LensProgram];

    static bool IsTextured(Gta6VehiclePart part) => part.Category is Gta6VehiclePart.Textured or Gta6VehiclePart.Tiled;

    // How much more of what shows may be glass and lamps once a level is simplified: more comes through its panels (1.3 % on the 747 with
    // black patches along its side).
    const float GlassThrough = 0.005f;

    // How much of the vehicle's outside the parts picked by `lost` are, where a body can't draw their own look.
    static string LostLook(IReadOnlyList<Gta6VehiclePart> parts, Func<Gta6VehiclePart, bool> lost, bool plain) =>
        Gta6VehicleFarBody.ShareSeen(parts, lost) is >= 0.005f and var share ? $"{(plain ? Gta6VehicleSelfCheck.PlainLook : Gta6VehicleSelfCheck.LostLook)} {share:P0} of its outside." : "";

    /// <summary>
    /// The material IDs (vertex slot 24's last byte) a body's vertices use, on every level: the others are free for plain
    /// colours (see <see cref="Gta6VehicleColours"/>).
    /// </summary>
    public static HashSet<int> MaterialIds(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var ids = new HashSet<int>();
        for (int level = 0; level < 4; level++)
        {
            long models = resource.PointerAt(drawable + 0x50 + level * 8);
            if (models < 0)
                continue;
            foreach (long geometry in resource.PointerArray(models).SelectMany(model => resource.PointerArray(model + 0x08)))
            {
                long vertexBuffer = resource.PointerAt(geometry + 0x08);
                var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
                if (elements.FirstOrDefault(e => e.Slot == MaterialSlot) is not { Stride: > 0 } element)
                    continue;
                var buffer = resource.Slice(vertexBuffer, 0x48);
                var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L);
                int end = elements.Where(e => e.Offset > element.Offset).Select(e => (int)e.Offset).DefaultIfEmpty(stream.Length).Min();
                for (int at = element.Offset + element.Stride; at <= end; at += element.Stride)
                    ids.Add(stream[at - 1]);
            }
        }
        return ids;
    }

    /// <summary>A preview of a built body's most detailed level as a Wavefront OBJ: one object per geometry, named after its shader.</summary>
    public static void WriteObj(byte[] data, ulong flags, uint kind, string path)
    {
        var drawable = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        using var writer = new StreamWriter(path);
        int based = 1, n = 0;
        foreach (var geometry in drawable.Model.Lods.First(lod => lod.Count > 0))
        {
            writer.WriteLine($"o g{n++}_shader{geometry.ShaderIndex}");
            var positions = geometry.Positions();
            foreach (var p in positions)
                writer.WriteLine(FormattableString.Invariant($"v {p.X} {p.Y} {p.Z}"));
            for (int i = 0; i + 2 < geometry.Indices.Length; i += 3)
                writer.WriteLine($"f {geometry.Indices[i] + based} {geometry.Indices[i + 1] + based} {geometry.Indices[i + 2] + based}");
            based += positions.Length;
        }
    }

    /// <summary>A fragment drawable's shader's texture references (each slot's reference and name record), as hex.</summary>
    public static IEnumerable<string> DescribeShader(byte[] data, ulong flags, int shaderIndex)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = resource.PointerAt(0x18);
        long shader = resource.PointerArray(resource.PointerAt(drawable + 0x10) + 0x10)[shaderIndex];
        yield return $"shader at 0x{shader:X}: {Convert.ToHexString(resource.Slice(shader, 0x40))}";
        foreach (var (parameter, slot) in TextureSlots(resource, shader))
        {
            long reference = resource.PointerAt(slot);
            if (reference < 0)
                continue;
            long record = resource.PointerAt(reference + 0x30);
            yield return $" {parameter:X8} ref 0x{reference:X}: {Convert.ToHexString(resource.Slice(reference, 0x80))}";
            if (record >= 0)
                yield return $"    record 0x{record:X}: {Convert.ToHexString(resource.Slice(record - 0x10, 0x30))}";
        }
    }

    /// <summary>
    /// Each geometry of a body's most detailed level: how many of its meshlets' bounding spheres (decoded the way
    /// <see cref="Gta6GeometryWriter.MeshletSphere"/> writes them) hold all their vertices, and what the meshlets keep in
    /// the bits the writer leaves zero (word 2 bits 24-31, word 3 bits 12-31).
    /// </summary>
    public static IEnumerable<string> DescribeMeshlets(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        int lod = Enumerable.Range(0, 4).First(l => template.Model.Lods[l].Count > 0);
        int index = 0;
        foreach (long model in resource.PointerArray(resource.PointerAt(drawable + 0x50 + lod * 8)))
            foreach (long geometry in resource.PointerArray(model + 0x08))
            {
                var g = template.Model.Lods[lod][index++];
                var positions = g.Positions();
                long descriptor = resource.PointerAt(geometry + 0x40);
                long indexData = resource.PointerAt(resource.PointerAt(descriptor) + 0x18);
                int count = Gta6Resource.U16(resource.Slice(indexData, 2));
                int triangles = (int)Gta6Resource.U32(resource.Slice(indexData + 4, 4));
                long referenceStart = indexData + 12 + 16L * count + 4L * triangles;
                int contained = 0;
                float worst = 0, radiusSum = 0, reachSum = 0;
                var high2 = new Dictionary<uint, int>();
                var high3 = new Dictionary<uint, int>();
                for (int m = 0; m < count; m++)
                {
                    var meshlet = resource.Slice(indexData + 12 + 16L * m, 16);
                    uint w0 = Gta6Resource.U32(meshlet), w1 = Gta6Resource.U32(meshlet[4..]), w2 = Gta6Resource.U32(meshlet[8..]), w3 = Gta6Resource.U32(meshlet[12..]);
                    int vertices = (int)(w0 & 0x7F) + 1;
                    int reference = (int)(w1 & 0xFFFF) | (int)((w0 >> 14) & 1) << 16;
                    float radius = (float)BitConverter.UInt16BitsToHalf((ushort)(w0 >> 16));
                    var centre = new Vector3((int)(w2 & 0xFFF) - 0x800 + 0.5f, (int)((w2 >> 12) & 0xFFF) - 0x800 + 0.5f, (int)(w3 & 0xFFF) - 0x800 + 0.5f) / 16;
                    float reach = 0;
                    for (int i = 0; i < vertices; i++)
                    {
                        int v = Gta6Resource.U16(resource.Slice(referenceStart + 2L * (reference + i), 2));
                        if (v < positions.Length)
                            reach = Math.Max(reach, Vector3.Distance(centre, positions[v]));
                    }
                    if (reach <= radius + 0.002f)
                        contained++;
                    worst = Math.Max(worst, reach - radius);
                    radiusSum += radius;
                    reachSum += reach;
                    high2[w2 >> 24] = high2.GetValueOrDefault(w2 >> 24) + 1;
                    high3[w3 >> 12] = high3.GetValueOrDefault(w3 >> 12) + 1;
                }
                string Top(Dictionary<uint, int> d) => string.Join(" ", d.OrderByDescending(e => e.Value).Take(4).Select(e => $"{e.Key:X}x{e.Value}"));
                yield return $"shader {g.ShaderIndex,2} meshlets {count,5} spheres holding their vertices {contained,5} worst overshoot {worst * 100,7:0.0} cm " +
                    $"mean radius {(count > 0 ? radiusSum / count : 0):0.000} mean reach {(count > 0 ? reachSum / count : 0):0.000} | w2>>24: {Top(high2)} | w3>>12 ({high3.Count} values): {Top(high3)}";
            }
    }

    /// <summary>Each shader of a body's most detailed level: program, texture slots, and the bones its geometries sit on.</summary>
    public static IEnumerable<string> DescribeShaders(byte[] data, ulong flags, uint kind)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        var shaders = resource.PointerArray(resource.PointerAt(drawable + 0x10) + 0x10);
        var lod = template.Model.Lods.First(g => g.Count > 0);
        var named = new[] { "DiffuseTex", "BumpTex", "SpecularTex", "EmissiveTex" }.ToDictionary(n => Hashing.GtaHash.Joaat(n), n => n[..1]);
        for (int i = 0; i < shaders.Length; i++)
        {
            var geometries = lod.Where(g => g.ShaderIndex == i).ToList();
            var bones = geometries.SelectMany(VertexBones).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b)
                .OrderByDescending(g => g.Count()).Take(6).Select(g => skeleton.Bones[g.Key].Name);
            var slots = TextureSlots(resource, shaders[i]);
            yield return $"shader {i,2} {template.Shaders[i].NameHash:X8} bucket {Bucket(resource, shaders[i]),2} slots {slots.Count,2} {string.Concat(slots.Select(s => named.GetValueOrDefault(s.Parameter, "")))} " +
                $"geoms {geometries.Count} tris {geometries.Sum(g => g.Indices.Length / 3),6} bones {string.Join(",", bones)}";
        }
    }

    /// <summary>
    /// For each geometry of a body's most detailed level: the commonest values of the vertex element in <paramref name="slot"/>
    /// (as hex) and the bones the vertices having each sit on.
    /// </summary>
    /// <summary>Every vertex of the most detailed level inside a box: geometry, shader, position, heaviest bone and its value in a slot (hex).</summary>
    public static IEnumerable<string> DescribeVerticesIn(byte[] data, ulong flags, uint kind, Vector3 low, Vector3 high, int slot)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        var lod = template.Model.Lods.First(g => g.Count > 0);
        var offsets = resource.PointerArray(resource.PointerAt(drawable + 0x50)).SelectMany(model => resource.PointerArray(model + 0x08)).ToArray();
        for (int g = 0; g < lod.Count && g < offsets.Length; g++)
        {
            long vertexBuffer = resource.PointerAt(offsets[g] + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            int found = Array.FindIndex(elements, e => e.Slot == slot);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var positions = lod[g].Positions();
            var bones = VertexBones(lod[g]);
            for (int v = 0; v < positions.Length; v++)
            {
                var p = positions[v];
                if (p != Vector3.Clamp(p, low, high))
                    continue;
                string value = found < 0 ? "-" : Convert.ToHexString(stream, elements[found].Offset + v * elements[found].Stride, elements[found].Stride);
                string bone = bones[v] >= 0 && bones[v] < skeleton.Bones.Count ? skeleton.Bones[bones[v]].Name : bones[v].ToString();
                yield return FormattableString.Invariant($"g{g}	{lod[g].ShaderIndex}	{p.X:0.000}	{p.Y:0.000}	{p.Z:0.000}	{bone}	{value}");
            }
        }
    }

    /// <summary>
    /// Each geometry of a shader in a body's most detailed level: its vertex elements (slot, format, stride), then for each
    /// bone the commonest values (hex) of every element but positions, normals and blend data.
    /// </summary>
    public static IEnumerable<string> DescribeShaderVertices(byte[] data, ulong flags, uint kind, int shaderIndex, string? vertexBone = null)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        int lodIndex = Enumerable.Range(0, 4).First(l => template.Model.Lods[l].Count > 0);
        var lod = template.Model.Lods[lodIndex];
        var offsets = resource.PointerArray(resource.PointerAt(drawable + 0x50 + lodIndex * 8)).SelectMany(model => resource.PointerArray(model + 0x08)).ToArray();
        for (int g = 0; g < lod.Count && g < offsets.Length; g++)
        {
            if (lod[g].ShaderIndex != shaderIndex)
                continue;
            long vertexBuffer = resource.PointerAt(offsets[g] + 0x08);
            var (elements, count) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var bones = VertexBones(lod[g]);
            yield return $"g{g} shader {shaderIndex} vertices {count}: " + string.Join(" ", elements.Select(e => $"s{e.Slot}/f{e.Format}/{e.Stride}"));
            // Triangles whose corners differ in an element (their values blend across the triangle), per element.
            var indices = lod[g].Indices;
            yield return "  triangles blending: " + string.Join(" ", elements.Where(e => e.Slot is not (0 or 4 or 16 or 20)).Select(e =>
            {
                int blended = 0;
                for (int t = 0; t + 2 < indices.Length; t += 3)
                {
                    var a = stream.AsSpan(e.Offset + indices[t] * e.Stride, e.Stride);
                    if (!a.SequenceEqual(stream.AsSpan(e.Offset + indices[t + 1] * e.Stride, e.Stride)) || !a.SequenceEqual(stream.AsSpan(e.Offset + indices[t + 2] * e.Stride, e.Stride)))
                        blended++;
                }
                return $"s{e.Slot} {blended}/{indices.Length / 3}";
            }));
            if (elements.FirstOrDefault(e => e.Slot == MaterialSlot) is { Stride: > 0 } ids)
            {
                int blended = 0;
                for (int t = 0; t + 2 < indices.Length; t += 3)
                    if (stream[ids.Offset + indices[t] * ids.Stride] != stream[ids.Offset + indices[t + 1] * ids.Stride] || stream[ids.Offset + indices[t] * ids.Stride] != stream[ids.Offset + indices[t + 2] * ids.Stride])
                        blended++;
                yield return $"  triangles blending s24 byte 0: {blended}/{indices.Length / 3}";
            }
            foreach (var e in elements.Where(e => e.Slot == 25))
            {
                var mixes = new Dictionary<string, int>();
                for (int t = 0; t + 2 < indices.Length; t += 3)
                {
                    var corners = Enumerable.Range(0, 3).Select(k => Convert.ToHexString(stream, e.Offset + indices[t + k] * e.Stride, e.Stride)).Distinct().Order().ToList();
                    if (corners.Count > 1)
                        mixes[string.Join("+", corners)] = mixes.GetValueOrDefault(string.Join("+", corners)) + 1;
                }
                yield return $"  s{e.Slot} blends: " + string.Join(" ", mixes.OrderByDescending(m => m.Value).Take(6).Select(m => $"{m.Key} x{m.Value}"));
            }
            if (vertexBone != null)
            {
                // Every vertex of one bone: position, normal and each element's value.
                var positions = lod[g].Positions();
                var normals = lod[g].Normals();
                for (int v = 0; v < count; v++)
                    if (bones[v] >= 0 && bones[v] < skeleton.Bones.Count && skeleton.Bones[bones[v]].Name == vertexBone)
                        yield return FormattableString.Invariant($"  v{v} p {positions[v].X:0.000} {positions[v].Y:0.000} {positions[v].Z:0.000} n {normals?[v].X:0.00} {normals?[v].Y:0.00} {normals?[v].Z:0.00} ") +
                            string.Join(" ", elements.Where(e => e.Slot is not (0 or 4 or 16 or 20 or 28)).Select(e => $"s{e.Slot}={Convert.ToHexString(stream, e.Offset + v * e.Stride, e.Stride)}"));
                continue;
            }
            foreach (var group in Enumerable.Range(0, count).GroupBy(v => bones[v]).OrderBy(b => b.Key))
            {
                string bone = group.Key >= 0 && group.Key < skeleton.Bones.Count ? skeleton.Bones[group.Key].Name : group.Key.ToString();
                foreach (var element in elements.Where(e => e.Slot is not (0 or 4 or 16 or 20)))
                    yield return $"  {bone} x{group.Count()} s{element.Slot}: " + string.Join(" ", group
                        .GroupBy(v => Convert.ToHexString(stream, element.Offset + v * element.Stride, element.Stride))
                        .OrderByDescending(v => v.Count()).Take(5).Select(v => $"{v.Key}x{v.Count()}"));
            }
        }
    }

    public static IEnumerable<string> DescribeVertexValues(byte[] data, ulong flags, uint kind, int slot)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var template = Gta6DrawableFile.Load(data, flags, kind).Drawables[0];
        var skeleton = template.Skeleton!;
        var lod = template.Model.Lods.First(g => g.Count > 0);
        var offsets = resource.PointerArray(resource.PointerAt(drawable + 0x50)).SelectMany(model => resource.PointerArray(model + 0x08)).ToArray();
        for (int g = 0; g < lod.Count && g < offsets.Length; g++)
        {
            long vertexBuffer = resource.PointerAt(offsets[g] + 0x08);
            var (elements, _) = Gta6DrawableGeometry.ReadDeclaration(resource, vertexBuffer);
            int found = Array.FindIndex(elements, e => e.Slot == slot);
            if (found < 0)
                continue;
            var element = elements[found];
            var buffer = resource.Slice(vertexBuffer, 0x48);
            var stream = resource.Slice(resource.Pointer(buffer[0x18..]), Gta6Resource.U32(buffer[0x08..]) * 4L).ToArray();
            var bones = VertexBones(lod[g]);
            var groups = Enumerable.Range(0, lod[g].VertexCount)
                .GroupBy(v => Convert.ToHexString(stream, element.Offset + v * element.Stride, element.Stride))
                .OrderByDescending(group => group.Count()).Take(4);
            foreach (var group in groups)
            {
                var names = group.Select(v => bones[v]).Where(b => b >= 0 && b < skeleton.Bones.Count).GroupBy(b => b)
                    .OrderByDescending(b => b.Count()).Take(5).Select(b => skeleton.Bones[b.Key].Name);
                yield return $"g{g,2} shader {lod[g].ShaderIndex,2} s{slot} {group.Key} x{group.Count(),6} bones {string.Join(",", names)}";
            }
        }
    }

    /// <summary>The models of a body's most detailed level and their first geometry's structures, as hex.</summary>
    public static IEnumerable<string> DescribeModels(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = resource.PointerAt(0x18);
        foreach (long model in resource.PointerArray(resource.PointerAt(drawable + 0x50)))
        {
            yield return $"model 0x{model:X}: {Convert.ToHexString(resource.Slice(model, 0x40))}";
            long shaderIndices = resource.PointerAt(model + 0x20);
            var all = resource.PointerArray(model + 0x08);
            for (int g = 0; g < all.Length; g++)
            {
                long vbg = resource.PointerAt(all[g] + 0x08);
                yield return $"  g{g} shader {resource.U16(shaderIndices + g * 2),2} geo+20 {Convert.ToHexString(resource.Slice(all[g] + 0x20, 0x20))} vb+08 {Convert.ToHexString(resource.Slice(vbg + 0x08, 0x10))} decl+138 {resource.U32(resource.PointerAt(vbg + 0x40) + 0x138):X8}";
            }
            long geometry = all[0];
            yield return $"  geometry 0x{geometry:X}: {Convert.ToHexString(resource.Slice(geometry, 0x60))}";
            long vb = resource.PointerAt(geometry + 0x08), descriptor = resource.PointerAt(geometry + 0x40);
            yield return $"  vertex buffer 0x{vb:X}: {Convert.ToHexString(resource.Slice(vb, 0x50))}";
            yield return $"  descriptor 0x{descriptor:X}: {Convert.ToHexString(resource.Slice(descriptor, 0x30))}";
            long ib = resource.PointerAt(descriptor);
            yield return $"  index buffer 0x{ib:X}: {Convert.ToHexString(resource.Slice(ib, 0x30))}";
        }
    }

    /// <summary>The resource root's page map (root +08), as hex.</summary>
    public static string DescribePageMap(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long map = resource.PointerAt(0x08);
        return map < 0 ? "none" : $"at 0x{map:X}: " + Convert.ToHexString(resource.Slice(map, 0x40));
    }

    /// <summary>Each geometry of a fragment's main drawable (most detailed level): its vertex count, buffer size and streams.</summary>
    public static IEnumerable<string> DescribeStreams(byte[] data, ulong flags)
    {
        var resource = new Gta6Resource(data, flags);
        long root = resource.PointerAt(0x18);
        foreach (long model in resource.PointerArray(resource.PointerAt(root + 0x50)))
        {
            var geometries = resource.PointerArray(model + 0x08);
            long shaderIndices = resource.PointerAt(model + 0x20);
            for (int g = 0; g < geometries.Length; g++)
            {
                long geometry = geometries[g];
                int shader = shaderIndices < 0 ? -1 : resource.U16(shaderIndices + g * 2);
                long vertexBuffer = resource.PointerAt(geometry + 0x08);
                long declaration = resource.PointerAt(vertexBuffer + 0x40);
                int count = (int)(resource.U32(declaration + Gta6GeometryWriter.DeclarationCount) >> 10);
                var streams = new List<string>();
                for (int slot = 0; slot < Gta6GeometryWriter.SlotCount; slot++)
                    if (resource.U8(declaration + Gta6GeometryWriter.DeclarationStrides + slot) is > 0 and var stride)
                        streams.Add($"s{slot}:f{resource.U8(declaration + Gta6GeometryWriter.DeclarationFormats + slot)}x{stride}@{resource.U32(declaration + slot * 4):X}");
                yield return $"shader {shader,2} count {count,6} {string.Join(" ", streams.Select(x => x[..x.IndexOf('@')]))}";
            }
        }
    }

    static readonly uint DiffuseParameter = Hashing.GtaHash.Joaat("DiffuseTex"), BumpParameter = Hashing.GtaHash.Joaat("BumpTex"),
        SpecularParameter = Hashing.GtaHash.Joaat("SpecularTex"), EmissiveParameter = Hashing.GtaHash.Joaat("EmissiveTex");

    // The shader a shader group's shader i takes its textures through: (parameter hash, pointer slot) of each.
    static List<(uint Parameter, long Slot)> TextureSlots(Gta6Resource resource, long shader)
    {
        var slots = new List<(uint, long)>();
        long layout = resource.PointerAt(shader + 0x20), pointers = resource.PointerAt(shader + 0x10);
        int count = layout < 0 || pointers < 0 ? 0 : resource.U8(layout + 1);
        for (int i = 0; i < count; i++)
            slots.Add((resource.U32(layout + 8 + i * 8), pointers + i * 8));
        return slots;
    }

    // The model's textures embedded in the shader group (+08: a dictionary {+18 u32 1; +20 atArray of u32 joaat keys,
    // sorted; +30 atArray of texture blocks}), and the textured shader's colour, normal and specular slots pointed at them
    // through references of their own (the donor's are shared with its other shaders). A reference (0x50) names its
    // texture at +30 through a record: a tagged pointer to {u32 6; u32 0; u32 joaat(name); u32 0} 0x10 before it, then
    // the name's 64-bit hash. The game finds an embedded texture by those hashes.
    // The 64-bit name hash of the texture a shader's slot names (reference +30 -> record: hash at +08), if any.
    static ulong? TextureHash(Gta6Resource resource, long slot) => ReferenceHash(resource, resource.PointerAt(slot));

    // The 64-bit name hash of the texture a reference names, if any.
    static ulong? ReferenceHash(Gta6Resource resource, long reference)
    {
        long record = reference < 0 ? -1 : resource.PointerAt(reference + 0x30);
        return record < 0 ? null : resource.U64(record + 8);
    }

    // Texture name hashes two or more shaders of a shader group name.
    static HashSet<ulong> SharedTextureHashes(Gta6Resource resource, long group)
    {
        var users = new Dictionary<ulong, HashSet<long>>();
        foreach (long shader in resource.PointerArray(group + 0x10))
            foreach (var (_, slot) in TextureSlots(resource, shader))
                if (TextureHash(resource, slot) is ulong hash)
                {
                    if (!users.TryGetValue(hash, out var set))
                        users[hash] = set = [];
                    set.Add(shader);
                }
        return [.. users.Where(u => u.Value.Count >= 2).Select(u => u.Key)];
    }

    // Each of `uses` (a shader and the colour map it takes: the textured parts' shader the model's colour map, the decals'
    // the decal map) gets its maps; the textures go into one dictionary (the shader group has one), each once.
    // A shader's texture slot: its parameter, the reference it holds in the donor, and where a new reference's address goes.
    // A copy's slot (see CloneShader) carries its reference's bytes and its texture's name hash instead (the record copied
    // may be another vehicle's).
    internal sealed record TextureSlot(uint Parameter, long Old, Action<ulong> Point)
    {
        public byte[]? Reference { get; init; }
        public ulong? Hash { get; init; }
    }

    // A shader the model's textures go to: its colour map; its slots when they aren't the donor record's own (a copy made
    // by CloneShader); a spec map of its own.
    internal sealed record TextureUse(int Shader, Texture Colour, IReadOnlyList<TextureSlot>? Slots = null, Texture? Spec = null);

    static ulong System(long at) => 0x5000_0000UL | (ulong)at;

    // Whether a shader's record can be copied as CloneShader does: its parameter values right before its texture pointers,
    // as the game lays them out (the values block's size is not recorded; it runs up to the pointers).
    static bool CanClone(Gta6Resource resource, long shader)
    {
        long values = resource.PointerAt(shader + 0x08), pointers = resource.PointerAt(shader + 0x10), layout = resource.PointerAt(shader + 0x20);
        return values >= 0 && pointers > values && pointers - values <= 0x1000 && layout >= 0;
    }

    // Makes the shader record `into` a copy of `from` (its program, pass, flags and parameters) with parameter values, a
    // layout and texture pointers of its own (the game's bodies never share them between records; the values block starts
    // with a pointer to itself that the game turns into an address when it loads), and its own copy of every texture
    // reference and name record (see EmbedTextures: a shared name record is turned twice). The texture pointers go to
    // `late`, to be placed after every reference that writes into them. Returns the copy's slots. `from` is a record of
    // `resource` (the body's own, as `patch` has it), or of another vehicle's body, `foreign` (see Gta6BorrowedShader):
    // a record is self-contained but for those three pointers, its texture references (0x50 bytes) but for their name.
    static List<TextureSlot> CloneShader(Gta6Resource resource, byte[] patch, long from, long into,
        List<(byte[] Bytes, Action<long> Placed)> appended, List<(byte[] Bytes, Action<long> Placed)> late, Gta6Resource? foreign = null)
    {
        var source = foreign ?? resource;
        long values = source.PointerAt(from + 0x08), pointers = source.PointerAt(from + 0x10), layout = source.PointerAt(from + 0x20);
        int count = source.U8(layout + 1), entries = source.U8(layout + 4);
        if (foreign != null)
            foreign.Slice(from, 0x40).CopyTo(patch.AsSpan((int)into));
        else
            patch.AsSpan((int)from, 0x40).CopyTo(patch.AsSpan((int)into));
        var valueCopy = source.Slice(values, pointers - values).ToArray();
        appended.Add((valueCopy, at =>
        {
            // Pointers into the block itself (the first) move with it.
            for (int o = 0; o + 8 <= valueCopy.Length; o += 8)
                if (BinaryPrimitives.ReadUInt64LittleEndian(valueCopy.AsSpan(o)) is var q && q >> 28 == 5 && source.Offset(q) is var target
                    && target >= values && target < pointers)
                    BinaryPrimitives.WriteUInt64LittleEndian(valueCopy.AsSpan(o), System(at + (target - values)) | (q & 7));
            BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)into + 0x08), System(at));
        }));
        var layoutCopy = source.Slice(layout, 8 + entries * 8).ToArray();
        appended.Add((layoutCopy, at => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)into + 0x20), System(at))));
        var pointerCopy = new byte[count * 8];
        var slots = new List<TextureSlot>();
        for (int i = 0; i < count; i++)
        {
            int index = i;
            long old = source.PointerAt(pointers + i * 8);
            slots.Add(new TextureSlot(source.U32(layout + 8 + i * 8), foreign == null ? old : -1, value => BinaryPrimitives.WriteUInt64LittleEndian(pointerCopy.AsSpan(index * 8), value))
            {
                Reference = old < 0 ? null : source.Slice(old, 0x50).ToArray(),
                Hash = ReferenceHash(source, old),
            });
            if (old < 0)
                continue;
            // The reference and its name record, copied (EmbedTextures replaces some with its own).
            long name = source.PointerAt(old + 0x30);
            var reference = source.Slice(old, 0x50).ToArray();
            if (name >= 0x10)
            {
                var record = source.Slice(name - 0x10, 0x20).ToArray();
                long recordAt = 0;
                appended.Add((record, at =>
                {
                    recordAt = at;
                    BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(0x10), System(at) | 5);
                }));
                appended.Add((reference, at =>
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(reference.AsSpan(0x30), System(recordAt + 0x10));
                    slots[index].Point(System(at));
                }));
            }
            else
                appended.Add((reference, at => slots[index].Point(System(at))));
        }
        late.Add((pointerCopy, at => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)into + 0x10), System(at))));
        return slots;
    }

    static void EmbedTextures(Gta6Resource resource, byte[] patch, long drawable, IReadOnlyList<TextureUse> uses, Gta6VehicleTextures textures,
        List<(byte[] Bytes, Action<long> Placed)> appended, List<(byte[] Bytes, Action<long> Placed)> pixels, List<string> notes)
    {
        long group = resource.PointerAt(drawable + 0x10);
        string prefix = textures.Name.ToLowerInvariant();
        var flat = new byte[16 * 16 * 4];
        var plain = new byte[16 * 16 * 4];
        var dark = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            (flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2], flat[i * 4 + 3]) = (255, 128, 128, 255);   // BGRA: x 0.5, y 0.5, z 1
            (plain[i * 4], plain[i * 4 + 1], plain[i * 4 + 2], plain[i * 4 + 3]) = (64, 64, 64, 255);
            dark[i * 4 + 3] = 255;
        }
        // A normal or specular map the shader shares with other shaders of the body is one of the game's own defaults
        // (engine-resident, in no texture database: 5A693BBE's specular 78D93E08A015F5B5 and normal AD54F974B44DD962): it
        // stays, as the game's own materials keep it (a plain grey specular map of ours made black plastic glossy enough to
        // mirror the street in sparkles, sierra25's bed floor, 2026-12-13). Only a map of the donor's own parts is replaced.
        var shared = SharedTextureHashes(resource, group);
        Texture? flatMap = null, plainMap = null, darkMap = null;
        var maps = new List<(TextureUse Use, uint Parameter, Texture Texture, bool Srgb)>();
        var records = resource.PointerArray(group + 0x10);
        IReadOnlyList<TextureSlot> SlotsOf(TextureUse use) => use.Slots ?? [.. TextureSlots(resource, records[use.Shader])
            .Select(s => new TextureSlot(s.Parameter, resource.PointerAt(s.Slot), value => BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)s.Slot), value)))];
        foreach (var use in uses)
        {
            var colour = use.Colour;
            var shaderSlots = SlotsOf(use);
            bool Own(uint parameter) => shaderSlots.Where(s => s.Parameter == parameter).Any(s => (s.Hash ?? ReferenceHash(resource, s.Old)) is ulong hash && !shared.Contains(hash));
            // The colour map always; a flat normal, a plain specular and a dark emissive map (the donor's would glow its own
            // pattern over the model) only for the slots the shader has.
            maps.Add((use, DiffuseParameter, colour, true));
            if (shaderSlots.Any(s => s.Parameter == BumpParameter) && Own(BumpParameter))
                maps.Add((use, BumpParameter, flatMap ??= Imaging.TextureEncoder.Encode(prefix + "_flat_n", 16, 16, flat, TextureFormat.A8R8G8B8, 1), false));
            // The colour map's shader takes the baked spec map, replacing even a shared default (2026-12-15): the default
            // is glossy (see export_vehicle.py's "Specular"), and the slot's reference is the shader's own copy, so the
            // shaders sharing the default keep it. The spec map is in the colour map's layout, so no other shader takes it.
            bool colourMap = colour.Name == textures.Atlas().Name;
            // A repeating material's copy of the textured shader takes its look as a spec map of its own.
            if (shaderSlots.Any(s => s.Parameter == SpecularParameter) && colourMap && textures.SpecMap() is { } specMap)
                maps.Add((use, SpecularParameter, specMap, false));
            else if (shaderSlots.Any(s => s.Parameter == SpecularParameter) && use.Spec is { } ownSpec)
                maps.Add((use, SpecularParameter, ownSpec, false));
            else if (shaderSlots.Any(s => s.Parameter == SpecularParameter) && Own(SpecularParameter))
                maps.Add((use, SpecularParameter, plainMap ??= Imaging.TextureEncoder.Encode(prefix + "_plain_s", 16, 16, plain, TextureFormat.A8R8G8B8, 1), false));
            // The emissive map: the model's glowing parts' (see Gta6VehicleGlow) for the colour map's shader, else a dark one.
            if (shaderSlots.Any(s => s.Parameter == EmissiveParameter))
                maps.Add((use, EmissiveParameter, (colourMap ? textures.GlowMap() : null)
                    ?? (darkMap ??= Imaging.TextureEncoder.Encode(prefix + "_dark_e", 16, 16, dark, TextureFormat.A8R8G8B8, 1)), true));
        }
        var entries = new List<(uint Joaat, byte[] Block)>();
        var blockAts = new Dictionary<byte[], long>(ReferenceEqualityComparer.Instance);
        foreach (var (texture, srgb) in maps.Select(m => (m.Texture, m.Srgb)).DistinctBy(m => m.Texture.Name))
        {
            string name = texture.Name;
            uint joaat = Hashing.GtaHash.Joaat(name);
            ulong hash = Gta6TextureDatabase.NameHash(name);
            // A name record: header, then a tagged pointer to it and the hash; its owner points at +10. Each owner needs a
            // record of its own: the game turns the record's pointer into an address in place when it loads, once per owner
            // (a shared record is turned twice and the load fails).
            Func<long> NameRecord()
            {
                var nameRecord = new byte[0x20];
                BinaryPrimitives.WriteUInt32LittleEndian(nameRecord, 6);
                BinaryPrimitives.WriteUInt32LittleEndian(nameRecord.AsSpan(8), joaat);
                BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x18), hash);
                long recordAt = 0;
                appended.Add((nameRecord, at =>
                {
                    recordAt = at;
                    BinaryPrimitives.WriteUInt64LittleEndian(nameRecord.AsSpan(0x10), System(at) | 5);
                }));
                return () => recordAt + 0x10;
            }
            // Each shader's own reference: a copy of its old one, naming the new texture.
            foreach (var slot in maps.Where(m => m.Texture.Name == texture.Name)
                .SelectMany(m => SlotsOf(m.Use).Where(s => s.Parameter == m.Parameter)))
            {
                long old = slot.Old;
                if (old < 0 && slot.Reference == null)
                    continue;
                var record = NameRecord();
                var reference = slot.Reference?.ToArray() ?? resource.Slice(old, 0x50).ToArray();
                appended.Add((reference, at =>
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(reference.AsSpan(0x30), System(record()));
                    slot.Point(System(at));
                }));
            }
            var blockRecord = NameRecord();
            var written = Gta6TextureWriter.Write(texture, Gta6TextureWriter.Dxgi(texture, srgb));
            var block = written.Block;
            pixels.Add((written.Pixels, at => BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x18), 0x6000_0000UL | (ulong)at)));
            entries.Add((joaat, block));
            appended.Add((block, at =>
            {
                BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x28), System(at + 0x50));
                BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x30), System(blockRecord()));
                blockAts[block] = at;
            }));
        }
        // Keys sorted, the blocks in the same order.
        var sorted = entries.OrderBy(e => e.Joaat).ToList();
        var keys = new byte[Math.Max(16, sorted.Count * 4)];
        for (int i = 0; i < sorted.Count; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(keys.AsSpan(i * 4), sorted[i].Joaat);
        var pointerArray = new byte[sorted.Count * 8];
        long keysAt = 0, pointersAt = 0;
        appended.Add((keys, at => keysAt = at));
        appended.Add((pointerArray, at =>
        {
            pointersAt = at;
            for (int i = 0; i < sorted.Count; i++)
                BinaryPrimitives.WriteUInt64LittleEndian(pointerArray.AsSpan(i * 8), System(blockAts[sorted[i].Block]));
        }));
        var dictionary = new byte[0x40];
        appended.Add((dictionary, at =>
        {
            var span = dictionary.AsSpan();
            uint counts = (uint)sorted.Count | (uint)sorted.Count << 16;
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x18..], 1);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x20..], System(keysAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x28..], counts);
            BinaryPrimitives.WriteUInt64LittleEndian(span[0x30..], System(pointersAt));
            BinaryPrimitives.WriteUInt32LittleEndian(span[0x38..], counts);
            BinaryPrimitives.WriteUInt64LittleEndian(patch.AsSpan((int)group + 0x08), System(at));
        }));
        foreach (var use in uses)
        {
            var colour = use.Colour;
            var others = maps.Where(m => m.Use == use && m.Texture.Name != colour.Name).Select(m => m.Texture.Name).ToList();
            notes.Add($"Embedded {colour.Name} ({colour.Width}x{colour.Height} {colour.Format}, {colour.Levels} mips)" +
                (others.Count > 0 ? $" and {string.Join(", ", others)}" : "") + $" for shader {use.Shader}.");
        }
    }

    // Where each appended item goes (16-byte aligned after the old data), so that none crosses the boundary between the
    // section's memory chunks once its final size is known.
    static long[] PlaceAppended(long start, List<int> sizes)
    {
        var placed = new long[sizes.Count];
        long boundary = 0;
        for (int round = 0; round < 8; round++)
        {
            long at = start;
            for (int i = 0; i < sizes.Count; i++)
            {
                at = (at + 15) & ~15L;
                if (boundary > 0 && at < boundary && at + sizes[i] > boundary)
                    at = boundary;
                placed[i] = at;
                at += sizes[i];
            }
            long end = (at + 15) & ~15L;
            long next = end > ChunkSize && end % ChunkSize != 0 ? end / ChunkSize * ChunkSize : 0;
            if (next == boundary)
                return placed;
            boundary = next;
        }
        return placed;
    }

    // Per-vertex tangents from the texture coordinates (handedness in w), perpendicular to the normals.
    internal static Vector4[] Tangents(Vector3[] positions, Vector3[] normals, Vector2[] uvs, ushort[] indices)
    {
        var tan = new Vector3[positions.Length];
        var bit = new Vector3[positions.Length];
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            int a = indices[t], b = indices[t + 1], c = indices[t + 2];
            Vector3 e1 = positions[b] - positions[a], e2 = positions[c] - positions[a];
            Vector2 d1 = uvs[b] - uvs[a], d2 = uvs[c] - uvs[a];
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-12f)
                continue;
            float r = 1 / det;
            var sdir = (e1 * d2.Y - e2 * d1.Y) * r;
            var tdir = (e2 * d1.X - e1 * d2.X) * r;
            foreach (int v in (int[])[a, b, c])
            {
                tan[v] += sdir;
                bit[v] += tdir;
            }
        }
        var result = new Vector4[positions.Length];
        for (int v = 0; v < positions.Length; v++)
        {
            var n = normals[v].LengthSquared() > 0 ? Vector3.Normalize(normals[v]) : Vector3.UnitZ;
            var t = tan[v] - n * Vector3.Dot(n, tan[v]);
            if (t.LengthSquared() < 1e-12f)
                t = Vector3.Cross(n, MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
            t = Vector3.Normalize(t);
            float w = Vector3.Dot(Vector3.Cross(n, t), bit[v]) < 0 ? -1 : 1;
            result[v] = new Vector4(t, w);
        }
        return result;
    }
}

/// <summary>A boat's hull: the box round its body, the keel its lowest point (see <see cref="Gta6VehicleFit.Between"/>).</summary>
public sealed record Gta6BoatHull(Vector3 Min, Vector3 Max)
{
    /// <summary>Bow to stern.</summary>
    public float Length => Max.Y - Min.Y;

    /// <summary>Side to side.</summary>
    public float Beam => Max.X - Min.X;

    public Vector3 Middle => (Min + Max) / 2;

    /// <summary>The box round the points; null without any.</summary>
    public static Gta6BoatHull? Of(IEnumerable<Vector3> points)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        bool any = false;
        foreach (var p in points)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
            any = true;
        }
        return any ? new Gta6BoatHull(min, max) : null;
    }
}

/// <summary>A GTA VI vehicle a model could be built on, and how far its wheels, seat and steering wheel are from the model's.</summary>
public sealed record Gta6VehicleDonor(string Name, string Class, double Score, IReadOnlyDictionary<string, Vector3> Bones, Gta6VehicleFit Fit);

/// <summary>
/// How a model is fitted onto a donor: scaled across (track) and along (wheelbase) and moved so its wheel arches sit over the
/// donor's wheels, which stay where the donor has them.
/// </summary>
public sealed record Gta6VehicleFit(Vector3 Scale, Vector3 Offset)
{
    public static readonly Gta6VehicleFit None = new(Vector3.One, Vector3.Zero);

    public Vector3 Apply(Vector3 position) => position * Scale + Offset;

    public Gta6VehiclePart Apply(Gta6VehiclePart part) => part with
    {
        Positions = [.. part.Positions.Select(Apply)],
        Normals = [.. part.Normals.Select(n => n / Scale is var m && m.LengthSquared() > 0 ? Vector3.Normalize(m) : n)],
    };

    /// <summary>
    /// The fit of a model's wheels (wheel_lf, wheel_lr, and wheel_rf, wheel_rr when there are) onto a donor's; null when
    /// either lacks the left ones. Across, the model's axles' middle goes onto the donor's: a model's wheels need not sit
    /// on x = 0 (the AMG One's are 2.3 cm to the right, its body with them), and centring on the left wheels alone kept the
    /// body off the donor's wheels by that much. A boat (see <see cref="Gta6VehicleDonors.IsBoat"/>) fits by its hull,
    /// <paramref name="hull"/> onto <paramref name="donorHull"/> (null without both).
    /// </summary>
    public static Gta6VehicleFit? Between(IReadOnlyDictionary<string, Vector3> model, IReadOnlyDictionary<string, Vector3> donor,
        Gta6BoatHull? hull = null, Gta6BoatHull? donorHull = null)
    {
        // A boat by its hull: as much bigger all round as the mean (geometric) of its length's and its beam's ratios to the
        // donor's, so neither comes out much off the donor's; its hull's middle (along and across) on the donor's, and its
        // keel on the donor's keel, so it lies in the water as deep as the donor's hull does. A boat has no wheels to stand
        // on, and its seat and steering wheel span a short stretch of it: the Sea-Doo's seat and handlebars are 0.9 m apart
        // on a 3.4 m hull, the Tecnomar's 0.5 m on 27 m (2026-12-17).
        if (Gta6VehicleDonors.IsBoat(model))
        {
            if (hull is not { } own || donorHull is not { } other || own.Length < 0.5f || own.Beam < 0.2f || other.Length < 0.5f || other.Beam < 0.2f)
                return null;
            float scale = MathF.Sqrt(other.Length / own.Length * (other.Beam / own.Beam));
            return new Gta6VehicleFit(new Vector3(scale), new Vector3(other.Middle.X - scale * own.Middle.X, other.Middle.Y - scale * own.Middle.Y, other.Min.Z - scale * own.Min.Z));
        }
        // A helicopter (two rotors) by its rotors: as much bigger all round as its rotors are further
        // apart, its main rotor's hub on the donor's (2026-12-16).
        if (Gta6VehicleDonors.IsHelicopter(model))
        {
            if (!model.TryGetValue("rotor_main", out var mainRotor) || !model.TryGetValue("rotor_rear", out var tailRotor)
                || !donor.TryGetValue("rotor_main", out var donorMain) || !donor.TryGetValue("rotor_rear", out var donorTail))
                return null;
            float span = mainRotor.Y - tailRotor.Y, donorSpan = donorMain.Y - donorTail.Y;
            if (span < 0.5f || donorSpan < 0.5f)
                return null;
            float scale = donorSpan / span;
            return new Gta6VehicleFit(new Vector3(scale), donorMain - scale * mainRotor);
        }
        // A plane by its wings and length: as much bigger all round as the mean (geometric) of its span's and its length's
        // (pilot's seat to elevators) ratios to the donor's, so neither the wings nor the fuselage come out much off the
        // donor's; on its centre line, and its main wheels on the donor's, so it stands on the donor's gear (2026-12-16).
        if (Gta6VehicleDonors.IsPlane(model))
        {
            if (!model.TryGetValue("seat_dside_f", out var seat) || !model.TryGetValue("elevator_l", out var tail)
                || !donor.TryGetValue("seat_dside_f", out var donorSeat) || !donor.TryGetValue("elevator_l", out var donorTail)
                || Wings(model, donor) is not var (half, middle, donorHalf, donorCentre))
                return null;
            float length = seat.Y - tail.Y, donorLength = donorSeat.Y - donorTail.Y;
            if (length < 0.5f || donorLength < 0.5f || half < 0.25f || donorHalf < 0.25f)
                return null;
            float scale = MathF.Sqrt(donorHalf / half * (donorLength / length));
            // (Without main wheels on both, the pilot's seat on the donor's.)
            var (anchor, donorAnchor) = MainWheels(model) is { } wheels && MainWheels(donor) is { } donorWheels ? (wheels, donorWheels) : (seat, donorSeat);
            return new Gta6VehicleFit(new Vector3(scale), new Vector3(donorCentre - scale * middle, donorAnchor.Y - scale * anchor.Y, donorAnchor.Z - scale * anchor.Z));
        }
        if (!model.TryGetValue("wheel_lf", out var mf) || !model.TryGetValue("wheel_lr", out var mr)
            || !donor.TryGetValue("wheel_lf", out var df) || !donor.TryGetValue("wheel_lr", out var dr))
            return null;
        var (modelTrack, modelMiddle) = Track(model, mf, mr);
        var (donorTrack, donorMiddle) = Track(donor, df, dr);
        float wheelbase = mf.Y - mr.Y;
        if (wheelbase < 0.1f || (modelTrack < 0.1f) != (donorTrack < 0.1f))
            return null;
        float sy = (df.Y - dr.Y) / wheelbase;
        // (A bike, its wheels on its middle line, has no track: stretched across as along.)
        float sx = modelTrack < 0.1f ? sy : donorTrack / modelTrack;
        return new Gta6VehicleFit(new Vector3(sx, sy, 1), new Vector3(donorMiddle - sx * modelMiddle, df.Y - sy * mf.Y, (df.Z + dr.Z - mf.Z - mr.Z) / 2));
    }

    // A plane's half span and where its middle is across, the model's and the donor's, by the first pair of wing bones both
    // have: the wing tips (wingtip_1 left, wingtip_2 right: GTA V's and GTA VI's lights and trails), else the ailerons.
    // The pair is the same on both, as modellers place a pair alike: the F-22's ailerons sit at its wing tips' 78%, lazer's
    // at 55%, its wing tips at 6.77 and 4.92 m (2026-12-16). A pair without its right bone counts as mirrored.
    static (float Half, float Middle, float DonorHalf, float DonorMiddle)? Wings(IReadOnlyDictionary<string, Vector3> model, IReadOnlyDictionary<string, Vector3> donor)
    {
        foreach (var (left, right) in new[] { ("wingtip_1", "wingtip_2"), ("aileron_l", "aileron_r") })
        {
            if (!model.TryGetValue(left, out var a) || !donor.TryGetValue(left, out var b))
                continue;
            var c = model.TryGetValue(right, out var found) ? found : a with { X = -a.X };
            var d = donor.TryGetValue(right, out var donorFound) ? donorFound : b with { X = -b.X };
            return (MathF.Abs(c.X - a.X) / 2, (a.X + c.X) / 2, MathF.Abs(d.X - b.X) / 2, (b.X + d.X) / 2);
        }
        return null;
    }

    /// <summary>
    /// Whether a plane stands on a nose wheel (true: lazer, mammatus) or a tail wheel (false: duster, duster2): its wheel on
    /// the centre line is ahead of its main wheels or behind them; null without one of them.
    /// </summary>
    public static bool? NoseWheel(IReadOnlyDictionary<string, Vector3> bones)
    {
        var centre = bones.Where(b => b.Key.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase) && MathF.Abs(b.Value.X) <= 0.3f).Select(b => (Vector3?)b.Value).FirstOrDefault();
        return centre is { } wheel && MainWheels(bones) is { } mains ? wheel.Y > mains.Y : null;
    }

    // Where a plane's main wheels are (their middle): its wheels off the centre line (more than 30 cm out), so a tricycle's
    // nose wheel (lazer's and mammatus's wheel_lf, on the middle) and a tail dragger's tail wheel (duster's wheel_lr) are
    // not among them; null without any.
    static Vector3? MainWheels(IReadOnlyDictionary<string, Vector3> bones)
    {
        var mains = bones.Where(b => b.Key.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase) && MathF.Abs(b.Value.X) > 0.3f).Select(b => b.Value).ToList();
        return mains.Count == 0 ? null : mains.Aggregate(Vector3.Zero, (sum, p) => sum + p) / mains.Count;
    }

    // Half the distance between the left and right wheels of the axles (both axles averaged), and where their middle is
    // across; an axle without its right wheel counts as mirrored about x = 0.
    static (float HalfTrack, float Middle) Track(IReadOnlyDictionary<string, Vector3> bones, Vector3 leftFront, Vector3 leftRear)
    {
        float half = 0, middle = 0;
        foreach (var (left, right) in new[] { (leftFront, "wheel_rf"), (leftRear, "wheel_rr") })
        {
            var other = bones.TryGetValue(right, out var found) ? found : left with { X = -left.X };
            half += MathF.Abs(other.X - left.X) / 4;
            middle += (other.X + left.X) / 4;
        }
        return (half, middle);
    }
}

/// <summary>How a door opens: the line it turns about (see <see cref="Gta6DoorAxes"/>).</summary>
public enum Gta6DoorKind
{
    /// <summary>About an upright line at its front edge, as a car's door.</summary>
    Swing,
    /// <summary>About a line across the car at its front, up and forward (vitello's).</summary>
    Scissor,
    /// <summary>About a line leaning back along the A-pillar, up and out (the AMG One's).</summary>
    Butterfly,
    /// <summary>About a line along the car at the roof, up (the 300 SL's).</summary>
    Gullwing,
}

/// <summary>
/// Doors by the axis their bone turns about as they open (its z in GTA V and GTA VI alike, signed by its rotation limit;
/// see Gta6VehicleBody.TurnDoor).
/// </summary>
public static class Gta6DoorAxes
{
    /// <summary>A door's own bone (door_dside_f, door_pside_r...), not its droop bone or a part on it.</summary>
    public static bool IsDoor(string bone) => bone.Length == 12 && bone.StartsWith("door_", StringComparison.OrdinalIgnoreCase)
        && (bone.EndsWith("_f", StringComparison.OrdinalIgnoreCase) || bone.EndsWith("_r", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The kind of door turning about <paramref name="axis"/> (the vehicle's space: x right, y forward, z up): within 25
    /// degrees of upright a swinging door; else across the car (vitello's z (0.87, 0, 0.5), 60 degrees off upright) a scissor
    /// door, along it lying flat (within 15 degrees; the 300 SL's (0, 1, 0)) a gullwing, and leaning between (the AMG One's
    /// (0.41, -0.79, 0.46)) a butterfly door.
    /// </summary>
    public static Gta6DoorKind Kind(Vector3 axis)
    {
        var a = Vector3.Normalize(axis);
        float upright = MathF.Acos(Math.Clamp(MathF.Abs(a.Z), 0, 1)) * 180 / MathF.PI;
        if (upright < 25)
            return Gta6DoorKind.Swing;
        if (MathF.Abs(a.X) > MathF.Abs(a.Y))
            return Gta6DoorKind.Scissor;
        return upright > 75 ? Gta6DoorKind.Gullwing : Gta6DoorKind.Butterfly;
    }

    /// <summary>The kind's name for notes: "swinging", "scissor", "butterfly", "gullwing".</summary>
    public static string Name(Vector3 axis) => Kind(axis) switch
    {
        Gta6DoorKind.Swing => "swinging",
        Gta6DoorKind.Scissor => "scissor",
        Gta6DoorKind.Butterfly => "butterfly",
        _ => "gullwing",
    };
}

public static class Gta6VehicleDonors
{
    // How much a metre of difference in the top's height along the length counts, against the stretch and seat terms.
    const double ProfileWeight = 2;

    // A donor with another number of wheels than the model's (see Rank).
    const double AxlePenalty = 1.5;

    // How many road wheels a skeleton's bone names hold: wheel_lf, wheel_rr, wheel_lm1, wheel_rr1... (not wheelmesh_*, hubs).
    static int WheelCount(IEnumerable<string> names) => names.Count(name => name.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)
        && name.Length >= 8 && name[6] is 'l' or 'r' or 'L' or 'R' && name[7] is 'f' or 'r' or 'm' or 'F' or 'R' or 'M'
        && (name.Length == 8 || name.Length > 8 && char.IsDigit(name[8])));

    // Past how much stretch (a seventh, as a log) a ground vehicle's fit costs extra, and how much per unit of log beyond.
    const double OverStretch = 0.15, OverStretchWeight = 8;
    // What a donor whose doors swing where the model's slide costs, against the stretch, seat and profile terms.
    const double SlidingPenalty = 1;
    // What a donor whose doors open another way than the model's (a car's swinging doors for gullwing, scissor or butterfly
    // ones) costs: the port turns them to the model's (see Gta6VehicleBody.TurnDoor), a donor of their kind needs no turn.
    const double DoorAxisPenalty = 1;
    // What a donor without a roof siren mount costs a model with a roof light bar.
    const double SirenPenalty = 1;
    // What a plane donor with propellers costs a jet, or one without a propeller plane (half that for another number of them).
    const double PropellerPenalty = 2;
    // What a plane donor whose landing gear retracts costs a model whose gear stays down, or the other way round.
    const double GearPenalty = 1;
    // How much a boat hull's proportions (length to beam) off the donor's count, against its size's.
    const double HullShapeWeight = 2;
    const int ProfileSlices = 16;

    /// <summary>
    /// The mean difference (metres) between two bodies' tops along their length: in slices between a metre before the front
    /// wheels and a metre behind the rear ones, each body's highest point (a slice one body doesn't reach counts from the
    /// wheels' height).
    /// </summary>
    public static double ProfileDifference(IReadOnlyList<Vector3> model, IReadOnlyList<Vector3> donor, IReadOnlyDictionary<string, Vector3> wheels)
    {
        if (!wheels.TryGetValue("wheel_lf", out var front) || !wheels.TryGetValue("wheel_lr", out var rear))
            return 0;
        return ProfileDifference(model, donor, rear.Y - 1, front.Y + 1, (front.Z + rear.Z) / 2);
    }

    /// <summary>
    /// The mean difference (metres) between two bodies' tops along their length, in slices from <paramref name="from"/> to
    /// <paramref name="to"/> (y), a slice one body doesn't reach counting from <paramref name="floor"/>.
    /// </summary>
    public static double ProfileDifference(IReadOnlyList<Vector3> model, IReadOnlyList<Vector3> donor, float from, float to, float floor)
    {
        if (model.Count == 0 || donor.Count == 0 || to <= from)
            return 0;
        float[] Tops(IReadOnlyList<Vector3> points)
        {
            var tops = Enumerable.Repeat(floor, ProfileSlices).ToArray();
            foreach (var p in points)
            {
                int slice = (int)MathF.Floor((p.Y - from) / (to - from) * ProfileSlices);
                if (slice >= 0 && slice < ProfileSlices && p.Z > tops[slice])
                    tops[slice] = p.Z;
            }
            return tops;
        }
        var a = Tops(model);
        var b = Tops(donor);
        return Enumerable.Range(0, ProfileSlices).Average(i => Math.Abs(a[i] - b[i]));
    }

    /// <summary>The bones a donor is matched on, and how much each counts.</summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> MatchedBones =
        [("wheel_lf", 1), ("wheel_lr", 1), ("seat_dside_f", 0.5), ("steeringwheel", 0.5)];

    /// <summary>A bike's: its two wheels, its rider's seat and its handlebars (GTA V and GTA VI name them alike).</summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> BikeMatchedBones =
        [("wheel_lf", 1), ("wheel_lr", 1), ("seat_f", 0.5), ("handlebars", 0.5)];

    /// <summary>Whether the model is a bike: a front and a rear wheel on its middle line, none beside them.</summary>
    public static bool IsBike(IReadOnlyDictionary<string, Vector3> model) =>
        model.TryGetValue("wheel_lf", out var front) && model.TryGetValue("wheel_lr", out var rear) && !model.ContainsKey("wheel_rf") && !model.ContainsKey("wheel_rr")
        && MathF.Abs(front.X) < 0.1f && MathF.Abs(rear.X) < 0.1f;

    /// <summary>A helicopter's: its main and tail rotors and its pilot's seat.</summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> HelicopterMatchedBones =
        [("rotor_main", 1), ("rotor_rear", 1), ("seat_dside_f", 0.5)];

    /// <summary>Whether the model is a helicopter: a main and a tail rotor (its wheels, if any, are landing gear: the AS350's
    /// skids carry wheel_lf..rr, and as a car it fitted a fire truck, 2026-12-16).</summary>
    public static bool IsHelicopter(IReadOnlyDictionary<string, Vector3> model) =>
        model.ContainsKey("rotor_main") && model.ContainsKey("rotor_rear");

    /// <summary>
    /// A plane's: its left aileron and elevator, its rudder and its pilot's seat. Every GTA VI plane has them (flyers:
    /// 216cstreamer, dodo, duster, duster2, jet, jet2, mallard, mammatus, nimbus, shamal; military: lazer), no other vehicle
    /// has an aileron (2026-12-16).
    /// </summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> PlaneMatchedBones =
        [("aileron_l", 1), ("elevator_l", 1), ("rudder", 0.5), ("seat_dside_f", 0.5)];

    /// <summary>
    /// A plane's bones the fit and ranking use besides the matched ones, when the donor has them: the wings' tips and right
    /// surfaces, the wheels, propellers and landing gear.
    /// </summary>
    public static readonly IReadOnlyList<string> PlaneFitBones =
        ["wingtip_1", "wingtip_2", "aileron_r", "elevator_r", "wheel_lf", "wheel_rf", "wheel_lr", "wheel_rr", "wheel_lm1", "wheel_rm1"];

    /// <summary>
    /// Whether the model is a plane: propellers or landing gear (prop_1.., gear_*), wings' control surfaces or wings
    /// (aileron_l/r, elevator_l/r, wing_l/r: a car's wings are its wing_lf/wing_rf fenders) and no rotors. The F-22 mod has a
    /// steering wheel (its stick) and as a car fitted the wastelander (2026-12-16).
    /// </summary>
    public static bool IsPlane(IReadOnlyDictionary<string, Vector3> model) =>
        !model.ContainsKey("rotor_main")
        && model.Keys.Any(b => b.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) || b.StartsWith("gear_", StringComparison.OrdinalIgnoreCase))
        && new[] { "aileron_l", "aileron_r", "elevator_l", "elevator_r", "wing_l", "wing_r" }.Any(model.ContainsKey);

    /// <summary>Whether a bone is a plane's landing gear leg (gear_f, gear_rl, gear_lm1 ...; not a gear door or a frag part).</summary>
    public static bool IsGear(string bone) => bone.StartsWith("gear_", StringComparison.OrdinalIgnoreCase)
        && !bone.StartsWith("gear_door", StringComparison.OrdinalIgnoreCase) && !bone.Contains("_inner", StringComparison.OrdinalIgnoreCase)
        && bone.Count(c => c == '_') == 1;

    /// <summary>The number of propellers (prop_1, prop_2 ..., not their _fast and _slow bones).</summary>
    public static int Propellers(IEnumerable<string> bones) =>
        bones.Count(b => b.Length > 5 && b.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) && b[5..].All(char.IsDigit));

    /// <summary>
    /// A boat's: its driver's seat and steering wheel (and its hull: see <see cref="Gta6VehicleFit.Between"/>). Every GTA VI
    /// boat with a helm has both (boats_speed: blade500, clarion, nepa, rhode, speeder700gt, squalo; boats_yachts: calder,
    /// dibnah, seaenchantress, shasa, torlan, yakuruna...), the jetskis aside (2026-12-17).
    /// </summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> BoatMatchedBones = [("seat_dside_f", 1), ("steeringwheel", 0.5)];

    /// <summary>
    /// A jetski's: its rider's seat and its handlebars, which GTA VI's jetskis alone of its boats have (boats_sports: azure,
    /// seashark, sedna), and GTA V's (seashark) as well (2026-12-17).
    /// </summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> JetskiMatchedBones = [("seat_dside_f", 1), ("handlebars", 0.5)];

    /// <summary>
    /// Whether the model is a boat: a propeller or rudder (static_prop, static_prop2, rudder, rudder2: GTA V's and GTA VI's
    /// boats name them alike; an airboat's prop_1) and no wheels, and neither a helicopter nor a plane (a plane has a rudder
    /// too). The Sea-Doo mod (GTA V's seashark2) has static_prop alone, no rudder (2026-12-17).
    /// </summary>
    public static bool IsBoat(IReadOnlyDictionary<string, Vector3> model) =>
        !IsHelicopter(model) && !IsPlane(model) && !model.Keys.Any(b => b.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase))
        && model.Keys.Any(IsBoatDriveBone);

    /// <summary>A boat's propeller or rudder bone (static_prop, static_prop2, rudder, rudder2...; not calder's static_prop_parent).</summary>
    public static bool IsBoatDriveBone(string bone) =>
        (bone.StartsWith("static_prop", StringComparison.OrdinalIgnoreCase) || bone.StartsWith("rudder", StringComparison.OrdinalIgnoreCase))
        && !bone.EndsWith("_parent", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a GTA VI vehicle class holds boats (boats_fishing, boats_misc, boats_sail, boats_small, boats_speed,
    /// boats_sports, boats_swamp, boats_tour, boats_util-transport, boats_yachts).</summary>
    public static bool IsBoatClass(string vehicleClass) => vehicleClass.StartsWith("boats_", StringComparison.OrdinalIgnoreCase);

    /// <summary>The bones a donor for this model is matched on.</summary>
    public static IReadOnlyList<(string Bone, double Weight)> MatchedBonesFor(IReadOnlyDictionary<string, Vector3> model) =>
        IsHelicopter(model) ? HelicopterMatchedBones : IsPlane(model) ? PlaneMatchedBones
        : IsBoat(model) ? model.ContainsKey("handlebars") && !model.ContainsKey("steeringwheel") ? JetskiMatchedBones : BoatMatchedBones
        : IsBike(model) ? BikeMatchedBones : IsQuad(model) ? QuadMatchedBones : MatchedBones;

    /// <summary>
    /// A quad's: its wheels, its rider's seat and its handlebars (an ATV has no steering wheel, and matched as a car on
    /// one the LSPD ATV took airtug, an airport tug, 2026-12-17; GTA VI's quads, blazer4..., have handlebars).
    /// </summary>
    public static readonly IReadOnlyList<(string Bone, double Weight)> QuadMatchedBones =
        [("wheel_lf", 1), ("wheel_lr", 1), ("seat_dside_f", 0.5), ("handlebars", 0.5)];

    /// <summary>Whether the model is a quad: four wheels and handlebars, no steering wheel.</summary>
    public static bool IsQuad(IReadOnlyDictionary<string, Vector3> model) =>
        model.ContainsKey("wheel_lf") && model.ContainsKey("wheel_rf") && model.ContainsKey("wheel_lr") && model.ContainsKey("wheel_rr")
        && model.ContainsKey("handlebars") && !model.ContainsKey("steeringwheel");

    /// <summary>
    /// The vehicle classes (<c>levels/americas/vehicles/vehicles_&lt;class&gt;</c>) in levels.rpf. A donor is chosen by its
    /// name, which the game's files hold only as a hash: without the app's name list this says so.
    /// </summary>
    public static IReadOnlyList<string> Classes(Archives.Rpf9.Rpf9Archive levels)
    {
        const string prefix = "levels/americas/vehicles/vehicles_";
        List<string> classes = [.. levels.Entries.Where(e => e.IsArchive && (e.Path ?? "").Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(e => Path.GetFileNameWithoutExtension(e.Path!.Replace('\\', '/')[prefix.Length..])).Distinct()];
        return classes.Count > 0 ? classes : throw new InvalidDataException("The names of the game's vehicles aren't known yet. " +
            "Open the game once in the OpenSix app and let it finish reading the file names, then try again.");
    }

    // A vehicle's broken or damaged body (bus2_frag, bus2_dmg), which has a _hi of its own but is no vehicle to build on.
    internal static bool IsOtherState(string name, IEnumerable<string> names) => new[] { "_frag", "_dmg" }.Any(state =>
        name.EndsWith(state, StringComparison.OrdinalIgnoreCase) && names.Contains(name[..^state.Length], StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Every GTA VI vehicle (a fragment with a <c>_hi</c> body beside it), best match for the model's bone positions first.
    /// A boat is fitted by its <paramref name="hull"/> (see <see cref="Gta6VehicleFit.Between"/>), and finds no donor without.
    /// </summary>
    public static IReadOnlyList<Gta6VehicleDonor> Rank(Archives.Rpf9.Rpf9Archive levels, IReadOnlyDictionary<string, Vector3> model,
        IEnumerable<string>? classes = null, IProgress<string>? progress = null, IReadOnlyList<Vector3>? modelPoints = null,
        IReadOnlyCollection<string>? modelSliding = null, bool roofBar = false, IReadOnlyDictionary<string, Vector3>? modelHinges = null,
        bool? gearRetracts = null, Gta6BoatHull? hull = null)
    {
        var result = new List<Gta6VehicleDonor>();
        var matched = MatchedBonesFor(model);
        bool plane = !IsHelicopter(model) && IsPlane(model);
        bool boat = IsBoat(model);
        foreach (string vehicleClass in classes ?? Classes(levels))
        {
            ulong hash = Archives.Rpf9.Rpf9Names.Hash($"levels/americas/vehicles/vehicles_{vehicleClass}");
            var nested = levels.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == hash);
            if (nested == null)
                continue;
            progress?.Report(vehicleClass);
            using var archive = levels.OpenNested(nested);
            var names = archive.Entries.Where(e => e.IsResource && (e.Flags & 0xFF) == Gta6DrawableFile.FragmentKind && e.Path is { Length: > 0 })
                .ToDictionary(e => Path.GetFileNameWithoutExtension(e.Path!), e => e, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, entry) in names)
            {
                if (!names.ContainsKey(name + "_hi") || IsOtherState(name, names.Keys))
                    continue;
                try
                {
                    var data = archive.Extract(entry);
                    var file = Gta6DrawableFile.Load(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                    var skeleton = file.Drawables[0].Skeleton?.ToSkeleton();
                    if (skeleton == null)
                        continue;
                    var bones = new Dictionary<string, Vector3>();
                    foreach (var (bone, _) in matched)
                        if (skeleton.FindByName(bone) is { } found)
                            bones[bone] = found.Global.Translation;
                    if (bones.Count < matched.Count)
                        continue;
                    // The right wheels too: the fit centres the model between both sides (a plane's wing tips, wheels and
                    // right surfaces).
                    foreach (string bone in plane ? PlaneFitBones : ["wheel_rf", "wheel_rr"])
                        if (skeleton.FindByName(bone) is { } found)
                            bones[bone] = found.Global.Translation;
                    // (A boat's hull: the donor body's least detailed level, as its profile below.)
                    var level = file.Drawables[0].Model.Lods.FirstOrDefault(l => l.Count > 0);
                    var donorHull = boat && level != null ? Gta6BoatHull.Of(level.SelectMany(g => g.Positions())) : null;
                    if (Gta6VehicleFit.Between(model, bones, hull, donorHull) is not { } fit)
                        continue;
                    // How much the model must be stretched to sit on the donor's wheels, and how far the driver then is
                    // from the donor's seat and steering wheel. (A plane's ailerons and elevators only up and down and
                    // along: modellers put their bones anywhere on the hinge line, the F-22's elevators on the centre line.)
                    double score = 2 * (Math.Abs(Math.Log(fit.Scale.X)) + Math.Abs(Math.Log(fit.Scale.Y)));
                    // A ground vehicle stretched or squashed by more than a seventh is misshapen (the C2 school bus, 12 m,
                    // squashed to 0.68 of its length on moocher, a van, outscored bus2, a bus it fits at 0.99 x 0.97,
                    // 2.10 against 3.17, 2026-12-17). (Not an aircraft: GTA VI has few, and they differ widely in size.)
                    if (!plane && !IsHelicopter(model))
                        score += OverStretchWeight * (Math.Max(0, Math.Abs(Math.Log(fit.Scale.X)) - OverStretch) + Math.Max(0, Math.Abs(Math.Log(fit.Scale.Y)) - OverStretch));
                    foreach (var (bone, weight) in matched.Where(b => !b.Bone.StartsWith("wheel_", StringComparison.Ordinal) && !b.Bone.StartsWith("rotor_", StringComparison.Ordinal)))
                        if (model.TryGetValue(bone, out var wanted))
                        {
                            var miss = fit.Apply(wanted) - bones[bone];
                            if (plane && (bone.StartsWith("aileron_", StringComparison.Ordinal) || bone.StartsWith("elevator_", StringComparison.Ordinal)))
                                miss.X = 0;
                            score += weight * miss.Length();
                        }
                    // And how far the model's top, along its length, is from the donor's (its body's least detailed level):
                    // by wheels, seat and steering wheel alone a van (the V-Class) fitted best on a pickup, whose bed, cut
                    // low behind the cab, is the vans' load space (2026-12-16). (Not a plane's: its wheels span a short
                    // stretch of it.)
                    if (!plane && !boat && modelPoints is { Count: > 0 } && level != null)
                        score += ProfileWeight * ProfileDifference([.. modelPoints.Select(fit.Apply)], [.. level.SelectMany(g => g.Positions())], bones);
                    // A boat: its hull's proportions against the donor's (a long, narrow trawler for a broad motor yacht of its
                    // length), its top along the hull (a yacht's decks and flybridge against a speedboat's open cockpit), and
                    // propellers and rudders of the donor's own: GTA VI's speedboats (blade500, clarion, nepa, rhode,
                    // speeder700gt, squalo) and some yachts (shasa, torlan, yakuruna) have none in their body, but a part of
                    // their own at inboard_attach, outboard_attach or engine_attach (squalo's vehicleinfo: part AABA81A6, model
                    // squalo_inboard: static_prop1, static_prop2, rudder1, rudder2), and the vehicleinfo copy takes every
                    // donor part out (Gta6VehicleInfo.StripDonorParts): the model's propellers would stand still on the body and
                    // the boat would have no propeller or rudder bone at all (2026-12-17).
                    if (boat && hull != null && donorHull != null)
                    {
                        score += HullShapeWeight * Math.Abs(Math.Log(donorHull.Length / hull.Length / (donorHull.Beam / hull.Beam)));
                        if (modelPoints is { Count: > 0 } && level != null)
                            score += ProfileWeight * ProfileDifference([.. modelPoints.Select(fit.Apply)], [.. level.SelectMany(g => g.Positions())], donorHull.Min.Y, donorHull.Max.Y, donorHull.Min.Z);
                        if (model.Keys.Any(IsBoatDriveBone) && !skeleton.Bones.Any(b => b.Name.StartsWith("static_prop", StringComparison.OrdinalIgnoreCase)))
                            score += PropellerPenalty;
                    }
                    // A plane wants a donor driven as it is: propellers (a jet none, a single-engined plane one) and landing
                    // gear that retracts or stays down (GTA V and GTA VI give retracting gear bones rotation limits: lazer's
                    // gear_f x -120..0, gear_rr x 0..100; mammatus's fixed gear_lf, gear_lr, gear_rr none).
                    if (plane)
                    {
                        int propellers = Propellers(model.Keys), donorPropellers = Propellers(skeleton.Bones.Select(b => b.Name));
                        if ((propellers == 0) != (donorPropellers == 0))
                            score += PropellerPenalty;
                        else if (propellers != donorPropellers)
                            score += PropellerPenalty / 2;
                        if (gearRetracts is { } retracts && retracts != Gta6VehicleBody.RetractingGear(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind))
                            score += GearPenalty;
                        // And a nose wheel for a nose wheel, a tail wheel for a tail wheel: on duster2, a tail dragger, the
                        // Cessna 182 (a nose wheel, 5.48 against mammatus's 5.31) would sit tail down with no wheel under
                        // its nose (2026-12-16).
                        if (Gta6VehicleFit.NoseWheel(model) is { } nose && Gta6VehicleFit.NoseWheel(bones) is { } donorNose && nose != donorNose)
                            score += GearPenalty;
                    }
                    // A model whose doors slide wants a donor whose doors of those names slide (the V-Class's side doors swung
                    // on granger3600lx's hinges, 2026-12-16).
                    // A model with a roof light bar wants a donor the game fits one on: a police car of GTA VI's, with a roof
                    // siren mount of its own (<donor>_siren_roof*: buffalo6, gauntlet4, lowline, stanierg2...) for the game's
                    // bar to stand on. The bar's lights flash; the model's own bar, on bones siren1..siren20 no car donor's
                    // body has, never did (2015polstang on buffalo6, 2026-12-16). See Gta6VehicleSirens.
                    if (roofBar && !names.Keys.Any(n => Gta6VehicleSirens.IsRoofMount(n, name)))
                        score += SirenPenalty;
                    // As many wheels as the model: GTA VI draws a wheel on each of the donor's wheel bones, and the C2 school
                    // bus (two axles) on coach drove on a tandem rear axle it hasn't (2026-12-17).
                    if (!plane && !IsHelicopter(model) && WheelCount(model.Keys) is > 0 and var wheels
                        && WheelCount(skeleton.Bones.Select(b => b.Name)) != wheels)
                        score += AxlePenalty;
                    if (modelSliding is { Count: > 0 })
                    {
                        var sliding = Gta6VehicleBody.SlidingBones(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                        if (modelSliding.Any(door => !sliding.Contains(door, StringComparer.OrdinalIgnoreCase)))
                            score += SlidingPenalty;
                    }
                    // A model whose doors open another way than a car's (the 300 SL's gullwings, the AMG One's butterfly
                    // doors) wants a donor whose doors of those names open that way; a car model wants swinging doors (not
                    // vitello's scissor doors). Only vitello's doors don't swing (2026-12-16).
                    if (modelHinges is { Count: > 0 })
                    {
                        var axes = Gta6VehicleBody.DoorAxes(data, entry.ResourceFlags!.Value, Gta6DrawableFile.FragmentKind);
                        if (modelHinges.Any(door => Gta6DoorAxes.IsDoor(door.Key) && axes.TryGetValue(door.Key, out var axis)
                            && Gta6DoorAxes.Kind(axis) != Gta6DoorAxes.Kind(door.Value)))
                            score += DoorAxisPenalty;
                    }
                    result.Add(new Gta6VehicleDonor(name, vehicleClass, score, bones, fit));
                    if (Environment.GetEnvironmentVariable("OPENSIX_RANK_DEBUG") is { Length: > 0 } watch && name.Contains(watch, StringComparison.OrdinalIgnoreCase))
                        Console.Error.WriteLine(FormattableString.Invariant($"RANK {vehicleClass}/{name} score {score:0.00} stretch {fit.Scale.X:0.00} x {fit.Scale.Y:0.00}"));
                }
                catch (Exception error) when (error is InvalidDataException or OverflowException or ArgumentException)
                {
                    if (Environment.GetEnvironmentVariable("OPENSIX_RANK_DEBUG") is { Length: > 0 } watch && name.Contains(watch, StringComparison.OrdinalIgnoreCase))
                        Console.Error.WriteLine($"RANK {vehicleClass}/{name} failed: {error.Message}");
                }
            }
        }
        return [.. result.OrderBy(donor => donor.Score)];
    }

    /// <summary>
    /// The model's bones that slide rather than turn (GTA V bone flags with translation limits and no rotation limits: a
    /// sliding door), as export_vehicle.py wrote them to <paramref name="stem"/>.json; empty for an older export.
    /// </summary>
    public static IReadOnlyList<string> ModelSliding(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        return json.RootElement.TryGetProperty("sliding", out var list) ? [.. list.EnumerateArray().Select(b => b.GetString() ?? "").Where(b => b.Length > 0)] : [];
    }

    /// <summary>
    /// The axis each of the model's panels turns about as it opens (in the vehicle's space, signed so it opens turning
    /// positively about it: see Gta6VehicleBody.TurnDoor), as export_vehicle.py wrote them to <paramref name="stem"/>.json
    /// ("hinges"); empty for an older export.
    /// </summary>
    public static IReadOnlyDictionary<string, Vector3> ModelHinges(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var hinges = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("hinges", out var list) && list.ValueKind == JsonValueKind.Object)
            foreach (var bone in list.EnumerateObject())
                if (bone.Value.TryGetProperty("axis", out var axis) && axis.GetArrayLength() == 3)
                {
                    var v = axis.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                    if (new Vector3(v[0], v[1], v[2]) is { } vector && vector.LengthSquared() > 1e-6f)
                        hinges[bone.Name] = Vector3.Normalize(vector);
                }
        return hinges;
    }

    /// <summary>
    /// Whether the model's landing gear retracts: a gear leg (see <see cref="IsGear"/>) its rotation limit turns at least
    /// 30 degrees (the F-22's gear_f 90; the Cessna 182's fixed gear_f 1, 2026-12-16), as export_vehicle.py wrote them to
    /// <paramref name="stem"/>.json ("hinges"); null for an older export.
    /// </summary>
    public static bool? ModelGearRetracts(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        if (!json.RootElement.TryGetProperty("hinges", out var list) || list.ValueKind != JsonValueKind.Object)
            return null;
        return list.EnumerateObject().Any(bone => IsGear(bone.Name) && bone.Value.TryGetProperty("angle", out var angle) && angle.GetDouble() >= 30);
    }

    /// <summary>
    /// Each bone's x, y and z axes in the vehicle's space, as export_vehicle.py wrote them to <paramref name="stem"/>.json
    /// ("axes"); empty for an older export.
    /// </summary>
    public static IReadOnlyDictionary<string, Vector3[]> ModelAxes(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var axes = new Dictionary<string, Vector3[]>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("axes", out var list) && list.ValueKind == JsonValueKind.Object)
            foreach (var bone in list.EnumerateObject().Where(b => b.Value.GetArrayLength() == 3))
                axes[bone.Name] = [.. bone.Value.EnumerateArray().Select(a => a.EnumerateArray().Select(x => x.GetSingle()).ToArray()).Select(v => new Vector3(v[0], v[1], v[2]))];
        return axes;
    }

    /// <summary>Each bone's parent, as export_vehicle.py wrote them to <paramref name="stem"/>.json ("parents"); empty for an older export.</summary>
    public static IReadOnlyDictionary<string, string> ModelParents(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("parents", out var list) && list.ValueKind == JsonValueKind.Object)
            foreach (var bone in list.EnumerateObject())
                parents[bone.Name] = bone.Value.GetString() ?? "";
        return parents;
    }

    /// <summary>
    /// The textures the model's materials name and none of its files hold, and whether each is a colour map (from the export
    /// next to the parts); none for exports from before they were noted.
    /// </summary>
    public static IReadOnlyDictionary<string, bool> MissingTextures(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        return json.RootElement.TryGetProperty("missing", out var list)
            ? list.EnumerateObject().ToDictionary(t => t.Name, t => t.Value.GetBoolean(), StringComparer.OrdinalIgnoreCase) : new Dictionary<string, bool>();
    }

    /// <summary>The bone positions export_vehicle.py wrote to <paramref name="stem"/>.json.</summary>
    public static IReadOnlyDictionary<string, Vector3> ModelBones(string stem)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(stem + ".json"));
        var bones = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("bones", out var list))
            foreach (var bone in list.EnumerateObject())
            {
                var v = bone.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                bones[bone.Name] = new Vector3(v[0], v[1], v[2]);
            }
        return bones;
    }
}

/// <summary>
/// A shader record of another vehicle body, to copy into a donor body that has none of its program (see
/// <see cref="Gta6VehicleBody.FindDecalShader"/>): the body's data and resource flags, the record's offset in it, and a
/// layout with bone indices its geometry is drawn with.
/// </summary>
public sealed record Gta6BorrowedShader(string From, byte[] Data, ulong Flags, long Record, Gta6GeometryWriter.Layout Layout)
{
    /// <summary>
    /// The commonest value its geometry gives each vertex element the geometry writer doesn't compute (by slot): what the
    /// copy's geometries take, as the donor's own shaders' geometries give theirs (slot 24 FFFFFFFF on every decal
    /// geometry of the game's: no material of the vehicle's material table).
    /// </summary>
    public IReadOnlyDictionary<int, byte[]> Values { get; init; } = new Dictionary<int, byte[]>();
}
