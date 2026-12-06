using System.Windows.Media.Media3D;

namespace OpenSix.App.Viewers;

sealed class AnimatedMeshOverlay(Func<MeshGeometry3D, double, Model3D> create)
{
    Model3DGroup? scene;
    MeshOverlay[] meshes = [];

    public Model3DGroup Content { get; } = new();

    public void SetScene(Model3DGroup group)
    {
        scene = group;
        Content.Children.Clear();
        var overlays = new List<MeshOverlay>();
        foreach (var (mesh, transform) in ViewportOverlays.Meshes(group, Matrix3D.Identity))
        {
            var overlay = new MeshOverlay(mesh, create);
            overlay.Refresh(transform);
            Content.Children.Add(overlay.Content);
            overlays.Add(overlay);
        }
        meshes = overlays.ToArray();
    }

    public void Refresh()
    {
        if (scene == null)
            return;
        int index = 0;
        foreach (var (_, transform) in ViewportOverlays.Meshes(scene, Matrix3D.Identity))
            meshes[index++].Refresh(transform);
    }

    sealed class MeshOverlay
    {
        readonly MeshGeometry3D mesh;
        readonly Func<MeshGeometry3D, double, Model3D> create;
        readonly MatrixTransform3D placement = new();
        readonly double radius;
        Point3DCollection? positions;

        public MeshOverlay(MeshGeometry3D mesh, Func<MeshGeometry3D, double, Model3D> create)
        {
            this.mesh = mesh;
            this.create = create;
            radius = Radius(mesh.Bounds);
            Content = new Model3DGroup { Transform = placement };
        }

        public Model3DGroup Content { get; }

        public void Refresh(Matrix3D transform)
        {
            if (placement.Matrix != transform)
                placement.Matrix = transform;
            if (ReferenceEquals(positions, mesh.Positions))
                return;

            // Skinning replaces the position collection. Rigid actors only change their transform.
            positions = mesh.Positions;
            var model = create(mesh, radius);
            if (Content.Children.Count == 0)
                Content.Children.Add(model);
            else
                Content.Children[0] = model;
        }

        static double Radius(Rect3D bounds)
        {
            if (bounds.IsEmpty)
                return 0.001;
            double size = Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ));
            return Math.Clamp(size / 600, 0.0005, 0.04);
        }
    }
}
