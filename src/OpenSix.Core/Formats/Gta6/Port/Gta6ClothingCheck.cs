using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Looks over a ported garment for what can be measured: lining that shows outside, and skin that comes out through the
/// cloth as the garment was made and in a few poses. The rest (shading, colours, how it hangs in motion) only the game shows.
/// </summary>
static class Gta6ClothingCheck
{
    /// <param name="Found">What looks wrong.</param>
    /// <param name="Unmeasured">What could not be told, and why.</param>
    public sealed record Report(IReadOnlyList<string> Found, IReadOnlyList<string> Unmeasured);

    /// <summary>A bone turned so that <paramref name="Child"/> lies that way from it; X counts away from the body, -Y is forward.</summary>
    readonly record struct Turn(string Bone, string Child, Vector3 Way);

    // Lining showing in one triangle, in square metres: a slit seen in the game was 100 mm2; specks of a few mm2 at a zip were not seen.
    const float LeastLining = 20e-6f;
    // The largest of them are named; a rig shows its inside in dozens of places.
    const int MostLinings = 5;
    // How many places of skin (15 mm apart) have to come out, and how much of what the garment covers, to be worth a look.
    const int LeastPlaces = 3;
    const float LeastShare = 0.005f;
    // Over this share of triangles by themselves, a mesh has no pieces to tell lining by.
    const float MostlyLoose = 0.5f;

    static readonly (string Name, Turn[] Turns)[] Poses =
    [
        ("with the arms down", [.. Arms(new(0.18f, 0, -1), new(0.12f, -0.15f, -1))]),
        ("with the arms held forward", [.. Arms(new(0.1f, -1, -0.1f), new(0, -1, 0))]),
        ("in a step", [new("SKEL_L_Thigh", "SKEL_L_Calf", new(0.1f, -0.6f, -1)), new("SKEL_L_Calf", "SKEL_L_Foot", new(0.05f, -0.1f, -1)),
            new("SKEL_R_Thigh", "SKEL_R_Calf", new(0.1f, 0.35f, -1)), new("SKEL_R_Calf", "SKEL_R_Foot", new(0.05f, 0.7f, -1))]),
    ];

    static readonly (string Bone, string Place)[] Places =
    [
        ("UpperArm", "upper arm"), ("Forearm", "forearm"), ("Hand", "hand"), ("Finger", "hand"), ("Clavicle", "shoulder"), ("Thigh", "thigh"), ("Calf", "calf"),
        ("Foot", "foot"), ("Toe", "foot"), ("Neck", "neck"), ("Head", "head"), ("Spine3", "chest"), ("Spine2", "chest"), ("Spine", "waist"), ("Pelvis", "hips"),
    ];

    // How high the lowest layer over the shoulders may hang (the game's own tops, rigs and backpacks: 0.5 cm at most).
    const float MostOverShoulders = 0.035f;
    // How far off the back the innermost layer of a rig or a backpack may stand (the game's rigs: 1 cm at most).
    const float MostBehindBack = 0.035f;
    // Over the tip of the nose: where glasses have their lower edge (the game's: 0.3 to 1.8 cm), and masks their upper one
    // in front, either under the eyes (1.6 to 3.3 cm) or over the forehead (13 to 14 cm).
    const float LowGlasses = -0.02f, HighGlasses = 0.03f, UnderEyes = 0.05f, OverForehead = 0.1f, HighMask = 0.16f;

    /// <summary>What is wrong with where a garment sits on the shoulders (<paramref name="skin"/>) or on the face (<paramref name="head"/>); null when nothing is.</summary>
    internal static string? Misplaced(string kind, IReadOnlyList<Vector3> positions, IReadOnlyList<int> triangles, IReadOnlyList<Vector3> skin, IReadOnlyList<Vector3> head)
    {
        if (kind is "top" or "vest" or "bag" && Gta6PedPartConverter.OverShoulders(positions, triangles, skin) is (> MostOverShoulders and var over, _))
            return $"it hangs {over * 100:F0} cm over the shoulders";
        if (kind is "vest" or "bag")
            return Gta6PedPartConverter.OffTrunk(positions, triangles, skin, back: true) is (> MostBehindBack and var off, _) ? $"it stands {off * 100:F0} cm off the back" : null;
        if (kind is not ("glasses" or "mask") || Gta6HeadFit.Marks(head) is not var (nose, _))
            return null;
        float low = positions.Min(p => p.Z) - nose.Z;
        float high = positions.Where(p => MathF.Abs(p.X) < 0.02f && p.Y < nose.Y + 0.06f).Select(p => p.Z).DefaultIfEmpty(nose.Z).Max() - nose.Z;
        return kind == "glasses" && low is < LowGlasses or > HighGlasses ? $"the lower edge of the glasses is {low * 100:F1} cm from the height of the nose's tip"
            : kind == "mask" && (low > 0 || high is > UnderEyes and < OverForehead or > HighMask) ? $"the mask reaches from {low * 100:F1} to {high * 100:F1} cm from the height of the nose's tip" : null;
    }

    static IEnumerable<Turn> Arms(Vector3 upper, Vector3 lower) =>
        from side in (string[])["L", "R"]
        from turn in (Turn[])[new($"SKEL_{side}_UpperArm", $"SKEL_{side}_Forearm", upper), new($"SKEL_{side}_Forearm", $"SKEL_{side}_Hand", lower)]
        select turn;

    /// <param name="hides">The part whose marks for covered skin the garment has: the skin that part covers isn't drawn.</param>
    public static Report Of(Gta6Drawable garment, Gta6BodySkin skin, Gta6Skeleton body, Gta6Drawable? hides = null)
    {
        var found = new List<string>();
        var unmeasured = new List<string>();
        var cloth = Gta6ClothingPort.MostDetailed(garment).Select(geometry => new Cloth(geometry, garment, body)).ToList();
        foreach (var mesh in cloth)
        {
            if (Gta6PedPartConverter.LooseTriangles(mesh.Positions.Length, mesh.Indices) > MostlyLoose)
                unmeasured.Add("lining that has folded over (the mesh is in loose triangles)");
            var showing = Gta6PedPartConverter.LiningOutside(mesh.Positions, mesh.Indices, skin).Where(show => show.Area >= LeastLining).OrderByDescending(show => show.Area).ToList();
            foreach (var (area, at) in showing.Take(MostLinings))
                found.Add($"lining shows outside the cloth: {area * 1e6f:F0} mm2 at the {PlaceOf(at, skin, body)}, {at.Z * 100:F0} cm from the hips' height");
            if (showing.Count > MostLinings)
                found.Add($"lining shows in {showing.Count - MostLinings} more places, each smaller than those");
        }
        var even = Gta6PedPartConverter.Spread(skin.Points);
        (Vector3, Vector3)[] places = [.. even.Select(i => (skin.Points[i], skin.Normals![i]))];
        var made = Gta6PedPartConverter.CoverOf(Meshes(cloth, null), places);
        var gone = hides != null ? Gta6PedPartConverter.CoverOf(Meshes(hides), places) : null;
        var under = even.Where((_, i) => made[i] != Gta6PedPartConverter.Cover.None && (gone == null || gone[i] == Gta6PedPartConverter.Cover.None)).ToArray();
        if (under.Length > 0)
        {
            Through("as it was made", null);
            foreach (var (name, turns) in Poses)
                Through(name, Pose(body, turns));
        }
        return new Report(found, [.. unmeasured.Distinct()]);

        void Through(string when, Matrix4x4[]? moved)
        {
            var at = under.Select(i => moved == null ? (skin.Points[i], skin.Normals![i]) : Moved(skin.Points[i], skin.Normals![i], [.. skin.Influences[i].Select(e => (body.IndexOf(e.Bone), e.Weight))], moved)).ToList();
            var cover = Gta6PedPartConverter.CoverOf(Meshes(cloth, moved), at);
            var through = under.Where((_, i) => cover[i] == Gta6PedPartConverter.Cover.Under).ToList();
            if (through.Count < Math.Max(LeastPlaces, LeastShare * under.Length))
                return;
            var most = through.GroupBy(i => PlaceOf(skin.Points[i], skin, body)).OrderByDescending(place => place.Count()).First();
            found.Add($"skin comes through the cloth {when}: {through.Count} of {under.Length} places, most at the {most.Key} ({most.Count()})");
        }
    }

    /// <summary>The share of the skin <paramref name="other"/> covers that <paramref name="garment"/> covers too.</summary>
    public static float CoversSkinOf(Gta6Drawable garment, Gta6Drawable other, Gta6BodySkin skin)
    {
        var places = Gta6PedPartConverter.Spread(skin.Points).Select(i => (skin.Points[i], skin.Normals![i])).ToList();
        var theirs = Gta6PedPartConverter.CoverOf(Meshes(other), places);
        places = [.. places.Where((_, i) => theirs[i] != Gta6PedPartConverter.Cover.None)];
        return Gta6PedPartConverter.Covered(Meshes(garment), places);
    }

    static List<(IReadOnlyList<Vector3>, IReadOnlyList<int>)> Meshes(Gta6Drawable drawable) =>
        [.. Gta6ClothingPort.MostDetailed(drawable).Select(g => ((IReadOnlyList<Vector3>)g.Positions(), (IReadOnlyList<int>)[.. g.Indices.Select(i => (int)i)]))];

    static List<(IReadOnlyList<Vector3>, IReadOnlyList<int>)> Meshes(List<Cloth> cloth, Matrix4x4[]? moved) =>
        [.. cloth.Select(mesh => (moved == null ? mesh.Positions : (IReadOnlyList<Vector3>)[.. mesh.Positions.Select((p, v) => Moved(p, Vector3.UnitZ, mesh.Bones[v], moved).Item1)], (IReadOnlyList<int>)mesh.Indices))];

    // A geometry of the garment, its vertices' bones by their index in the body.
    sealed class Cloth
    {
        public Vector3[] Positions { get; }
        public int[] Indices { get; }
        public (int Bone, float Weight)[][] Bones { get; }

        public Cloth(DrawableGeometry geometry, Gta6Drawable garment, Gta6Skeleton body)
        {
            Positions = geometry.Positions();
            Indices = [.. geometry.Indices.Select(i => (int)i)];
            Bones = new (int, float)[Positions.Length][];
            int weightAt = geometry.OffsetOf(1), indexAt = geometry.OffsetOf(2);
            var ids = garment.SkinBoneIds.GetValueOrDefault(geometry) ?? [];
            for (int v = 0; v < Bones.Length; v++)
            {
                int vertex = v * geometry.Stride;
                Bones[v] = weightAt < 0 || indexAt < 0 ? [] : [.. Enumerable.Range(0, 4)
                    .Select(k => (Slot: geometry.Vertices[vertex + indexAt + k], Weight: geometry.Vertices[vertex + weightAt + k] / 255f))
                    .Where(e => e.Weight > 0 && e.Slot < ids.Length).Select(e => (body.IndexOf(ids[e.Slot]), e.Weight))];
            }
        }
    }

    // How each bone's surroundings move from the bind pose when bones are turned, each along with all that hangs on it.
    static Matrix4x4[] Pose(Gta6Skeleton body, Turn[] turns)
    {
        var joints = body.ToSkeleton().Bones.Select(bone => bone.Global.Translation).ToArray();
        var moved = Enumerable.Repeat(Matrix4x4.Identity, joints.Length).ToArray();
        foreach (var (name, child, outward) in turns)
        {
            int bone = body.IndexOf(GtaHash.Joaat(name)), end = body.IndexOf(GtaHash.Joaat(child));
            if (bone < 0 || end < 0)
                continue;
            var pivot = Vector3.Transform(joints[bone], moved[bone]);
            var have = Vector3.Normalize(Vector3.Transform(joints[end], moved[end]) - pivot);
            var want = Vector3.Normalize(outward with { X = outward.X * MathF.Sign(joints[bone].X) });
            var axis = Vector3.Cross(have, want);
            if (axis.Length() < 1e-5f)
                continue;
            var turn = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Atan2(axis.Length(), Vector3.Dot(have, want))) *
                Matrix4x4.CreateTranslation(pivot);
            var hangs = new bool[joints.Length];
            for (int i = bone; i < joints.Length; i++)
                if (hangs[i] = i == bone || body.Bones[i].Parent is >= 0 and var parent && hangs[parent])
                    moved[i] *= turn;
        }
        return moved;
    }

    // Bones the body doesn't have leave their share to the others.
    static (Vector3, Vector3) Moved(Vector3 position, Vector3 normal, (int Bone, float Weight)[] bones, Matrix4x4[] moved)
    {
        Vector3 at = default, facing = default;
        float total = 0;
        foreach (var (bone, weight) in bones)
            if (bone >= 0)
            {
                at += Vector3.Transform(position, moved[bone]) * weight;
                facing += Vector3.TransformNormal(normal, moved[bone]) * weight;
                total += weight;
            }
        return total > 0 && facing.LengthSquared() > 1e-8f ? (at / total, Vector3.Normalize(facing)) : (position, normal);
    }

    // Where on the body a point is, in words: by the bone the nearest skin hangs on most.
    static string PlaceOf(Vector3 at, Gta6BodySkin skin, Gta6Skeleton body)
    {
        int nearest = Enumerable.Range(0, skin.Points.Count).MinBy(i => Vector3.DistanceSquared(skin.Points[i], at));
        for (int bone = body.IndexOf(skin.Influences[nearest].MaxBy(e => e.Weight).Bone); bone >= 0; bone = body.Bones[bone].Parent)
            if (body.Bones[bone].Name is var name && name.StartsWith("SKEL_", StringComparison.Ordinal) && Places.FirstOrDefault(p => name.Contains(p.Bone, StringComparison.Ordinal)).Place is { } place)
                return name.StartsWith("SKEL_L_", StringComparison.Ordinal) ? $"left {place}" : name.StartsWith("SKEL_R_", StringComparison.Ordinal) ? $"right {place}"
                    : skin.Normals![nearest].Y < -0.5f ? $"front of the {place}" : skin.Normals![nearest].Y > 0.5f ? $"back of the {place}" : $"side of the {place}";
        return "body";
    }
}
