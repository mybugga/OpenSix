using System.Numerics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    enum CollisionView { Hidden, Overlay, Only }

    CollisionView collisionView;
    IReadOnlyDictionary<Drawable, CollisionBound>? drawableBounds;
    readonly Dictionary<(CollisionBound Bound, Matrix4x4 Transform), Model3DGroup> collisionMeshes = [];
    readonly Dictionary<(CollisionBound Bound, Matrix4x4 Transform), Model3DGroup> collisionEdges = [];

    void ConfigureOrbisCollisionView(OrbisFragmentFile file)
    {
        if (file.PhysicsLods.Any(level => level.Collisions.Count > 0 || level.DamagedCollisions.Count > 0))
            AddCollisionMenu();
    }

    void ConfigureOrbisCollisionView(OrbisDrawableFile file) => ConfigureDrawableCollisionView(file.CollisionBounds);

    /// <summary>Bounds embedded in drawables (PS4 drawables, GTA VI .zdr and .zdd), each drawn with its model.</summary>
    void ConfigureDrawableCollisionView(IReadOnlyDictionary<Drawable, CollisionBound> bounds)
    {
        if (bounds.Count == 0)
            return;
        drawableBounds = bounds;
        if (Current is { } model && model.Lods.All(lod => lod.Count == 0) && drawableBounds.ContainsKey(model))
            collisionView = CollisionView.Only;
        AddCollisionMenu();
        if (collisionView == CollisionView.Only)
            BuildScene(resetCamera: true);
    }

    void AddCollisionMenu()
    {
        var menu = new MenuItem { Header = "Collision bounds" };
        AddOption("Hidden", CollisionView.Hidden);
        AddOption("Overlay", CollisionView.Overlay);
        AddOption("Collision only", CollisionView.Only);
        DisplayMenu.Items.Add(menu);

        void AddOption(string title, CollisionView view)
        {
            var option = new MenuItem { Header = title, IsCheckable = true, IsChecked = collisionView == view };
            option.Click += (_, _) =>
            {
                collisionView = view;
                foreach (var choice in menu.Items.OfType<MenuItem>())
                    choice.IsChecked = choice == option;
                BuildScene(resetCamera: false);
            };
            menu.Items.Add(option);
        }
    }

    Model3DGroup ComposeCollisionView(Model3DGroup geometry, out int count)
    {
        count = -1;
        if (collisionView == CollisionView.Hidden)
            return geometry;

        bool overlay = collisionView == CollisionView.Overlay;
        var bounds = new Model3DGroup();
        if (orbisPhysicsLod is { } level)
        {
            var parts = level.Parts.Concat(level.DamagedParts).ToLookup(part => part.SourceIndex);
            foreach (var collision in damagedView ? level.DamagedCollisions : level.Collisions)
            {
                if (parts[collision.SourceIndex].FirstOrDefault() is { } part && fragmentVisibility?.Includes(part) == false)
                    continue;
                bounds.Children.Add(CollisionGeometry(collision.Bound, collision.Transform, overlay));
            }
        }
        else if (drawableBounds != null)
        {
            IEnumerable<Drawable> models = multipleRendering ? entries.Where(entry => entry.IsShown).Select(entry => entry.Drawable)
                : Current is { } drawable ? [drawable] : [];
            foreach (var model in models)
                if (drawableBounds.TryGetValue(model, out var bound))
                    bounds.Children.Add(CollisionGeometry(bound, Matrix4x4.Identity, overlay));
        }
        else if (xenonPhysicsLod is { } xenonLevel)
            AddVisibleXenonChildCollisions(xenonLevel, bounds, overlay);
        count = bounds.Children.Count;
        if (!overlay)
            return bounds;
        var combined = new Model3DGroup();
        combined.Children.Add(geometry);
        combined.Children.Add(bounds);
        return combined;
    }

    Model3DGroup CollisionGeometry(CollisionBound bound, Matrix4x4 transform, bool overlay)
    {
        var key = (bound, transform);
        if (!collisionMeshes.TryGetValue(key, out var model))
        {
            model = SpatialGeometry.FromCollision(bound, transform).Model;
            collisionMeshes.Add(key, model);
        }
        if (!overlay)
            return model;
        if (collisionEdges.TryGetValue(key, out var edges))
            return edges;

        edges = new Model3DGroup();
        if (model.Bounds is { IsEmpty: false } extents)
        {
            double size = Math.Max(extents.SizeX, Math.Max(extents.SizeY, extents.SizeZ));
            if (double.IsFinite(size))
            {
                double radius = Math.Max(0.0001, size / 350);
                foreach (var (mesh, _) in ViewportOverlays.Meshes(model, Matrix3D.Identity))
                    edges.Children.Add(ViewportOverlays.CreateMeshEdges(mesh, radius, Colors.Gold));
            }
        }
        collisionEdges.Add(key, edges);
        return edges;
    }
}
