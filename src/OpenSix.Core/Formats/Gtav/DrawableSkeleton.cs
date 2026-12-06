using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// A crBone as openFormats carries it. Parent and Mirror are bone indices. Flags holds the twelve degree-of-freedom
/// bits; the has-children bit is derived from the hierarchy.
/// </summary>
internal sealed record DrawableBone(string Name, ushort Id, int Parent, int Mirror, ushort Flags,
    Vector4 Rotation, Vector3 Offset, Vector3 Scale);

/// <summary>A Legacy crSkeletonData whose bones are in depth-first hierarchy order.</summary>
internal sealed record DrawableSkeleton(IReadOnlyList<DrawableBone> Bones, uint DataCrc)
{
    public const ushort OpenFormatsFlags = 0x0FFF;
    const ushort HasChildren = 0x1000;
    const ulong SkeletonType = 0x140611CA0;
    const int HeaderSize = 0x70;
    const int BoneSize = 0x50;

    public bool ContentEquals(DrawableSkeleton other) => DataCrc == other.DataCrc && Bones.SequenceEqual(other.Bones);

    /// <summary>The openFormats data CRC: flags and ID, offset, rotation and scale of every bone (0x11788F0).</summary>
    public static uint ComputeDataCrc(IReadOnlyList<DrawableBone> bones)
    {
        var flags = StoredFlags(bones);
        uint crc = 0;
        Span<byte> record = stackalloc byte[56];
        for (int index = 0; index < bones.Count; index++)
        {
            var bone = bones[index];
            record.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(record, flags[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], bone.Id);
            WriteVector(record[8..], new Vector4(bone.Offset, 0));
            WriteVector(record[24..], bone.Rotation);
            WriteVector(record[40..], new Vector4(bone.Scale, 1));
            crc = Crc32.Append(crc, record);
        }
        return crc;
    }

    public static DrawableSkeleton Read(Rsc7Resource resource, ulong pointer)
    {
        var header = resource.Resolve(pointer, HeaderSize);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x5E..]);
        if (count == 0)
            throw new InvalidDataException("The drawable skeleton has no bones.");
        var data = resource.ResolveToEnd(BinaryPrimitives.ReadUInt64LittleEndian(header[0x20..]));
        if (data.Length < count * BoneSize)
            throw new InvalidDataException("The drawable skeleton's bone array extends past its segment.");

        var bones = new DrawableBone[count];
        var nextSibling = new int[count];
        var ids = new HashSet<ushort>();
        for (int index = 0; index < count; index++)
        {
            var bone = data.Slice(index * BoneSize, BoneSize);
            ulong namePointer = BinaryPrimitives.ReadUInt64LittleEndian(bone[0x38..]);
            string name = namePointer == 0 ? "" : resource.ReadString(namePointer);
            CheckName(name);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(bone[0x40..]);
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bone[0x44..]);
            int mirror = BinaryPrimitives.ReadUInt16LittleEndian(bone[0x46..]);
            int parent = BinaryPrimitives.ReadInt16LittleEndian(bone[0x32..]);
            nextSibling[index] = BinaryPrimitives.ReadInt16LittleEndian(bone[0x30..]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(bone[0x42..]) != index || mirror >= count || parent < -1 || parent >= count ||
                (index == 0) != (parent < 0) || nextSibling[index] < -1 || nextSibling[index] >= count)
                throw new InvalidDataException($"The skeleton bone '{name}' has an invalid index, parent or mirror.");
            if ((flags & 0xE000) != 0)
                throw new NotSupportedException($"The skeleton bone '{name}' uses flags outside the openFormats list.");
            if (!ids.Add(id))
                throw new InvalidDataException($"The skeleton repeats bone ID {id}.");
            bones[index] = new DrawableBone(name, id, parent, mirror, (ushort)(flags & OpenFormatsFlags), ReadVector(bone),
                ReadVector3(bone[0x10..]), ReadVector3(bone[0x20..]));
        }
        CheckExportOrder(bones, nextSibling);
        return new DrawableSkeleton(bones, BinaryPrimitives.ReadUInt32LittleEndian(header[0x58..]));
    }

    /// <summary>
    /// openFormats writes children from the first bone naming the parent along the sibling chain, and import numbers
    /// bones in the order it reads them. Only a skeleton already in that order keeps its indices, which blend indices
    /// and rigid model bindings depend on.
    /// </summary>
    static void CheckExportOrder(DrawableBone[] bones, int[] nextSibling)
    {
        int expected = 0;
        var stack = new Stack<int>();
        stack.Push(0);
        while (stack.Count > 0)
        {
            int index = stack.Pop();
            if (index != expected++ || expected > bones.Length)
                throw new NotSupportedException("The skeleton's bones are not in hierarchy order, so openFormats would renumber them.");
            var children = new List<int>();
            int child = Array.FindIndex(bones, bone => bone.Parent == index);
            for (; child >= 0 && children.Count < bones.Length; child = nextSibling[child])
            {
                if (bones[child].Parent != index)
                    throw new InvalidDataException("The skeleton's sibling chain crosses parents.");
                children.Add(child);
            }
            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }
        if (expected != bones.Length)
            throw new NotSupportedException("The skeleton contains bones outside the hierarchy of its root.");
    }

    internal static void CheckName(string name)
    {
        if (name.Length == 0 || name.Any(character => character <= ' ' || character > '~' || character is '{' or '}'))
            throw new InvalidDataException($"The skeleton bone name '{name}' cannot be written to openFormats.");
    }

    /// <summary>Validates the hierarchy order that import produces and the bone references.</summary>
    public void Validate()
    {
        if (Bones.Count is 0 or > ushort.MaxValue)
            throw new InvalidDataException("The skeleton needs between 1 and 65535 bones.");
        var ids = new HashSet<ushort>();
        for (int index = 0; index < Bones.Count; index++)
        {
            var bone = Bones[index];
            CheckName(bone.Name);
            if ((index == 0) != (bone.Parent < 0) || bone.Parent >= index || bone.Mirror < 0 || bone.Mirror >= Bones.Count ||
                (bone.Flags & ~OpenFormatsFlags) != 0 || !ids.Add(bone.Id) || !IsFinite(bone.Rotation) ||
                !IsFinite(new Vector4(bone.Offset, 0)) || !IsFinite(new Vector4(bone.Scale, 0)))
                throw new InvalidDataException($"The skeleton bone '{bone.Name}' is invalid.");
            // Depth-first order: a bone's parent is the previous bone or one of its ancestors.
            if (index > 0)
            {
                int ancestor = index - 1;
                while (ancestor >= 0 && ancestor != bone.Parent)
                    ancestor = Bones[ancestor].Parent;
                if (ancestor < 0)
                    throw new InvalidDataException($"The skeleton bone '{bone.Name}' is out of hierarchy order.");
            }
        }
    }

    /// <summary>
    /// Writes the skeleton and the data OpenIV's importer regenerates: bone tree links, the ID map, child/parent
    /// quads, the local and inverse world matrices and the CRCs (crSkeletonDataImportWorker.Import, 0x191B644).
    /// </summary>
    public Rsc7Builder.Block Write(Rsc7Builder builder)
    {
        Validate();
        int count = Bones.Count;
        var flags = StoredFlags(Bones);
        var header = builder.Add(new byte[HeaderSize]);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Data, SkeletonType);
        var bones = builder.Add(new byte[count * BoneSize]);
        var inverse = builder.Add(new byte[count * 64]);
        var local = builder.Add(new byte[count * 64]);
        var parents = builder.Add(new byte[Align(count * 2, 16)]);
        builder.Pointer(header, 0x20, bones);
        builder.Pointer(header, 0x28, inverse);
        builder.Pointer(header, 0x30, local);
        builder.Pointer(header, 0x38, parents);

        var nextSibling = new int[count];
        Array.Fill(nextSibling, -1);
        var lastChild = new int[count];
        Array.Fill(lastChild, -1);
        var world = new Matrix4x4[count];
        for (int index = 0; index < count; index++)
        {
            var bone = Bones[index];
            if (bone.Parent >= 0)
            {
                if (lastChild[bone.Parent] >= 0)
                    nextSibling[lastChild[bone.Parent]] = index;
                lastChild[bone.Parent] = index;
            }
            world[index] = Rotation(bone.Rotation) * Matrix4x4.CreateTranslation(bone.Offset);
            if (bone.Parent >= 0)
                world[index] *= world[bone.Parent];
        }
        for (int index = 0; index < count; index++)
        {
            var bone = Bones[index];
            int at = index * BoneSize;
            var span = bones.Data.AsSpan(at, BoneSize);
            WriteVector(span, bone.Rotation);
            WriteVector(span[0x10..], new Vector4(bone.Offset, 0));
            WriteVector(span[0x20..], new Vector4(bone.Scale, 1));
            BinaryPrimitives.WriteInt16LittleEndian(span[0x30..], (short)nextSibling[index]);
            BinaryPrimitives.WriteInt16LittleEndian(span[0x32..], (short)bone.Parent);
            builder.Pointer(bones, at + 0x38, builder.Add(Encoding.ASCII.GetBytes(bone.Name + "\0"), alignment: 1));
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x40..], flags[index]);
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x42..], (ushort)index);
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x44..], bone.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(span[0x46..], (ushort)bone.Mirror);
            BinaryPrimitives.WriteInt16LittleEndian(parents.Data.AsSpan(index * 2), (short)bone.Parent);
            WriteMatrix(local.Data.AsSpan(index * 64), LocalTransform(bone));
            if (!Matrix4x4.Invert(world[index], out var inverted))
                throw new InvalidDataException($"The skeleton bone '{bone.Name}' has a singular world transform.");
            WriteMatrix(inverse.Data.AsSpan(index * 64), inverted);
        }

        uint[]? mapOrder = null;
        if (count > 1)
        {
            mapOrder = AddBoneMap(builder, header);
            var quads = ChildParentIndices();
            var childParents = builder.Add(new byte[Align(quads.Length * 2, 16)]);
            for (int index = 0; index < quads.Length; index++)
                BinaryPrimitives.WriteUInt16LittleEndian(childParents.Data.AsSpan(index * 2), quads[index]);
            builder.Pointer(header, 0x40, childParents);
            BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x60), checked((ushort)quads.Length));
        }

        uint idCrc = 0, flagsCrc = 0;
        Span<byte> pair = stackalloc byte[8];
        for (int index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pair, flags[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(pair[4..], Bones[index].Id);
            idCrc = Crc32.Append(idCrc, pair);
        }
        // CalculateBoneFlagsCrc (0x11786A8) visits bones in ID map order when the map exists.
        foreach (uint index in mapOrder ?? Enumerable.Range(0, count).Select(index => (uint)index))
        {
            ushort value = flags[index];
            uint locks = ((value & 0x70) == 0x70 ? 1u : 0) | ((value & 7) == 7 ? 2u : 0) | ((value & 0x700) == 0x700 ? 4u : 0);
            BinaryPrimitives.WriteUInt32LittleEndian(pair, locks);
            BinaryPrimitives.WriteUInt32LittleEndian(pair[4..], Bones[(int)index].Id);
            flagsCrc = Crc32.Append(flagsCrc, pair);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(header.Data.AsSpan(0x50), idCrc);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Data.AsSpan(0x54), flagsCrc);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Data.AsSpan(0x58), DataCrc == uint.MaxValue ? ComputeDataCrc(Bones) : DataCrc);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x5C), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x5E), (ushort)count);
        return header;
    }

    /// <summary>
    /// The ID-to-index hash map: a prime bucket count from pgMap64.GetOptimalSize (0x117C678), key modulo the
    /// bucket count, and each insertion placed at the head of its bucket. Returns the indices in iteration order.
    /// </summary>
    uint[] AddBoneMap(Rsc7Builder builder, Rsc7Builder.Block header)
    {
        int count = Bones.Count;
        int size = OptimalMapSize(count);
        var buckets = builder.Add(new byte[size * 8]);
        var entries = builder.Add(new byte[count * 0x10]);
        var heads = new int[size];
        Array.Fill(heads, -1);
        var next = new int[count];
        for (int index = 0; index < count; index++)
        {
            int bucket = Bones[index].Id % size;
            next[index] = heads[bucket];
            heads[bucket] = index;
            BinaryPrimitives.WriteUInt32LittleEndian(entries.Data.AsSpan(index * 0x10), Bones[index].Id);
            BinaryPrimitives.WriteUInt32LittleEndian(entries.Data.AsSpan(index * 0x10 + 4), (uint)index);
            if (next[index] >= 0)
                builder.Pointer(entries, index * 0x10 + 8, entries, next[index] * 0x10);
            builder.Pointer(buckets, bucket * 8, entries, index * 0x10);
        }
        builder.Pointer(header, 0x10, buckets);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x18), (ushort)size);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Data.AsSpan(0x1A), (ushort)count);
        header.Data[0x1F] = 1;

        var order = new List<uint>(count);
        foreach (int head in heads)
            for (int entry = head; entry >= 0; entry = next[entry])
                order.Add((uint)entry);
        return order.ToArray();
    }

    static int OptimalMapSize(int count)
    {
        ReadOnlySpan<int> primes = [11, 29, 59, 107, 191, 331, 563, 953, 1609, 2729, 4621, 7841, 13297, 22571, 38351, 65167];
        foreach (int prime in primes)
            if (count < prime)
                return prime;
        throw new InvalidDataException("The skeleton has too many bones for its ID map.");
    }

    /// <summary>
    /// Child/parent index quads, filled breadth-first from the root and padded with the last child of a group
    /// (crSkeletonData.GenerateChildParentIndices, 0x117BFAC).
    /// </summary>
    ushort[] ChildParentIndices()
    {
        int count = Bones.Count;
        var remaining = new bool[count];
        Array.Fill(remaining, true);
        remaining[0] = false;
        int left = count - 1;
        var output = new List<ushort>();
        Span<int> found = stackalloc int[4];
        int groupBase = 0, end = 0, cursor = 0, parent = 0, foundCount = 0;
        while (left > 0)
        {
            bool flush = false;
            while (!flush)
            {
                for (int bone = 1; bone < count && foundCount < 4; bone++)
                    if (remaining[bone] && Bones[bone].Parent == parent)
                        found[foundCount++] = bone;
                if (foundCount >= 4 || groupBase == 0)
                    break;
                cursor++;
                int previous = parent;
                if (cursor >= end && cursor < 8 && parent != 0)
                    parent = 0;
                else
                {
                    if (cursor >= end)
                    {
                        if (cursor < 8)
                            break;
                        end -= 4;
                        cursor = end - 4;
                    }
                    parent = output[cursor * 2];
                }
                flush = parent == previous;
            }
            if (foundCount == 0)
                throw new InvalidDataException("The skeleton's child/parent table cannot be generated.");
            for (int i = 0; i < 4; i++)
            {
                int child = found[Math.Min(i, foundCount - 1)];
                output.Add((ushort)child);
                output.Add((ushort)Bones[child].Parent);
                if (i < foundCount && remaining[child])
                {
                    remaining[child] = false;
                    left--;
                }
            }
            cursor = groupBase;
            parent = output[groupBase * 2];
            groupBase += 4;
            end = groupBase;
            foundCount = 0;
        }
        return output.ToArray();
    }

    static ushort[] StoredFlags(IReadOnlyList<DrawableBone> bones)
    {
        var flags = bones.Select(bone => (ushort)(bone.Flags & OpenFormatsFlags)).ToArray();
        foreach (var bone in bones)
            if (bone.Parent >= 0)
                flags[bone.Parent] |= HasChildren;
        return flags;
    }

    /// <summary>Rotation then translation, followed by a column scale unless it is one (CalculateBoneLocalTransform, 0x1178988).</summary>
    static Matrix4x4 LocalTransform(DrawableBone bone)
    {
        var matrix = Rotation(bone.Rotation);
        matrix.Translation = bone.Offset;
        if (bone.Scale != Vector3.One)
        {
            var scale = bone.Scale;
            matrix.M11 *= scale.X; matrix.M12 *= scale.Y; matrix.M13 *= scale.Z;
            matrix.M21 *= scale.X; matrix.M22 *= scale.Y; matrix.M23 *= scale.Z;
            matrix.M31 *= scale.X; matrix.M32 *= scale.Y; matrix.M33 *= scale.Z;
        }
        return matrix;
    }

    static Matrix4x4 Rotation(Vector4 value) => Matrix4x4.CreateFromQuaternion(new Quaternion(value.X, value.Y, value.Z, value.W));

    static bool IsFinite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
    static int Align(int size, int alignment) => Math.Max(alignment, (size + alignment - 1) & -alignment);

    static Vector4 ReadVector(ReadOnlySpan<byte> data) => new(ReadFinite(data), ReadFinite(data[4..]), ReadFinite(data[8..]), ReadFinite(data[12..]));
    static Vector3 ReadVector3(ReadOnlySpan<byte> data) => new(ReadFinite(data), ReadFinite(data[4..]), ReadFinite(data[8..]));

    static float ReadFinite(ReadOnlySpan<byte> data)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(data);
        return float.IsFinite(value) ? value : throw new InvalidDataException("The skeleton contains a non-finite value.");
    }

    static void WriteVector(Span<byte> data, Vector4 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data, value.X);
        BinaryPrimitives.WriteSingleLittleEndian(data[4..], value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(data[8..], value.Z);
        BinaryPrimitives.WriteSingleLittleEndian(data[12..], value.W);
    }

    static void WriteMatrix(Span<byte> data, Matrix4x4 value)
    {
        WriteVector(data, new Vector4(value.M11, value.M12, value.M13, value.M14));
        WriteVector(data[16..], new Vector4(value.M21, value.M22, value.M23, value.M24));
        WriteVector(data[32..], new Vector4(value.M31, value.M32, value.M33, value.M34));
        WriteVector(data[48..], new Vector4(value.M41, value.M42, value.M43, value.M44));
    }
}

/// <summary>The zlib CRC-32 OpenIV uses for skeleton signatures.</summary>
internal static class Crc32
{
    static readonly uint[] Table = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++)
            value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
        return value;
    }).ToArray();

    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte value in data)
            crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
