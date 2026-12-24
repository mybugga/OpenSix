using System.Numerics;
using System.Runtime.InteropServices;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>The steps a model goes through while it is ported, in order. Not every port has all of them.</summary>
public enum Gta6PortStep
{
    /// <summary>As the mod has it.</summary>
    Read,
    /// <summary>What GTA VI draws by itself or can't show is cut off.</summary>
    Trimmed,
    /// <summary>Its colour maps made one.</summary>
    Coloured,
    /// <summary>Moved to where it is in GTA VI.</summary>
    Placed,
    /// <summary>Pushed out of the body's skin.</summary>
    Fitted,
    /// <summary>Drawn in to the skin where it is worn close.</summary>
    Settled,
    /// <summary>Its own collision, shown as a shape.</summary>
    Hull,
    /// <summary>Its finest level as built, while the others are still being made.</summary>
    Built,
    /// <summary>As the built model reads back.</summary>
    Finished,
}

/// <summary>A colour a model comes in: a texture for each of the drawable's shaders, by the name the shader has for it.</summary>
/// <param name="Name">The colour's name; empty for a model that comes in one.</param>
public sealed record Gta6PortLook(string Name, IReadOnlyList<Texture> Textures);

/// <summary>A model as it is after a step of its port, to be shown: a copy, which the port doesn't read back.</summary>
/// <param name="Thing">What of the mod it is.</param>
/// <param name="Levels">Its levels of detail, the finest first; only a finished model has several.</param>
/// <param name="Moved">How far the step moved each vertex of the first level, in metres; null when they aren't those of the step before.</param>
public sealed record Gta6PortStage(string Thing, Gta6PortStep Step, IReadOnlyList<Drawable> Levels, IReadOnlyList<Gta6PortLook> Looks, IReadOnlyList<float>? Moved)
{
    /// <summary>The most triangles a level is shown with; a finer one is too slow to turn (one of 268,000 turned with some 38 pictures a second, 2026-12-24).</summary>
    public const int MostTurned = 300_000;
}

/// <summary>
/// Tells a port's watcher of its steps. A port only has one when somebody watches, so nothing is copied otherwise. The
/// watcher stops the port by throwing <see cref="OperationCanceledException"/>.
/// </summary>
/// <param name="log">Where a step that can't be shown is noted.</param>
internal sealed class Gta6PortWatch(Action<Gta6PortStage> watch, List<string>? log = null)
{
    /// <summary>What is shown of a model whose texture the mod doesn't have.</summary>
    public static readonly Texture Plain = TextureEncoder.Encode("plain", 4, 4, [.. Enumerable.Repeat((byte)0x80, 4 * 4 * 4)], TextureFormat.A8R8G8B8, 1);

    Gta6PortStage? last;

    /// <summary>Runs what tells of a step of <paramref name="thing"/>. One that can't be shown doesn't stop the port, which only the watcher does.</summary>
    public void Try(string thing, Action tell)
    {
        try
        {
            tell();
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            log?.Add($"{thing}: a step can't be shown in the preview ({e.Message}); the port isn't affected.");
        }
    }

    /// <summary>Tells of a step.</summary>
    /// <param name="levels">The model's geometries by level of detail, copied here.</param>
    /// <param name="looks">Its colours; null for those of the step before.</param>
    /// <param name="byShader">Whether the looks have a texture for each shader the geometries name, not for each geometry.</param>
    public void Reached(string thing, Gta6PortStep step, IEnumerable<IReadOnlyList<DrawableGeometry>> levels, IReadOnlyList<Gta6PortLook>? looks = null, bool byShader = false)
    {
        var before = last?.Thing == thing && step != Gta6PortStep.Read ? last : null;
        looks ??= before?.Looks ?? [];
        var shown = levels.OrderByDescending(geometries => geometries.Sum(geometry => geometry.Indices.Length)).Select(geometries => Copy(thing, geometries, looks, byShader)).ToList();
        last = new Gta6PortStage(thing, step, shown, looks, before == null ? null : Moved(before.Levels[0].Lods[0], shown[0].Lods[0]));
        watch(last);
    }

    /// <summary>Tells of a finished model as its files read back, each level in the texture its own file has.</summary>
    /// <param name="levels">The levels, and of which file each is.</param>
    public void Finished(string thing, IEnumerable<(Drawable File, IReadOnlyList<DrawableGeometry> Geometries)> levels)
    {
        var maps = new List<Texture>();
        var firsts = new Dictionary<Drawable, int>(ReferenceEqualityComparer.Instance);
        var shown = new List<IReadOnlyList<DrawableGeometry>>();
        foreach (var (file, geometries) in levels)
        {
            if (!firsts.TryGetValue(file, out int first))
            {
                firsts[file] = first = maps.Count;
                var own = file.EmbeddedTextures?.Textures ?? [];
                maps.AddRange(file.Shaders.Select(shader => own.FirstOrDefault(texture => string.Equals(texture.Name, shader.DiffuseTexture, StringComparison.OrdinalIgnoreCase)) ?? Plain));
            }
            shown.Add([.. geometries.Select(geometry => Placed(geometry, Matrix4x4.Identity, first + geometry.ShaderIndex))]);
        }
        Reached(thing, Gta6PortStep.Finished, shown, [Look("", maps)], byShader: true);
    }

    /// <summary>A look's textures under the names <see cref="Reached"/> gives the shaders: one for each geometry or shader, or one for all.</summary>
    public static Gta6PortLook Look(string name, IEnumerable<Texture> textures) => new(name, [.. textures.Select((texture, i) => texture with { Name = MapName(i) })]);

    static string MapName(int map) => $"map{map}";

    static Drawable Copy(string name, IReadOnlyList<DrawableGeometry> geometries, IReadOnlyList<Gta6PortLook> looks, bool byShader)
    {
        var points = geometries.SelectMany(geometry => geometry.Positions()).DefaultIfEmpty().ToList();
        var copy = new Drawable { Name = name, BoundsMin = points.Aggregate(Vector3.Min), BoundsMax = points.Aggregate(Vector3.Max) };
        int maps = Math.Max(1, looks.FirstOrDefault()?.Textures.Count ?? 0);
        for (int i = 0; i < maps; i++)
            copy.Shaders.Add(new DrawableShader { Textures = { [DrawableShader.DiffuseSampler] = MapName(i) } });
        copy.Lods[0].AddRange(geometries.Select((geometry, i) => new DrawableGeometry
        {
            ShaderIndex = Math.Min(byShader ? geometry.ShaderIndex : i, maps - 1),
            VertexCount = geometry.VertexCount,
            Stride = geometry.Stride,
            ComponentFlags = geometry.ComponentFlags,
            ComponentTypes = geometry.ComponentTypes,
            Vertices = [.. geometry.Vertices],
            Indices = [.. geometry.Indices],
        }));
        return copy;
    }

    // By how far each vertex is from where it was, when the triangles are the same ones.
    static IReadOnlyList<float>? Moved(List<DrawableGeometry> before, List<DrawableGeometry> after)
    {
        if (!Triangles(before).SequenceEqual(Triangles(after)))
            return null;
        Vector3[] from = [.. before.SelectMany(geometry => geometry.Positions())], to = [.. after.SelectMany(geometry => geometry.Positions())];
        return from.Length != to.Length ? null : [.. from.Zip(to, Vector3.Distance)];
    }

    static IEnumerable<int> Triangles(List<DrawableGeometry> geometries)
    {
        int first = 0;
        foreach (var geometry in geometries)
        {
            foreach (ushort index in geometry.Indices)
                yield return first + index;
            first += geometry.VertexCount;
        }
    }

    /// <summary>A mesh of any size as geometries, each of as many triangles as its vertex numbers can address.</summary>
    public static List<DrawableGeometry> Geometries(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> texCoords, IReadOnlyList<int> triangles)
    {
        var result = new List<DrawableGeometry>();
        var places = new Dictionary<int, ushort>();
        var vertices = new List<Vertex>();
        var indices = new List<ushort>();
        void Finish()
        {
            if (indices.Count == 0)
                return;
            result.Add(Geometry(0, CollectionsMarshal.AsSpan(vertices), [.. indices]));
            places.Clear();
            vertices.Clear();
            indices.Clear();
        }
        // Whole meshes keep their vertices in order, those no triangle has too: only so do two steps of one compare.
        var all = Vertices(positions, normals, texCoords);
        if (positions.Count <= ushort.MaxValue)
        {
            vertices.AddRange(all);
            indices.AddRange(triangles.Select(index => (ushort)index));
            Finish();
            return result;
        }
        for (int i = 0; i + 2 < triangles.Count; i += 3)
        {
            if (vertices.Count + 3 > ushort.MaxValue)
                Finish();
            for (int corner = 0; corner < 3; corner++)
            {
                int vertex = triangles[i + corner];
                if (!places.TryGetValue(vertex, out ushort place))
                {
                    places[vertex] = place = (ushort)vertices.Count;
                    vertices.Add(all[vertex]);
                }
                indices.Add(place);
            }
        }
        Finish();
        return result;
    }

    /// <summary>A geometry moved by <paramref name="placement"/>, drawn with the same shader or with <paramref name="shader"/>.</summary>
    public static DrawableGeometry Placed(DrawableGeometry geometry, Matrix4x4 placement, int? shader = null) =>
        Geometry(shader ?? geometry.ShaderIndex, Vertices([.. geometry.Positions().Select(point => Vector3.Transform(point, placement))],
            [.. (geometry.Normals() ?? []).Select(normal => Vector3.TransformNormal(normal, placement))], geometry.TexCoords() ?? []), geometry.Indices);

    /// <summary>A geometry of the given vertices, drawn with shader <paramref name="shader"/>.</summary>
    public static DrawableGeometry Geometry(int shader, IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> texCoords, ushort[] indices) =>
        Geometry(shader, Vertices(positions, normals, texCoords), indices);

    static DrawableGeometry Geometry(int shader, ReadOnlySpan<Vertex> vertices, ushort[] indices) => new()
    {
        ShaderIndex = shader,
        VertexCount = vertices.Length,
        Stride = Marshal.SizeOf<Vertex>(),
        // Position and normal of three floats, one set of texture coordinates of two.
        ComponentFlags = 1 | 1 << 3 | 1 << 6,
        ComponentTypes = 6 | 6ul << 12 | 5ul << 24,
        Vertices = MemoryMarshal.AsBytes(vertices).ToArray(),
        Indices = indices,
    };

    static Vertex[] Vertices(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> texCoords) =>
        [.. positions.Select((position, i) => new Vertex(position, i < normals.Count ? normals[i] : Vector3.UnitZ, i < texCoords.Count ? texCoords[i] : default))];

    readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 TexCoord);
}
