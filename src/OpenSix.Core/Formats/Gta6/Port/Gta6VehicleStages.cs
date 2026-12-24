using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Tells a vehicle port's watcher of its steps. It only reads what the port has, and makes textures of its own: the port's
/// (<see cref="Gta6VehicleTextures"/>) are encoded once under the pack's names, after the build has changed the colour map.
/// A step that can't be shown is left out and said in the log: only the watcher's own <see cref="OperationCanceledException"/> stops the port.
/// </summary>
/// <remarks>
/// A vehicle's close body has up to about 240,000 triangles, more than turn smoothly, so a step of more than
/// <see cref="Gta6PortStage.MostTurned"/> is shown by a thinner copy.
/// </remarks>
internal sealed class Gta6VehicleStages(string name, Action<Gta6PortStage> watch, Action<string> log)
{
    const int MapSide = 2048, TileSide = 512;
    // The parts' maps in the order they are drawn: what is seen through comes last.
    const int PaintMap = 0, TrimMap = 1, LightMap = 2, AtlasMap = 3, FirstTile = 4;

    static readonly Texture Paint = Colour(0xB4, 0xB4, 0xB4), Trim = Colour(0x48, 0x48, 0x48), Light = Colour(0xF0, 0xE6, 0xD2), Glass = Colour(0x30, 0x3C, 0x44, 0x70);

    readonly Gta6PortWatch told = new(watch);
    // Each part's thinner copy, by its vertices: a part keeps those when only its bone changes.
    readonly Dictionary<Vector3[], Gta6VehiclePart> thinner = new(ReferenceEqualityComparer.Instance);
    IReadOnlyList<Gta6VehicleTile> tiles = [];
    Gta6VehicleFit fit = Gta6VehicleFit.None;
    (Gta6VehicleBodyResult Body, List<IReadOnlyList<DrawableGeometry>> Levels, List<Texture> Maps)? close;

    int DecalMap => FirstTile + tiles.Count;
    int GlassMap => DecalMap + 1;

    /// <summary>The model as exported, then in its own colours when it has any.</summary>
    public void Read(IReadOnlyList<Gta6VehiclePart> parts, Gta6VehicleTextures? textures)
    {
        tiles = textures?.Tiles ?? [];
        List<IReadOnlyList<DrawableGeometry>>? levels = null;
        Show(() =>
        {
            if (parts.Sum(Triangles) > Gta6PortStage.MostTurned)
                foreach (var (part, thin) in parts.Zip(Thinner(parts)))
                    thinner[part.Positions] = thin;
            levels = Levels(parts);
            told.Reached(name, Gta6PortStep.Read, levels, [Gta6PortWatch.Look("", [Gta6PortWatch.Plain])], byShader: true);
        });
        if (textures != null && levels != null)
            Show(() => told.Reached(name, Gta6PortStep.Coloured, levels, [Colours(textures)], byShader: true));
    }

    // The maps as MapOf numbers them.
    Gta6PortLook Colours(Gta6VehicleTextures textures) => Gta6PortWatch.Look("", [Paint, Trim, Light, Map(textures.Bgra, textures.Width, textures.Height, MapSide, TextureFormat.DXT1),
        .. tiles.Select(tile => Map(tile.Bgra, tile.Width, tile.Height, TileSide, TextureFormat.A8R8G8B8)),
        textures.Decals is var (bgra, width, height) ? Map(bgra, width, height, MapSide, TextureFormat.DXT5) : Trim, Glass]);

    /// <summary>The model where it goes on the donor.</summary>
    public void Placed(IReadOnlyList<Gta6VehiclePart> parts, Gta6VehicleFit onDonor) => Show(() =>
    {
        fit = onDonor;
        told.Reached(name, Gta6PortStep.Placed, Levels(parts), byShader: true);
    });

    /// <summary>The model without what the game puts there itself.</summary>
    public void Trimmed(IReadOnlyList<Gta6VehiclePart> parts) => Show(() => told.Reached(name, Gta6PortStep.Trimmed, Levels(parts), byShader: true));

    /// <summary>The model's own collision, when it has one; its box isn't a shape.</summary>
    public void Hull(IReadOnlyList<Gta6CollisionMesh>? collision) => Show(() =>
    {
        thinner.Clear();
        // Each triangle with corners of its own, flat as a hull is.
        var corners = (collision ?? []).Where(mesh => !mesh.IsBox).SelectMany(mesh => mesh.Indices.Select(index => fit.Apply(mesh.Positions[index]))).ToList();
        if (corners.Count == 0)
            return;
        var normals = corners.Chunk(3).SelectMany(corner => Enumerable.Repeat(Facing(corner), corner.Length)).ToList();
        told.Reached(name, Gta6PortStep.Hull, [Gta6PortWatch.Geometries(corners, normals, [], [.. Enumerable.Range(0, corners.Count)])],
            [Gta6PortWatch.Look("", [Gta6PortWatch.Plain])], byShader: true);
    });

    /// <summary>The body seen up close, while the others are being built.</summary>
    public void Built(Gta6VehicleBodyResult body, uint kind) => Show(() =>
    {
        var maps = new List<Texture>();
        close = (body, Levels(body, kind, maps), maps);
        told.Reached(name, Gta6PortStep.Built, close.Value.Levels, [Gta6PortWatch.Look("", maps)], byShader: true);
    });

    /// <summary>All bodies as they read back, each one's levels of detail after the other's.</summary>
    public void Finished(IEnumerable<(Gta6VehicleBodyResult Body, uint Kind)> bodies) => Show(() =>
    {
        var maps = close?.Maps ?? [];
        var levels = close?.Levels ?? [];
        foreach (var (body, kind) in bodies.Where(other => other.Body != close?.Body))
            levels.AddRange(Levels(body, kind, maps));
        told.Reached(name, Gta6PortStep.Finished, levels, [Gta6PortWatch.Look("", maps)], byShader: true);
    });

    void Show(Action step)
    {
        try
        {
            step();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log($"A step can't be shown ({error.Message}); the port isn't affected.");
        }
    }

    // ------------------------------------------------------------------ the model's parts

    List<IReadOnlyList<DrawableGeometry>> Levels(IReadOnlyList<Gta6VehiclePart> parts) =>
        [Meshes(parts.Sum(Triangles) > Gta6PortStage.MostTurned ? [.. parts.Select(part => thinner[part.Positions])] : parts)];

    // The parts of one map as one mesh: a model of a thousand parts turns slowly otherwise.
    List<DrawableGeometry> Meshes(IReadOnlyList<Gta6VehiclePart> parts)
    {
        var meshes = new List<DrawableGeometry>();
        foreach (var map in parts.GroupBy(MapOf).OrderBy(map => map.Key))
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var texCoords = new List<Vector2>();
            var triangles = new List<int>();
            // (A tiled part's coordinates are over its map repeated, which is shown once.)
            int repeat = map.Key >= FirstTile && map.Key < DecalMap ? tiles[map.Key - FirstTile].Repeat : 1;
            foreach (var part in map.Select(fit.Apply))
            {
                triangles.AddRange(part.Indices.Select(index => index + positions.Count));
                positions.AddRange(part.Positions);
                normals.AddRange(part.Normals);
                texCoords.AddRange(part.TexCoords.Select(at => at * repeat));
            }
            meshes.AddRange(Gta6PortWatch.Geometries(positions, normals, texCoords, triangles).Select(mesh => Gta6PortWatch.Placed(mesh, Matrix4x4.Identity, map.Key)));
        }
        return meshes;
    }

    int MapOf(Gta6VehiclePart part) => part.Category switch
    {
        Gta6VehiclePart.Paint => PaintMap,
        Gta6VehiclePart.Light or Gta6VehiclePart.Lens => LightMap,
        Gta6VehiclePart.Textured => AtlasMap,
        Gta6VehiclePart.Tiled when tiles.ToList().FindIndex(tile => tile.Material == part.Material) is >= 0 and var tile => FirstTile + tile,
        Gta6VehiclePart.Decal => DecalMap,
        Gta6VehiclePart.Glass => GlassMap,
        _ => TrimMap,
    };

    // ------------------------------------------------------------------ built bodies

    // A body's levels, with the textures it holds itself added to the maps; the game's are not at hand here.
    static List<IReadOnlyList<DrawableGeometry>> Levels(Gta6VehicleBodyResult body, uint kind, List<Texture> maps)
    {
        var drawable = Gta6DrawableFile.Load(body.Data, body.Flags, kind).Drawables[0];
        var own = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var texture in drawable.Model.EmbeddedTextures?.Textures ?? [])
            own.TryAdd(texture.Name, Small(texture));
        // One map for all shaders of a texture: each map is decoded once more to be shown.
        int[] mapOf = [.. drawable.Model.Shaders.Select(shader =>
        {
            var map = Gta6VehicleBody.SeeThroughPrograms.Contains(shader.NameHash) ? Glass : own.GetValueOrDefault(shader.DiffuseTexture ?? "") ?? Gta6PortWatch.Plain;
            int at = maps.FindIndex(other => ReferenceEquals(other, map));
            if (at < 0)
            {
                at = maps.Count;
                maps.Add(map);
            }
            return at;
        })];
        var levels = new List<IReadOnlyList<DrawableGeometry>>();
        foreach (var lod in drawable.Model.Lods.Where(lod => lod.Count > 0))
        {
            List<DrawableGeometry> geometries = [.. lod.Where(geometry => geometry.LayoutMatchesStride())
                .Select(geometry => Gta6PortWatch.Placed(geometry, Matrix4x4.Identity, mapOf[geometry.ShaderIndex]))
                .OrderBy(geometry => maps[geometry.ShaderIndex] is var map && ReferenceEquals(map, Glass) ? 2 : map.Format == TextureFormat.DXT5 ? 1 : 0)];
            levels.Add(geometries.Sum(geometry => geometry.Indices.Length / 3) <= Gta6PortStage.MostTurned ? geometries
                : [.. geometries.Zip(Thinner([.. geometries.Select(PartOf)])).SelectMany(pair =>
                    Gta6PortWatch.Geometries(pair.Second.Positions, pair.Second.Normals, pair.Second.TexCoords, pair.Second.Indices)
                        .Select(mesh => Gta6PortWatch.Placed(mesh, Matrix4x4.Identity, pair.First.ShaderIndex)))]);
        }
        return levels;
    }

    static Gta6VehiclePart PartOf(DrawableGeometry geometry) => new("", "", "", "", "", geometry.Positions(), geometry.Normals() ?? new Vector3[geometry.VertexCount],
        geometry.TexCoords() ?? new Vector2[geometry.VertexCount], [.. geometry.Indices.Select(index => (int)index)]);

    // ------------------------------------------------------------------ helpers

    // Below the limit, the smallest parts left whole. Seams in the texture hold at first, and give way when that isn't enough:
    // a model's paint comes out in patches then.
    static IReadOnlyList<Gta6VehiclePart> Thinner(IReadOnlyList<Gta6VehiclePart> parts)
    {
        for (int round = 0; round < 4 && parts.Sum(Triangles) is var triangles && triangles > Gta6PortStage.MostTurned; round++)
        {
            double share = 0.9 * Gta6PortStage.MostTurned / triangles;
            bool keepSeams = round == 0;
            parts = [.. parts.AsParallel().AsOrdered().Select(part => Gta6MeshDecimator.Decimate(part, Math.Max(12, (int)(Triangles(part) * share)), keepSeams))];
        }
        return parts;
    }

    static int Triangles(Gta6VehiclePart part) => part.Indices.Length / 3;

    static Vector3 Facing(Vector3[] corner) =>
        Vector3.Cross(corner[1] - corner[0], corner[2] - corner[0]) is var across && across.LengthSquared() > 0 ? Vector3.Normalize(across) : Vector3.UnitZ;

    static Texture Small(Texture texture) =>
        Gta6VehicleTextures.Skipped(texture, Math.Max(0, BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) - BitOperations.Log2(MapSide)));

    static Texture Map(byte[] bgra, int width, int height, int side, TextureFormat format)
    {
        int longer = Math.Max(width, height);
        if (longer > side)
        {
            int newWidth = Math.Max(4, (int)((long)width * side / longer)), newHeight = Math.Max(4, (int)((long)height * side / longer));
            (bgra, width, height) = (ImageFile.Resize(bgra, width, height, newWidth, newHeight), newWidth, newHeight);
        }
        return TextureEncoder.Encode("map", width, height, bgra, format, 1);
    }

    static Texture Colour(byte red, byte green, byte blue, byte alpha = 255) =>
        TextureEncoder.Encode("colour", 4, 4, [.. Enumerable.Repeat(new[] { blue, green, red, alpha }, 4 * 4).SelectMany(pixel => pixel)], TextureFormat.A8R8G8B8, 1);
}
