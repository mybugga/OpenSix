using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Hanging a garment on the bones of the skin under it (<see cref="Gta6BodySkin"/>).</summary>
public static partial class Gta6PedPartConverter
{
    // The skin points a garment vertex takes its bones from: those up to this much further off than the nearest one, more
    // where the cloth hangs loose, so its bones change gradually along it.
    const float FollowSpread = 0.012f, FollowLoose = 0.6f;
    // A skin point on a limb by more than the first share is not for a vertex on it by less than the second (the other leg
    // across the crotch, the arm beside the ribs), nor one off the limb for a vertex on it by more than the third.
    const float OnLimb = 0.25f, OffLimb = 0.03f, WhollyOnLimb = 0.75f, PointOffLimb = 0.05f;
    const int Limbs = 5;

    static readonly string[] ArmBones = ["UpperArm", "Forearm", "Hand", "Finger", "Acromion"], LegBones = ["Thigh", "Calf", "Foot", "Toe"];

    /// <summary>
    /// The influences (body bone index and weight) of garment vertices hung on the bones of the skin around them, by
    /// nearness. A vertex keeps to the limbs its own <paramref name="influences"/> are on, and keeps those where no skin
    /// near it is on them. Vertices at one place get the same ones, so seams stay shut.
    /// (Evening the weights out along the cloth as well tore collars from their lining and let the skin out at the crotch.)
    /// </summary>
    internal static (int Bone, float Weight)[][] FollowSkin(IReadOnlyList<Vector3> positions, IReadOnlyList<(int Bone, float Weight)[]> influences,
        Gta6BodySkin skin, Gta6Skeleton body)
    {
        var result = influences.ToArray();
        var limbs = LimbsOf(body);
        var points = new List<Vector3>();
        var bones = new List<(int Bone, float Weight)[]>();
        for (int i = 0; i < skin.Points.Count; i++)
        {
            var known = skin.Influences[i].Select(entry => (Bone: body.IndexOf(entry.Bone), entry.Weight)).Where(entry => entry.Bone >= 0).ToArray();
            if (known.Length == 0)
                continue;
            points.Add(skin.Points[i]);
            bones.Add(known);
        }
        if (points.Count == 0)
            return result;
        var pointShares = bones.Select(list => LimbShares(list, limbs)).ToArray();
        var grid = new NearestGrid([.. points]);
        var near = new List<int>();
        foreach (var place in Enumerable.Range(0, positions.Count).GroupBy(v => ((int)MathF.Round(positions[v].X * 1e4f),
            (int)MathF.Round(positions[v].Y * 1e4f), (int)MathF.Round(positions[v].Z * 1e4f))))
        {
            var vertices = place.ToList();
            var position = positions[vertices[0]];
            var own = LimbShares([.. vertices.SelectMany(v => influences[v])], limbs);
            float nearest = Vector3.Distance(position, points[grid.Nearest(position)]);
            float spread = Math.Max(FollowSpread, nearest * FollowLoose);
            // Further out when the nearest skin is all on other limbs.
            for (int reach = 1; reach <= 4; reach *= 2)
            {
                grid.Within(position, nearest * reach + spread * reach, near);
                near.RemoveAll(i => !SameLimbs(own, pointShares[i]));
                if (near.Count > 0)
                    break;
            }
            if (near.Count == 0)
                continue;
            float closest = near.Min(i => Vector3.Distance(position, points[i]));
            var merged = new Dictionary<int, float>();
            foreach (int i in near)
            {
                float share = Math.Max(0, 1 - (Vector3.Distance(position, points[i]) - closest) / spread);
                if (share <= 0)
                    continue;
                foreach (var (bone, weight) in bones[i])
                    merged[bone] = merged.GetValueOrDefault(bone) + weight * share * share;
            }
            float total = merged.Values.Sum();
            var followed = merged.Select(entry => (entry.Key, entry.Value / total)).ToArray();
            foreach (int v in vertices)
                result[v] = followed;
        }
        return result;
    }

    static bool SameLimbs(float[] vertex, float[] point)
    {
        for (int limb = 0; limb < Limbs; limb++)
            if (point[limb] > OnLimb && vertex[limb] < OffLimb || vertex[limb] > WhollyOnLimb && point[limb] < PointOffLimb)
                return false;
        return true;
    }

    // The share of the weight on each limb: the trunk (0), left and right arm (1, 2), left and right leg (3, 4).
    static float[] LimbShares((int Bone, float Weight)[] influences, int[] limbs)
    {
        var shares = new float[Limbs];
        float total = 0;
        foreach (var (bone, weight) in influences)
        {
            shares[bone < limbs.Length ? limbs[bone] : 0] += weight;
            total += weight;
        }
        for (int limb = 0; total > 0 && limb < Limbs; limb++)
            shares[limb] /= total;
        return shares;
    }

    // The limb each bone of the body is on, by the nearest bone of the plain skeleton above it.
    internal static int[] LimbsOf(Gta6Skeleton body)
    {
        var limbs = new int[body.Bones.Count];
        foreach (var bone in body.Bones)
        {
            string name = bone.Name;
            if (!name.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase))
            {
                limbs[bone.Index] = bone.Parent >= 0 ? limbs[bone.Parent] : 0;
                continue;
            }
            int side = name.StartsWith("SKEL_L_", StringComparison.OrdinalIgnoreCase) ? 0 : name.StartsWith("SKEL_R_", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
            if (side < 0)
                continue;
            string rest = name["SKEL_L_".Length..];
            limbs[bone.Index] = ArmBones.Any(part => rest.StartsWith(part, StringComparison.OrdinalIgnoreCase)) ? 1 + side
                : LegBones.Any(part => rest.StartsWith(part, StringComparison.OrdinalIgnoreCase)) ? 3 + side : 0;
        }
        return limbs;
    }
}
