using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The colour side of a port: which GTA V shaders draw see-through (so only their triangles are cut), and the colour atlas
/// a donor part gets when what is built into it has several colour maps (several drawables in one part, or a drawable of
/// several materials): the game gives each part one colour map.
/// </summary>
static class Gta6PortColours
{
    // GTA V ped shaders that are see-through where their colour map's alpha is (alpha-tested or blended).
    static readonly HashSet<uint> SeeThroughShaders = [.. new[]
    {
        "ped_alpha", "ped_alpha_cloth", "ped_alpha_cloth_enveloped", "ped_decal", "ped_decal_decoration", "ped_decal_exp",
        "ped_decal_expensive", "ped_decal_medals", "ped_decal_nodiff", "ped_default_cutout", "ped_fur", "ped_hair_cutout_alpha",
        "ped_hair_cutout_alpha_cloth", "ped_hair_spiked", "ped_hair_spiked_enveloped", "ped_hair_spiked_mask",
    }.Select(GtaHash.Joaat)];

    // GTA V ped shaders that draw solid whatever their colour map's alpha holds (mods often leave junk in it: Red Skull's
    // legs were half cut away, 2026-12-14).
    static readonly HashSet<uint> SolidShaders = [.. new[]
    {
        "ped", "ped_cloth", "ped_cloth_enveloped", "ped_default", "ped_default_cloth", "ped_default_enveloped", "ped_default_mp",
        "ped_default_palette", "ped_emissive", "ped_enveloped", "ped_hair_spiked_noalpha", "ped_nopeddamagedecals", "ped_palette",
        "ped_wrinkle", "ped_wrinkle_cloth", "ped_wrinkle_cloth_enveloped", "ped_wrinkle_cs", "ped_wrinkle_enveloped",
    }.Select(GtaHash.Joaat)];

    /// <summary>Whether a GTA V ped shader may be see-through where its colour map is.</summary>
    public static bool MaySeeThrough(uint shader) => !SolidShaders.Contains(shader);

    static bool IsShaderName(string name) => GtaHash.Joaat(name) is var hash && (SeeThroughShaders.Contains(hash) || SolidShaders.Contains(hash));

    /// <summary>
    /// Whether a material of a source drawable may be see-through: its GTA V shader (found by the material's name, which
    /// the import takes from the colour map or else the shader) is not a solid one. Shaders sharing a colour map (a solid
    /// one and a see-through fringe, Mai's shorts) are told apart by the import's numbering: the drawable's materials of
    /// that name (<paramref name="siblings"/>), "name", "name.001"..., are its shaders of that map in order. True when
    /// nothing is known (a model file, or a shader not listed).
    /// </summary>
    public static bool MaySeeThrough(IReadOnlyList<DrawableShader>? shaders, string material, IReadOnlyList<string>? siblings = null)
    {
        string name = Gta6AddonParts.BaseName(material);
        if (IsShaderName(name))
            return !SolidShaders.Contains(GtaHash.Joaat(name));
        if (shaders is not { Count: > 0 })
            return true;
        var matched = shaders.Where(s => Same(s.DiffuseTexture, name)).ToList();
        if (matched.Count == 0)
            return shaders.Any(s => !SolidShaders.Contains(s.NameHash));
        var ranks = (siblings ?? [material]).Where(m => string.Equals(Gta6AddonParts.BaseName(m), name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Suffix).ToList();
        int rank = ranks.FindIndex(m => string.Equals(m, material, StringComparison.OrdinalIgnoreCase));
        return ranks.Count == matched.Count && rank >= 0
            ? !SolidShaders.Contains(matched[rank].NameHash)
            : matched.Any(s => !SolidShaders.Contains(s.NameHash));
    }

    // The import's number on a repeated material name ("name.002": 2; none: 0).
    static int Suffix(string material) =>
        material.Length - Gta6AddonParts.BaseName(material).Length is > 1 and var length && int.TryParse(material.AsSpan(material.Length - length + 1), out int number) ? number : 0;

    /// <summary>
    /// The colour map a material of a source drawable shows: the drawable's own set (by its chosen variant) for a material
    /// named after it, else the texture the material is named after, else the one its shader names; null when none is
    /// found (the drawable's own set is then used).
    /// </summary>
    public static Texture? ColourOf(Gta6AddonParts.TextureFinder finder, Gta6PortPart part, IReadOnlyList<DrawableShader>? shaders, string material)
    {
        string name = Gta6AddonParts.BaseName(material);
        var pieces = part.Drawable.Split('_');
        if (name.Length == 0 || pieces.Length < 2 || name.StartsWith($"{pieces[0]}_diff_{pieces[1]}_", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!IsShaderName(name) && finder.Find(name).Texture is { } named)
            return named;
        // Named after its shader (no colour map in its name): the shader's own, when only one shader of that kind has one.
        var hash = GtaHash.Joaat(name);
        var textures = (shaders ?? []).Where(s => s.NameHash == hash && !string.IsNullOrEmpty(s.DiffuseTexture)).Select(s => s.DiffuseTexture!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return textures is [var only] ? finder.Find(only).Texture : null;
    }

    static bool Same(string? a, string b) => a != null &&
        string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>A colour atlas: its pixels (BGRA), the texture to embed, and each source map's cell.</summary>
    public sealed record Atlas(byte[] Pixels, int Width, int Height, Texture Texture, IReadOnlyList<(Vector2 Offset, Vector2 Scale)> Cells);

    /// <summary>
    /// Several colour maps side by side in one: a grid of square cells as big as the largest map (power of two), smaller
    /// when the atlas would be over <paramref name="maxSize"/>; each map is scaled to its cell. A cell's edge is left
    /// unused by its UVs, so mip levels don't bleed the neighbour in.
    /// </summary>
    public static Atlas Build(IReadOnlyList<Texture> maps, int maxSize, string name)
    {
        int columns = (int)Math.Ceiling(Math.Sqrt(maps.Count)), rows = (maps.Count + columns - 1) / columns;
        int cell = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, maps.Max(m => Math.Max(m.Width, m.Height))));
        while (maxSize > 0 && cell * Math.Max(columns, rows) > maxSize && cell > 64)
            cell /= 2;
        int width = columns * cell, height = rows * cell;
        var pixels = new byte[width * height * 4];
        var cells = new List<(Vector2, Vector2)>();
        float pad = Math.Max(2, cell / 64);
        for (int i = 0; i < maps.Count; i++)
        {
            int x0 = i % columns * cell, y0 = i / columns * cell;
            var source = BcDecoder.DecodeToBgra(maps[i], 0);
            var scaled = Gta6AddonParts.Resize(source, maps[i].Width, maps[i].Height, cell, cell);
            for (int y = 0; y < cell; y++)
                scaled.AsSpan(y * cell * 4, cell * 4).CopyTo(pixels.AsSpan(((y0 + y) * width + x0) * 4));
            cells.Add((new Vector2((x0 + pad) / width, (y0 + pad) / height), new Vector2((cell - 2 * pad) / width, (cell - 2 * pad) / height)));
        }
        // Opaque: the template draws solid, and DXT1 keeps the part small.
        for (int i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
        int levels = Math.Max(1, BitOperations.Log2((uint)Math.Min(width, height)) - 1);
        var texture = TextureEncoder.Encode(name, width, height, pixels, TextureFormat.DXT1, levels);
        return new Atlas(pixels, width, height, texture, cells);
    }

    /// <summary>A geometry with its UVs moved into an atlas cell (UVs of a map that repeats are wrapped first).</summary>
    public static DrawableGeometry IntoCell(DrawableGeometry geometry, Vector2 offset, Vector2 scale)
    {
        int at = geometry.OffsetOf(6);
        var uvs = geometry.TexCoords(0);
        if (at < 0 || uvs == null)
            return geometry;
        bool half = (geometry.ComponentTypes >> 24 & 0xF) == 1;
        bool inside = uvs.All(uv => uv.X is >= -0.002f and <= 1.002f && uv.Y is >= -0.002f and <= 1.002f);
        var vertices = geometry.Vertices.ToArray();
        for (int v = 0; v < uvs.Length; v++)
        {
            var uv = inside ? Vector2.Clamp(uvs[v], Vector2.Zero, Vector2.One) : uvs[v] - new Vector2(MathF.Floor(uvs[v].X), MathF.Floor(uvs[v].Y));
            var moved = offset + uv * scale;
            var span = vertices.AsSpan(v * geometry.Stride + at);
            if (half)
            {
                BinaryPrimitives.WriteHalfLittleEndian(span, (Half)moved.X);
                BinaryPrimitives.WriteHalfLittleEndian(span[2..], (Half)moved.Y);
            }
            else
            {
                BinaryPrimitives.WriteSingleLittleEndian(span, moved.X);
                BinaryPrimitives.WriteSingleLittleEndian(span[4..], moved.Y);
            }
        }
        return new DrawableGeometry
        {
            ShaderIndex = geometry.ShaderIndex,
            VertexCount = geometry.VertexCount,
            Stride = geometry.Stride,
            ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes,
            Vertices = vertices,
            Indices = geometry.Indices,
            BonePalette = geometry.BonePalette,
            RigidBoneIndex = geometry.RigidBoneIndex,
        };
    }
}
