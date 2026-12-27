using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Builds a GTA VI prop drawable (<c>.zdr</c>) out of a GTA V one: every geometry of every level of detail, the materials on
/// shaders of the game's own props (<see cref="Gta6ObjectDonors"/>), the textures embedded, and the collision
/// (<see cref="Gta6ObjectCollision"/>).
/// </summary>
static class Gta6ObjectModel
{
    const int RootSize = 0xE0, LevelCount = 4, MostGeometries = 100, MostTriangles = 65535, PlainSize = 16;
    const int MainColourSlot = 24, SecondColourSlot = 25, SecondTexCoordSlot = 29;
    const float LastDistance = 9998;

    static readonly uint BumpSampler = GtaHash.Joaat("BumpSampler"), SpecularSampler = GtaHash.Joaat("SpecSampler");
    static readonly HashSet<uint> GlowingShaders = [.. new[]
    {
        "emissive", "emissive_additive_alpha", "emissive_additive_uv_alpha", "emissive_alpha", "emissive_alpha_tnt", "emissive_clip", "emissive_speclum",
        "emissive_tnt", "emissivenight", "emissivenight_alpha", "emissivenight_geomnightonly", "emissivestrong", "emissivestrong_alpha", "normal_spec_emissive",
        "decal_emissive_only", "decal_emissivenight_only",
    }.Select(GtaHash.Joaat)];

    /// <summary>A built drawable, its bounds and what its archetype needs to know.</summary>
    public sealed record Built(byte[] Data, ulong Flags, Vector3 Minimum, Vector3 Maximum, int Triangles);

    /// <summary>A GTA V shader and the colour (0xRRGGBB) its texture is multiplied by.</summary>
    readonly record struct Material(int Shader, int Tint);

    /// <summary>A geometry placed in the object's space.</summary>
    sealed record Piece(Material Material, Vector3[] Positions, Vector3[] Normals, Vector2[] TexCoords, ushort[] Indices);

    /// <param name="name">The new model's name.</param>
    /// <param name="source">The GTA V drawable.</param>
    /// <param name="bound">Its collision; null builds one of its coarsest level's triangles.</param>
    /// <param name="find">Finds a texture by the name the drawable's shaders give it.</param>
    /// <param name="floor">The height its lowest point is put at; null leaves it where the source has it.</param>
    /// <param name="tint">The row of its tint palettes that colours it.</param>
    /// <param name="moves">Whether it needs a collision it can fall and be pushed with.</param>
    /// <param name="watch">Told of its steps before it is built.</param>
    public static Built Build(string name, Drawable source, CollisionBound? bound, Func<string, Texture?> find, Gta6ObjectDonors donors, List<string> log,
        float? floor = null, int tint = 0, bool moves = false, Gta6PortWatch? watch = null)
    {
        var tints = new Gta6ObjectTints(source, find, tint);
        var levels = Enumerable.Range(0, LevelCount).Select(lod => (Distance: source.LodDistances[lod], Pieces: Pieces(source, lod, tints)))
            .Where(level => level.Pieces.Count > 0).ToList();
        if (levels.Count == 0)
            throw new InvalidDataException($"{name} has no geometry.");
        void Reached(Gta6PortStep step, Func<Gta6PortLook>? look = null) => watch?.Try(name, () => watch.Reached(name, step,
            [[.. levels[0].Pieces.Select(piece => Gta6PortWatch.Geometry(piece.Material.Shader, piece.Positions, piece.Normals, piece.TexCoords, piece.Indices))]],
            look == null ? null : [look()], byShader: true));
        Reached(Gta6PortStep.Read, () => Gta6PortWatch.Look("", source.Shaders.Select(shader => (shader.DiffuseTexture is { } map ? find(map) : null) ?? Gta6PortWatch.Plain)));
        float lift = floor - levels[0].Pieces.SelectMany(piece => piece.Positions).Min(point => point.Z) ?? 0;
        if (lift != 0)
        {
            levels = [.. levels.Select(level => (level.Distance, level.Pieces.Select(piece => piece with
            {
                Positions = [.. piece.Positions.Select(point => point with { Z = point.Z + lift })],
            }).ToList()))];
            Reached(Gta6PortStep.Placed);
        }
        var points = levels.SelectMany(level => level.Pieces).SelectMany(piece => piece.Positions).ToList();
        var (low, high) = (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));

        var builder = new Gta6ResourceBuilder();
        var root = builder.System(RootSize);
        var pageMap = builder.System(0x20);
        root.Link(0x08, pageMap);
        root.Vector(0x20, (low + high) / 2, Vector3.Distance(low, high) / 2);
        root.Vector(0x30, low);
        root.Vector(0x40, high);
        var text = builder.System(Encoding.ASCII.GetBytes(name + ".#dr\0"));
        root.Link(0xA8, text);

        if (tints.Missing.Count > 0)
            log.Add($"{name}: tint palettes the source doesn't include, left untinted: {string.Join(", ", tints.Missing)}.");
        var materials = levels.SelectMany(level => level.Pieces).Select(piece => piece.Material).Distinct()
            .OrderBy(material => material.Shader).ThenBy(material => material.Tint).ToList();
        var surfaces = materials.ToDictionary(material => material, material => Surface(source.Shaders[material.Shader]));
        root.Link(0x10, AddShaders(builder, name, source, materials, surfaces, find, donors, log));

        var regions = new Regions();
        for (int lod = 0; lod < LevelCount; lod++)
        {
            root.F32(0x70 + lod * 4, lod < levels.Count - 1 ? levels[lod].Distance : LastDistance);
            if (lod >= levels.Count)
                continue;
            var models = levels[lod].Pieces.Chunk(MostGeometries)
                .Select(pieces => AddModel(builder, pieces, materials, surfaces, donors, low, high, regions)).ToList();
            regions.EndLevel(models.Count);
            var list = builder.System(0x10);
            Gta6ResourceBuilder.Array(list, 0, builder.Pointers(models), models.Count);
            root.Link(0x50 + lod * 8, list);
            // The passes the level is drawn in.
            uint passes = levels[lod].Pieces.Aggregate(0u, (mask, piece) => mask | 1u << donors[surfaces[piece.Material]].Bucket);
            root.U32(0x80 + lod * 4, 0xFF00 | passes);
        }
        root.Link(0xB0, regions.Write(builder));
        root.U32(0xB8, 0x103);

        var collision = bound == null ? null : Gta6ObjectCollision.Build(builder, bound, Matrix4x4.CreateTranslation(0, 0, lift), moves);
        if (collision == null)
        {
            var coarsest = levels[^1].Pieces.Where(piece => surfaces[piece.Material] != Gta6ObjectSurface.Decal).ToList();
            collision = Gta6ObjectCollision.Build(builder, coarsest.Select(piece => (piece.Positions, piece.Indices)), moves);
            log.Add($"{name}: no collision in the source, made from its {(levels.Count > 1 ? "coarsest " : "")}model.");
        }
        if (collision != null)
            root.Link(0xC8, collision);

        var (data, flags) = builder.Build(pageMap);
        return new Built(data, flags, low, high, levels[0].Pieces.Sum(piece => piece.Indices.Length / 3));
    }

    static Gta6ObjectSurface Surface(DrawableShader shader) =>
        shader.DrawBucket is 0 or 3 && GlowingShaders.Contains(shader.NameHash) ? Gta6ObjectSurface.Glow
        : shader.DrawBucket switch
        {
            0 => Gta6ObjectSurface.Solid,
            2 => Gta6ObjectSurface.Decal,
            3 => Gta6ObjectSurface.Cutout,
            _ => Gta6ObjectSurface.Glass,
        };

    // A level's geometries: the drawable's own at their bones, and a fragment's separate parts.
    static List<Piece> Pieces(Drawable source, int lod, Gta6ObjectTints tints)
    {
        var pieces = new List<Piece>();
        void Add(Drawable drawable, Matrix4x4 place)
        {
            foreach (var geometry in drawable.Lods[lod])
            {
                var transform = geometry.RigidBoneIndex is { } bone && drawable.Skeleton is { } skeleton && bone < skeleton.Bones.Count
                    ? skeleton.Bones[bone].Global * place : place;
                pieces.AddRange(Split(geometry, transform, tints.Of(geometry)));
            }
        }

        Add(source, Matrix4x4.Identity);
        foreach (var part in source.Parts)
            Add(part.Drawable, part.Transform);
        return pieces;
    }

    // A geometry's triangles by their colour; a triangle's is that of its first vertex.
    static IEnumerable<Piece> Split(DrawableGeometry geometry, Matrix4x4 transform, int[]? tints)
    {
        var positions = geometry.Positions().Select(point => Vector3.Transform(point, transform)).ToArray();
        var triangles = geometry.Indices.Chunk(3).Where(t => t.Length == 3 && t[0] != t[1] && t[1] != t[2] && t[2] != t[0]).SelectMany(t => t).ToArray();
        if (triangles.Length == 0)
            yield break;
        var normals = geometry.Normals()?.Select(normal => Unit(Vector3.TransformNormal(normal, transform))).ToArray() ?? FaceNormals(positions, triangles);
        var texCoords = geometry.TexCoords() ?? new Vector2[positions.Length];
        foreach (var colour in triangles.Chunk(3).GroupBy(t => tints?[t[0]] ?? Gta6ObjectTints.White))
            foreach (var part in colour.SelectMany(t => t).Chunk(MostTriangles / 2 * 3))
                yield return Compact(new Piece(new Material(geometry.ShaderIndex, colour.Key), positions, normals, texCoords, part));
    }

    // A piece with only the vertices its triangles use.
    static Piece Compact(Piece piece)
    {
        var used = piece.Indices.Distinct().Order().ToArray();
        if (used.Length == piece.Positions.Length)
            return piece;
        var places = used.Select((vertex, place) => (vertex, place)).ToDictionary(pair => pair.vertex, pair => (ushort)pair.place);
        return piece with
        {
            Positions = [.. used.Select(vertex => piece.Positions[vertex])],
            Normals = [.. used.Select(vertex => piece.Normals[vertex])],
            TexCoords = [.. used.Select(vertex => piece.TexCoords[vertex])],
            Indices = [.. piece.Indices.Select(vertex => places[vertex])],
        };
    }

    static Vector3 Unit(Vector3 value) => value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : Vector3.UnitZ;

    static Vector3[] FaceNormals(Vector3[] positions, ushort[] indices)
    {
        var normals = new Vector3[positions.Length];
        foreach (var t in indices.Chunk(3))
        {
            var normal = Vector3.Cross(positions[t[1]] - positions[t[0]], positions[t[2]] - positions[t[0]]);
            foreach (ushort vertex in t)
                normals[vertex] += normal;
        }
        return [.. normals.Select(Unit)];
    }

    static Gta6ResourceBuilder.Block AddModel(Gta6ResourceBuilder builder, Piece[] pieces, List<Material> materials,
        Dictionary<Material, Gta6ObjectSurface> surfaces, Gta6ObjectDonors donors, Vector3 low, Vector3 high, Regions regions)
    {
        var model = builder.System(0x40);
        var geometries = new List<Gta6ResourceBuilder.Block>();
        var indices = builder.System(pieces.Length * 2);
        var boxes = new List<(Vector3 Low, Vector3 High)>();
        for (int i = 0; i < pieces.Length; i++)
        {
            var surface = surfaces[pieces[i].Material];
            var (geometry, minimum, maximum) = AddGeometry(builder, pieces[i], donors[surface].Layout, surface == Gta6ObjectSurface.Cutout, low, high);
            geometries.Add(geometry);
            indices.U16(i * 2, materials.IndexOf(pieces[i].Material));
            boxes.Add((minimum, maximum));
            regions.Add(minimum, maximum, TexelDensity(pieces[i]));
        }
        regions.EndModel(pieces.Length);
        if (boxes.Count > 1)
            boxes.Insert(0, (boxes.Select(box => box.Low).Aggregate(Vector3.Min), boxes.Select(box => box.High).Aggregate(Vector3.Max)));
        var boxTable = builder.System(boxes.Count * 0x20);
        for (int i = 0; i < boxes.Count; i++)
        {
            boxTable.Vector(i * 0x20, boxes[i].Low, boxes[i].Low.X);
            boxTable.Vector(i * 0x20 + 0x10, boxes[i].High, boxes[i].High.X);
        }
        Gta6ResourceBuilder.Array(model, 0x08, builder.Pointers(geometries), geometries.Count);
        model.U16(0x16, geometries.Count);
        model.Link(0x18, boxTable);
        model.Link(0x20, indices);
        model.U32(0x30, 0x2400);
        model.U32(0x34, (uint)geometries.Count << 16 | (uint)(geometries.Count * 2) << 8 | 0xFF);
        return model;
    }

    static (Gta6ResourceBuilder.Block Geometry, Vector3 Low, Vector3 High) AddGeometry(Gta6ResourceBuilder builder, Piece piece,
        Gta6GeometryWriter.Layout layout, bool twoSided, Vector3 low, Vector3 high)
    {
        if (twoSided)
            piece = TwoSided(piece);
        int count = piece.Positions.Length;
        var white = Enumerable.Repeat((byte)0xFF, count * 4).ToArray();
        var raw = new Dictionary<int, byte[]> { [MainColourSlot] = white, [SecondColourSlot] = white };
        if (layout.Find(SecondTexCoordSlot) is { } second)
        {
            raw[SecondTexCoordSlot] = new byte[count * second.Stride];
            Gta6GeometryWriter.WriteTexCoords(raw[SecondTexCoordSlot], second, piece.TexCoords);
        }
        var encoded = Gta6GeometryWriter.Encode(layout, new Gta6GeometryWriter.Mesh
        {
            Positions = piece.Positions, Normals = piece.Normals, TexCoords = piece.TexCoords, Indices = piece.Indices,
            Tangents = Gta6VehicleBody.Tangents(piece.Positions, piece.Normals, piece.TexCoords, piece.Indices),
            Bones = [], Weights = [], Raw = raw,
        }, low, high);

        var vertices = AddBuffer(builder, 0x50, encoded.Vertices, 0x0009_0004, 0x1601);
        vertices.Link(0x40, builder.System(encoded.Declaration));
        var descriptor = builder.System(0x20);
        descriptor.Link(0x00, AddBuffer(builder, 0x40, encoded.Indices, 0x0008_0004, 0x1380));
        descriptor.U16(0x08, encoded.Meshlets);
        descriptor.U16(0x0A, encoded.Triangles);
        descriptor.U32(0x0C, (uint)encoded.References << 8);
        var geometry = builder.System(0x50);
        geometry.Link(0x08, vertices);
        // Differs per geometry in every stock prop and is the same for equal ones, with the low nine bits clear: a hash of its data.
        geometry.U64(0x30, BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData([.. encoded.Vertices, .. encoded.Indices])) >> 1 & ~0x1FFUL);
        geometry.Link(0x40, descriptor);
        return (geometry, encoded.Minimum, encoded.Maximum);
    }

    static Gta6ResourceBuilder.Block AddBuffer(Gta6ResourceBuilder builder, int size, byte[] data, uint format, uint usage)
    {
        var view = builder.System(0x20);
        view.U32(0x10, 0xFFFF_0214);
        view.U32(0x14, 0xFFFF_FFFF);
        var buffer = builder.System(size);
        buffer.U32(0x08, (uint)(data.Length / 4));
        buffer.U32(0x0C, format);
        buffer.U32(0x10, usage);
        buffer.Link(0x18, builder.Graphics(data));
        buffer.Link(0x28, view);
        return buffer;
    }

    // The triangles again facing the other way, on vertices of their own: GTA V draws its cutouts from both sides.
    static Piece TwoSided(Piece piece)
    {
        int count = piece.Positions.Length;
        if (count > ushort.MaxValue / 2)
            return piece;
        return piece with
        {
            Positions = [.. piece.Positions, .. piece.Positions],
            Normals = [.. piece.Normals, .. piece.Normals.Select(normal => -normal)],
            TexCoords = [.. piece.TexCoords, .. piece.TexCoords],
            Indices = [.. piece.Indices, .. piece.Indices.Chunk(3).SelectMany(t => new[] { (ushort)(t[0] + count), (ushort)(t[2] + count), (ushort)(t[1] + count) })],
        };
    }

    // Texture repeats per metre, the middle one of the triangles'.
    static float TexelDensity(Piece piece)
    {
        var densities = new List<float>();
        foreach (var t in piece.Indices.Chunk(3))
        {
            float area = Vector3.Cross(piece.Positions[t[1]] - piece.Positions[t[0]], piece.Positions[t[2]] - piece.Positions[t[0]]).Length();
            Vector2 a = piece.TexCoords[t[1]] - piece.TexCoords[t[0]], b = piece.TexCoords[t[2]] - piece.TexCoords[t[0]];
            if (area > 1e-10f)
                densities.Add(MathF.Sqrt(MathF.Abs(a.X * b.Y - a.Y * b.X) / area));
        }
        densities.Sort();
        return densities.Count > 0 ? densities[densities.Count / 2] : 1;
    }

    /// <summary>The drawable's +B0 block: texel densities, and the boxes of each geometry, by model and level.</summary>
    sealed class Regions
    {
        readonly List<(int Start, int End)> levels = [], models = [];
        readonly List<(Vector3 Low, Vector3 High, float Density)> boxes = [];

        public void Add(Vector3 low, Vector3 high, float density) => boxes.Add((low, high, density));
        public void EndModel(int geometries) => models.Add((boxes.Count - geometries, boxes.Count));
        public void EndLevel(int count) => levels.Add((models.Count - count, models.Count));

        public Gta6ResourceBuilder.Block Write(Gta6ResourceBuilder builder)
        {
            const int BoxSize = 0x50;
            var block = builder.System(0x70);
            var densities = builder.System(boxes.Count * 16);
            var table = builder.System(boxes.Count * BoxSize);
            for (int i = 0; i < boxes.Count; i++)
            {
                densities.F32(i * 16, boxes[i].Density);
                table.Vector(i * BoxSize, boxes[i].Low);
                table.Vector(i * BoxSize + 0x10, boxes[i].High);
                table.Vector(i * BoxSize + 0x20, Vector3.UnitX);
                table.Vector(i * BoxSize + 0x30, Vector3.UnitY);
                table.Vector(i * BoxSize + 0x40, Vector3.UnitZ);
            }
            Gta6ResourceBuilder.Array(block, 0x00, densities, boxes.Count * 4);
            Gta6ResourceBuilder.Array(block, 0x10, Ranges(builder, levels), levels.Count);
            Gta6ResourceBuilder.Array(block, 0x20, Ranges(builder, models), models.Count);
            Gta6ResourceBuilder.Array(block, 0x30, Ranges(builder, [.. Enumerable.Range(0, boxes.Count).Select(i => (i, i + 1))]), boxes.Count);
            Gta6ResourceBuilder.Array(block, 0x40, table, boxes.Count);
            return block;
        }

        static Gta6ResourceBuilder.Block Ranges(Gta6ResourceBuilder builder, List<(int Start, int End)> ranges)
        {
            var table = builder.System(ranges.Count * 4);
            for (int i = 0; i < ranges.Count; i++)
            {
                table.U16(i * 4, ranges[i].Start);
                table.U16(i * 4 + 2, ranges[i].End);
            }
            return table;
        }
    }

    static Gta6ResourceBuilder.Block AddShaders(Gta6ResourceBuilder builder, string name, Drawable source, List<Material> used,
        Dictionary<Material, Gta6ObjectSurface> surfaces, Func<string, Texture?> find, Gta6ObjectDonors donors, List<string> log)
    {
        var embedded = new Dictionary<string, (Texture Texture, bool Srgb)>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        // The object's version of a GTA V texture, made once; null when the texture is nowhere.
        string? Embed(string? texture, string suffix, bool srgb, Func<string, Texture, Texture> convert)
        {
            if (string.IsNullOrEmpty(texture))
                return null;
            string own = $"{name}_{Path.GetFileNameWithoutExtension(texture)}{suffix}".ToLowerInvariant();
            if (embedded.ContainsKey(own))
                return own;
            if (find(texture) is not { } found)
            {
                missing.Add(texture);
                return null;
            }
            embedded.Add(own, (convert(own, found), srgb));
            return own;
        }
        string Plain(string suffix, bool srgb, byte blue, byte green, byte red)
        {
            string own = name.ToLowerInvariant() + suffix;
            if (!embedded.ContainsKey(own))
                embedded.Add(own, (TextureEncoder.Encode(own, PlainSize, PlainSize,
                    Enumerable.Repeat(new[] { blue, green, red, (byte)0xFF }, PlainSize * PlainSize).SelectMany(pixel => pixel).ToArray(), TextureFormat.A8R8G8B8, 1), srgb));
            return own;
        }

        var blocks = new List<Gta6ResourceBuilder.Block>();
        foreach (var material in used)
        {
            var shader = source.Shaders[material.Shader];
            string tinted = material.Tint == Gta6ObjectTints.White ? "" : $"_{material.Tint:x6}";
            string colour = Embed(shader.DiffuseTexture, tinted, srgb: true, (own, texture) => tinted == "" ? Colour(own, texture) : Tinted(own, texture, material.Tint))
                ?? Plain("_plain" + tinted, srgb: true, Times(128, material.Tint), Times(128, material.Tint >> 8), Times(128, material.Tint >> 16));
            var textures = new Dictionary<uint, string>
            {
                [Gta6ObjectDonors.DiffuseTexture] = colour,
                [Gta6ObjectDonors.NormalTexture] = Embed(shader.Textures.GetValueOrDefault(BumpSampler), "_n", srgb: false, Normal)
                    ?? Plain("_flat_n", srgb: false, 255, 128, 128),
                [Gta6ObjectDonors.SurfaceTexture] = Embed(shader.Textures.GetValueOrDefault(Gta6ObjectModelFile.SurfaceSampler), "", srgb: false, (_, texture) => texture)
                    ?? Embed(shader.Textures.GetValueOrDefault(SpecularSampler), "_s", srgb: false, Shine)
                    ?? Plain("_plain_s", srgb: false, 255, Roughness(PlainShine), 0),
                [Gta6ObjectDonors.GlowTexture] = colour,
            };
            blocks.Add(Gta6ObjectDonors.AddShader(builder, donors[surfaces[material]], textures));
        }
        if (missing.Count > 0)
            log.Add($"{name}: textures the source doesn't include, left plain: {string.Join(", ", missing)}.");
        var group = builder.System(0x40);
        group.Link(0x08, AddDictionary(builder, embedded));
        Gta6ResourceBuilder.Array(group, 0x10, builder.Pointers(blocks), blocks.Count);
        return group;
    }

    static Gta6ResourceBuilder.Block AddDictionary(Gta6ResourceBuilder builder, Dictionary<string, (Texture Texture, bool Srgb)> textures)
    {
        var sorted = textures.OrderBy(entry => GtaHash.Joaat(entry.Key)).ToList();
        var keys = builder.System(sorted.Count * 4);
        var blocks = new List<Gta6ResourceBuilder.Block>();
        for (int i = 0; i < sorted.Count; i++)
        {
            var (name, (texture, srgb)) = sorted[i];
            keys.U32(i * 4, GtaHash.Joaat(name));
            var written = Gta6TextureWriter.Write(texture, Gta6TextureWriter.Dxgi(texture, srgb));
            var block = builder.System(written.Block);
            block.Link(0x18, builder.Graphics(written.Pixels, 0x1000));
            block.Link(0x28, block, 0x50);
            block.Link(0x30, Gta6ObjectDonors.AddName(builder, name), 0x10);
            blocks.Add(block);
        }
        var dictionary = builder.System(0x40);
        dictionary.U32(0x18, 1);
        Gta6ResourceBuilder.Array(dictionary, 0x20, keys, sorted.Count);
        Gta6ResourceBuilder.Array(dictionary, 0x30, builder.Pointers(blocks), sorted.Count);
        return dictionary;
    }

    // ------------------------------------------------------------------ textures

    // How shiny a GTA V material without a specular map is, of 255.
    const int PlainShine = 90;

    static int FullChain(Texture texture) => BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) + 1;

    static Texture Colour(string name, Texture texture)
    {
        bool kept = texture.Format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.BC7
            or TextureFormat.A8R8G8B8 or TextureFormat.A8B8G8R8;
        return kept ? texture : TextureEncoder.Encode(name, texture.Width, texture.Height, BcDecoder.DecodeToBgra(texture), TextureFormat.DXT5, FullChain(texture));
    }

    // GTA V multiplies the texture by the tint before it turns it linear, so the stored bytes are multiplied.
    static Texture Tinted(string name, Texture texture, int tint)
    {
        var pixels = BcDecoder.DecodeToBgra(texture);
        for (int i = 0; i < pixels.Length; i++)
            if (i % 4 < 3)
                pixels[i] = Times(pixels[i], tint >> i % 4 * 8);
        return TextureEncoder.Encode(name, texture.Width, texture.Height, pixels,
            texture.Format == TextureFormat.DXT1 ? TextureFormat.DXT1 : TextureFormat.DXT5, FullChain(texture));
    }

    static byte Times(byte value, int tint) => (byte)((value * (tint & 0xFF) + 127) / 255);

    static Texture Normal(string name, Texture texture) =>
        TextureEncoder.Encode(name, texture.Width, texture.Height, Gta6AddonParts.NormalPixels(texture), TextureFormat.DXT1, FullChain(texture));

    // GTA V's specular intensity as the game's surface map: metalness (red), roughness (green) and occlusion (blue).
    static Texture Shine(string name, Texture texture)
    {
        var pixels = BcDecoder.DecodeToBgra(texture);
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (255, Roughness(pixels[i + 2]), 0, 255);
        return TextureEncoder.Encode(name, texture.Width, texture.Height, pixels, TextureFormat.DXT1, FullChain(texture));
    }

    static byte Roughness(int shine) => (byte)Math.Round(float.Lerp(230, 90, shine / 255f));
}
