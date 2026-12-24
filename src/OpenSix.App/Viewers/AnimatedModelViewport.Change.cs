using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace OpenSix.App.Viewers;

/// <summary>How a model came from the one shown before it, both of the same vertices in the same order.</summary>
/// <param name="From">Where each vertex was.</param>
/// <param name="Marked">Whether each vertex is one to show as moved; null marks none.</param>
internal sealed record ModelChange(Vector3[] From, bool[]? Marked);

public partial class AnimatedModelViewport
{
    static readonly Brush MarkBrush = FrozenBrush(Color.FromArgb(0x90, 0xFF, 0xA0, 0x10));

    /// <summary>The meshes of a geometry whose vertices go from one place to another.</summary>
    sealed record Blended(IReadOnlyList<MeshGeometry3D> Meshes, Point3D[] From, Point3D[] To);

    readonly List<Blended> blended = [];
    ModelChange? change;
    int changedVertices;

    /// <summary>Whether textures' alpha is shown as see-through. A weapon's picks its paint instead.</summary>
    internal bool AlphaShows { get; set; } = true;

    /// <summary>Shows a model without bones that came from the one shown before: <see cref="Blend"/> takes it from there.</summary>
    /// <param name="keepView">Whether a camera the user has moved stays where it is.</param>
    internal void ShowModel(AnimationModel shown, ModelChange? from, bool keepView)
    {
        bool moved = cameraMoved && keepView;
        change = from;
        ShowModel(shown, moved);
    }

    /// <summary>Puts the vertices of a changed model between where they were (0) and where they are (1).</summary>
    internal void Blend(double part)
    {
        foreach (var (meshes, from, to) in blended)
        {
            var points = new Point3D[to.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = from[i] + (to[i] - from[i]) * part;
            var shown = new Point3DCollection(points);
            shown.Freeze();
            foreach (var mesh in meshes)
                mesh.Positions = shown;
        }
    }

    /// <summary>Lets the model come up out of the background.</summary>
    internal void FadeIn(TimeSpan length) => Viewport.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, length));

    // A geometry of a changed model: its marked triangles in a colour of their own, all to be moved by Blend.
    IEnumerable<GeometryModel3D> Changed(MeshGeometry3D mesh, Material material)
    {
        var to = mesh.Positions.ToArray();
        int first = changedVertices;
        changedVertices += to.Length;
        var from = change!.From.AsSpan(first, to.Length).ToArray().Select(point => new Point3D(point.X, point.Y, point.Z)).ToArray();
        var corners = mesh.TriangleIndices.Chunk(3).ToLookup(triangle => change.Marked != null && triangle.Any(corner => change.Marked[first + corner]));
        var shown = new List<GeometryModel3D>();
        foreach (var triangles in corners)
        {
            var part = new MeshGeometry3D { Positions = mesh.Positions, Normals = mesh.Normals, TextureCoordinates = mesh.TextureCoordinates,
                TriangleIndices = [.. triangles.SelectMany(triangle => triangle)] };
            var look = triangles.Key ? new MaterialGroup { Children = { material, new DiffuseMaterial(MarkBrush) } } : material;
            shown.Add(new GeometryModel3D(part, look) { BackMaterial = look });
        }
        blended.Add(new([.. shown.Select(model => (MeshGeometry3D)model.Geometry)], from, to));
        return shown;
    }

    static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
