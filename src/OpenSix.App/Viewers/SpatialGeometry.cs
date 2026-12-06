using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

sealed record SpatialGeometry(Model3DGroup Model, string Summary, GeometryModel3D? PolygonFaces = null)
{
    /// <param name="hidden">Child bounds to leave out, matched by reference.</param>
    /// <param name="materialColor">Tints surfaces by material, as OpenIV does; without it faces and primitives get one color each.</param>
    public static SpatialGeometry FromCollision(CollisionBound root, Matrix4x4? transform = null, IReadOnlySet<object>? hidden = null,
        Func<byte, Color>? materialColor = null)
    {
        var faces = new MeshBuilder();
        var shapes = new MeshBuilder();
        var tinted = new Dictionary<Color, MeshBuilder>();
        var envelopes = new MeshBuilder();
        int primitives = 0;
        int triangles = 0;
        int boundsOnly = 0;
        int skippedPolygons = 0;
        Visit(root, transform ?? Matrix4x4.Identity);

        var model = new Model3DGroup();
        GeometryModel3D? polygonFaces;
        if (materialColor == null)
            polygonFaces = faces.AddTo(model, Color.FromRgb(0x54, 0xBD, 0xB4));
        else
        {
            foreach (var (color, mesh) in tinted)
                mesh.AddTo(model, color);
            // Normals still come from one mesh of every face, kept out of the scene.
            polygonFaces = faces.AddTo(new Model3DGroup(), Colors.Transparent);
        }
        shapes.AddTo(model, Color.FromRgb(0xED, 0xA8, 0x50));
        envelopes.AddTo(model, Color.FromArgb(0x58, 0x9A, 0xB3, 0xDE));
        string summary = $"{triangles:N0} triangles · {primitives:N0} primitives";
        if (boundsOnly > 0)
            summary += $" · {boundsOnly:N0} bounding extents only";
        if (skippedPolygons > 0)
            summary += $" · {skippedPolygons:N0} unsupported polygons";
        return new SpatialGeometry(model, summary, polygonFaces);

        MeshBuilder Tint(byte material)
        {
            var color = materialColor!(material);
            if (!tinted.TryGetValue(color, out var builder))
                tinted.Add(color, builder = new MeshBuilder());
            return builder;
        }

        void Visit(CollisionBound bound, Matrix4x4 transform)
        {
            // Grid children are inspectable individually in their stored coordinates.
            if (bound.Type != CollisionBoundType.Grid)
                foreach (var child in bound.Children)
                    if (hidden == null || !hidden.Contains(child.Bound))
                        Visit(child.Bound, child.Transform * transform);

            foreach (var polygon in bound.Polygons)
            {
                if (polygon.Vertex0 < 0)
                {
                    skippedPolygons++;
                    continue;
                }
                Vector3 a = bound.Vertices[polygon.Vertex0];
                byte material = polygon.MaterialId ?? bound.MaterialId;
                if (polygon.Type == CollisionPolygonType.Triangle)
                {
                    faces.Triangle(a, bound.Vertices[polygon.Vertex1], bound.Vertices[polygon.Vertex2], transform);
                    if (materialColor != null)
                        Tint(material).Triangle(a, bound.Vertices[polygon.Vertex1], bound.Vertices[polygon.Vertex2], transform);
                    triangles++;
                    continue;
                }
                var target = materialColor == null ? shapes : Tint(material);

                switch (polygon.Type)
                {
                    case CollisionPolygonType.Sphere:
                        target.Sphere(a, polygon.Radius, transform);
                        break;
                    case CollisionPolygonType.Capsule:
                    case CollisionPolygonType.Cylinder:
                        Vector3 b = bound.Vertices[polygon.Vertex1];
                        bool capsule = polygon.Type == CollisionPolygonType.Capsule;
                        target.Cylinder(a, b, polygon.Radius, transform, caps: !capsule);
                        if (capsule)
                        {
                            target.Sphere(a, polygon.Radius, transform);
                            if (a != b)
                                target.Sphere(b, polygon.Radius, transform);
                        }
                        break;
                    case CollisionPolygonType.Box:
                        Vector3 v1 = bound.Vertices[polygon.Vertex1], v2 = bound.Vertices[polygon.Vertex2],
                            v3 = bound.Vertices[polygon.Vertex3];
                        target.Box((a + v1 + v2 + v3) * 0.25f, (a + v1 - v2 - v3) * 0.25f,
                            (a + v2 - v1 - v3) * 0.25f, (a + v3 - v1 - v2) * 0.25f, transform);
                        break;
                    default:
                        continue;
                }
                primitives++;
            }

            if (bound.AxialShape is { } axial)
            {
                var half = axial.Axis * (0.5f * axial.Height);
                if (bound.Type == CollisionBoundType.Capsule)
                    shapes.Capsule(half, axial.Axis, axial.Radius, transform);
                else if (axial.Height > 0)
                    shapes.Cylinder(-half, half, axial.Radius, transform, caps: true, axial.Axis);
                else
                    shapes.Disc(axial.Axis, axial.Radius, transform);
                primitives++;
                return;
            }

            switch (bound.Type)
            {
                case CollisionBoundType.Sphere:
                    shapes.Sphere(bound.Center, bound.SphereRadius, transform);
                    primitives++;
                    break;
                case CollisionBoundType.Box when bound.Polygons.Count == 0:
                    shapes.EnclosingBox(bound.BoundsMin, bound.BoundsMax, transform);
                    primitives++;
                    break;
                case CollisionBoundType.Composite when bound.Children.Count > 0:
                case CollisionBoundType.Box or CollisionBoundType.Geometry or CollisionBoundType.CurvedGeometry or CollisionBoundType.Bvh or CollisionBoundType.Capsule
                    when bound.Polygons.Any(polygon => polygon.Vertex0 >= 0):
                    break;
                default:
                    envelopes.EnclosingBox(bound.BoundsMin, bound.BoundsMax, transform);
                    boundsOnly++;
                    break;
            }
        }
    }

    public static SpatialGeometry FromNavmesh(Navmesh navmesh)
    {
        var mesh = new MeshBuilder();
        int skipped = 0;
        foreach (var polygon in navmesh.Polygons)
        {
            // GTA VI tiles close their borders with two-point polygons, which have no surface (the edge overlay draws them).
            if (polygon.IndexCount < 3)
                continue;
            var points = new Vector3[polygon.IndexCount];
            for (int i = 0; i < points.Length; i++)
                points[i] = navmesh.Vertices[navmesh.Indices[polygon.StartIndex + i]];
            if (!AddNavmeshPolygon(mesh, points))
                skipped++;
        }
        var model = new Model3DGroup();
        mesh.AddTo(model, Color.FromRgb(0x79, 0xC7, 0x7B));
        string summary = $"Sector {navmesh.SectorId} · {navmesh.Polygons.Count:N0} polygons · {navmesh.Vertices.Count:N0} vertices";
        if (skipped > 0)
            summary += $" · {skipped:N0} could not be triangulated";
        return new SpatialGeometry(model, summary);
    }

    public static Model3DGroup NavmeshBounds(Navmesh navmesh, NavmeshSector? sector)
    {
        var mesh = new MeshBuilder();
        if (sector != null)
            mesh.EnclosingBox(sector.BoundsMin - navmesh.Origin, sector.BoundsMax - navmesh.Origin, Matrix4x4.Identity);
        else
            foreach (var bound in navmesh.Bounds)
                mesh.Sphere(bound.Center, bound.Radius, Matrix4x4.Identity);
        var model = new Model3DGroup();
        mesh.AddTo(model, Color.FromArgb(0x58, 0xF5, 0xC1, 0x52));
        model.Freeze();
        return model;
    }

    static bool AddNavmeshPolygon(MeshBuilder mesh, Vector3[] vertices)
    {
        // Reduce the perimeter to its dominant plane. Ear clipping keeps concave polygons intact.
        var normal = Vector3.Zero;
        for (int i = 1; i < vertices.Length - 1; i++)
            normal += Vector3.Cross(vertices[i] - vertices[0], vertices[i + 1] - vertices[0]);
        if (normal == Vector3.Zero || !float.IsFinite(normal.X) || !float.IsFinite(normal.Y) || !float.IsFinite(normal.Z))
            return false;

        var axis = Vector3.Abs(normal);
        Vector2[] plane = vertices.Select(p => axis.X >= axis.Y && axis.X >= axis.Z
            ? new Vector2(p.Y, p.Z)
            : axis.Y >= axis.Z ? new Vector2(p.Z, p.X) : new Vector2(p.X, p.Y)).ToArray();
        float signedArea = 0;
        for (int i = 1; i < plane.Length - 1; i++)
            signedArea += Cross(plane[0], plane[i], plane[i + 1]);
        float winding = MathF.Sign(signedArea);
        var remaining = Enumerable.Range(0, plane.Length).Where(i => plane[i] != plane[(i + 1) % plane.Length]).ToList();
        if (remaining.Count < 3 || winding == 0)
            return false;

        var faces = new List<(int A, int B, int C)>(remaining.Count - 2);
        while (remaining.Count > 3)
        {
            int ear = -1;
            for (int i = 0; i < remaining.Count; i++)
            {
                int a = remaining[(i + remaining.Count - 1) % remaining.Count];
                int b = remaining[i];
                int c = remaining[(i + 1) % remaining.Count];
                if (winding * Cross(plane[a], plane[b], plane[c]) <= 0 ||
                    remaining.Any(other => other != a && other != b && other != c &&
                        IsInside(plane[a], plane[b], plane[c], plane[other], winding)))
                    continue;
                faces.Add((a, b, c));
                ear = i;
                break;
            }

            if (ear < 0)
                return false;
            remaining.RemoveAt(ear);
        }
        faces.Add((remaining[0], remaining[1], remaining[2]));
        foreach (var (a, b, c) in faces)
            mesh.Triangle(vertices[a], vertices[b], vertices[c], Matrix4x4.Identity);
        return true;
    }

    static float Cross(Vector2 a, Vector2 b, Vector2 c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    static bool IsInside(Vector2 a, Vector2 b, Vector2 c, Vector2 p, float winding) =>
        winding * Cross(a, b, p) >= 0 && winding * Cross(b, c, p) >= 0 && winding * Cross(c, a, p) >= 0;

    sealed class MeshBuilder
    {
        const int Segments = 12;
        readonly Point3DCollection positions = [];
        readonly Int32Collection indices = [];

        static Point3D Point(Vector3 value, Matrix4x4 transform)
        {
            var p = Vector3.Transform(value, transform);
            return new Point3D(p.X, p.Y, p.Z);
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, Matrix4x4 transform)
        {
            int i = positions.Count;
            positions.Add(Point(a, transform));
            positions.Add(Point(b, transform));
            positions.Add(Point(c, transform));
            indices.Add(i);
            indices.Add(i + 1);
            indices.Add(i + 2);
        }

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Matrix4x4 transform)
        {
            Triangle(a, b, c, transform);
            Triangle(a, c, d, transform);
        }

        public void EnclosingBox(Vector3 min, Vector3 max, Matrix4x4 transform)
        {
            var half = (max - min) * 0.5f;
            Box((max + min) * 0.5f, Vector3.UnitX * half.X, Vector3.UnitY * half.Y, Vector3.UnitZ * half.Z, transform);
        }

        public void Box(Vector3 center, Vector3 x, Vector3 y, Vector3 z, Matrix4x4 transform)
        {
            var a = center - x - y - z;
            var b = center + x - y - z;
            var c = center + x + y - z;
            var d = center - x + y - z;
            var e = a + 2 * z;
            var f = b + 2 * z;
            var g = c + 2 * z;
            var h = d + 2 * z;
            Quad(d, c, b, a, transform);
            Quad(e, f, g, h, transform);
            Quad(a, b, f, e, transform);
            Quad(b, c, g, f, transform);
            Quad(c, d, h, g, transform);
            Quad(d, a, e, h, transform);
        }

        public void Sphere(Vector3 center, float radius, Matrix4x4 transform)
        {
            for (int row = 0; row < Segments / 2; row++)
                for (int column = 0; column < Segments; column++)
                    Quad(SpherePoint(row, column), SpherePoint(row, column + 1),
                        SpherePoint(row + 1, column + 1), SpherePoint(row + 1, column), transform);

            Vector3 SpherePoint(int row, int column)
            {
                float pitch = 2 * MathF.PI * row / Segments - MathF.PI / 2;
                float yaw = 2 * MathF.PI * column / Segments;
                return center + radius * new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw),
                    MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch));
            }
        }

        public void Cylinder(Vector3 a, Vector3 b, float radius, Matrix4x4 transform, bool caps, Vector3? axis = null)
        {
            if (a == b)
                return;
            var (x, y) = RingBasis(axis ?? Vector3.Normalize(b - a));
            for (int i = 0; i < Segments; i++)
            {
                var first = radius * RingPoint(x, y, i);
                var second = radius * RingPoint(x, y, i + 1);
                Quad(a + first, a + second, b + second, b + first, transform);
                if (caps)
                {
                    Triangle(a, a + second, a + first, transform);
                    Triangle(b, b + first, b + second, transform);
                }
            }
        }

        public void Disc(Vector3 axis, float radius, Matrix4x4 transform)
        {
            var (x, y) = RingBasis(axis);
            for (int i = 0; i < Segments; i++)
                Triangle(Vector3.Zero, radius * RingPoint(x, y, i), radius * RingPoint(x, y, i + 1), transform);
        }

        public void Capsule(Vector3 half, Vector3 axis, float radius, Matrix4x4 transform)
        {
            if (half == Vector3.Zero)
            {
                Sphere(Vector3.Zero, radius, transform);
                return;
            }

            var (x, y) = RingBasis(axis);
            Cylinder(-half, half, radius, transform, caps: false, axis);
            Hemisphere(-half, -MathF.PI / 2);
            Hemisphere(half, 0);

            void Hemisphere(Vector3 center, float start)
            {
                const int rings = Segments / 4;
                for (int row = 0; row < rings; row++)
                {
                    float lower = start + MathF.PI * row / (2 * rings);
                    float upper = start + MathF.PI * (row + 1) / (2 * rings);
                    for (int i = 0; i < Segments; i++)
                        Quad(Position(lower, i), Position(lower, i + 1), Position(upper, i + 1), Position(upper, i), transform);
                }

                Vector3 Position(float angle, int step) => center + radius *
                    (MathF.Cos(angle) * RingPoint(x, y, step) + MathF.Sin(angle) * axis);
            }
        }

        static (Vector3 X, Vector3 Y) RingBasis(Vector3 axis)
        {
            var x = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY));
            return (x, Vector3.Cross(axis, x));
        }

        static Vector3 RingPoint(Vector3 x, Vector3 y, int step)
        {
            float angle = 2 * MathF.PI * step / Segments;
            return MathF.Cos(angle) * x + MathF.Sin(angle) * y;
        }

        public GeometryModel3D? AddTo(Model3DGroup scene, Color color)
        {
            if (indices.Count == 0)
                return null;
            var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
            var material = new DiffuseMaterial(new SolidColorBrush(color));
            var shape = new GeometryModel3D(mesh, material) { BackMaterial = material };
            shape.Freeze();
            scene.Children.Add(shape);
            return shape;
        }
    }
}
