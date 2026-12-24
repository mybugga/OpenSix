using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The convex hull of a set of points, for the bounds a moving object rests on (type 4, see <see cref="Gta6ObjectCollision"/>), with
/// the values the game keeps with one: volume, centre of gravity, inertia and the corners moved in by its margin.
/// </summary>
sealed class Gta6ConvexHull
{
    // Points this near the hull (a part of its size) are left out, and further ones while it has more corners than the game's largest.
    const float Nearness = 0.002f;
    const int MostCorners = 256;

    // How far beyond a face a point sees it, a part of the hull's size.
    const double Sight = 1e-9;

    /// <summary>(A mesh's thin triangles need more than floats: with those some hulls came out torn.)</summary>
    readonly record struct Point(double X, double Y, double Z)
    {
        public Point(Vector3 point) : this(point.X, point.Y, point.Z) { }
        public double Length => Math.Sqrt(Dot(this));
        public Point Direction => new(X / Length, Y / Length, Z / Length);
        public double Dot(Point other) => X * other.X + Y * other.Y + Z * other.Z;
        public Point Cross(Point other) => new(Y * other.Z - Z * other.Y, Z * other.X - X * other.Z, X * other.Y - Y * other.X);
        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    }

    readonly record struct Face(int A, int B, int C, Point Normal, double Offset)
    {
        public double Beyond(Point point) => Normal.Dot(point) - Offset;
    }

    public IReadOnlyList<Vector3> Corners { get; }
    /// <summary>Counterclockwise from outside.</summary>
    public List<(int A, int B, int C)> Triangles { get; }
    public float Volume { get; }
    public Vector3 Centre { get; }
    /// <summary>About the centre of gravity, per unit mass.</summary>
    public Vector3 Inertia { get; }
    readonly List<Vector3> normals;

    Gta6ConvexHull(IReadOnlyList<Vector3> corners, List<(int A, int B, int C)> triangles)
    {
        (Corners, Triangles) = (corners, triangles);
        normals = [.. triangles.Select(t => Vector3.Normalize(Vector3.Cross(corners[t.B] - corners[t.A], corners[t.C] - corners[t.A])))];
        // By the tetrahedra between a corner and the triangles.
        var from = corners[0];
        var (middle, squares) = (Vector3.Zero, Vector3.Zero);
        foreach (var (a, b, c) in triangles)
        {
            var (x, y, z) = (corners[a] - from, corners[b] - from, corners[c] - from);
            float volume = Vector3.Dot(x, Vector3.Cross(y, z)) / 6;
            var sum = x + y + z;
            Volume += volume;
            middle += sum * (volume / 4);
            squares += (x * x + y * y + z * z + sum * sum) * (volume / 20);
        }
        middle /= Volume;
        squares = squares / Volume - middle * middle;
        Centre = from + middle;
        Inertia = new Vector3(squares.Y + squares.Z, squares.X + squares.Z, squares.X + squares.Y);
    }

    /// <summary>The hull of <paramref name="points"/>; null when they lie in a plane, or nearly.</summary>
    public static Gta6ConvexHull? Of(IEnumerable<Vector3> points, float leastThickness)
    {
        var all = points.Distinct().ToArray();
        if (all.Length < 4)
            return null;
        var exact = all.Select(point => new Point(point)).ToArray();
        float size = Vector3.Distance(all.Aggregate(Vector3.Min), all.Aggregate(Vector3.Max));
        for (float near = size * Nearness; near < size / 4; near *= 2)
        {
            if (Grow(exact, near, size * Sight, leastThickness) is not { } faces)
                return null;
            var used = faces.SelectMany(face => new[] { face.A, face.B, face.C }).Distinct().ToList();
            // (A closed hull of triangles has four less than twice as many as corners.)
            if (used.Count > MostCorners || faces.Count != 2 * used.Count - 4)
                continue;
            var index = used.Select((point, i) => (point, i)).ToDictionary(pair => pair.point, pair => pair.i);
            return new Gta6ConvexHull([.. used.Select(point => all[point])], [.. faces.Select(face => (index[face.A], index[face.B], index[face.C]))]);
        }
        return null;
    }

    // From a tetrahedron on, the point furthest outside replaces the faces it sees by ones between it and their rim.
    static List<Face>? Grow(Point[] points, double near, double sight, double leastThickness)
    {
        int Furthest(Func<Point, double> distance) => Enumerable.Range(0, points.Length).MaxBy(i => distance(points[i]));
        int a = Furthest(point => -point.X), b = Furthest(point => (point - points[a]).Length);
        var along = (points[b] - points[a]).Direction;
        int c = Furthest(point => (point - points[a]).Cross(along).Length);
        if ((points[c] - points[a]).Cross(along).Length < leastThickness)
            return null;
        var across = (points[b] - points[a]).Cross(points[c] - points[a]).Direction;
        int d = Furthest(point => Math.Abs((point - points[a]).Dot(across)));
        double height = (points[d] - points[a]).Dot(across);
        if (Math.Abs(height) < leastThickness)
            return null;
        if (height > 0)
            (b, c) = (c, b);
        List<Face> faces = [Plane(points, a, b, c), Plane(points, a, d, b), Plane(points, b, d, c), Plane(points, c, d, a)];
        // (What is once inside stays inside.)
        var outside = Enumerable.Range(0, points.Length).ToList();
        while (true)
        {
            var beyond = outside.Select(i => (Point: i, Most: faces.Max(face => face.Beyond(points[i])))).Where(point => point.Most > near).ToList();
            if (beyond.Count == 0)
                return faces;
            int next = beyond.MaxBy(point => point.Most).Point;
            outside = [.. beyond.Select(point => point.Point)];
            var seen = faces.Where(face => face.Beyond(points[next]) > sight).ToHashSet();
            var edges = seen.SelectMany(face => new[] { (face.A, face.B), (face.B, face.C), (face.C, face.A) }).ToHashSet();
            faces.RemoveAll(seen.Contains);
            faces.AddRange(edges.Where(edge => !edges.Contains((edge.Item2, edge.Item1))).Select(edge => Plane(points, edge.Item1, edge.Item2, next)));
        }
    }

    static Face Plane(Point[] points, int a, int b, int c)
    {
        var normal = (points[b] - points[a]).Cross(points[c] - points[a]).Direction;
        return new Face(a, b, c, normal, normal.Dot(points[a]));
    }

    /// <summary>How far the furthest of <paramref name="points"/> lies beyond a side.</summary>
    public float Beyond(IEnumerable<Vector3> points) =>
        points.Max(point => Triangles.Select((triangle, t) => Vector3.Dot(normals[t], point - Corners[triangle.A])).Max());

    /// <summary>The corners with every side moved in by <paramref name="margin"/>; null when that leaves nothing of the hull.</summary>
    public Vector3[]? Shrink(float margin)
    {
        var shrunk = new Vector3[Corners.Count];
        for (int corner = 0; corner < shrunk.Length; corner++)
        {
            // The point the corner's sides meet in once moved, or comes nearest to it for more than three.
            var sum = Vector3.Zero;
            var squares = Matrix4x4.Identity * 1e-3f;
            squares.M44 = 1;
            for (int t = 0; t < normals.Count; t++)
                if (Triangles[t].A == corner || Triangles[t].B == corner || Triangles[t].C == corner)
                {
                    var n = normals[t];
                    sum += n;
                    squares += new Matrix4x4(n.X * n.X, n.X * n.Y, n.X * n.Z, 0, n.Y * n.X, n.Y * n.Y, n.Y * n.Z, 0, n.Z * n.X, n.Z * n.Y, n.Z * n.Z, 0, 0, 0, 0, 0);
                }
            Matrix4x4.Invert(squares, out var inverse);
            shrunk[corner] = Corners[corner] - margin * Vector3.TransformNormal(sum, inverse);
        }
        bool inside = Triangles.Select((triangle, t) => shrunk.All(point => Vector3.Dot(normals[t], Corners[triangle.A] - point) > margin / 2)).All(ok => ok);
        return inside ? shrunk : null;
    }
}
