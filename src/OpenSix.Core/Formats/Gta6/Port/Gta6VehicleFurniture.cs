using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// Whether a ported body has front seats and a steering wheel of its own. The game's cars do, and swap them for shared ones
/// at some spawns (fr36's sports seats, pmp700's small wheels); on an addon those would stand inside the model's own, unless
/// it has none.
/// </summary>
static class Gta6VehicleFurniture
{
    const string Wheel = "steeringwheel";
    static readonly string[] Seats = ["seat_dside_f", "seat_pside_f"];
    // The smallest wheel seen on a car's body is 27 cm across (contender's), the ported ones 30 to 48.
    const float WheelAcross = 0.25f;
    // From the seat's bone: a cushion 30 cm below to 15 above it, a backrest up to 60 cm behind, at half the places looked at.
    const float CushionLow = -0.3f, CushionHigh = 0.15f, BackBehind = 0.6f, Share = 0.5f;

    /// <summary>Those of the bones <paramref name="mounts"/> (joaat) at which the body has no wheel or seat of its own.</summary>
    public static HashSet<uint> Bare(byte[] data, ulong flags, uint kind, IReadOnlySet<uint> mounts)
    {
        var resource = new Gta6Resource(data, flags);
        long drawable = kind == Gta6DrawableFile.FragmentKind ? resource.PointerAt(0x18) : 0;
        var skeleton = Gta6Skeleton.Read(resource, resource.PointerAt(drawable + 0x18));
        var global = skeleton.ToSkeleton();
        Vector3 At(Gta6Bone bone) => global.Bones[bone.Index].Global.Translation;
        int wheel = skeleton.Bones.FirstOrDefault(b => b.Name.Equals(Wheel, StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
        var (body, wheelPoints) = Triangles(Gta6DrawableFile.Load(data, flags, kind).Drawables[0].Model.Lods[0], wheel);
        bool ownWheel = wheelPoints.Count > 0 && wheelPoints.Max(p => p.X) - wheelPoints.Min(p => p.X) >= WheelAcross;
        var seats = skeleton.Bones.Where(b => Seats.Contains(b.Name, StringComparer.OrdinalIgnoreCase)).Select(b => (At: At(b), Own: IsSeat(body, At(b)))).ToList();
        var bare = new HashSet<uint>();
        foreach (var mount in skeleton.Bones.Where(b => mounts.Contains(b.Id)))
            if (mount.Index == wheel ? !ownWheel : seats.Count == 0 || !seats.MinBy(s => Vector3.Distance(s.At, At(mount))).Own)
                bare.Add(mount.Id);
        return bare;
    }

    // A body's triangles, and the corners of those that turn with the steering wheel.
    static (List<(Vector3 A, Vector3 B, Vector3 C)> Body, List<Vector3> Wheel) Triangles(IReadOnlyList<DrawableGeometry> geometries, int wheel)
    {
        var body = new List<(Vector3, Vector3, Vector3)>();
        var turning = new List<Vector3>();
        foreach (var geometry in geometries)
        {
            var bones = Gta6VehicleBody.VertexBones(geometry);
            var points = new Vector3[geometry.VertexCount];
            for (int v = 0; v < points.Length; v++)
            {
                var at = geometry.Vertices.AsSpan(v * geometry.Stride, 12);
                points[v] = new(BinaryPrimitives.ReadSingleLittleEndian(at), BinaryPrimitives.ReadSingleLittleEndian(at[4..]), BinaryPrimitives.ReadSingleLittleEndian(at[8..]));
            }
            for (int t = 0; t + 2 < geometry.Indices.Length; t += 3)
            {
                var (a, b, c) = (geometry.Indices[t], geometry.Indices[t + 1], geometry.Indices[t + 2]);
                if (wheel >= 0 && bones[a] == wheel && bones[b] == wheel && bones[c] == wheel)
                    turning.AddRange([points[a], points[b], points[c]]);
                else
                    body.Add((points[a], points[b], points[c]));
            }
        }
        return (body, turning);
    }

    /// <summary>Whether the triangles have a cushion below and a backrest behind a seat's place (y forward, z up).</summary>
    internal static bool IsSeat(IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> triangles, Vector3 seat)
    {
        const float Above = 0.35f, Ahead = 0.1f;
        var low = seat + new Vector3(-0.2f, -BackBehind, CushionLow);
        var high = seat + new Vector3(0.2f, 0.3f, 0.6f);
        var near = triangles.Where(t => Overlaps(t, low, high)).ToList();
        float[] across = [-0.12f, -0.06f, 0, 0.06f, 0.12f], along = [-0.05f, 0.05f, 0.15f, 0.25f], up = [0.2f, 0.3f, 0.4f, 0.5f];
        int cushion = across.Sum(x => along.Count(y => Hit(near, seat + new Vector3(x, y, Above), -Vector3.UnitZ, Above - CushionLow) >= Above - CushionHigh));
        int back = across.Sum(x => up.Count(z => Hit(near, seat + new Vector3(x, Ahead, z), -Vector3.UnitY, Ahead + BackBehind) >= 0));
        return cushion >= Share * across.Length * along.Length && back >= Share * across.Length * up.Length;
    }

    static bool Overlaps((Vector3 A, Vector3 B, Vector3 C) t, Vector3 low, Vector3 high)
    {
        var (min, max) = (Vector3.Min(t.A, Vector3.Min(t.B, t.C)), Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        return min.X <= high.X && max.X >= low.X && min.Y <= high.Y && max.Y >= low.Y && min.Z <= high.Z && max.Z >= low.Z;
    }

    // How far the first triangle lies along a ray; NaN (which compares as neither) when none does within reach.
    static float Hit(List<(Vector3 A, Vector3 B, Vector3 C)> triangles, Vector3 from, Vector3 along, float reach)
    {
        float nearest = float.NaN;
        foreach (var (a, b, c) in triangles)
        {
            var (ab, ac) = (b - a, c - a);
            var side = Vector3.Cross(along, ac);
            float scale = Vector3.Dot(ab, side);
            if (MathF.Abs(scale) < 1e-9f)
                continue;
            float u = Vector3.Dot(from - a, side) / scale;
            var other = Vector3.Cross(from - a, ab);
            float v = Vector3.Dot(along, other) / scale, distance = Vector3.Dot(ac, other) / scale;
            if (u >= 0 && v >= 0 && u + v <= 1 && distance > 0 && distance <= reach && !(distance >= nearest))
                nearest = distance;
        }
        return nearest;
    }
}
