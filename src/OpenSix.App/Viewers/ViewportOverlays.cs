using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

sealed class ViewportOverlays(ModelVisual3D visual, Navmesh? navmesh = null)
{
    readonly Model3DGroup layers = new();
    Model3DGroup? surface;
    GeometryModel3D? collisionFaces;
    NavmeshSector? selectedNavmeshSector;
    Model3D? grid, edges, vertices, normals, bounds, portals;
    AnimatedMeshOverlay? animatedEdges, animatedVertices;
    Rect3D gridBounds = Rect3D.Empty;
    Color edgeColor = Colors.Black;
    bool moving, gridSuppressed;

    public bool ShowGrid { get; set; }
    public bool ShowEdges { get; set; }
    public bool ShowVertices { get; set; }
    public bool ShowNormals { get; set; }
    public bool ShowBounds { get; set; }
    public bool ShowPortals { get; set; }
    internal bool LiveMeshOverlays { get; set; }
    internal Model3DGroup? Surface => surface;

    internal void UpdateLiveMeshOverlays()
    {
        if (ShowEdges)
            animatedEdges?.Refresh();
        if (ShowVertices)
            animatedVertices?.Refresh();
    }

    public void UpdateAnimatedGeometry(bool moving)
    {
        this.moving = moving;
        edges = vertices = normals = null;
        Refresh();
    }

    public void SetEdgeColor(Color color)
    {
        if (edgeColor == color)
            return;
        edgeColor = color;
        edges = null;
        animatedEdges = null;
        Refresh();
    }

    internal void SetGridSuppressed(bool suppressed)
    {
        if (gridSuppressed != suppressed)
        {
            gridSuppressed = suppressed;
            Refresh();
        }
    }

    public void SetScene(Model3DGroup scene, GeometryModel3D? faces = null)
    {
        surface = scene;
        collisionFaces = faces;
        if (SceneBounds.Of(scene) is { IsEmpty: false } sceneBounds)
            gridBounds = sceneBounds;
        grid = edges = vertices = normals = bounds = portals = null;
        animatedEdges = animatedVertices = null;
        visual.Content = layers;
        Refresh();
    }

    public void SelectNavmeshSector(NavmeshSector sector)
    {
        selectedNavmeshSector = sector;
        bounds = null;
        Refresh();
    }

    public void Refresh()
    {
        layers.Children.Clear();
        if (ShowGrid && !gridSuppressed && !gridBounds.IsEmpty && double.IsFinite(LargestSide(gridBounds)))
            layers.Children.Add(grid ??= BuildGrid(gridBounds, Math.Max(LargestSide(gridBounds), 0.01)));
        if (moving && !LiveMeshOverlays || surface == null || SceneBounds.Of(surface) is not { IsEmpty: false } extent)
            return;

        double span = LargestSide(extent);
        if (!double.IsFinite(span))
            return;
        span = Math.Max(span, 0.01);
        double radius = span / 1000;

        if (ShowEdges)
            layers.Children.Add(LiveMeshOverlays ? AnimatedLayer(surface, ref animatedEdges,
                (mesh, width) => CreateMeshEdges(mesh, width, edgeColor)) : edges ??= BuildEdges(surface, radius));
        if (ShowVertices)
            layers.Children.Add(LiveMeshOverlays ? AnimatedLayer(surface, ref animatedVertices, CreateMeshVertices) :
                vertices ??= BuildVertices(surface, radius * 2));
        if (ShowNormals && collisionFaces != null)
            layers.Children.Add(normals ??= BuildNormals(collisionFaces, radius, span / 30));
        if (ShowBounds && navmesh != null && (selectedNavmeshSector != null || navmesh.Bounds.Count > 0))
            layers.Children.Add(bounds ??= SpatialGeometry.NavmeshBounds(navmesh, selectedNavmeshSector));
        if (ShowPortals && navmesh is { Portals.Count: > 0 })
            layers.Children.Add(portals ??= BuildPortals(navmesh.Portals, radius));
    }

    static Model3D AnimatedLayer(Model3DGroup scene, ref AnimatedMeshOverlay? overlay, Func<MeshGeometry3D, double, Model3D> create)
    {
        if (overlay == null)
        {
            overlay = new AnimatedMeshOverlay(create);
            overlay.SetScene(scene);
        }
        else
            overlay.Refresh();
        return overlay.Content;
    }

    static double LargestSide(Rect3D extent) => Math.Max(Math.Max(extent.SizeX, extent.SizeY), extent.SizeZ);

    static Model3D BuildGrid(Rect3D extent, double span)
    {
        double step = span / 12;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        double units = step / magnitude;
        step = (units <= 1 ? 1 : units <= 2 ? 2 : units <= 5 ? 5 : 10) * magnitude;
        const int cells = 10;
        double width = step * cells;
        double x = Math.Round((extent.X + extent.SizeX / 2) / step) * step;
        double y = Math.Round((extent.Y + extent.SizeY / 2) / step) * step;
        double z = extent.Z - step * 0.015;
        var lines = new OverlayMesh();
        for (int i = -cells; i <= cells; i++)
        {
            double offset = i * step;
            lines.Line(new Point3D(x - width, y + offset, z), new Point3D(x + width, y + offset, z), step / 200);
            lines.Line(new Point3D(x + offset, y - width, z), new Point3D(x + offset, y + width, z), step / 200);
        }
        // OpenIV draws its ground grid as thin dark lines that sit quietly on the gradient.
        return lines.Create(Color.FromRgb(0x3A, 0x44, 0x4E));
    }

    Model3D BuildEdges(Model3DGroup scene, double radius)
    {
        var lines = new OverlayMesh();
        if (navmesh != null)
        {
            foreach (var polygon in navmesh.Polygons)
            {
                int end = polygon.StartIndex + polygon.IndexCount;
                var previous = Point(navmesh.Vertices[navmesh.Indices[end - 1]]);
                for (int i = polygon.StartIndex; i < end; i++)
                {
                    var next = Point(navmesh.Vertices[navmesh.Indices[i]]);
                    lines.Line(previous, next, radius);
                    previous = next;
                }
            }
        }
        else
        {
            foreach (var (mesh, matrix) in Meshes(scene, Matrix3D.Identity))
            {
                var points = mesh.Positions.ToArray();
                matrix.Transform(points);
                AddMeshEdges(lines, mesh, points, radius);
            }
        }
        return lines.Create(edgeColor);
    }

    internal static Model3D CreateMeshEdges(MeshGeometry3D mesh, double radius, Color color)
    {
        var lines = new OverlayMesh();
        AddMeshEdges(lines, mesh, mesh.Positions, radius);
        return lines.Create(color);
    }

    static void AddMeshEdges(OverlayMesh lines, MeshGeometry3D mesh, IList<Point3D> points, double radius)
    {
        var seen = new HashSet<(int, int)>();
        foreach (var (a, b, c) in Triangles(mesh))
        {
            Line(a, b);
            Line(b, c);
            Line(c, a);
        }

        void Line(int a, int b)
        {
            if (seen.Add(a < b ? (a, b) : (b, a)))
                lines.Line(points[a], points[b], radius);
        }
    }

    static Model3D CreateMeshVertices(MeshGeometry3D mesh, double radius)
    {
        var marks = new OverlayMesh();
        foreach (var point in mesh.Positions.Distinct())
            marks.Vertex(point, radius * 2);
        return marks.Create(Color.FromRgb(0xFF, 0xD2, 0x68));
    }

    Model3D BuildVertices(Model3DGroup scene, double radius)
    {
        var marks = new OverlayMesh();
        IEnumerable<Point3D> positions = navmesh == null
            ? Meshes(scene, Matrix3D.Identity).SelectMany(entry => entry.Mesh.Positions.Select(entry.Transform.Transform))
            : navmesh.Vertices.Select(Point);
        foreach (var point in positions.Distinct())
            marks.Vertex(point, radius);
        return marks.Create(Color.FromRgb(0xFF, 0xD2, 0x68));
    }

    static Model3D BuildNormals(GeometryModel3D faceModel, double radius, double length)
    {
        var lines = new OverlayMesh();
        var mesh = (MeshGeometry3D)faceModel.Geometry;
        foreach (var (ia, ib, ic) in Triangles(mesh))
        {
            var a = mesh.Positions[ia];
            var ab = mesh.Positions[ib] - a;
            var ac = mesh.Positions[ic] - a;
            var normal = Vector3D.CrossProduct(ab, ac);
            if (normal.LengthSquared <= 0)
                continue;
            normal.Normalize();
            var center = a + (ab + ac) / 3;
            lines.Line(center, center + normal * length, radius);
        }
        return lines.Create(Color.FromRgb(0x7D, 0xEC, 0xFF));
    }

    static Model3D BuildPortals(IReadOnlyList<NavmeshPortal> connections, double radius)
    {
        var lines = new OverlayMesh();
        foreach (var portal in connections)
            lines.Line(Point(portal.Start), Point(portal.End), radius);
        return lines.Create(Color.FromRgb(0x7D, 0xEC, 0xFF));
    }

    static Point3D Point(System.Numerics.Vector3 point) => new(point.X, point.Y, point.Z);

    internal static IEnumerable<(MeshGeometry3D Mesh, Matrix3D Transform)> Meshes(Model3D model, Matrix3D parent)
    {
        var transform = model.Transform.Value;
        transform.Append(parent);
        if (model is GeometryModel3D { Geometry: MeshGeometry3D mesh })
            yield return (mesh, transform);
        else if (model is Model3DGroup group)
            foreach (var child in group.Children)
                foreach (var entry in Meshes(child, transform))
                    yield return entry;
    }

    static IEnumerable<(int A, int B, int C)> Triangles(MeshGeometry3D mesh)
    {
        var indices = mesh.TriangleIndices;
        uint count = (uint)mesh.Positions.Count;
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if ((uint)a < count && (uint)b < count && (uint)c < count)
                yield return (a, b, c);
        }
    }

    // Build a small 3D mesh so the annotations rotate with the resource and share its depth buffer.
    sealed class OverlayMesh
    {
        readonly Point3DCollection positions = [];
        readonly Int32Collection indices = [];

        public void Line(Point3D start, Point3D end, double radius)
        {
            var direction = end - start;
            if (!double.IsFinite(direction.LengthSquared) || direction.LengthSquared <= 0)
                return;
            direction.Normalize();
            var reference = Math.Abs(direction.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(0, 1, 0);
            var side = Vector3D.CrossProduct(direction, reference);
            side.Normalize();
            side *= radius;
            var height = Vector3D.CrossProduct(direction, side) * (Math.Sqrt(3) / 2);
            var lower = -side / 2;
            int index = positions.Count;
            positions.Add(start + side);
            positions.Add(end + side);
            positions.Add(start + lower + height);
            positions.Add(end + lower + height);
            positions.Add(start + lower - height);
            positions.Add(end + lower - height);
            Quad(index, index + 1, index + 3, index + 2);
            Quad(index + 2, index + 3, index + 5, index + 4);
            Quad(index + 4, index + 5, index + 1, index);
        }

        public void Vertex(Point3D center, double radius)
        {
            if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(center.Z))
                return;
            int index = positions.Count;
            positions.Add(center + new Vector3D(radius, 0, 0));
            positions.Add(center + new Vector3D(0, radius, 0));
            positions.Add(center - new Vector3D(radius, 0, 0));
            positions.Add(center - new Vector3D(0, radius, 0));
            positions.Add(center + new Vector3D(0, 0, radius));
            positions.Add(center - new Vector3D(0, 0, radius));
            for (int i = 0; i < 4; i++)
            {
                int next = index + (i + 1) % 4;
                Triangle(index + i, next, index + 4);
                Triangle(next, index + i, index + 5);
            }
        }

        void Quad(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }

        void Triangle(int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        public Model3D Create(Color color)
        {
            var material = new MaterialGroup();
            material.Children.Add(new DiffuseMaterial(Brushes.Black));
            material.Children.Add(new EmissiveMaterial(new SolidColorBrush(color)));
            var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
            var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
            model.Freeze();
            return model;
        }
    }
}
