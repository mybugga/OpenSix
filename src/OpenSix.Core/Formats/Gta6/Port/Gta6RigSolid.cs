using System.Numerics;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// A model as a block of small cubes, solid where its surface is and everywhere inside it, in the auto-rigger's "shares"
/// (<see cref="Gta6AutoRig"/>): the model 1 tall. Distances are measured through the body, so a hand held against a hip is
/// far from it. Ported from VicePeds' importer (src/rig.js, MIT, (c) 2026 FrosttysBots).
/// </summary>
internal sealed class Gta6RigSolid
{
    public readonly float H;
    public Vector3 Origin;
    public readonly int Nx, Ny, Nz;
    public readonly int[] Step;
    /// <summary>Each grid cell's solid cube, or -1.</summary>
    public readonly int[] Id;
    /// <summary>Each solid cube's grid cell.</summary>
    public readonly int[] Cell;
    public readonly int Count;
    /// <summary>The 26 cubes around one (grid offset) and how far each is, in tenths of a cube.</summary>
    public readonly (int Offset, int Cost)[] Around;

    /// <param name="soup">Each mesh's vertices (x, y, z in shares) and triangles (vertex indices, three a triangle).</param>
    public Gta6RigSolid(IReadOnlyList<(float[] Positions, int[] Triangles)> soup)
    {
        var lo = new Vector3(float.PositiveInfinity);
        var hi = new Vector3(float.NegativeInfinity);
        foreach (var (pos, _) in soup)
            for (int i = 0; i + 2 < pos.Length; i += 3)
            {
                var v = new Vector3(pos[i], pos[i + 1], pos[i + 2]);
                lo = Vector3.Min(lo, v);
                hi = Vector3.Max(hi, v);
            }
        var size = hi - lo;
        float h = 1 / 190f;
        double Cells(float c) => (size.X / c + 5.0) * (size.Y / c + 5.0) * (size.Z / c + 5.0);
        while (Cells(h) > 9e6)   // wide wings, long capes
            h *= 1.1f;
        H = h;
        Origin = lo - new Vector3(2 * h);
        Nx = (int)MathF.Ceiling(size.X / h) + 5;
        Ny = (int)MathF.Ceiling(size.Y / h) + 5;
        Nz = (int)MathF.Ceiling(size.Z / h) + 5;
        Step = [1, Nx, Nx * Ny];
        int total = Nx * Ny * Nz;
        var grid = new byte[total];   // 1 surface, 2 inside, 3 outside
        Surface(soup, grid);
        Fill(grid);
        Id = new int[total];
        Array.Fill(Id, -1);
        int count = 0;
        for (int i = 0; i < total; i++)
            if (grid[i] is 1 or 2)
                Id[i] = count++;
        Cell = new int[count];
        for (int i = 0; i < total; i++)
            if (Id[i] >= 0)
                Cell[Id[i]] = i;
        Count = count;
        var around = new List<(int, int)>();
        int[] costs = [0, 10, 14, 17];
        for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++)
                {
                    int k = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
                    if (k > 0)
                        around.Add((x + y * Nx + z * Nx * Ny, costs[k]));
                }
        Around = [.. around];
    }

    void Surface(IReadOnlyList<(float[] Positions, int[] Triangles)> soup, byte[] grid)
    {
        float h = H;
        var o = Origin;
        foreach (var (pos, index) in soup)
            for (int t = 0; t + 2 < index.Length; t += 3)
            {
                int a = index[t] * 3, b = index[t + 1] * 3, c = index[t + 2] * 3;
                float ax = pos[a], ay = pos[a + 1], az = pos[a + 2];
                float ux = pos[b] - ax, uy = pos[b + 1] - ay, uz = pos[b + 2] - az;
                float wx = pos[c] - ax, wy = pos[c + 1] - ay, wz = pos[c + 2] - az;
                float longest = MathF.Max(MathF.Sqrt(ux * ux + uy * uy + uz * uz), MathF.Max(MathF.Sqrt(wx * wx + wy * wy + wz * wz),
                    MathF.Sqrt((ux - wx) * (ux - wx) + (uy - wy) * (uy - wy) + (uz - wz) * (uz - wz))));
                int n = Math.Max(1, (int)MathF.Ceiling(longest / (h * 0.6f)));
                for (int i = 0; i <= n; i++)
                    for (int j = 0; i + j <= n; j++)
                    {
                        float s = (float)i / n, r = (float)j / n;
                        int x = (int)MathF.Floor((ax + s * ux + r * wx - o.X) / h);
                        int y = (int)MathF.Floor((ay + s * uy + r * wy - o.Y) / h);
                        int z = (int)MathF.Floor((az + s * uz + r * wz - o.Z) / h);
                        grid[x + Nx * (y + Ny * z)] = 1;
                    }
            }
    }

    // Inside is what can't be reached from outside. Most models have holes (an open collar, hollow sleeves), so a cube that
    // has the surface on at least five of its six sides is inside as well.
    void Fill(byte[] grid)
    {
        int[] n = [Nx, Ny, Nz];
        int total = grid.Length;
        var votes = new byte[total];
        for (int axis = 0; axis < 3; axis++)
        {
            int d = Step[axis], len = n[axis];
            int u = axis == 0 ? 1 : 0, w = axis == 2 ? 1 : 2;
            for (int a = 0; a < n[u]; a++)
                for (int b = 0; b < n[w]; b++)
                {
                    int start = a * Step[u] + b * Step[w];
                    for (int i = 0, hit = 0; i < len; i++)
                        if (grid[start + i * d] == 1)
                            hit = 1;
                        else
                            votes[start + i * d] += (byte)hit;
                    for (int i = len - 1, hit = 0; i >= 0; i--)
                        if (grid[start + i * d] == 1)
                            hit = 1;
                        else
                            votes[start + i * d] += (byte)hit;
                }
        }
        var stack = new int[total];
        int top = 0;
        stack[top++] = 0;
        grid[0] = 3;
        while (top > 0)
        {
            int i = stack[--top];
            int x = i % Nx, y = i / Nx % Ny, z = i / (Nx * Ny);
            void Go(int j)
            {
                if (grid[j] == 0)
                {
                    grid[j] = 3;
                    stack[top++] = j;
                }
            }
            if (x > 0) Go(i - 1);
            if (x < Nx - 1) Go(i + 1);
            if (y > 0) Go(i - Nx);
            if (y < Ny - 1) Go(i + Nx);
            if (z > 0) Go(i - Nx * Ny);
            if (z < Nz - 1) Go(i + Nx * Ny);
        }
        for (int i = 0; i < total; i++)
            if (grid[i] == 0 || (grid[i] == 3 && votes[i] >= 5))
                grid[i] = 2;
    }

    public void Shift(float x) => Origin.X += x;

    /// <summary>The middle of solid cube <paramref name="id"/>.</summary>
    public Vector3 Place(int id)
    {
        int i = Cell[id];
        return new Vector3(i % Nx + 0.5f, i / Nx % Ny + 0.5f, i / (Nx * Ny) + 0.5f) * H + Origin;
    }

    /// <summary>The solid cube at a point, or -1.</summary>
    public int At(float x, float y, float z)
    {
        int i = (int)MathF.Floor((x - Origin.X) / H), j = (int)MathF.Floor((y - Origin.Y) / H), k = (int)MathF.Floor((z - Origin.Z) / H);
        return i < 0 || j < 0 || k < 0 || i >= Nx || j >= Ny || k >= Nz ? -1 : Id[i + Nx * (j + Ny * k)];
    }

    public int At(Vector3 p) => At(p.X, p.Y, p.Z);

    /// <summary>The solid cube nearest to <paramref name="p"/>, within <paramref name="far"/>; -1 when there is none.</summary>
    public int Nearest(Vector3 p, float far = 0.2f)
    {
        int here = At(p);
        if (here >= 0)
            return here;
        int best = -1;
        float bestD = far * far;
        for (int r = 1; r * H <= far; r++)
        {
            if (best >= 0 && (r - 1) * H > MathF.Sqrt(bestD))
                break;
            for (int a = -r; a <= r; a++)
                for (int b = -r; b <= r; b++)
                    for (int c = -r; c <= r; c += Math.Max(Math.Abs(a), Math.Abs(b)) == r ? 1 : 2 * r)
                    {
                        int id = At(p.X + a * H, p.Y + b * H, p.Z + c * H);
                        float d = (a * a + b * b + c * c) * H * H;
                        if (id >= 0 && d < bestD)
                            (best, bestD) = (id, d);
                    }
        }
        return best;
    }

    /// <summary>The middle of the body from side to side, at chest height (not of the box: something in one hand moves that).</summary>
    public float MiddleX()
    {
        var xs = new List<float>();
        for (int k = 0; k < Count; k++)
        {
            var p = Place(k);
            if (p.Y > 0.5f && p.Y < 0.8f)
                xs.Add(p.X);
        }
        if (xs.Count == 0)
            return 0;
        xs.Sort();
        return xs[xs.Count >> 1];
    }

    /// <summary>How far every cube is from <paramref name="seeds"/> going through the body, in shares; infinity where it can't be reached.</summary>
    public float[] Distances(IEnumerable<Vector3> seeds, float most = 1e9f)
    {
        var dist = new int[Count];
        Array.Fill(dist, int.MaxValue);
        float unit = H / 10;
        var buckets = new List<List<int>?>();
        void Put(int k, int d)
        {
            if (d >= dist[k] || d * unit > most)
                return;
            dist[k] = d;
            while (buckets.Count <= d)
                buckets.Add(null);
            (buckets[d] ??= []).Add(k);
        }
        foreach (var p in seeds)
        {
            int k = Nearest(p);
            if (k >= 0)
                Put(k, (int)MathF.Round(MathF.Max(0, Vector3.Distance(Place(k), p) - H) / unit));
        }
        for (int d = 0; d < buckets.Count; d++)
        {
            var list = buckets[d];
            if (list == null)
                continue;
            foreach (int k in list)
            {
                if (dist[k] != d)
                    continue;
                foreach (var (offset, cost) in Around)
                {
                    int j = Id[Cell[k] + offset];
                    if (j >= 0)
                        Put(j, d + cost);
                }
            }
            buckets[d] = null;
        }
        var result = new float[Count];
        for (int k = 0; k < Count; k++)
            result[k] = dist[k] == int.MaxValue ? float.PositiveInfinity : dist[k] * unit;
        return result;
    }

    /// <summary>The middle of the body from front to back at (x, y), or of the body nearest to there; <paramref name="near"/> picks the layer when there are more.</summary>
    public float Depth(float x, float y, float near = 0)
    {
        float? Column(int i, int j)
        {
            if (i < 0 || j < 0 || i >= Nx || j >= Ny)
                return null;
            float? best = null;
            float bestOff = 0;
            int from = -1;
            for (int k = 0; k <= Nz; k++)
            {
                bool solid = k < Nz && Id[i + Nx * (j + Ny * k)] >= 0;
                if (solid && from < 0)
                    from = k;
                if (!solid && from >= 0)
                {
                    float z = (from + k) / 2f * H + Origin.Z, off = MathF.Max(0, MathF.Abs(z - near) - (k - from) * H / 2);
                    if (best == null || off < bestOff)
                        (best, bestOff) = (z, off);
                    from = -1;
                }
            }
            return best;
        }
        int ci = (int)MathF.Floor((x - Origin.X) / H), cj = (int)MathF.Floor((y - Origin.Y) / H);
        for (int r = 0; r < 24; r++)
            for (int a = -r; a <= r; a++)
                for (int b = -r; b <= r; b += Math.Abs(a) == r ? 1 : Math.Max(1, 2 * r))
                    if (Column(ci + a, cj + b) is { } z)
                        return z;
        return near;
    }
}
