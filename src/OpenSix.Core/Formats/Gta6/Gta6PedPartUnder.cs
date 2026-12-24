using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

// Clothes drawn in to the skin: tight tops, cut for the fuller GTA V body, the copy of a top the game wears under other
// clothes (its kits' _cull_00 parts), and trousers round the hips, where tops hang over them.
public static partial class Gta6PedPartConverter
{
    // What the game's own come to: a crew neck T-shirt lies 7 mm off the chest, its copy 3 mm; at the hem both hang alike.
    const float UnderDepth = 0.003f, UnderLining = 0.001f, UnderLoose = 0.004f, UnderFold = 0.01f, UnderReach = 0.1f;
    const int UnderPasses = 4;
    // A top is tight when the lowest band of it lies this close to the skin (a crop top 12 mm, a loose T-shirt 33 or more).
    const float TightHem = 0.02f, HemBand = 0.05f;
    // Heights in metres from the bodies' origin: both have it at the hips, the legs part 17 cm under it and the soles are 1 m
    // under it, while their spine joints sit 8 cm apart. Trousers are drawn in wholly down to HipsWhole, not at all from HipsNone.
    const float HipsWhole = -0.06f, HipsNone = -0.16f;
    // Between these the legs of the game's trousers and shorts have parted, and its skirts still run across.
    const float LegsFrom = -0.22f, LegsTo = -0.23f, LegsStep = 0.004f;
    // Half of the game's loosest jeans lies this close to the legs there (29 mm), rounded up.
    const float LegsLoose = 0.035f;

    /// <summary>
    /// How close to the skin a garment is drawn, in metres: its outside, its lining, and how much further off (at most) what
    /// hung loose stays, over what distance. What lies within Together moves as one, so a garment's
    /// layers stay in order. Hips: it is drawn in from the hips up (trousers), not from the ribs up.
    /// </summary>
    internal readonly record struct Closeness(float Depth, float Lining, float Loose, float Fold, float Together, bool Hips = false)
    {
        public static readonly Closeness Under = new(UnderDepth, UnderLining, UnderLoose, UnderFold, 0.03f);
        public static readonly Closeness Tight = new(0.005f, 0.002f, 0.006f, 0.015f, 0.03f);
        // The game's own trousers stand 6 to 17 mm off the hips, and none of them comes through a top worn over them.
        public static readonly Closeness Trousers = new(0.007f, 0.003f, 0.004f, 0.015f, 0.03f, Hips: true);
    }

    /// <summary>Whether a top hugs the body: its hem does.</summary>
    internal static bool IsTight(IReadOnlyList<Vector3> positions, Gta6BodySkin skin)
    {
        if (positions.Count == 0)
            return false;
        float hem = positions.Min(p => p.Z) + HemBand;
        var grid = new NearestGrid([.. skin.Points]);
        var depths = positions.Where(p => p.Z <= hem).Select(p => Vector3.Distance(p, skin.Points[grid.Nearest(p)])).Order().ToList();
        return depths[depths.Count / 2] < TightHem;
    }

    /// <summary>
    /// Whether a garment for the legs is a pair of trousers or shorts lying about as close as the game's own: it reaches down
    /// to where the legs part, and no cloth there faces forward or back across the middle, as a skirt's does.
    /// </summary>
    internal static bool HasLegs(IEnumerable<(IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Indices)> meshes, Gta6BodySkin skin)
    {
        var grid = new NearestGrid([.. skin.Points]);
        var depths = new List<float>();
        float lowest = float.MaxValue;
        foreach (var (positions, indices) in meshes)
        {
            foreach (var position in positions)
            {
                lowest = Math.Min(lowest, position.Z);
                if (position.Z < HipsNone && position.Z > HipsNone - 0.1f)
                    depths.Add(Vector3.Distance(position, skin.Points[grid.Nearest(position)]));
            }
            for (int i = 0; i + 2 < indices.Count; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                if (MathF.Abs(normal.Y) <= 0.7f * normal.Length())
                    continue;
                // Where the triangle meets the middle of the body.
                float low = float.MaxValue, high = float.MinValue;
                foreach (var (start, end) in (ReadOnlySpan<(Vector3, Vector3)>)[(a, b), (b, c), (c, a)])
                    if (start.X < 0 != end.X < 0)
                    {
                        float met = start.Z + (end.Z - start.Z) * (start.X / (start.X - end.X));
                        (low, high) = (Math.Min(low, met), Math.Max(high, met));
                    }
                for (float height = LegsFrom; height > LegsTo; height -= LegsStep)
                    if (low <= height && high >= height)
                        return false;
            }
        }
        depths.Sort();
        return lowest < LegsTo && depths.Count > 0 && depths[depths.Count / 2] < LegsLoose;
    }

    /// <summary>
    /// Draws a garment in to the skin beneath it: from the lowest ribs up to between 3 and 7 mm (<see cref="Closeness.Under"/>),
    /// what hung further off staying further off, and less and less below them: the hem hangs over the trousers. Trousers are
    /// drawn in round the hips instead, less and less down the thighs. The lining may come closer than the outside. A vertex goes by the skin of its own limb. Returns how many vertices moved.
    /// </summary>
    internal static int DrawToSkin(IList<Vector3> positions, IReadOnlyList<Vector3> facing, IReadOnlyList<(int Bone, float Weight)[]> influences,
        Gta6BodySkin skin, Gta6Skeleton body, Closeness? closeness = null)
    {
        var close = closeness ?? Closeness.Under;
        if (skin.Normals is not { } normals)
            throw new ArgumentException("The skin's normals are needed.", nameof(skin));
        var limbs = LimbsOf(body);
        var shares = skin.Influences.Select(list => LimbShares([.. list.Select(entry => (Bone: body.IndexOf(entry.Bone), entry.Weight)).Where(entry => entry.Bone >= 0)], limbs)).ToArray();
        var grid = new NearestGrid([.. skin.Points]);
        float hips = HeightOf(body, "SKEL_Spine0", float.MinValue), ribs = HeightOf(body, "SKEL_Spine2", float.MinValue);
        var (none, whole) = close.Hips ? (HipsNone, HipsWhole) : (hips, ribs);
        var (placeOf, places) = PlacesOf(positions);
        var offsets = new Vector3[places.Count];
        // The skin under each place: which way it faces and how far off it is.
        var under = new (Vector3 Normal, float Depth)?[places.Count];
        var near = new List<int>();
        for (int place = 0; place < places.Count; place++)
        {
            var position = positions[places[place][0]];
            float t = whole > none ? Math.Clamp((position.Z - none) / (whole - none), 0, 1) : 1;
            if (t <= 0)
                continue;
            var own = LimbShares([.. places[place].SelectMany(v => influences[v])], limbs);
            float nearest = Vector3.Distance(position, skin.Points[grid.Nearest(position)]);
            grid.Within(position, Math.Min(nearest * 2 + 0.01f, UnderReach), near);
            near.RemoveAll(i => !SameLimbs(own, shares[i]));
            if (near.Count == 0)
                continue;
            int closest = near.MinBy(i => Vector3.DistanceSquared(position, skin.Points[i]));
            float depth = Vector3.Dot(position - skin.Points[closest], normals[closest]);
            float drawn = close.Depth + close.Loose * (1 - MathF.Exp((close.Depth - depth) / close.Fold));
            float share = t * t * (3 - 2 * t);
            offsets[place] = normals[closest] * (Math.Min(drawn - depth, 0) * share);
            under[place] = (normals[closest], depth);
        }
        var neighbours = new List<int>[places.Count];
        var together = new NearestGrid([.. places.Select(place => positions[place[0]])]);
        for (int place = 0; place < places.Count; place++)
            together.Within(positions[places[place][0]], close.Together, neighbours[place] = []);
        for (int pass = 0; pass < UnderPasses; pass++)
            offsets = [.. offsets.Select((offset, place) => neighbours[place] is { Count: > 0 } around
                ? (offset + around.Aggregate(Vector3.Zero, (sum, n) => sum + offsets[n]) / around.Count) / 2 : offset)];
        for (int place = 0; place < places.Count; place++)
        {
            if (under[place] is not { } beneath)
                continue;
            float inwards = -Vector3.Dot(offsets[place], beneath.Normal);
            // A lining, or the edge where it ends: it faces the body or along it, never out.
            bool lining = places[place].All(v => Vector3.Dot(facing[v], beneath.Normal) < 0.3f);
            float most = Math.Max(beneath.Depth - (lining ? close.Lining : close.Depth), 0);
            if (inwards > most)
                offsets[place] *= most / inwards;
        }
        int moved = 0;
        for (int v = 0; v < placeOf.Length; v++)
        {
            positions[v] += offsets[placeOf[v]];
            if (offsets[placeOf[v]] != Vector3.Zero)
                moved++;
        }
        return moved;
    }

    static float HeightOf(Gta6Skeleton body, string bone, float otherwise) =>
        body.Bones.FirstOrDefault(b => b.Name.Equals(bone, StringComparison.OrdinalIgnoreCase)) is { } found
            ? body.ToSkeleton().Bones[found.Index].Global.Translation.Z : otherwise;
}
