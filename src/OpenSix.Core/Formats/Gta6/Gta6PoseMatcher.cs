using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI pose matcher dictionary (<c>.zpmd</c>, RPF9 resource type 69, <c>anim/posematchers/standard_poses.rpf</c>):
/// pose matchers (<c>pack:/male.pmdb</c>) holding a set of standard poses, each a frame of a clip reduced to the positions
/// of a few weighted bones, against which the game finds the pose closest to a ragdoll or animated body (to pick the
/// get-up or blend-in clip).
/// </summary>
public sealed class Gta6PoseMatcher
{
    public const uint ResourceKind = 69;

    public string Name { get; }
    public uint Hash { get; }
    public IReadOnlyList<Gta6PoseMatcherSet> Matchers { get; }

    Gta6PoseMatcher(string name, uint hash, IReadOnlyList<Gta6PoseMatcherSet> matchers) => (Name, Hash, Matchers) = (name, hash, matchers);

    // Root (0x70), laid out as a clip dictionary's: +00 u64 0, +08 page map, +38 atString name, +48 atMap<u64 key,
    // Matcher*>, +68 u32 joaat(name).
    public static Gta6PoseMatcher Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        if (resource.U64(0) != 0)
            throw new InvalidDataException("This is not a GTA VI pose matcher.");
        var matchers = resource.Map(0x48).OrderBy(entry => entry.Value)
            .Select(entry => Gta6PoseMatcherSet.Read(resource, entry.Value, entry.Key)).ToArray();
        return new Gta6PoseMatcher(resource.AtString(0x38) ?? "", resource.U32(0x68), matchers);
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("PoseMatcherDictionary");
        xml.Text("Name", Name);
        xml.Open("PoseMatchers");
        foreach (var matcher in Matchers)
            xml.Part("Item", () => matcher.Write(xml));
        xml.Close();
        xml.Close();
    }
}

/// <summary>
/// One pose matcher: the bones a pose is compared by (each with two weights), the skeleton and the poses.
/// </summary>
/// <param name="SampleInterval">Seconds between the two samples of each bone a pose holds (1/30).</param>
public sealed record Gta6PoseMatcherSet(ulong Key, string Name, IReadOnlyList<Gta6PoseMatcherBone> Bones, Gta6Skeleton? Skeleton,
    IReadOnlyList<Gta6Pose> Poses, float SampleInterval, uint Value, uint Hash, uint Flag)
{
    // Matcher: +10 u32 ref count, +18 root*, +20 atArray<Pose*>, +30 atArray<{u32 bone id; f32 weight; f32 1/weight;
    // u32 0}>, +40 atString name, +50 crSkeletonData*, +58 an object pointing back at the matcher [unknown], +60
    // u32 key, u32 root hash, +68 f32 sample interval, +6C u32, +70 u32 hash, +74 u32 1.
    internal static Gta6PoseMatcherSet Read(Gta6Resource resource, long offset, ulong key)
    {
        string name = resource.AtString(offset + 0x40) ?? "";
        int boneCount = resource.U16(offset + 0x38);
        if (boneCount > resource.U16(offset + 0x3A))
            throw new InvalidDataException($"Pose matcher {name}'s bone count exceeds its capacity.");
        long boneItems = boneCount == 0 ? -1 : resource.PointerAt(offset + 0x30);
        var bones = new Gta6PoseMatcherBone[boneCount];
        for (int i = 0; i < boneCount; i++)
        {
            var bone = resource.Slice(boneItems + i * 16L, 16);
            bones[i] = new Gta6PoseMatcherBone(Gta6Resource.U32(bone), Gta6Resource.F32(bone[4..]), Gta6Resource.F32(bone[8..]));
        }
        var poses = resource.PointerArray(offset + 0x20).Select(pose => Gta6Pose.Read(resource, pose, bones.Length)).ToArray();
        long skeletonAt = resource.PointerAt(offset + 0x50);
        return new Gta6PoseMatcherSet(key, name, bones, skeletonAt < 0 ? null : Gta6Skeleton.Read(resource, skeletonAt), poses,
            resource.F32(offset + 0x68), resource.U32(offset + 0x6C), resource.U32(offset + 0x70), resource.U32(offset + 0x74));
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("Item");
        xml.Text("Name", Name);
        xml.Value("SampleInterval", SampleInterval);
        xml.Value("Unknown_6C", Value);
        xml.HexValue("Hash", Hash);
        xml.Value("Unknown_74", Flag);
        xml.Open("Bones");
        foreach (var bone in Bones)
            xml.Empty("Item", Gta6ResourceXml.Attr("bone", xml.BoneText(bone.BoneId)) + Gta6ResourceXml.Attr("weight", bone.Weight) +
                Gta6ResourceXml.Attr("inverseWeight", bone.InverseWeight));
        xml.Close();
        if (Skeleton != null)
            Gta6MatcherReader.WriteSkeleton(xml, Skeleton);
        xml.Open("Poses");
        foreach (var pose in Poses)
        {
            xml.Open("Item");
            xml.Hash("Folder", (uint)(pose.ClipKey >> 32));
            xml.Hash("Clip", (uint)pose.ClipKey);
            xml.Value("Time", pose.Time);
            xml.Value("Unknown_0C", pose.Value);
            xml.Value("TotalWeight", pose.TotalWeight);
            xml.Vector("BoundsMin", pose.BoundsMin.X, pose.BoundsMin.Y, pose.BoundsMin.Z);
            xml.Vector("BoundsMax", pose.BoundsMax.X, pose.BoundsMax.Y, pose.BoundsMax.Z);
            xml.Text("PointsNote", "One line per point: x y z weight, two points per bone (the second half repeats the first in the game's poses).");
            xml.Floats("Points", pose.Points.SelectMany((point, i) => new[] { point.X, point.Y, point.Z, pose.Weights[i] }).ToArray(), 4);
            xml.Close();
        }
        xml.Close();
        xml.Close();
    }
}

/// <param name="Weight">The bone's weight; each pose repeats it for both of the bone's points.</param>
/// <param name="InverseWeight">1 / <paramref name="Weight"/> in all the game's data.</param>
public readonly record struct Gta6PoseMatcherBone(uint BoneId, float Weight, float InverseWeight);

/// <summary>
/// A standard pose: a frame of a clip as two points per weighted bone, in the order of the matcher's bones (the second
/// set, probably the bones a sample interval later, equals the first in all the game's poses), with each point's weight
/// and the points' bounds.
/// </summary>
public sealed record Gta6Pose(ulong ClipKey, float Time, uint Value, IReadOnlyList<Vector3> Points, IReadOnlyList<float> Weights,
    Vector3 BoundsMin, Vector3 BoundsMax, float TotalWeight)
{
    // Pose (0x30): +00 u64 clip key (as a clip dictionary's: low word the clip, high word its folder), +08 f32 time, +0C
    // u32, +20 Data*. Data (0x50): +00 atArray<vector (16 bytes)> points, +10 atArray<f32> weights, +20 vector min (w =
    // FLT_MAX), +30 vector max (w = -FLT_MAX), +40 f32 sum of the weights.
    internal static Gta6Pose Read(Gta6Resource resource, long offset, int bones)
    {
        var head = resource.Slice(offset, 0x30);
        long data = resource.Pointer(head[0x20..]);
        int count = resource.U16(data + 8), weightCount = resource.U16(data + 0x18);
        if (count != weightCount || count != bones * 2)
            throw new InvalidDataException($"A pose has {count} points and {weightCount} weights for {bones} bones.");
        var points = new Vector3[count];
        var weights = new float[count];
        long pointItems = count == 0 ? -1 : resource.PointerAt(data), weightItems = count == 0 ? -1 : resource.PointerAt(data + 0x10);
        for (int i = 0; i < count; i++)
        {
            points[i] = Gta6Resource.ReadVector3(resource.Slice(pointItems + i * 16L, 12));
            weights[i] = resource.F32(weightItems + i * 4L);
        }
        return new Gta6Pose(BitConverter.ToUInt64(head), Gta6Resource.F32(head[8..]), Gta6Resource.U32(head[0x0C..]), points, weights,
            Gta6Resource.ReadVector3(resource.Slice(data + 0x20, 12)), Gta6Resource.ReadVector3(resource.Slice(data + 0x30, 12)), resource.F32(data + 0x40));
    }
}
