using System.Buffers.Binary;
using System.Numerics;
using System.Text;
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
    const int BoneSize = 0x50, MatrixSize = 0x40, SignatureAt = 0x60, PoseSignatureAt = 0x68;
    /// <summary>A bone's flags (+40) for the axes it takes from animations.</summary>
    const uint RotationFlags = 7, TranslationFlags = 0x70, ScaleFlags = 0x700;
    const uint EmptySlot = 0xFFFFFFFF;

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

    /// <summary>
    /// Moves the bone <paramref name="id"/> of the drawable resource <paramref name="data"/> (a <c>.zdr</c>) to
    /// <paramref name="position"/> in the drawable's space, turned to <paramref name="rotation"/> there when one is given, its
    /// children with it: the bone's own translation and rotation, its bind matrix and the inverse bind matrices of all of them,
    /// and the skeleton's signature. False when the drawable has no such bone.
    /// </summary>
    internal static bool MoveBone(byte[] data, ulong resourceFlags, uint id, Vector3 position, Quaternion? rotation = null)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        long header = resource.PointerAt(0x18);
        if (header < 0 || Read(resource, header) is not { } skeleton || skeleton.IndexOf(id) is not (>= 0 and var moved))
            return false;
        var globals = skeleton.ToSkeleton().Bones.Select(bone => bone.Global).ToArray();
        int parent = skeleton.Bones[moved].Parent;
        if (!Matrix4x4.Invert(parent < 0 ? Matrix4x4.Identity : globals[parent], out var toParent))
            throw new InvalidDataException("A bone's parent has no inverse transform.");
        if (!Matrix4x4.Invert(globals[moved], out var fromOld))
            throw new InvalidDataException("A bone has no inverse transform.");
        var place = globals[moved];
        if (rotation is { } turn)
            place = Matrix4x4.CreateScale(skeleton.Bones[moved].Scale) * Matrix4x4.CreateFromQuaternion(turn);
        place.Translation = position;
        long bone = resource.PointerAt(header + 0x28) + moved * BoneSize, bind = resource.PointerAt(header + 0x38) + moved * MatrixSize;
        var local = Vector3.Transform(position, toParent);
        Write(bone + 0x10, local);
        Write(bind + 0x30, local);
        if (rotation != null)
        {
            var own = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(rotation.Value) * toParent);
            Write(bone, new Vector3(own.X, own.Y, own.Z));
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(checked((int)bone) + 0x0C), own.W);
            WriteAxes(bind, place * toParent);
        }
        long inverses = resource.PointerAt(header + 0x30);
        var carried = new bool[skeleton.Bones.Count];
        for (int i = moved; i < carried.Length; i++)
        {
            carried[i] = i == moved || (skeleton.Bones[i].Parent >= 0 && carried[skeleton.Bones[i].Parent]);
            if (!carried[i])
                continue;
            if (!Matrix4x4.Invert(globals[i] * fromOld * place, out var inverse))
                throw new InvalidDataException($"Bone {i} has no inverse transform.");
            Write(inverses + i * MatrixSize + 0x30, inverse.Translation);
            if (rotation != null)
                WriteAxes(inverses + i * MatrixSize, inverse);
        }
        var bones = data.AsSpan(checked((int)resource.PointerAt(header + 0x28)), carried.Length * BoneSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(checked((int)header) + PoseSignatureAt), PoseSignature(bones));
        return true;

        void WriteAxes(long at, Matrix4x4 matrix)
        {
            Write(at, new Vector3(matrix.M11, matrix.M12, matrix.M13));
            Write(at + 0x10, new Vector3(matrix.M21, matrix.M22, matrix.M23));
            Write(at + 0x20, new Vector3(matrix.M31, matrix.M32, matrix.M33));
        }

        // The three floats only: the fourth column of a bind matrix holds other values.
        void Write(long at, Vector3 value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(checked((int)at)), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(checked((int)at) + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(checked((int)at) + 8), value.Z);
        }
    }

    /// <summary>
    /// Renames bones of the drawable resource <paramref name="data"/> (a <c>.zdr</c>), in place, so a new name is no longer than
    /// the old one: their names, ids and tags, the skeleton's bone map and name table, its signatures, and the ids the meshes'
    /// bone tables hold. One that <c>Moves</c> takes positions from animations besides rotations.
    /// </summary>
    internal static void RenameBones(byte[] data, ulong resourceFlags, params (string From, string To, bool Moves)[] names)
    {
        var resource = new Gta6Resource(data, resourceFlags);
        long header = resource.PointerAt(0x18);
        var skeleton = Read(resource, header);
        int bonesAt = checked((int)resource.PointerAt(header + 0x28)), localsAt = checked((int)resource.PointerAt(header + 0x38));
        var renamed = skeleton.Bones.Select(bone => bone.Name).ToArray();
        foreach (var (from, to, moves) in names)
        {
            int index = skeleton.IndexOf(GtaHash.Joaat(from));
            if (index < 0)
                throw new InvalidDataException($"The skeleton has no bone {from}.");
            if (to.Length > from.Length)
                throw new ArgumentException($"{to} is longer than {from}.");
            renamed[index] = to;
            var bone = data.AsSpan(bonesAt + index * BoneSize, BoneSize);
            var text = data.AsSpan(checked((int)resource.PointerAt(bonesAt + index * BoneSize + 0x30)), from.Length);
            text.Clear();
            Encoding.ASCII.GetBytes(to, text);
            uint id = GtaHash.Joaat(to);
            BinaryPrimitives.WriteUInt32LittleEndian(bone[0x1C..], id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(localsAt + index * MatrixSize + 0x3C), id);
            // The root's tag is 0 whatever its name.
            if (skeleton.Bones[index].Tag != 0)
                BinaryPrimitives.WriteUInt16LittleEndian(bone[0x4A..], Gta6BoneNames.Tag(to));
            if (moves)
                BinaryPrimitives.WriteUInt32LittleEndian(bone[0x40..], Gta6Resource.U32(bone[0x40..]) | TranslationFlags);
        }

        var bones = data.AsSpan(bonesAt, renamed.Length * BoneSize);
        var table = data.AsSpan(checked((int)resource.PointerAt(header + 0x48)));
        var tree = Gta6BoneNameTree.Build(renamed);
        int room = Gta6Resource.U16(table[2..]) + renamed.Length * 2;
        if (tree.Length > room)
            throw new InvalidDataException($"The bones' new names take {tree.Length} bytes of the name table's {room}.");
        table[..room].Clear();
        tree.CopyTo(table);
        var map = BoneMap(bones, checked((int)resource.U32(header + 0x18)));
        map.CopyTo(data.AsSpan(checked((int)resource.PointerAt(header + 0x20))));
        var signatures = data.AsSpan(checked((int)header) + SignatureAt);
        BinaryPrimitives.WriteUInt32LittleEndian(signatures, Signature(bones));
        BinaryPrimitives.WriteUInt32LittleEndian(signatures[4..], MapSignature(bones, map));
        BinaryPrimitives.WriteUInt32LittleEndian(signatures[8..], PoseSignature(bones));

        // The tables the models' vertices address bones by (+28, u16 count +14); two levels may share one.
        var ids = names.ToDictionary(name => GtaHash.Joaat(name.From), name => GtaHash.Joaat(name.To));
        var tables = new HashSet<long>();
        for (int lod = 0; lod < 4; lod++)
            foreach (long model in resource.PointerAt(0x50 + lod * 8) is >= 0 and var models ? resource.PointerArray(models) : [])
                if (resource.PointerAt(model + 0x28) is >= 0 and var held && tables.Add(held))
                    for (int i = 0; i < resource.U16(model + 0x14); i++)
                        if (ids.TryGetValue(resource.U32(held + i * 4), out uint own))
                            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(checked((int)held) + i * 4), own);
    }

    /// <summary>
    /// The skeleton's map from a bone's tag and from its id to its index, of <paramref name="slots"/> places: each key goes to
    /// the place it gives modulo their number, or to the next free one.
    /// </summary>
    internal static byte[] BoneMap(ReadOnlySpan<byte> bones, int slots)
    {
        var map = new byte[slots * 8];
        for (int slot = 0; slot < slots; slot++)
            BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(slot * 8), EmptySlot);
        for (int i = 0; i < bones.Length / BoneSize; i++)
        {
            Add(Gta6Resource.U16(bones[(i * BoneSize + 0x4A)..]), i);
            Add(Gta6Resource.U32(bones[(i * BoneSize + 0x1C)..]), i);
        }
        return map;

        void Add(uint key, int index)
        {
            int slot = (int)(key % (uint)slots);
            while (Gta6Resource.U32(map.AsSpan(slot * 8)) is var taken && taken != EmptySlot && taken != key)
                slot = (slot + 1) % slots;
            BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(slot * 8), key);
            BinaryPrimitives.WriteUInt32LittleEndian(map.AsSpan(slot * 8 + 4), (uint)index);
        }
    }

    /// <summary>The signature of a skeleton's bones: CRC-32 of each one's flags and id.</summary>
    internal static uint Signature(ReadOnlySpan<byte> bones)
    {
        uint crc = 0;
        for (; !bones.IsEmpty; bones = bones[BoneSize..])
            crc = Crc32.Append(Crc32.Append(crc, bones.Slice(0x40, 4)), bones.Slice(0x1C, 4));
        return crc;
    }

    /// <summary>
    /// The signature of a skeleton's bone map: CRC-32 of what each filled place's bone takes from animations (1 positions,
    /// 2 rotations, 4 scales) and its id, in the map's order, so every bone counts twice, by its tag and by its id.
    /// </summary>
    internal static uint MapSignature(ReadOnlySpan<byte> bones, ReadOnlySpan<byte> map)
    {
        uint crc = 0;
        Span<byte> kinds = stackalloc byte[4];
        for (; !map.IsEmpty; map = map[8..])
        {
            if (Gta6Resource.U32(map) == EmptySlot)
                continue;
            var bone = bones.Slice(checked((int)Gta6Resource.U32(map[4..])) * BoneSize, BoneSize);
            uint flags = Gta6Resource.U32(bone[0x40..]);
            BinaryPrimitives.WriteUInt32LittleEndian(kinds,
                ((flags & TranslationFlags) != 0 ? 1u : 0) | ((flags & RotationFlags) != 0 ? 2u : 0) | ((flags & ScaleFlags) != 0 ? 4u : 0));
            crc = Crc32.Append(Crc32.Append(crc, kinds), bone.Slice(0x1C, 4));
        }
        return crc;
    }

    /// <summary>
    /// The signature of a skeleton's bones with their bind pose: CRC-32 of each bone's flags, id, translation (its fourth value
    /// the id again), rotation and scale. The game's skeletons of the same bones in other places differ in it alone of their
    /// three signatures, so one whose bones moved must not keep the signature of the one it was made from.
    /// </summary>
    internal static uint PoseSignature(ReadOnlySpan<byte> bones)
    {
        uint crc = 0;
        for (; !bones.IsEmpty; bones = bones[BoneSize..])
        {
            crc = Crc32.Append(crc, bones.Slice(0x40, 4));
            crc = Crc32.Append(crc, bones.Slice(0x1C, 4));
            crc = Crc32.Append(crc, bones.Slice(0x10, 0x10));
            crc = Crc32.Append(crc, bones[..0x10]);
            crc = Crc32.Append(crc, bones.Slice(0x20, 0x10));
        }
        return crc;
    }

    /// <summary>Writes <see cref="PoseSignature"/> anew into a skeleton at <paramref name="header"/> of <paramref name="data"/>, whose bones were moved.</summary>
    internal static void Sign(Gta6Resource resource, byte[] data, long header)
    {
        var bones = data.AsSpan(checked((int)resource.PointerAt(header + 0x28)), resource.U16(header + 0x6C) * BoneSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(checked((int)header) + PoseSignatureAt), PoseSignature(bones));
    }

    // crSkeletonData: +18 u32 bone map size, +1C u32 keys in it, +20 bone map (BoneMap: {u32 bone tag or id; u32 index}, FFFFFFFF when empty), +28 bones,
    // +30 inverse bind matrices (of the global pose), +38 bind matrices (relative to the parent), +40 parent indices (i16), +48 name table
    // (Gta6BoneNameTree), +60 u32 Signature, +64 u32 MapSignature, +68 u32 PoseSignature, +6C u16 bone count.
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
