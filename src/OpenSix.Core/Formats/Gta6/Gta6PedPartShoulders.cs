using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// What hangs on the shoulders, set down on them and against the back.
public static partial class Gta6PedPartConverter
{
    // The shoulders between neck and arm, in steps across them, and how far forward and back of their ridge counts as over it.
    const float ShoulderNear = 0.07f, ShoulderFar = 0.15f, ShoulderStep = 0.01f, RidgeReach = 0.015f, RidgeUnder = 0.02f;
    // Steps that have to be covered for a height to be told, and what is worth moving or too much to be a matter of fit.
    const int LeastSteps = 4;
    const float LeastSettle = 0.01f, MostSettle = 0.08f;
    // The trunk's back and front are looked at in squares, off the arms and from a hand over the hips to one under the shoulders.
    const float TrunkStep = 0.02f, TrunkHalf = 0.12f, OverHips = 0.05f, UnderRidge = 0.08f, TrunkWithin = 0.02f, TrunkBeyond = 0.12f;
    const int LeastSquares = 12;
    // How far off the skin what is worn there lies, for the clothes under it (the game's T-shirts: up to 1.8 cm off the back; its rigs, to 1 cm).
    const float TrunkClearance = 0.02f;

    /// <summary>
    /// How high a garment hangs over the ridge of the shoulders: the height its lowest layer has there, the middle one of the
    /// places measured, with the height of the ridge. Null when it does not lie over them.
    /// </summary>
    internal static (float Gap, float Ridge)? OverShoulders(IReadOnlyList<Vector3> positions, IReadOnlyList<int> triangles, IReadOnlyList<Vector3> skin)
    {
        var ridges = new List<Vector3>();
        foreach (int side in (int[])[-1, 1])
            for (float x = ShoulderNear; x < ShoulderFar; x += ShoulderStep)
            {
                var here = skin.Where(point => MathF.Abs(point.X * side - x) < ShoulderStep / 2).ToList();
                if (here.Count > 0)
                    ridges.Add(here.MaxBy(point => point.Z));
            }
        if (ridges.Count < LeastSteps)
            return null;
        float under = ridges.Min(ridge => ridge.Z) - RidgeUnder;
        var lowest = new float[ridges.Count];
        Array.Fill(lowest, float.MaxValue);
        for (int t = 0; t + 2 < triangles.Count; t += 3)
        {
            Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
            if (high.Z < under)
                continue;
            int steps = Math.Clamp((int)((high - low).Length() / (ShoulderStep / 2)) + 1, 1, 40);
            for (int i = 0; i <= steps; i++)
                for (int j = 0; j <= steps - i; j++)
                {
                    var point = a + (b - a) * i / steps + (c - a) * j / steps;
                    for (int r = 0; r < ridges.Count; r++)
                        if (MathF.Abs(point.X - ridges[r].X) < ShoulderStep / 2 && MathF.Abs(point.Y - ridges[r].Y) < RidgeReach && point.Z > ridges[r].Z - RidgeUnder)
                            lowest[r] = Math.Min(lowest[r], point.Z);
                }
        }
        var covered = Enumerable.Range(0, ridges.Count).Where(r => lowest[r] < float.MaxValue).ToList();
        if (covered.Count < LeastSteps)
            return null;
        var gaps = covered.Select(r => lowest[r] - ridges[r].Z).Order().ToList();
        return (gaps[gaps.Count / 2], covered.Average(r => ridges[r].Z));
    }

    /// <summary>
    /// How far a garment's innermost layer lies off the back of the trunk, or off its front: the middle one of the squares it
    /// covers, with how far back (Y) the skin is there. Null when it covers too little of it.
    /// </summary>
    internal static (float Gap, float Skin)? OffTrunk(IReadOnlyList<Vector3> positions, IReadOnlyList<int> triangles, IReadOnlyList<Vector3> skin, bool back)
    {
        float way = back ? 1 : -1;
        var shoulders = skin.Where(point => MathF.Abs(point.X) is >= ShoulderNear and < ShoulderFar).ToList();
        if (shoulders.Count == 0)
            return null;
        float top = shoulders.Max(point => point.Z) - UnderRidge;
        var surface = new Dictionary<(int, int), float>();
        foreach (var point in skin.Where(Within))
            surface[Square(point)] = Math.Max(surface.GetValueOrDefault(Square(point), float.MinValue), point.Y * way);
        var nearest = new Dictionary<(int, int), float>();
        for (int t = 0; t + 2 < triangles.Count; t += 3)
        {
            Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
            int steps = Math.Clamp((int)((Vector3.Max(a, Vector3.Max(b, c)) - Vector3.Min(a, Vector3.Min(b, c))).Length() / (TrunkStep / 2)) + 1, 1, 40);
            for (int i = 0; i <= steps; i++)
                for (int j = 0; j <= steps - i; j++)
                {
                    var point = a + (b - a) * i / steps + (c - a) * j / steps;
                    if (Within(point) && surface.TryGetValue(Square(point), out float skinAt) && point.Y * way - skinAt is > -TrunkWithin and < TrunkBeyond and var gap)
                        nearest[Square(point)] = Math.Min(nearest.GetValueOrDefault(Square(point), float.MaxValue), gap);
                }
        }
        if (nearest.Count < LeastSquares)
            return null;
        var gaps = nearest.Values.Order().ToList();
        return (gaps[gaps.Count / 2], way * nearest.Keys.Average(square => surface[square]));

        bool Within(Vector3 point) => MathF.Abs(point.X) < TrunkHalf && point.Z > OverHips && point.Z < top;
        static (int, int) Square(Vector3 point) => ((int)MathF.Floor(point.X / TrunkStep), (int)MathF.Floor(point.Z / TrunkStep));
    }

    /// <summary>
    /// Draws what hangs on the shoulders in to the trunk where it stands off its back or its front, what lies between the two
    /// less the further from it: a rig made for a deeper chest stood 7 cm off Jason's back (2026-12-23).
    /// Returns how far each side came in.
    /// </summary>
    internal static (float Front, float Back) DrawIn(IList<Vector3> positions, IReadOnlyList<int> triangles, IReadOnlyList<Vector3> skin)
    {
        List<Vector3> made = [.. positions];
        var (front, back) = (OffTrunk(made, triangles, skin, back: false), OffTrunk(made, triangles, skin, back: true));
        float forward = Off(back), backward = Off(front);
        if (forward == 0 && backward == 0)
            return (0, 0);
        // Where only one side is covered, the other is the skin itself.
        float behind = back?.Skin ?? skin.Where(OnTrunk).Max(point => point.Y), before = front?.Skin ?? skin.Where(OnTrunk).Min(point => point.Y);
        for (int v = 0; v < positions.Count; v++)
        {
            float share = Math.Clamp((positions[v].Y - before) / (behind - before), 0, 1);
            positions[v] += new Vector3(0, backward * (1 - share) - forward * share, 0);
        }
        return (backward, forward);

        static float Off((float Gap, float Skin)? side) => side is var (gap, _) && gap - TrunkClearance is > LeastSettle and < MostSettle and var off ? off : 0;
        static bool OnTrunk(Vector3 point) => MathF.Abs(point.X) < TrunkHalf && point.Z > OverHips;
    }

    /// <summary>
    /// Lowers what hangs on the shoulders until its straps lie on them, the less the nearer the hips: some peds have their
    /// shoulders higher over the same bones (Carl Johnson's by 4 to 5 cm), and a rig made for one stood off Jason's neck and
    /// back (2026-12-23). Returns how far the straps came down.
    /// </summary>
    static float SettleOnShoulders(IList<Vector3> positions, IReadOnlyList<int> triangles, IReadOnlyList<Vector3> skin, float hips)
    {
        if (OverShoulders([.. positions], triangles, skin) is not var (gap, ridge) || gap - ShoulderClearance is not (> LeastSettle and < MostSettle and var down))
            return 0;
        for (int v = 0; v < positions.Count; v++)
            positions[v] -= new Vector3(0, 0, down * Math.Clamp((positions[v].Z - hips) / (ridge - hips), 0, 1));
        return down;
    }
}
