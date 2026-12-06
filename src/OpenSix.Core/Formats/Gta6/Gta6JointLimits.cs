using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A GTA VI joint limit dictionary (<c>.zjd</c>, RPF9 resource type 77, <c>anim/jlimits.rpf</c>): the rotation limits the
/// IK solvers keep bones within, in named sets (<c>ik_biped.zjd</c>: <c>default</c>, <c>defaultfirstperson</c>,
/// <c>defaultanklehighheel</c>...; <c>ik_quadruped.zjd</c>: <c>dog</c>, <c>horse</c>...). Each limit bounds a bone's twist
/// and its swing, the swing as an angle in up to eight directions around the bone.
/// </summary>
public sealed class Gta6JointLimits
{
    public const uint ResourceKind = 77;

    public IReadOnlyList<Gta6JointLimitSet> Sets { get; }

    Gta6JointLimits(IReadOnlyList<Gta6JointLimitSet> sets) => Sets = sets;

    // The root is a pgDictionary (+20 hashes, +30 set pointers), each hash the joaat of the set's name.
    public static Gta6JointLimits Load(byte[] data, ulong resourceFlags)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        return new Gta6JointLimits(resource.Dictionary(0).Select(item => Gta6JointLimitSet.Read(resource, item.Offset, item.Hash)).ToArray());
    }

    internal void Write(Gta6ResourceXml xml)
    {
        xml.Open("JointLimitDictionary");
        xml.Open("Sets");
        foreach (var set in Sets)
        {
            xml.Open("Item");
            xml.Text("Name", set.Name);
            xml.HexValue("Signature", set.Signature);
            xml.Open("Limits");
            foreach (var limit in set.Limits)
            {
                xml.Open("Item");
                xml.Bone("BoneId", limit.BoneId);
                xml.HexValue("Flags", limit.Flags);
                xml.Vector("ZeroRotation", limit.ZeroRotation.X, limit.ZeroRotation.Y, limit.ZeroRotation.Z, limit.ZeroRotation.W);
                xml.Empty("Twist", Gta6ResourceXml.Attr("min", limit.TwistMin) + Gta6ResourceXml.Attr("max", limit.TwistMax));
                if (limit.Swing.Count == 0)
                    xml.Empty("Swing");
                else
                {
                    xml.Open("Swing");
                    foreach (var swing in limit.Swing)
                        xml.Empty("Item", Gta6ResourceXml.Attr("min", swing.Min) + Gta6ResourceXml.Attr("max", swing.Max) +
                            Gta6ResourceXml.Attr("angle", swing.Angle));
                    xml.Close();
                }
                xml.Close();
            }
            xml.Close();
            xml.Close();
        }
        xml.Close();
        xml.Close();
    }
}

/// <summary>A named set of joint limits, one per bone.</summary>
/// <param name="Signature">A hash stored with the set; sets with the same limits share it.</param>
public sealed record Gta6JointLimitSet(string Name, uint Hash, uint Signature, IReadOnlyList<Gta6JointLimit> Limits)
{
    // Set (0x70): +00 u64 0, +10 u32 ref count, +18 u32 count, +1C u32 capacity, +20 Limit* (0x90 each), +58 atString name,
    // +68 u32 signature.
    internal static Gta6JointLimitSet Read(Gta6Resource resource, long offset, uint hash)
    {
        uint count = resource.U32(offset + 0x18);
        if (count > resource.U32(offset + 0x1C))
            throw new InvalidDataException("A GTA VI joint limit set's count exceeds its capacity.");
        long items = count == 0 ? -1 : resource.PointerAt(offset + 0x20);
        var limits = new Gta6JointLimit[count];
        for (int i = 0; i < count; i++)
            limits[i] = Gta6JointLimit.Read(resource, items + i * 0x90L);
        return new Gta6JointLimitSet(resource.AtString(offset + 0x58) ?? "", hash, resource.U32(offset + 0x68), limits);
    }
}

/// <summary>
/// One bone's limit. <see cref="TwistMin"/>..<see cref="TwistMax"/> (radians) bounds the rotation about the bone's axis —
/// for a hinge (knees, elbows, toes: flag 0x200) the bend itself; the swing entries bound the rotation away from it, one
/// angle per direction around the bone (4 or 8; mirrored between left and right bones).
/// </summary>
public sealed record Gta6JointLimit(uint BoneId, uint Flags, Quaternion ZeroRotation, float TwistMin, float TwistMax, IReadOnlyList<Gta6JointSwing> Swing)
{
    public const int MaxSwing = 8;

    // Limit (0x90): +00 quaternion, +10 f32 twist min, +14 twist max, +18 eight {f32 min, f32 max, f32 angle}, +78 u32 swing
    // count, +7C u32 flags, +80 u32 bone id, +84 12 bytes of padding.
    internal static Gta6JointLimit Read(Gta6Resource resource, long offset)
    {
        var data = resource.Slice(offset, 0x90);
        uint count = Gta6Resource.U32(data[0x78..]);
        if (count > MaxSwing)
            throw new InvalidDataException($"A GTA VI joint limit has {count} swing limits.");
        var swing = new Gta6JointSwing[count];
        for (int i = 0; i < count; i++)
        {
            var item = data[(0x18 + i * 12)..];
            swing[i] = new Gta6JointSwing(Gta6Resource.F32(item), Gta6Resource.F32(item[4..]), Gta6Resource.F32(item[8..]));
        }
        var rotation = new Quaternion(Gta6Resource.F32(data), Gta6Resource.F32(data[4..]), Gta6Resource.F32(data[8..]), Gta6Resource.F32(data[12..]));
        return new Gta6JointLimit(Gta6Resource.U32(data[0x80..]), Gta6Resource.U32(data[0x7C..]), rotation,
            Gta6Resource.F32(data[0x10..]), Gta6Resource.F32(data[0x14..]), swing);
    }
}

/// <summary>One direction of a swing limit: the angle (radians) and a range stored with it, 0..0 or -π..π in the game's data.</summary>
public readonly record struct Gta6JointSwing(float Min, float Max, float Angle);
