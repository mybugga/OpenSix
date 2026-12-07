using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A triangle mesh for closest-point queries: its triangles bucketed in a uniform grid, searched ring by ring outwards from
/// the query point's cell until no nearer triangle can be left.
/// </summary>
public sealed class Gta6TriangleSurface
{
    readonly Vector3[] vertices;
    readonly int[] triangles;
    readonly float cell;
    readonly Dictionary<(int, int, int), List<int>> cells = [];
    readonly int[] stamp;
    int query;

    public IReadOnlyList<Vector3> Vertices => vertices;
    public IReadOnlyList<int> Triangles => triangles;

    public Gta6TriangleSurface(Vector3[] vertices, int[] triangles, float cell = 0.008f)
    {
        this.vertices = vertices;
        this.triangles = triangles;
        this.cell = cell;
        stamp = new int[triangles.Length / 3];
        for (int t = 0; t < triangles.Length / 3; t++)
        {
            Vector3 a = vertices[triangles[3 * t]], b = vertices[triangles[3 * t + 1]], c = vertices[triangles[3 * t + 2]];
            var low = Cell(Vector3.Min(a, Vector3.Min(b, c)));
            var high = Cell(Vector3.Max(a, Vector3.Max(b, c)));
            for (int x = low.X; x <= high.X; x++)
                for (int y = low.Y; y <= high.Y; y++)
                    for (int z = low.Z; z <= high.Z; z++)
                    {
                        if (!cells.TryGetValue((x, y, z), out var list))
                            cells[(x, y, z)] = list = [];
                        list.Add(t);
                    }
        }
    }

    (int X, int Y, int Z) Cell(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

    /// <summary>The unit normal of a triangle (its winding's).</summary>
    public Vector3 Normal(int triangle)
    {
        Vector3 a = vertices[triangles[3 * triangle]], b = vertices[triangles[3 * triangle + 1]], c = vertices[triangles[3 * triangle + 2]];
        var n = Vector3.Cross(b - a, c - a);
        return n.LengthSquared() > 1e-24f ? Vector3.Normalize(n) : Vector3.UnitZ;
    }

    /// <summary>Barycentric weights of a point on a triangle.</summary>
    public Vector3 Barycentric(int triangle, Vector3 p)
    {
        Vector3 a = vertices[triangles[3 * triangle]], b = vertices[triangles[3 * triangle + 1]], c = vertices[triangles[3 * triangle + 2]];
        Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
        float d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
        float denominator = d00 * d11 - d01 * d01;
        if (MathF.Abs(denominator) < 1e-20f)
            return new Vector3(1, 0, 0);
        float v = (d11 * d20 - d01 * d21) / denominator, w = (d00 * d21 - d01 * d20) / denominator;
        return new Vector3(1 - v - w, v, w);
    }

    /// <summary>The triangle's three vertex indices.</summary>
    public (int A, int B, int C) Corners(int triangle) => (triangles[3 * triangle], triangles[3 * triangle + 1], triangles[3 * triangle + 2]);

    /// <summary>The closest point of the surface within <paramref name="maxDistance"/>, its triangle and distance; false when none is that near.</summary>
    public bool Closest(Vector3 p, float maxDistance, out Vector3 closest, out int triangle, out float distance)
    {
        closest = default;
        triangle = -1;
        distance = float.MaxValue;
        float best = maxDistance * maxDistance;
        var center = Cell(p);
        int rings = (int)MathF.Ceiling(maxDistance / cell);
        query++;
        for (int ring = 0; ring <= rings; ring++)
        {
            for (int x = center.X - ring; x <= center.X + ring; x++)
                for (int y = center.Y - ring; y <= center.Y + ring; y++)
                    for (int z = center.Z - ring; z <= center.Z + ring; z++)
                    {
                        if (Math.Max(Math.Abs(x - center.X), Math.Max(Math.Abs(y - center.Y), Math.Abs(z - center.Z))) != ring)
                            continue;
                        if (!cells.TryGetValue((x, y, z), out var list))
                            continue;
                        foreach (int t in list)
                        {
                            if (stamp[t] == query)
                                continue;
                            stamp[t] = query;
                            var q = ClosestOnTriangle(p, vertices[triangles[3 * t]], vertices[triangles[3 * t + 1]], vertices[triangles[3 * t + 2]]);
                            float d = Vector3.DistanceSquared(p, q);
                            if (d <= best)
                            {
                                best = d;
                                closest = q;
                                triangle = t;
                            }
                        }
                    }
            // Every cell nearer than the next ring has been searched.
            if (triangle >= 0 && MathF.Sqrt(best) <= ring * cell)
                break;
        }
        if (triangle < 0)
            return false;
        distance = MathF.Sqrt(best);
        return true;
    }

    // Ericson, Real-Time Collision Detection 5.1.5.
    static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return a;
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float denominator = 1 / (va + vb + vc);
        return a + ab * (vb * denominator) + ac * (vc * denominator);
    }
}
