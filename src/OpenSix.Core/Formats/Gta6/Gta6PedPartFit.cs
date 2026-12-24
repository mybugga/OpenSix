using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// Fitting a garment over the body it was not made for: first centred on it, then pushed out of the skin.
public static partial class Gta6PedPartConverter
{
    // How far the game's own trousers stand off the skin, and a shirt over them has to: from WaistbandTop over the lowest
    // spine joint a waistband's thickness all round, and from Waist down to HemReach below it more and more in front (the fly).
    const float WaistbandTop = 0.14f, WaistbandEase = 0.05f, OverWaistband = 0.010f, Waist = 0.05f, HemReach = 0.15f, OverFly = 0.016f;

    internal static float OverTrousers(Vector3 position, Vector3 skinNormal, float hips)
    {
        if (hips == float.MinValue)
            return 0;
        float band = Math.Clamp((hips + WaistbandTop - position.Z) / WaistbandEase, 0, 1), fly = Math.Clamp((hips + Waist - position.Z) / HemReach, 0, 1);
        return SkinClearance + OverWaistband * band * band * (3 - 2 * band) + OverFly * fly * Math.Max(-skinNormal.Y, 0);
    }

    // The heights Centre works in, and how far it evens its moves out along them.
    const float CentreBand = 0.02f, CentreWindow = 0.04f, CentreEase = 0.04f;

    /// <summary>
    /// Moves a garment forward or back on the trunk and on each leg, height by height, where the skin is too close on one side
    /// and the other has room to spare: pushed out of the skin on the tight side alone, it would hang off the other. Returns
    /// the furthest it moved anything.
    /// </summary>
    internal static float Centre(IList<Vector3> positions, IReadOnlyList<Vector3> facing, IReadOnlyList<(int Bone, float Weight)[]> influences,
        Gta6BodySkin skin, Gta6Skeleton body, Func<Vector3, Vector3, float> marginAt)
    {
        var limbs = LimbsOf(body);
        var grid = new NearestGrid([.. skin.Points]);
        var shares = influences.Select(list => LimbShares(list, limbs)).ToArray();
        float low = positions.Min(p => p.Z);
        int bands = (int)((positions.Max(p => p.Z) - low) / CentreBand) + 1;
        var moves = new Vector3[positions.Count];
        foreach (int limb in (ReadOnlySpan<int>)[0, 3, 4])
        {
            // By vertex: height, whether it is in front, and how much further out than it has to be.
            var spare = new List<(float Height, bool Front, float Spare)>();
            for (int v = 0; v < positions.Count; v++)
            {
                var position = positions[v];
                int nearest = grid.Nearest(position);
                var normal = skin.Normals![nearest];
                var offset = position - skin.Points[nearest];
                if (shares[v][limb] > 0.5f && MathF.Abs(normal.Y) > 0.5f && offset.Length() < 0.06f && Vector3.Dot(facing[v], normal) > 0.1f)
                    spare.Add((position.Z, normal.Y < 0, Vector3.Dot(offset, normal) - marginAt(position, normal)));
            }
            var wanted = new float?[bands];
            for (int band = 0; band < bands; band++)
            {
                float height = low + (band + 0.5f) * CentreBand;
                var here = spare.Where(entry => MathF.Abs(entry.Height - height) < CentreWindow).ToLookup(entry => entry.Front, entry => entry.Spare);
                if (here[true].Count() < 4 || here[false].Count() < 4)
                    continue;
                float front = Tightest(here[true]), back = Tightest(here[false]);
                wanted[band] = front < 0 && back > 0 ? -Math.Min(-front, back) : back < 0 && front > 0 ? Math.Min(-back, front) : 0;
            }
            if (wanted.All(move => move is null or 0))
                continue;
            for (int v = 0; v < moves.Length; v++)
            {
                if (shares[v][limb] == 0)
                    continue;
                float sum = 0, total = 0;
                for (int band = 0; band < bands; band++)
                    if (wanted[band] is { } move && MathF.Exp(-MathF.Pow((low + (band + 0.5f) * CentreBand - positions[v].Z) / CentreEase, 2)) is var weight)
                        (sum, total) = (sum + move * weight, total + weight);
                if (total > 1e-6f)
                    moves[v].Y += sum / total * shares[v][limb];
            }
        }
        for (int v = 0; v < moves.Length; v++)
            positions[v] += moves[v];
        return moves.Max(move => MathF.Abs(move.Y));

        static float Tightest(IEnumerable<float> spare)
        {
            var sorted = spare.Order().ToList();
            return sorted[sorted.Count / 5];
        }
    }

    // Cloth is modelled in layers no triangle joins (a sleeve's lining a few millimetres inside it), so a push belongs to
    // the space round it and not to the surface: every place within PushReach moves along, cloth and lining alike, less the
    // further off it is and only where the skin under it faces the same way. A lining then sinks LiningDepth deeper,
    // easing in over LiningEase from the seam where it meets the cloth.
    const float PushReach = 0.04f, SkinPatch = 0.03f, LiningDepth = 0.006f, LiningEase = 0.03f;
    const int PushPasses = 8;

    internal static Vector3[] MoveAsOne(List<Vector3> places, bool[] lining, List<Vector3>[] facing, List<int>[] neighbours,
        List<Vector3> points, List<Vector3> normals, NearestGrid grid, Func<Vector3, Vector3, float> marginAt, float reach)
    {
        static (int, int, int) CellOf(Vector3 p) => ((int)MathF.Floor(p.X / PushReach), (int)MathF.Floor(p.Y / PushReach), (int)MathF.Floor(p.Z / PushReach));
        int count = places.Count;
        var moves = new Vector3[count];
        // Which way the skin under each place faces, over SkinPatch round it: single vertices of an ear or an armpit differ too much.
        var skinByCell = Enumerable.Range(0, points.Count).ToLookup(i => CellOf(points[i]));
        var skinNormals = new Vector3[count];
        Parallel.For(0, count, v =>
        {
            var centre = points[grid.Nearest(places[v])];
            var (x, y, z) = CellOf(centre);
            var sum = Vector3.Zero;
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    for (int k = -1; k <= 1; k++)
                        foreach (int near in skinByCell[(x + i, y + j, z + k)])
                            if (1 - Vector3.DistanceSquared(centre, points[near]) / (SkinPatch * SkinPatch) is > 0 and var weight)
                                sum += normals[near] * weight;
            skinNormals[v] = sum.LengthSquared() > 1e-6f ? Vector3.Normalize(sum) : normals[grid.Nearest(places[v])];
        });
        for (int pass = 0; pass < PushPasses; pass++)
        {
            var pushes = new Vector3[count];
            var pushed = new List<int>();
            for (int v = 0; v < count; v++)
            {
                if (lining[v])
                    continue;
                var position = places[v] + moves[v];
                int nearest = grid.Nearest(position);
                var offset = position - points[nearest];
                float missing = marginAt(places[v], normals[nearest]) - Vector3.Dot(offset, normals[nearest]);
                if (offset.Length() > reach || missing <= 0.0002f)
                    continue;
                pushes[v] = normals[nearest] * Math.Min(missing, reach);
                pushed.Add(v);
            }
            if (pushed.Count == 0)
                break;
            var byCell = pushed.ToLookup(v => CellOf(places[v]));
            var next = new Vector3[count];
            Parallel.For(0, count, v =>
            {
                var (x, y, z) = CellOf(places[v]);
                var sum = Vector3.Zero;
                float total = 0, most = 0;
                for (int i = -1; i <= 1; i++)
                    for (int j = -1; j <= 1; j++)
                        for (int k = -1; k <= 1; k++)
                            foreach (int near in byCell[(x + i, y + j, z + k)])
                            {
                                float t = 1 - Vector3.DistanceSquared(places[v], places[near]) / (PushReach * PushReach);
                                float weight = t <= 0 ? 0 : t * t * Math.Max(0, Vector3.Dot(skinNormals[v], skinNormals[near]));
                                sum += pushes[near] * weight;
                                total += weight;
                                most = Math.Max(most, weight);
                            }
                var move = moves[v] + (total > 0 ? sum / total * most : Vector3.Zero);
                next[v] = move.Length() > reach ? move * (reach / move.Length()) : move;
            });
            moves = next;
        }
        var seam = DistanceToCloth(places, lining, neighbours);
        for (int v = 0; v < count; v++)
        {
            if (!lining[v])
                continue;
            var inward = facing[v].Aggregate(Vector3.Zero, (sum, normal) => sum + normal);
            float t = Math.Clamp(seam[v] / LiningEase, 0, 1);
            if (inward.LengthSquared() > 1e-6f)
                moves[v] += Vector3.Normalize(inward) * (LiningDepth * t * t * (3 - 2 * t));
        }
        return moves;
    }

    // How far each lining place is from the nearest cloth place along the mesh's edges (infinite where none joins them).
    static float[] DistanceToCloth(List<Vector3> places, bool[] lining, List<int>[] neighbours)
    {
        var distances = lining.Select(inside => inside ? float.PositiveInfinity : 0).ToArray();
        var queue = new PriorityQueue<int, float>(Enumerable.Range(0, places.Count).Where(v => !lining[v]).Select(v => (v, 0f)));
        while (queue.TryDequeue(out int v, out float distance))
        {
            if (distance > distances[v])
                continue;
            foreach (int near in neighbours[v] ?? [])
                if (distance + Vector3.Distance(places[v], places[near]) is var further && further < distances[near])
                    queue.Enqueue(near, distances[near] = further);
        }
        return distances;
    }
}
