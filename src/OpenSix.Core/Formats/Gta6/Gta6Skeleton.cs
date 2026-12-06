using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A bone of a GTA VI skeleton in its bind pose, relative to its parent. <see cref="Id"/> is the joaat hash of the bone's
/// name, which is how the game's clip dictionaries (<c>.zcd</c>) address bones; <see cref="Tag"/> is GTA V's 16-bit bone tag
/// for the same name, which the game still stores.
/// </summary>
public sealed record Gta6Bone(int Index, string Name, uint Id, ushort Tag, int Parent, Quaternion Rotation, Vector3 Translation,
    Vector3 Scale)
{
    public Matrix4x4 Local => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
}

/// <summary>A GTA VI drawable's skeleton (crSkeletonData).</summary>
public sealed class Gta6Skeleton
{
    const int BoneSize = 0x50;

    public IReadOnlyList<Gta6Bone> Bones { get; }

    Dictionary<uint, int>? indexById;

    internal Gta6Skeleton(IReadOnlyList<Gta6Bone> bones) => Bones = bones;

    /// <summary>The index of the bone with the given id (the joaat of its name), or -1.</summary>
    public int IndexOf(uint id)
    {
        if (indexById == null)
        {
            var map = new Dictionary<uint, int>(Bones.Count);
            foreach (var bone in Bones)
                map.TryAdd(bone.Id, bone.Index);
            indexById = map;
        }
        return indexById.GetValueOrDefault(id, -1);
    }

    /// <summary>Bone id (the joaat hash of the bone's name, as clip dictionary tracks store it) to the bone's name.</summary>
    public IReadOnlyDictionary<uint, string> BoneNames() => BuildBoneNames([this]);

    /// <summary>
    /// Bone id to name for every bone of the given skeletons, e.g. a ped's body and its clothing. The first skeleton that
    /// names a bone wins.
    /// </summary>
    public static IReadOnlyDictionary<uint, string> BuildBoneNames(IEnumerable<Gta6Skeleton?> skeletons)
    {
        var names = new Dictionary<uint, string>();
        foreach (var skeleton in skeletons)
            foreach (var bone in skeleton?.Bones ?? [])
                if (bone.Name.Length > 0)
                    names.TryAdd(bone.Id, bone.Name);
        return names;
    }

    /// <summary>The skeleton as the model viewer shows it, with each bone's global bind pose resolved.</summary>
    public Skeleton ToSkeleton()
    {
        var skeleton = new Skeleton();
        foreach (var bone in Bones)
        {
            var converted = new Bone(bone.Name, bone.Tag, bone.Parent, bone.Local);
            // Parents always come before their children (checked while reading).
            converted.Global = bone.Parent >= 0 ? converted.Local * skeleton.Bones[bone.Parent].Global : converted.Local;
            skeleton.Bones.Add(converted);
        }
        return skeleton;
    }

    // crSkeletonData: +18 u32 bone map size, +20 bone map ({u32 bone id; u32 index}, FFFFFFFF when empty), +28 bones,
    // +30 inverse bind matrices, +38 bind matrices, +40 parent indices (i16), +48 packed name table, +6C u16 bone count.
    // Bone (0x50): +00 rotation (quaternion), +10 translation, +1C u32 id = joaat(name), +20 scale, +30 name, +40 u32
    // flags, +44 i16 next sibling, +46 i16 parent, +48 u16 index, +4A u16 GTA V bone tag.
    internal static Gta6Skeleton Read(Gta6Resource resource, long offset)
    {
        var header = resource.Slice(offset, 0x80);
        int count = Gta6Resource.U16(header[0x6C..]);
        if (count == 0)
            return new Gta6Skeleton([]);
        var bones = resource.Slice(resource.Pointer(header[0x28..]), count * BoneSize);
        long parentsAt = resource.Pointer(header[0x40..], optional: true);
        ReadOnlySpan<byte> parents = parentsAt < 0 ? [] : resource.Slice(parentsAt, count * 2);
        var result = new Gta6Bone[count];
        for (int i = 0; i < count; i++)
        {
            var bone = bones.Slice(i * BoneSize, BoneSize);
            long nameAt = resource.Pointer(bone[0x30..], optional: true);
            string name = nameAt < 0 ? "" : resource.ReadString(nameAt);
            uint id = Gta6Resource.U32(bone[0x1C..]);
            int parent = Gta6Resource.I16(bone[0x46..]);
            if (parent < -1 || parent >= i || (parents.Length > 0 && Gta6Resource.I16(parents[(i * 2)..]) != parent))
                throw new InvalidDataException($"Bone {i} of the skeleton has an invalid parent.");
            if (name.Length > 0 && GtaHash.Joaat(name) != id)
                throw new InvalidDataException($"Bone {name}'s id is not the hash of its name.");
            result[i] = new Gta6Bone(i, name, id, Gta6Resource.U16(bone[0x4A..]), parent,
                new Quaternion(Gta6Resource.ReadVector3(bone), Gta6Resource.F32(bone[0x0C..])), Gta6Resource.ReadVector3(bone[0x10..]),
                Gta6Resource.ReadVector3(bone[0x20..]));
        }
        return new Gta6Skeleton(result);
    }
}
