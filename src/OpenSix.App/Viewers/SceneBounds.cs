using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;

namespace OpenSix.App.Viewers;

/// <summary>
/// The space a 3D scene takes, for framing the camera and placing the grid: WPF's <see cref="Model3D.Bounds"/>, except
/// for skinned geometry the pose moves as a rigid part of a bone (hair on the head), which is measured by its vertices as
/// it was when they were blended. WPF bounds a transformed model by the corners of its box, which would frame a turned
/// head's hair a little looser than before.
/// </summary>
static class SceneBounds
{
    static readonly ConditionalWeakTable<GeometryModel3D, object?> byVertices = new();

    /// <summary>Measures a model by its transformed vertices from now on.</summary>
    public static void MeasureByVertices(GeometryModel3D model) => byVertices.AddOrUpdate(model, null);

    public static Rect3D Of(Model3D model)
    {
        switch (model)
        {
            case GeometryModel3D { Geometry: MeshGeometry3D mesh } shape when byVertices.TryGetValue(shape, out _):
            {
                var transform = shape.Transform.Value;
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
                foreach (var position in mesh.Positions)
                {
                    var point = transform.Transform(position);
                    (minX, minY, minZ) = (Math.Min(minX, point.X), Math.Min(minY, point.Y), Math.Min(minZ, point.Z));
                    (maxX, maxY, maxZ) = (Math.Max(maxX, point.X), Math.Max(maxY, point.Y), Math.Max(maxZ, point.Z));
                }
                return minX > maxX ? Rect3D.Empty : new Rect3D(minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ);
            }
            case Model3DGroup group:
            {
                // As WPF measures a group: its children's space, through the group's own transform.
                var bounds = Rect3D.Empty;
                foreach (var child in group.Children)
                    bounds.Union(Of(child));
                return group.Transform == null || group.Transform.Value.IsIdentity ? bounds : group.Transform.TransformBounds(bounds);
            }
            default:
                return model.Bounds;
        }
    }
}
