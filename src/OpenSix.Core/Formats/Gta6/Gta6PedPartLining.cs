using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Keeping a garment's lining within its cloth.</summary>
public static partial class Gta6PedPartConverter
{
    // How far off the cloth over a lining's back may be, how far a lining may have come out through it, how far within it
    // the lining is put back, and how far that may move it, by pass and in all.
    const float LiningCover = 0.03f, LiningReach = 0.008f, LiningInside = 0.001f, TuckStep = 0.003f, TuckMost = 0.008f;
    // Skin further off than this doesn't tell a lining from cloth. Pieces smaller than a trim (a rivet, a label) sit half in the cloth as made.
    const float LiningSkin = 0.06f, TrimSize = 0.08f, TuckSample = 0.004f;
    // The share of a piece's area that faces the skin when it is lining: 0.78 and up in the larger pieces of two tops, 0.2 at most in their cloth.
    const float LiningPiece = 0.6f;
    const int TuckPasses = 12;

    // Where lining shows from outside: the triangle, the place on it (its corners' shares), the way and distance back in, and the area it stands for.
    readonly record struct Showing(int Triangle, Vector3 Shares, Vector3 Way, float Depth, float Area);

    // A garment's mesh by place, and which of its triangles are lining: those facing the skin, and those folded over in a piece that is lining.
    sealed class LiningMesh
    {
        readonly NearestGrid grid;
        readonly Gta6BodySkin skin;
        readonly int[][] around = [];

        public int[] PlaceOf { get; }
        public Vector3[] Spots { get; }
        public (int A, int B, int C, bool Turned)[] Corners { get; }
        /// <summary>Which places are lining all round, and so free to move.</summary>
        public bool[] Free { get; }
        /// <summary>The lining's triangles.</summary>
        public int[] Lining { get; } = [];

        public LiningMesh(IList<Vector3> positions, IReadOnlyList<int> triangles, Gta6BodySkin skin)
        {
            this.skin = skin.Normals != null ? skin : throw new ArgumentException("The skin's normals are needed.", nameof(skin));
            (PlaceOf, var vertices) = PlacesOf(positions);
            Spots = [.. vertices.Select(list => positions[list[0]])];
            grid = new NearestGrid([.. skin.Points]);
            var turned = TurnedLining(positions, triangles);
            Corners = [.. Enumerable.Range(0, triangles.Count / 3)
                .Select(t => (A: PlaceOf[triangles[t * 3]], B: PlaceOf[triangles[t * 3 + 1]], C: PlaceOf[triangles[t * 3 + 2]], Turned: turned[t]))
                .Where(t => t.A != t.B && t.B != t.C && t.A != t.C)];
            var facing = new Vector3[Spots.Length];
            foreach (var t in Corners)
                foreach (int place in (ReadOnlySpan<int>)[t.A, t.B, t.C])
                    facing[place] += Vector3.Cross(Spots[t.B] - Spots[t.A], Spots[t.C] - Spots[t.A]) * (t.Turned ? -1 : 1);
            Free = [.. Spots.Select((spot, place) => FacesSkin(spot, facing[place], 0))];
            if (Corners.Length == 0)
                return;
            var centres = Corners.Select(t => (Spots[t.A] + Spots[t.B] + Spots[t.C]) / 3).ToArray();
            var radii = Corners.Select((t, i) => MathF.Sqrt(Math.Max(Vector3.DistanceSquared(centres[i], Spots[t.A]),
                Math.Max(Vector3.DistanceSquared(centres[i], Spots[t.B]), Vector3.DistanceSquared(centres[i], Spots[t.C]))))).ToArray();
            var trim = TrimPlaces(Spots, Corners);
            Lining = [.. Enumerable.Range(0, Corners.Length).Where(i => !trim[Corners[i].A] && FacesSkin(centres[i], FacingOf(i), 0.1f))];
            // What can be over or in front of each lining triangle.
            around = new int[Lining.Length][];
            var byCentre = new NearestGrid(centres);
            float widest = radii.Max();
            for (int i = 0; i < Lining.Length; i++)
            {
                var near = new List<int>();
                int own = Lining[i];
                byCentre.Within(centres[own], radii[own] + widest + LiningCover + TuckMost, near);
                around[i] = [.. near.Where(t => t != own && Vector3.Distance(centres[own], centres[t]) < radii[own] + radii[t] + LiningCover + TuckMost)];
            }
        }

        /// <summary>Where the lining shows from outside as the places are now.</summary>
        public List<Showing> Look()
        {
            var facings = Enumerable.Range(0, Corners.Length).Select(FacingOf).ToArray();
            var found = new List<Showing>[Lining.Length];
            Parallel.For(0, Lining.Length, i => found[i] = LookBehind(Spots, Corners, facings, Lining[i], around[i]));
            return [.. found.SelectMany(list => list)];
        }

        // Which triangles face away from the skin in a piece (whatever vertices join: seams part them) that is lining by most of its area.
        bool[] TurnedLining(IList<Vector3> positions, IReadOnlyList<int> triangles)
        {
            var pieceOf = Joined(positions.Count, Enumerable.Range(0, triangles.Count / 3).Select(t => (triangles[t * 3], triangles[t * 3 + 1], triangles[t * 3 + 2])));
            var all = new float[positions.Count];
            var inward = new float[positions.Count];
            var outward = new bool[triangles.Count / 3];
            for (int t = 0; t < outward.Length; t++)
            {
                Vector3 a = positions[triangles[t * 3]], b = positions[triangles[t * 3 + 1]], c = positions[triangles[t * 3 + 2]];
                var cross = Vector3.Cross(b - a, c - a);
                float area = cross.Length();
                if (area < 1e-10f)
                    continue;
                int piece = pieceOf[triangles[t * 3]];
                all[piece] += area;
                if (FacesSkin((a + b + c) / 3, cross / area, 0.1f))
                    inward[piece] += area;
                outward[t] = FacesSkin((a + b + c) / 3, -cross / area, 0.1f);
            }
            return [.. outward.Select((away, t) => away && pieceOf[triangles[t * 3]] is var piece && inward[piece] > LiningPiece * all[piece])];
        }

        // The way a triangle's cloth faces: a turned lining's is its back's.
        Vector3 FacingOf(int triangle)
        {
            var t = Corners[triangle];
            var cross = Vector3.Cross(Spots[t.B] - Spots[t.A], Spots[t.C] - Spots[t.A]);
            return cross.LengthSquared() > 1e-20f ? Vector3.Normalize(t.Turned ? -cross : cross) : Vector3.Zero;
        }

        bool FacesSkin(Vector3 position, Vector3 normal, float least)
        {
            int nearest = grid.Nearest(position);
            return Vector3.Distance(position, skin.Points[nearest]) < LiningSkin && Vector3.Dot(normal, skin.Normals![nearest]) < -least;
        }
    }

    /// <summary>
    /// Moves the lining (the side facing the skin) back in where it has come out through the cloth: GTA V draws no back of
    /// it there, GTA VI does, as a dark slit. A crease's underside has cloth over its back and stays. Where the lining has
    /// folded over on its way out, its front shows instead; the piece it belongs to, most of which faces the skin, tells it from cloth.
    /// Returns how many places moved.
    /// </summary>
    internal static int TuckLining(IList<Vector3> positions, IReadOnlyList<int> triangles, Gta6BodySkin skin)
    {
        var mesh = new LiningMesh(positions, triangles, skin);
        var (spots, corners, free) = (mesh.Spots, mesh.Corners, mesh.Free);
        var made = spots.ToArray();
        for (int pass = 0; pass < TuckPasses; pass++)
        {
            var pushes = new Vector3[spots.Length];
            float furthest = 0;
            foreach (var show in mesh.Look())
            {
                var t = corners[show.Triangle];
                var held = new Vector3(free[t.A] ? show.Shares.X : 0, free[t.B] ? show.Shares.Y : 0, free[t.C] ? show.Shares.Z : 0);
                if (held.LengthSquared() < 1e-3f)
                    continue;
                foreach (var (place, share) in (ReadOnlySpan<(int, float)>)[(t.A, held.X), (t.B, held.Y), (t.C, held.Z)])
                    if (Math.Min(share * show.Depth / held.LengthSquared(), TuckStep) is var push && push * push > pushes[place].LengthSquared())
                    {
                        pushes[place] = show.Way * push;
                        furthest = Math.Max(furthest, push);
                    }
            }
            if (furthest < 1e-5f)
                break;
            for (int place = 0; place < spots.Length; place++)
                if (spots[place] + pushes[place] - made[place] is var move && move != Vector3.Zero)
                    spots[place] = made[place] + move * Math.Min(1, TuckMost / move.Length());
        }
        // Where as much shows as before, moving did not help: those places go back, each lot of moved places that triangles join by itself.
        var lots = Joined(spots.Length, corners.Where(t => Moved(t.A) || Moved(t.B) || Moved(t.C)).Select(t => (t.A, t.B, t.C)));
        var after = ShowingBy(lots);
        var tucked = spots.ToArray();
        made.CopyTo(spots, 0);
        var before = ShowingBy(lots);
        for (int place = 0; place < spots.Length; place++)
            if (after[lots[place]] < before[lots[place]])
                spots[place] = tucked[place];
        for (int v = 0; v < positions.Count; v++)
            positions[v] += spots[mesh.PlaceOf[v]] - made[mesh.PlaceOf[v]];
        return spots.Where((spot, place) => spot != made[place]).Count();

        bool Moved(int place) => spots[place] != made[place];

        // How much lining shows, by the lot of places it is in.
        float[] ShowingBy(int[] lots)
        {
            var areas = new float[spots.Length];
            foreach (var show in mesh.Look())
                areas[lots[corners[show.Triangle].A]] += show.Area;
            return areas;
        }
    }

    /// <summary>The triangles of a garment's lining that show from outside: how much of each (square metres), and where it is.</summary>
    internal static List<(float Area, Vector3 At)> LiningOutside(IList<Vector3> positions, IReadOnlyList<int> triangles, Gta6BodySkin skin)
    {
        var mesh = new LiningMesh(positions, triangles, skin);
        return [.. mesh.Look().GroupBy(show => show.Triangle).Select(shown => (shown.Sum(show => show.Area),
            (mesh.Spots[mesh.Corners[shown.Key].A] + mesh.Spots[mesh.Corners[shown.Key].B] + mesh.Spots[mesh.Corners[shown.Key].C]) / 3))];
    }

    /// <summary>The share of a mesh's triangles that share no corner with another: where most do not, its pieces say nothing.</summary>
    internal static float LooseTriangles(int vertices, IReadOnlyList<int> triangles)
    {
        var uses = new int[vertices];
        foreach (int vertex in triangles)
            uses[vertex]++;
        int count = triangles.Count / 3;
        return count == 0 ? 0 : Enumerable.Range(0, count).Count(t => uses[triangles[t * 3]] + uses[triangles[t * 3 + 1]] + uses[triangles[t * 3 + 2]] == 3) / (float)count;
    }

    // Where nothing of the cloth is behind a lining triangle and some of it is in front: the lining has come through it.
    static List<Showing> LookBehind(Vector3[] spots, (int A, int B, int C, bool Turned)[] corners, Vector3[] normals, int own, int[] around)
    {
        var showing = new List<Showing>();
        var (a, b, c, _) = corners[own];
        float longest = Math.Max(Vector3.Distance(spots[a], spots[b]), Math.Max(Vector3.Distance(spots[b], spots[c]), Vector3.Distance(spots[c], spots[a])));
        int steps = Math.Clamp((int)MathF.Ceiling(longest / TuckSample), 3, 12);
        float area = Vector3.Cross(spots[b] - spots[a], spots[c] - spots[a]).Length() / (steps * (steps + 1));
        for (int i = 0; i < steps; i++)
            for (int j = 0; j < steps - i; j++)
            {
                float u = (i + 1 / 3f) / steps, v = (j + 1 / 3f) / steps;
                var shares = new Vector3(1 - u - v, u, v);
                var from = spots[a] * shares.X + spots[b] * shares.Y + spots[c] * shares.Z;
                float behind = float.NegativeInfinity, front = LiningReach;
                int over = -1, through = -1;
                foreach (int t in around)
                {
                    var (x, y, z, turned) = corners[t];
                    if (Along(from, normals[own], spots[x], spots[y], spots[z]) is not { } distance)
                        continue;
                    if (distance < -1e-6f && distance > behind && !turned)
                        (behind, over) = (distance, t);
                    else if (distance > 1e-6f && distance < front && Vector3.Dot(normals[t], normals[own]) < -0.3f &&
                        x != a && x != b && x != c && y != a && y != b && y != c && z != a && z != b && z != c)
                        (front, through) = (distance, t);
                }
                bool covered = over >= 0 && behind > -LiningCover && Vector3.Dot(normals[over], normals[own]) < 0.1f;
                if (!covered && through >= 0)
                    showing.Add(new(own, shares, -normals[through], -Vector3.Dot(normals[through], normals[own]) * front + LiningInside, area));
            }
        return showing;
    }

    // How far along a line (before its start when negative) it meets a triangle; null when it passes it by.
    internal static float? Along(Vector3 from, Vector3 way, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, h = Vector3.Cross(way, ac);
        float determinant = Vector3.Dot(ab, h);
        if (MathF.Abs(determinant) < 1e-14f)
            return null;
        var offset = from - a;
        float u = Vector3.Dot(offset, h) / determinant;
        var q = Vector3.Cross(offset, ab);
        float v = Vector3.Dot(way, q) / determinant;
        return u < -1e-6f || v < -1e-6f || u + v > 1 + 1e-6f ? null : Vector3.Dot(ac, q) / determinant;
    }

    // The places of pieces (whatever triangles join) no larger than a trim.
    static bool[] TrimPlaces(Vector3[] spots, (int A, int B, int C, bool Turned)[] corners)
    {
        var pieceOf = Joined(spots.Length, corners.Select(t => (t.A, t.B, t.C)));
        var small = Enumerable.Range(0, spots.Length).GroupBy(place => pieceOf[place]).ToDictionary(piece => piece.Key, piece =>
        {
            var size = piece.Aggregate(new Vector3(float.MinValue), (high, place) => Vector3.Max(high, spots[place])) -
                piece.Aggregate(new Vector3(float.MaxValue), (low, place) => Vector3.Min(low, spots[place]));
            return Math.Max(size.X, Math.Max(size.Y, size.Z)) < TrimSize;
        });
        return [.. pieceOf.Select(piece => small[piece])];
    }

    // Which piece each of a number of points belongs to, triangles joining their corners.
    static int[] Joined(int count, IEnumerable<(int A, int B, int C)> triangles)
    {
        var parent = Enumerable.Range(0, count).ToArray();
        int Root(int point)
        {
            while (parent[point] != point)
                point = parent[point] = parent[parent[point]];
            return point;
        }
        foreach (var (a, b, c) in triangles)
        {
            parent[Root(b)] = Root(a);
            parent[Root(c)] = Root(a);
        }
        return [.. parent.Select((_, point) => Root(point))];
    }

    // The vertices by place, 0.1 mm to one: those at one place move as one, or seams would open.
    static (int[] PlaceOf, List<List<int>> Places) PlacesOf(IList<Vector3> positions)
    {
        var placeOf = new int[positions.Count];
        var places = new List<List<int>>();
        var byPlace = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < placeOf.Length; v++)
        {
            var p = positions[v];
            var key = ((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f), (int)MathF.Round(p.Z * 1e4f));
            if (!byPlace.TryGetValue(key, out placeOf[v]))
            {
                byPlace.Add(key, placeOf[v] = places.Count);
                places.Add([]);
            }
            places[placeOf[v]].Add(v);
        }
        return (placeOf, places);
    }
}
