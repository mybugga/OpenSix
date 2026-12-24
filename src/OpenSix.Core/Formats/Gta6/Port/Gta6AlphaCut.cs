using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Cuts a mesh along its colour map's see-through parts, for a template that draws solid: hair cards, lace, torn hems.
/// Every triangle on an edge is cut once, straight along it; the one most in the wrong on the body is halved first, until
/// none is by more than can be seen or the vertices are used up. Strands finer than those allow would leave teeth (the
/// hairline of a braid, 2026-12-23), so the edge is then smoothed, by as little as will do and only while the hair stays.
/// </summary>
static class Gta6AlphaCut
{
    const int MostVertices = 60000;
    const int Half2 = 1, Float3 = 6;
    const float Solid = 127.5f;
    // The area of a piece that may be on the wrong side of the cut, in square metres (2 mm²), and the pixels it isn't halved below.
    const float Unseen = 2e-6f, Smallest = 4;
    // The most vertices halving a piece adds: its middle and two on the cut of each half.
    const int AddedAtOnce = 5;
    // How much of a geometry must be left when its edge is smoothed: thin strands with as much air between them would all go.
    const float Left = 0.9f;

    // How far the edge is smoothed, in pixels of the map: the first of these the vertices suffice for.
    static readonly int[] Smoothed = [0, 1, 3, 6, 10];

    // A geometry being cut, the triangles it has now, and the vertices (by one number, or by the two an edge between them is cut) those left use.
    sealed class Mesh(DrawableGeometry geometry, Map map)
    {
        public readonly DrawableGeometry Geometry = geometry;
        public readonly Map Map = map;
        public readonly List<Vector2> Uvs = [.. geometry.TexCoords(0)!];
        public readonly List<Vector3> Places = [.. geometry.Positions()];
        public readonly List<byte> Vertices = [.. geometry.Vertices.AsSpan(0, geometry.VertexCount * geometry.Stride)];
        public readonly Dictionary<(int, int), int> Middles = [], Edges = [], Uses = [];
        public readonly List<Piece?> Pieces = [];
        public float KeptArea => Pieces.OfType<Piece>().Sum(piece => piece.Area * (!piece.Cut ? piece.Kept ? 1 : 0 : piece.Kept ? piece.FromB * piece.FromC : 1 - piece.FromB * piece.FromC));
    }

    // A triangle turned so that A is the corner unlike the others, when it is cut: at FromB and FromC of the way to them.
    readonly record struct Piece(int A, int B, int C, bool Cut, bool Kept, float FromB, float FromC, float Area, float Wrong);

    /// <summary>
    /// The geometries without their see-through parts (null for one with nothing left), cut as finely as
    /// <paramref name="budget"/> vertices for all of them together allow. One without a map is only counted.
    /// </summary>
    public static IReadOnlyList<DrawableGeometry?> Cut(IReadOnlyList<(DrawableGeometry Geometry, (byte[] Bgra, int Width, int Height)? Map)> geometries, int budget)
    {
        var shared = geometries.Select(g => g.Map == null || g.Geometry.TexCoords(0) == null ? null : Weld(g.Geometry)).ToList();
        int others = geometries.Where((_, i) => shared[i] == null).Sum(g => g.Geometry.Indices.Distinct().Count());
        List<Mesh?> best = [];
        foreach (int smoothed in Smoothed)
        {
            var maps = new Dictionary<byte[], Map>();
            var meshes = shared.Select((g, i) =>
            {
                if (g == null || geometries[i].Map is not var (bgra, width, height))
                    return null;
                if (!maps.TryGetValue(bgra, out var map))
                    maps[bgra] = map = new Map(bgra, width, height, smoothed);
                return new Mesh(g, map);
            }).ToList();
            bool done = Refine([.. meshes.OfType<Mesh>()], budget - others);
            if (smoothed > 0 && meshes.Zip(best).Any(pair => pair.First is { } mesh && mesh.KeptArea < Left * pair.Second!.KeptArea))
                break;
            best = meshes;
            if (done)
                break;
        }
        return [.. best.Select((mesh, i) => mesh == null ? geometries[i].Geometry : Kept(mesh))];
    }

    // Halves the worst piece again and again. Whether none is left that is wrong by more than can be seen.
    static bool Refine(List<Mesh> meshes, int budget)
    {
        var worst = new PriorityQueue<(Mesh Mesh, int Piece), (float, int)>();
        int added = 0;
        void Add(Mesh mesh, int a, int b, int c)
        {
            var piece = PieceOf(mesh, a, b, c);
            Count(mesh, piece, 1);
            mesh.Pieces.Add(piece);
            if (piece.Wrong > Unseen)
                worst.Enqueue((mesh, mesh.Pieces.Count - 1), (-piece.Wrong, added++));
        }
        foreach (var mesh in meshes)
            for (int t = 0; t + 2 < mesh.Geometry.Indices.Length; t += 3)
                Add(mesh, mesh.Geometry.Indices[t], mesh.Geometry.Indices[t + 1], mesh.Geometry.Indices[t + 2]);
        int used = meshes.Sum(mesh => mesh.Uses.Count);
        while (worst.TryDequeue(out var next, out _))
        {
            var (mesh, index) = next;
            var (a, b, c) = (mesh.Pieces[index]!.Value.A, mesh.Pieces[index]!.Value.B, mesh.Pieces[index]!.Value.C);
            float Pixels(int from, int to) => ((mesh.Uvs[from] - mesh.Uvs[to]) * mesh.Map.Size).Length();
            // Turned so that its longest side is the first.
            while (Pixels(a, b) < Pixels(b, c) || Pixels(a, b) < Pixels(c, a))
                (a, b, c) = (b, c, a);
            if (Pixels(a, b) < Smallest)
                continue;
            if (used + AddedAtOnce > budget || mesh.Uvs.Count + 1 > MostVertices)
                return false;
            var key = (Math.Min(a, b), Math.Max(a, b));
            if (!mesh.Middles.TryGetValue(key, out int middle))
                mesh.Middles[key] = middle = Between(mesh, key.Item1, key.Item2, 0.5f);
            used -= mesh.Uses.Count;
            Count(mesh, mesh.Pieces[index]!.Value, -1);
            mesh.Pieces[index] = null;
            Add(mesh, a, middle, c);
            Add(mesh, middle, b, c);
            used += mesh.Uses.Count;
        }
        return true;
    }

    static void Count(Mesh mesh, Piece piece, int by)
    {
        void One((int, int) key)
        {
            int uses = mesh.Uses.GetValueOrDefault(key) + by;
            if (uses == 0)
                mesh.Uses.Remove(key);
            else
                mesh.Uses[key] = uses;
        }
        if (piece.Cut)
        {
            One((Math.Min(piece.A, piece.B), Math.Max(piece.A, piece.B)));
            One((Math.Min(piece.A, piece.C), Math.Max(piece.A, piece.C)));
        }
        if (piece.Kept)
            One((piece.A, piece.A));
        if (piece.Kept != piece.Cut)
        {
            One((piece.B, piece.B));
            One((piece.C, piece.C));
        }
    }

    // A triangle and its cut: where the map turns see-through along its sides, or none when its corners are all of one kind (it
    // is kept or left out as most of it is). Kept says so of its corner A when it is cut. How much of it is wrong then, in square metres.
    static Piece PieceOf(Mesh mesh, int a, int b, int c)
    {
        const int steps = 8;
        var map = mesh.Map;
        var middle = (mesh.Uvs[a] + mesh.Uvs[b] + mesh.Uvs[c]) / 3;
        var tile = new Vector2(MathF.Floor(middle.X), MathF.Floor(middle.Y));
        bool inA = map.IsSolid(mesh.Uvs[a], tile), inB = map.IsSolid(mesh.Uvs[b], tile), inC = map.IsSolid(mesh.Uvs[c], tile);
        bool cut = inA != inB || inB != inC;
        while (cut && (inA == inB || inA == inC))
            (a, b, c, inA, inB, inC) = (b, c, a, inB, inC, inA);
        float fromB = cut ? Turn(a, b) : 0, fromC = cut ? Turn(a, c) : 0;
        int solid = 0, wrong = 0, samples = 0;
        for (int i = 0; i <= steps; i++)
            for (int j = 0; j <= steps - i; j++)
            {
                // Pulled in a little, so a corner on another strand's pixel doesn't count.
                float toB = float.Lerp((float)i / steps, 1 / 3f, 0.05f), toC = float.Lerp((float)j / steps, 1 / 3f, 0.05f);
                bool here = map.IsSolid(mesh.Uvs[a] + (mesh.Uvs[b] - mesh.Uvs[a]) * toB + (mesh.Uvs[c] - mesh.Uvs[a]) * toC, tile);
                solid += here ? 1 : 0;
                wrong += cut && here != (toB / fromB + toC / fromC < 1 == inA) ? 1 : 0;
                samples++;
            }
        bool kept = cut ? inA : solid * 2 >= samples;
        if (!cut)
            wrong = kept ? samples - solid : solid;
        float area = Vector3.Cross(mesh.Places[b] - mesh.Places[a], mesh.Places[c] - mesh.Places[a]).Length() / 2;
        return new(a, b, c, cut, kept, fromB, fromC, area, area * wrong / samples);

        // The same place for both triangles on a side: always looked for from the lower number.
        float Turn(int from, int to)
        {
            var (first, last) = (Math.Min(from, to), Math.Max(from, to));
            bool start = map.IsSolid(mesh.Uvs[first], tile);
            float near = 0, far = 1;
            for (int i = 0; i < 10; i++)
            {
                float half = (near + far) / 2;
                (near, far) = map.IsSolid(Vector2.Lerp(mesh.Uvs[first], mesh.Uvs[last], half), tile) == start ? (half, far) : (near, half);
            }
            float at = (near + far) / 2;
            return first == from ? at : 1 - at;
        }
    }

    // The geometry of the pieces' kept sides, with the vertices they use.
    static DrawableGeometry? Kept(Mesh mesh)
    {
        var kept = new List<int>();
        foreach (var piece in mesh.Pieces.OfType<Piece>())
        {
            var (a, b, c) = (piece.A, piece.B, piece.C);
            if (!piece.Cut || mesh.Uvs.Count + 2 > MostVertices)
            {
                if (piece.Kept)
                    kept.AddRange([a, b, c]);
                continue;
            }
            int ab = Edge(a, b, piece.FromB), ca = Edge(a, c, piece.FromC);
            kept.AddRange(piece.Kept ? [a, ab, ca] : [ab, b, c, ab, c, ca]);
        }
        if (kept.Count == 0)
            return null;
        int stride = mesh.Geometry.Stride;
        int[] used = [.. kept.Distinct().Order()];
        var numbers = used.Select((vertex, i) => (vertex, i)).ToDictionary(x => x.vertex, x => (ushort)x.i);
        return With(mesh.Geometry, used.Length, [.. used.SelectMany(vertex => mesh.Vertices.GetRange(vertex * stride, stride))], [.. kept.Select(vertex => numbers[vertex])]);

        int Edge(int from, int to, float share)
        {
            var key = (Math.Min(from, to), Math.Max(from, to));
            return mesh.Edges.TryGetValue(key, out int known) ? known : mesh.Edges[key] = Between(mesh, key.Item1, key.Item2, from < to ? share : 1 - share);
        }
    }

    // A new vertex so far from one to another: place, normal and texture coordinates between theirs, the rest (its bones) the first's.
    static int Between(Mesh mesh, int a, int b, float share)
    {
        var geometry = mesh.Geometry;
        int stride = geometry.Stride, uvAt = geometry.OffsetOf(6);
        byte[] one = [.. mesh.Vertices.GetRange(a * stride, stride)], two = [.. mesh.Vertices.GetRange(b * stride, stride)];
        void Mix(int at, int count)
        {
            for (int i = 0; i < count; i++)
                BinaryPrimitives.WriteSingleLittleEndian(one.AsSpan(at + i * 4),
                    float.Lerp(BinaryPrimitives.ReadSingleLittleEndian(one.AsSpan(at + i * 4)), BinaryPrimitives.ReadSingleLittleEndian(two.AsSpan(at + i * 4)), share));
        }
        Mix(geometry.OffsetOf(0), 3);
        if (geometry.OffsetOf(3) is >= 0 and var normal && (geometry.ComponentTypes >> 12 & 0xF) == Float3)
            Mix(normal, 3);
        var uv = Vector2.Lerp(mesh.Uvs[a], mesh.Uvs[b], share);
        if ((geometry.ComponentTypes >> 24 & 0xF) == Half2)
        {
            BinaryPrimitives.WriteHalfLittleEndian(one.AsSpan(uvAt), (Half)uv.X);
            BinaryPrimitives.WriteHalfLittleEndian(one.AsSpan(uvAt + 2), (Half)uv.Y);
        }
        else
            Mix(uvAt, 2);
        mesh.Vertices.AddRange(one);
        mesh.Uvs.Add(uv);
        mesh.Places.Add(Vector3.Lerp(mesh.Places[a], mesh.Places[b], share));
        return mesh.Uvs.Count - 1;
    }

    // The geometry with equal vertices made one: some exporters write three to every triangle.
    static DrawableGeometry Weld(DrawableGeometry geometry)
    {
        int stride = geometry.Stride;
        var places = new Dictionary<string, ushort>();
        var vertices = new List<byte>();
        var moved = new ushort[geometry.VertexCount];
        for (int v = 0; v < geometry.VertexCount; v++)
        {
            var bytes = geometry.Vertices.AsSpan(v * stride, stride);
            string key = System.Text.Encoding.Latin1.GetString(bytes);
            if (!places.TryGetValue(key, out moved[v]))
            {
                places[key] = moved[v] = (ushort)places.Count;
                vertices.AddRange(bytes);
            }
        }
        return With(geometry, places.Count, [.. vertices], [.. geometry.Indices.Select(i => moved[i])]);
    }

    static DrawableGeometry With(DrawableGeometry geometry, int count, byte[] vertices, ushort[] indices) => new()
    {
        ShaderIndex = geometry.ShaderIndex, VertexCount = count, Stride = geometry.Stride, ComponentFlags = geometry.ComponentFlags,
        ComponentTypes = geometry.ComponentTypes, Vertices = vertices, Indices = indices, BonePalette = geometry.BonePalette,
        RigidBoneIndex = geometry.RigidBoneIndex,
    };

    // How solid a colour map is, its edges smoothed by some pixels.
    sealed class Map
    {
        readonly float[] alpha;
        readonly int width, height;

        public Vector2 Size => new(width, height);

        public Map(byte[] bgra, int width, int height, int smoothed)
        {
            (this.width, this.height) = (width, height);
            alpha = new float[width * height];
            for (int i = 0; i < alpha.Length; i++)
                alpha[i] = bgra[i * 4 + 3];
            // Three box filters are as good as a Gaussian one.
            for (int pass = 0; smoothed > 0 && pass < 3; pass++)
            {
                Parallel.For(0, height, row => Smooth(row * width, 1, width, smoothed));
                Parallel.For(0, width, column => Smooth(column, width, height, smoothed));
            }
        }

        // The mean of each of a line's pixels and those up to so far from it; the line goes on as it ends.
        void Smooth(int first, int step, int count, int radius)
        {
            var line = new float[count];
            for (int i = 0; i < count; i++)
                line[i] = alpha[first + i * step];
            float At(int i) => line[Math.Clamp(i, 0, count - 1)];
            float sum = 0;
            for (int i = -radius; i <= radius; i++)
                sum += At(i);
            for (int i = 0; i < count; i++)
            {
                alpha[first + i * step] = sum / (2 * radius + 1);
                sum += At(i + radius + 1) - At(i - radius);
            }
        }

        // Between its four nearest pixels. At the map's border it is the side the triangle is on.
        public bool IsSolid(Vector2 uv, Vector2 tile)
        {
            float x = Along(uv.X - tile.X) * width - 0.5f, y = Along(uv.Y - tile.Y) * height - 0.5f;
            int left = (int)MathF.Floor(x), top = (int)MathF.Floor(y);
            float At(int column, int row) => alpha[Math.Clamp(row, 0, height - 1) * width + Math.Clamp(column, 0, width - 1)];
            return float.Lerp(float.Lerp(At(left, top), At(left + 1, top), x - left), float.Lerp(At(left, top + 1), At(left + 1, top + 1), x - left), y - top) >= Solid;

            static float Along(float at) => at is > -0.0001f and < 1.0001f ? Math.Clamp(at, 0, 1) : at - MathF.Floor(at);
        }
    }
}
