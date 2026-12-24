using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Reduces a vehicle part's triangles by edge collapse with quadric error metrics (Garland and Heckbert): the edge whose
/// removal moves the surface least goes first, onto one of its ends (so every vertex kept keeps its own normal and texture
/// coordinates). Vertices at one place are collapsed as one (a part's seams stay closed), a part's open edges are held by
/// planes across them, and a collapse that would turn a face over is not made. Merging vertices on a grid instead, as the
/// porter once did, crumpled a far body made 13 times smaller into spikes (AMG One, 2026-12-15).
/// </summary>
public static class Gta6MeshDecimator
{
    // Open edges count this much more than surfaces (a panel's outline stays).
    const double BoundaryWeight = 100;
    const float WeldCell = 1e-4f;

    sealed class Quadric
    {
        public double A, B, C, D, E, F, G, H, I, J; // the symmetric 4x4: aa ab ac ad bb bc bd cc cd dd

        public void AddPlane(Vector3 normal, float d, double weight)
        {
            double a = normal.X, b = normal.Y, c = normal.Z, w = weight;
            A += w * a * a; B += w * a * b; C += w * a * c; D += w * a * d;
            E += w * b * b; F += w * b * c; G += w * b * d;
            H += w * c * c; I += w * c * d; J += w * (double)d * d;
        }

        public void Add(Quadric q)
        {
            A += q.A; B += q.B; C += q.C; D += q.D; E += q.E; F += q.F; G += q.G; H += q.H; I += q.I; J += q.J;
        }

        public double Error(Vector3 p, Quadric other)
        {
            double x = p.X, y = p.Y, z = p.Z;
            double a = A + other.A, b = B + other.B, c = C + other.C, d = D + other.D, e = E + other.E, f = F + other.F,
                g = G + other.G, h = H + other.H, i = I + other.I, j = J + other.J;
            return a * x * x + 2 * b * x * y + 2 * c * x * z + 2 * d * x + e * y * y + 2 * f * y * z + 2 * g * y + h * z * z + 2 * i * z + j;
        }
    }

    /// <summary>
    /// The part with at most about <paramref name="target"/> triangles (fewer collapses when the shape won't allow them).
    /// With <paramref name="keepSeams"/>, a place where the part's texture layout is cut (its vertices there have texture
    /// coordinates of more than one island) is never collapsed away, and a corner moved onto such a place takes the vertex
    /// of its own island there: a moved corner otherwise takes the place's first vertex, whatever its island, and a livery's
    /// faces then stretched across the decal map's other islands (white zig-zags over the police Mustang's black flanks at
    /// buffalo6_mid's coarser level, 2026-12-16). A face whose three corners share one texture coordinate (a flat colour's
    /// swatch in the colour map) cuts no layout: its places collapse freely and it keeps its own coordinate wherever its
    /// corners go. Counted as seams, the swatches (a face each, of its own shade) held kim4's cabin trim at a third of the
    /// reduction asked; left to take the place's first vertex, a third of its _hi trim faces stretched across the swatch
    /// strip, dark to light, and drew as grey, white and black shards (2026-12-20).
    /// </summary>
    public static Gta6VehiclePart Decimate(Gta6VehiclePart part, int target, bool keepSeams = false)
    {
        int faceCount = part.Indices.Length / 3;
        if (faceCount <= target || faceCount == 0)
            return part;

        // Vertices at one place, as one.
        var weld = new Dictionary<(int, int, int), int>();
        var welded = new int[part.Positions.Length];
        var positions = new List<Vector3>();
        var representative = new List<int>();
        for (int v = 0; v < part.Positions.Length; v++)
        {
            var p = part.Positions[v] / WeldCell;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (!weld.TryGetValue(key, out int w))
            {
                weld[key] = w = positions.Count;
                positions.Add(part.Positions[v]);
                representative.Add(v);
            }
            welded[v] = w;
        }
        int count = positions.Count;
        // (keepSeams: the swatch faces, the places where the layout is cut, and each face corner's own vertex. A place where
        // swatches meet an island is a seam too: an island's corner moved there would find no vertex of its island.)
        var seam = new bool[count];
        int[]? cornerVertex = null;
        bool[]? swatch = null;
        if (keepSeams)
        {
            swatch = new bool[faceCount];
            var first = new int[count];
            var onSwatch = new bool[count];
            var onIsland = new bool[count];
            Array.Fill(first, -1);
            for (int f = 0; f < faceCount; f++)
            {
                var uv = part.TexCoords[part.Indices[f * 3]];
                swatch[f] = Vector2.DistanceSquared(uv, part.TexCoords[part.Indices[f * 3 + 1]]) <= 1e-10f
                    && Vector2.DistanceSquared(uv, part.TexCoords[part.Indices[f * 3 + 2]]) <= 1e-10f;
                for (int k = 0; k < 3; k++)
                {
                    int v = part.Indices[f * 3 + k], w = welded[v];
                    if (swatch[f])
                    {
                        onSwatch[w] = true;
                        continue;
                    }
                    onIsland[w] = true;
                    if (first[w] < 0)
                        first[w] = v;
                    else if (Vector2.DistanceSquared(part.TexCoords[first[w]], part.TexCoords[v]) > 1e-10f)
                        seam[w] = true;
                }
            }
            for (int w = 0; w < count; w++)
                seam[w] |= onSwatch[w] && onIsland[w];
            cornerVertex = (int[])part.Indices.Clone();
        }
        var faces = new int[faceCount * 3];          // welded corners
        var alive = new bool[faceCount];
        var adjacent = new List<int>[count];
        for (int w = 0; w < count; w++)
            adjacent[w] = [];
        int live = 0;
        for (int f = 0; f < faceCount; f++)
        {
            int a = welded[part.Indices[f * 3]], b = welded[part.Indices[f * 3 + 1]], c = welded[part.Indices[f * 3 + 2]];
            faces[f * 3] = a;
            faces[f * 3 + 1] = b;
            faces[f * 3 + 2] = c;
            if (a == b || b == c || a == c)
                continue;
            alive[f] = true;
            live++;
            adjacent[a].Add(f);
            adjacent[b].Add(f);
            adjacent[c].Add(f);
        }

        // Each vertex's quadric: its faces' planes (by area), and planes across its open edges.
        var quadrics = new Quadric[count];
        for (int w = 0; w < count; w++)
            quadrics[w] = new Quadric();
        var edgeFaces = new Dictionary<(int, int), int>();
        for (int f = 0; f < faceCount; f++)
        {
            if (!alive[f])
                continue;
            var (normal, area) = Plane(positions, faces, f);
            if (area <= 0)
                continue;
            float d = -Vector3.Dot(normal, positions[faces[f * 3]]);
            for (int k = 0; k < 3; k++)
            {
                quadrics[faces[f * 3 + k]].AddPlane(normal, d, area);
                int u = faces[f * 3 + k], v = faces[f * 3 + (k + 1) % 3];
                var edge = (Math.Min(u, v), Math.Max(u, v));
                edgeFaces[edge] = edgeFaces.GetValueOrDefault(edge) + 1;
            }
        }
        for (int f = 0; f < faceCount; f++)
        {
            if (!alive[f])
                continue;
            var (normal, area) = Plane(positions, faces, f);
            // A face of no area (three corners in a line) counted no edges above: it has no plane to bound. Without the 5 mm
            // grid weld before the decimator, such faces reach it (sierra25's _mid failed on one, 2026-12-15).
            if (area <= 0)
                continue;
            for (int k = 0; k < 3; k++)
            {
                int u = faces[f * 3 + k], v = faces[f * 3 + (k + 1) % 3];
                if (edgeFaces.GetValueOrDefault((Math.Min(u, v), Math.Max(u, v))) != 1)
                    continue;
                var along = positions[v] - positions[u];
                float length = along.Length();
                if (length <= 0)
                    continue;
                var across = Vector3.Cross(along / length, normal);
                if (across.LengthSquared() < 1e-12f)
                    continue;
                across = Vector3.Normalize(across);
                float d = -Vector3.Dot(across, positions[u]);
                quadrics[u].AddPlane(across, d, BoundaryWeight * length * length);
                quadrics[v].AddPlane(across, d, BoundaryWeight * length * length);
            }
        }

        // Candidate collapses, cheapest first; a stale entry (its ends changed since) is skipped.
        var version = new int[count];
        var removed = new bool[count];
        var queue = new PriorityQueue<(int From, int To, int FromVersion, int ToVersion), double>();
        void Consider(int u, int v)
        {
            double toV = quadrics[u].Error(positions[v], quadrics[v]), toU = quadrics[u].Error(positions[u], quadrics[v]);
            if (toV <= toU)
                queue.Enqueue((u, v, version[u], version[v]), toV);
            else
                queue.Enqueue((v, u, version[v], version[u]), toU);
        }
        foreach (var (u, v) in edgeFaces.Keys)
            Consider(u, v);

        var neighbours = new HashSet<int>();
        while (live > target && queue.TryDequeue(out var candidate, out _))
        {
            var (from, to, fromVersion, toVersion) = candidate;
            if (removed[from] || removed[to] || version[from] != fromVersion || version[to] != toVersion)
                continue;
            // (keepSeams: never a seam away; the vertex the moved corners take at `to`, that of a face on the edge.)
            int toVertex = -1;
            if (cornerVertex != null)
            {
                if (seam[from])
                    continue;
                foreach (int f in adjacent[from])
                    if (alive[f] && HasCorner(faces, f, to))
                        for (int k = 0; k < 3; k++)
                            if (faces[f * 3 + k] == to)
                                toVertex = cornerVertex[f * 3 + k];
                if (toVertex < 0)
                    continue;
            }
            // The faces that stay (not on the edge) must not turn over or fold flat.
            bool flips = false;
            foreach (int f in adjacent[from])
            {
                if (!alive[f] || HasCorner(faces, f, to))
                    continue;
                var (before, _) = Plane(positions, faces, f);
                var moved = Corners(positions, faces, f, from, positions[to]);
                var after = Vector3.Cross(moved.B - moved.A, moved.C - moved.A);
                if (after.LengthSquared() < 1e-14f || Vector3.Dot(Vector3.Normalize(after), before) < 0.2f)
                {
                    flips = true;
                    break;
                }
            }
            if (flips)
                continue;
            foreach (int f in adjacent[from])
            {
                if (!alive[f])
                    continue;
                if (HasCorner(faces, f, to))
                {
                    alive[f] = false;
                    live--;
                    continue;
                }
                for (int k = 0; k < 3; k++)
                    if (faces[f * 3 + k] == from)
                    {
                        faces[f * 3 + k] = to;
                        if (cornerVertex != null)
                            cornerVertex[f * 3 + k] = toVertex;
                    }
                adjacent[to].Add(f);
            }
            adjacent[from].Clear();
            removed[from] = true;
            quadrics[to].Add(quadrics[from]);
            version[to]++;
            adjacent[to].RemoveAll(f => !alive[f]);
            neighbours.Clear();
            foreach (int f in adjacent[to])
                for (int k = 0; k < 3; k++)
                    if (faces[f * 3 + k] != to)
                        neighbours.Add(faces[f * 3 + k]);
            foreach (int n in neighbours)
                Consider(to, n);
        }

        // The faces left, on the part's own vertices: a corner whose place survived keeps its vertex (its normal and texture
        // coordinates), one moved onto another place takes that place's first vertex, or the one whose normal suits its face
        // (see Facing). A swatch face's corners take its own coordinate (a vertex of their place split off for it where
        // another swatch's face has the place's vertex).
        var atPlace = new List<int>?[count];
        for (int v = 0; v < welded.Length; v++)
            (atPlace[welded[v]] ??= []).Add(v);
        var map = new Dictionary<(int Vertex, Vector2 Uv, Vector3 Normal), int>();
        var order = new List<(int Vertex, Vector2 Uv, Vector3 Normal)>();
        var indices = new List<int>();
        for (int f = 0; f < faceCount; f++)
        {
            if (!alive[f])
                continue;
            var (facing, _) = Plane(positions, faces, f);
            for (int k = 0; k < 3; k++)
            {
                int original = part.Indices[f * 3 + k];
                int vertex = cornerVertex != null ? cornerVertex[f * 3 + k]
                    : welded[original] == faces[f * 3 + k] ? original : representative[faces[f * 3 + k]];
                var normal = part.Normals[vertex];
                if (vertex != original)
                    (vertex, normal) = Facing(part, atPlace[faces[f * 3 + k]]!, vertex, original, facing, cornerVertex != null && !swatch![f]);
                var corner = (vertex, swatch?[f] == true ? part.TexCoords[original] : part.TexCoords[vertex], normal);
                if (!map.TryGetValue(corner, out int n))
                {
                    map[corner] = n = order.Count;
                    order.Add(corner);
                }
                indices.Add(n);
            }
        }
        return part with
        {
            Positions = [.. order.Select(c => part.Positions[c.Vertex])],
            Normals = [.. order.Select(c => c.Normal)],
            TexCoords = [.. order.Select(c => c.Uv)],
            Indices = [.. indices],
        };
    }

    // The vertex a moved corner takes at its new place, and its normal. The place's vertices belong to every face that met
    // there: on a thin part's front and back sheets (one on the other), or across a sharp edge, the first one's normal can
    // point away from the face, which is then lit from the wrong side (18.2 of the 422 m2 of c2bus's far body, 2.3 m2 so;
    // files only, 2026-12-22). Such a corner takes the place's vertex that suits the face best (with keepUv, of the same
    // texture coordinate), or keeps its own normal.
    static (int Vertex, Vector3 Normal) Facing(Gta6VehiclePart part, List<int> place, int vertex, int original, Vector3 facing, bool keepUv)
    {
        const float Suits = 0.2f;
        var normal = part.Normals[vertex];
        if (facing == Vector3.Zero || Vector3.Dot(normal, facing) >= Suits)
            return (vertex, normal);
        int best = vertex;
        foreach (int v in place)
            if ((!keepUv || Vector2.DistanceSquared(part.TexCoords[v], part.TexCoords[vertex]) <= 1e-10f)
                && Vector3.Dot(part.Normals[v], facing) > Vector3.Dot(part.Normals[best], facing))
                best = v;
        return Vector3.Dot(part.Normals[best], facing) >= Suits ? (best, part.Normals[best]) : (vertex, part.Normals[original]);
    }

    static bool HasCorner(int[] faces, int f, int w) => faces[f * 3] == w || faces[f * 3 + 1] == w || faces[f * 3 + 2] == w;

    static (Vector3 Normal, float Area) Plane(List<Vector3> positions, int[] faces, int f)
    {
        var n = Vector3.Cross(positions[faces[f * 3 + 1]] - positions[faces[f * 3]], positions[faces[f * 3 + 2]] - positions[faces[f * 3]]);
        float length = n.Length();
        return length > 0 ? (n / length, length / 2) : (Vector3.Zero, 0);
    }

    static (Vector3 A, Vector3 B, Vector3 C) Corners(List<Vector3> positions, int[] faces, int f, int replaced, Vector3 with)
    {
        Vector3 At(int k) => faces[f * 3 + k] == replaced ? with : positions[faces[f * 3 + k]];
        return (At(0), At(1), At(2));
    }
}
