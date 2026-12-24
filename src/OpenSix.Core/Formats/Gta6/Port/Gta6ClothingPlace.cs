using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Tells what a garment of one of GTA V's small slots is by where its surface lies on the body. Those slots say little:
/// <c>berd</c> holds masks on the online peds, caps on Franklin and glasses on an add-on ped, <c>accs</c> anything from a
/// watch to a jacket.
/// </summary>
static class Gta6ClothingPlace
{
    /// <summary>What it is taken for (<see cref="Gta6ClothingPort.Kinds"/>), what else it could be, or why it is nothing to wear.</summary>
    internal readonly record struct Found(string? Kind, string? Or = null, string? Nothing = null);

    /// <summary>The slots whose name does not tell the kind.</summary>
    internal static bool SaysLittle(string slot) => slot is "accs" or "berd" or "task" or "teef" or "hand" or "decl";

    /// <summary>What a surface is drawn as: cloth, a print lying on another garment, or hair and other see-through strands.</summary>
    internal enum Look { Cloth, Print, Strands }

    internal readonly record struct Spot(Vector3 At, float Area, Look Look = Look.Cloth);

    static readonly HashSet<uint> Prints = [.. new[]
    {
        "ped_decal", "ped_decal_decoration", "ped_decal_exp", "ped_decal_expensive", "ped_decal_medals", "ped_decal_nodiff",
    }.Select(GtaHash.Joaat)];

    static readonly HashSet<uint> Strands = [.. new[]
    {
        "ped_alpha", "ped_hair_cutout_alpha", "ped_hair_cutout_alpha_cloth", "ped_hair_spiked", "ped_hair_spiked_enveloped",
        "ped_hair_spiked_mask", "ped_hair_spiked_noalpha",
    }.Select(GtaHash.Joaat)];

    internal static Found Of(IReadOnlyList<DrawableGeometry> geometries, IReadOnlyList<DrawableShader> shaders, Skeleton skeleton, string slot)
    {
        var spots = new List<Spot>();
        var toUsual = ToUsualPose(skeleton);
        foreach (var geometry in geometries)
        {
            uint shader = (uint)geometry.ShaderIndex < (uint)shaders.Count ? shaders[geometry.ShaderIndex].NameHash : 0;
            var look = Prints.Contains(shader) ? Look.Print : Strands.Contains(shader) ? Look.Strands : Look.Cloth;
            var at = InUsualPose(geometry, toUsual);
            for (int t = 0; t + 2 < geometry.Indices.Length; t += 3)
            {
                Vector3 a = at[geometry.Indices[t]], b = at[geometry.Indices[t + 1]], c = at[geometry.Indices[t + 2]];
                float area = Vector3.Cross(b - a, c - a).Length() / 2;
                if (area > 0)
                    spots.Add(new((a + b + c) / 3, area, look));
            }
        }
        return Of(spots, slot);
    }

    /// <summary>
    /// The same for places on GTA V's usual bind pose in metres: x to the wearer's left, y to the back, z up, the head bone at
    /// 0.64. Women's faces lie up to 7 cm lower than men's, so what is on the head is told by its shape. The limits come from
    /// seven of the game's own men and a mod; seven others, 78 garments, were then told without a wrong one.
    /// </summary>
    internal static Found Of(IReadOnlyList<Spot> all, string slot)
    {
        float whole = all.Sum(s => s.Area);
        Spot[] spots = [.. all.Where(s => s.Look != Look.Print)];
        float area = spots.Sum(s => s.Area);
        if (whole >= Empty && area < 0.02f * whole)
            return new(null, Nothing: "a print that lies on another garment");
        // A few triangles are the stand-in peds have in a slot they don't use.
        if (area < Empty || spots.Length <= 12 && area < 0.01f)
            return new(null, Nothing: "an empty stand-in, with nothing to see");
        float Share(Func<Vector3, bool> where) => spots.Where(s => where(s.At)).Sum(s => s.Area) / area;
        var low = spots.Aggregate(new Vector3(float.MaxValue), (least, s) => Vector3.Min(least, s.At));
        var high = spots.Aggregate(new Vector3(float.MinValue), (most, s) => Vector3.Max(most, s.At));
        float reach = Math.Max(-low.X, high.X);

        if (Share(p => MathF.Abs(p.X) > 0.42f && p.Z < 0.12f) > 0.9f)
        {
            float left = Share(p => p.X > 0.42f), right = Share(p => p.X < -0.42f);
            if (Math.Min(left, right) > 0.2f)
                return low.Z < -0.08f ? new("gloves") : new(null, Nothing: "something on both wrists, and there is no kind for a pair");
            return left > right ? new("watch", "bracelet") : new("bracelet", "watch");
        }
        float strands = spots.Where(s => s.Look == Look.Strands).Sum(s => s.Area) / area;
        if (high.Z < 0.78f && low.Z < 0.6f && high.Y < 0.05f && high.X - low.X > 0.07f && Share(p => p.Z > 0.5f) > 0.9f
            && (strands > 0.3f || slot == "berd" && strands > 0))
            return new(null, Nothing: slot == "teef" ? PartOfTheFace : "a beard, and there is no kind for that yet");
        if (reach < 0.25f && high.Z > 0.66f && Share(p => p.Z > 0.5f) > 0.9f && Share(p => p.Z > 0.55f) > 0.8f && Share(p => p.Z < 0.6f && p.Y > 0.03f) < 0.3f)
            return OnTheHead(low, high, Share);
        if (Share(p => p.Z is > -0.2f and < 0.68f) < 0.75f)
            return new(null, Nothing: "it hangs from the hips or legs, like a belt or a holster, and there is no kind for that yet");
        if (high.Y > 0.27f && Share(p => p.Y > 0.17f) > 0.3f)
            return new("bag");
        if (Share(p => p.Z < 0.16f) > 0.6f)
            return new(null, Nothing: "most of it lies round the waist, like a belt with pouches, and there is no kind for that yet");
        if (reach < 0.15f && high.Z > 0.5f && low.Y < -0.03f)
            return new("necklace");
        if (area < 0.25f)
            return new(null, Nothing: "small things spread over the body, like badges, and there is no kind for that yet");
        // More cloth than a jacket has: armour with pieces for the arms and legs.
        if (area > 3)
            return new("vest", "top");
        if (Share(p => MathF.Abs(p.X) > 0.27f && p.Z < 0.45f) > 0.05f)
            return new("top");
        // Gear with pouches is mostly in front; what lies close round the chest is a shirt without sleeves.
        if (Share(p => p.Y < -0.02f) > 0.65f)
            return new("vest", "top");
        var chest = spots.Where(s => s.At.Z is > 0.05f and < 0.35f).Select(s => (Side: MathF.Abs(s.At.X), s.Area)).OrderBy(s => s.Side).ToList();
        float upTo = 0.95f * chest.Sum(s => s.Area), sum = 0;
        float width = chest.FirstOrDefault(s => (sum += s.Area) >= upTo).Side;
        return width > 0.2f ? new("vest", "top") : new("top", "vest");
    }

    const string PartOfTheFace = "a part of the face, like teeth or make-up";

    // A surface under a square centimetre is none.
    const float Empty = 1e-4f;

    static Found OnTheHead(Vector3 low, Vector3 high, Func<Func<Vector3, bool>, float> share)
    {
        float wide = high.X - low.X, tall = high.Z - low.Z;
        bool front = low.Y < -0.06f;
        if (tall < 0.1f && share(p => MathF.Abs(p.X) > 0.06f && MathF.Abs(p.Y - 0.02f) < 0.06f) > 0.9f)
            return new("earrings");
        if (front && tall < 0.09f && wide > 0.12f && high.Y < 0.1f)
            return new("glasses");
        if (front && wide < 0.12f && tall < 0.15f)
            return new(null, Nothing: PartOfTheFace);
        if (!front && share(p => MathF.Abs(p.X) > 0.07f) > 0.5f)
            return new("headphones");
        // Down to the neck reach balaclavas, no hat or helmet.
        if (high.Z < 0.78f || low.Z < 0.54f)
            return new("mask");
        if (share(p => p.Z < 0.7f && p.Y < 0) < 0.12f)
            return new("hat");
        // Over the crown and the face: a helmet stands off the head, a balaclava does not.
        return wide > 0.21f ? new("hat", "mask") : new("mask", "hat");
    }

    // What takes each bone from where the skeleton has it to its place in the usual pose; a bone that pose doesn't know goes with its parent.
    static Matrix4x4[] ToUsualPose(Skeleton skeleton)
    {
        var moves = new Matrix4x4[skeleton.Bones.Count];
        for (int i = 0; i < moves.Length; i++)
        {
            var bone = skeleton.Bones[i];
            moves[i] = PedBindPose.Find(bone.Name) is { } usual && Matrix4x4.Invert(bone.Global, out var back) ? back * usual
                : bone.Parent >= 0 && bone.Parent < i ? moves[bone.Parent] : Matrix4x4.Identity;
        }
        return moves;
    }

    static Vector3[] InUsualPose(DrawableGeometry geometry, Matrix4x4[] moves)
    {
        var positions = geometry.Positions();
        int weightAt = geometry.OffsetOf(1), indexAt = geometry.OffsetOf(2);
        var palette = geometry.BonePalette.Span;
        for (int v = 0; v < positions.Length; v++)
        {
            var moved = Vector3.Zero;
            float total = 0;
            for (int k = 0; weightAt >= 0 && indexAt >= 0 && k < 4; k++)
            {
                int weight = geometry.Vertices[v * geometry.Stride + weightAt + k], slot = geometry.Vertices[v * geometry.Stride + indexAt + k];
                int bone = palette.IsEmpty ? slot : slot < palette.Length ? palette[slot] : -1;
                if (weight == 0 || (uint)bone >= (uint)moves.Length)
                    continue;
                moved += weight * Vector3.Transform(positions[v], moves[bone]);
                total += weight;
            }
            if (total > 0)
                positions[v] = moved / total;
            else if (geometry.RigidBoneIndex is { } rigid && (uint)rigid < (uint)moves.Length)
                positions[v] = Vector3.Transform(positions[v], moves[rigid]);
        }
        return positions;
    }
}
