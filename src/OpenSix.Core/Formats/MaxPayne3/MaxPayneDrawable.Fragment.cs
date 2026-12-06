using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneDrawable
{
    sealed partial class Reader
    {
        public Drawable ReadFragmentDrawable(string name)
        {
            var fragment = Resolve(Root, 0x194);
            uint primary = Word(fragment, 0xB4);
            if (!Assigned(primary))
                throw new InvalidDataException("The Max Payne 3 fragment has no intact main drawable.");

            var drawable = ReadDrawable(primary, name, useRigidPose: true, readVehicleSkeleton: true);
            var header = Resolve(primary, 0x10);
            bool useChildShaders = !Assigned(Word(header, 8));
            var (groups, childGroups) = ReadPhysicsGroups(fragment);
            drawable.FragmentGroups = groups;
            var vehicleBones = drawable.Skeleton?.Bones;
            var groupBones = new int[groups.Length];
            var matchedNames = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < groups.Length; index++)
            {
                string groupName = groups[index].Name;
                groupBones[index] = vehicleBones != null && matchedNames.Add(groupName)
                    ? vehicleBones.FindIndex(bone => bone.Name == groupName) : -1;
            }
            var collisions = new List<DrawableCollisionEntry>();
            var bounds = new CollisionBound.MaxPayneBoundsReader(Resolve);
            AddBound("Fragment root", Word(fragment, 0xF0), embedded: false);
            AddBound("Main drawable", primary, embedded: true);
            var children = ResolveArray(Word(fragment, 0xD4), fragment[0x133], 4);
            for (int index = 0; index < children.Length / 4; index++)
            {
                uint child = Word(children, index * 4);
                if (!Assigned(child))
                    continue;
                var record = Resolve(child, 0x98);
                uint intactPointer = Word(record, 0x90);
                uint damagedPointer = Word(record, 0x94);
                int group = index < childGroups.Length ? childGroups[index] : -1;
                int bone = group < 0 ? -1 : groupBones[group];
                string partName = group < 0 ? $"Part {index + 1}" : $"Child: {index}";
                if (bone >= 0)
                    partName = $"{vehicleBones![bone].Name} · {partName}";
                var intact = Assigned(intactPointer) ? ReadPart(intactPointer, index, group, bone, partName) : null;
                if (intact != null && HasGeometry(intact.Drawable))
                    drawable.Parts.Add(intact);

                if (Assigned(damagedPointer))
                    drawable.DamagedParts.Add(ReadPart(damagedPointer, index, group, bone, partName));
                AddBound($"{partName} · intact", intactPointer, embedded: true);
                AddBound($"{partName} · damaged", damagedPointer, embedded: true);
            }
            if (drawable.DamagedParts.Count != 0)
            {
                var replaced = drawable.DamagedParts.Select(part => part.SourceIndex).ToHashSet();
                foreach (var part in drawable.Parts.Where(part => !replaced.Contains(part.SourceIndex)))
                    drawable.DamagedParts.Add(part with { });
                drawable.DamagedParts.Sort((left, right) => left.SourceIndex.CompareTo(right.SourceIndex));
            }
            drawable.CollisionEntries = collisions;
            return drawable;

            void AddBound(string label, uint address, bool embedded)
            {
                if (!Assigned(address))
                    return;
                try
                {
                    if (embedded)
                        address = Word(Resolve(address, 0xC4), 0xC0);
                    if (Assigned(address))
                        collisions.Add(new DrawableCollisionEntry(label, bounds.Read(address)));
                }
                catch (InvalidDataException error)
                {
                    // An unreadable optional collision does not prevent the mesh preview.
                    collisions.Add(new DrawableCollisionEntry(label, null, error.Message));
                }
            }

            DrawablePart ReadPart(uint pointer, int index, int group, int bone, string partName)
            {
                // The native renderer uses the main shader group and the selected child drawable's pose.
                var part = ReadDrawable(pointer, partName, useRigidPose: true, useOwnShaders: useChildShaders);
                return new DrawablePart(part, Matrix4x4.Identity, partName)
                {
                    SourceIndex = index, GroupIndex = group, BoneIndex = bone,
                };
            }
        }

        (DrawableFragmentGroup[] Groups, int[] Children) ReadPhysicsGroups(ReadOnlySpan<byte> fragment)
        {
            int count = fragment[0x132];
            if (count == 0)
                return ([], []);
            try
            {
                var pointers = ResolveArray(Word(fragment, 0xD0), count, 4);
                var groups = new DrawableFragmentGroup[count];
                var children = new int[fragment[0x133]];
                Array.Fill(children, -1);
                for (int i = 0; i < groups.Length; i++)
                {
                    uint pointer = Word(pointers, i * 4);
                    if (!Assigned(pointer))
                    {
                        groups[i] = new("", -1);
                        continue;
                    }
                    var row = Resolve(pointer, 0x7C);
                    int parent = row[0x45] == byte.MaxValue ? -1 : row[0x45];
                    int start = row[0x46], length = row[0x47];
                    if (parent >= count || parent == i || (length > 0 && start + length > children.Length))
                        throw new InvalidDataException("A Max Payne 3 fragment group has invalid member indices.");
                    var name = row[0x54..];
                    int end = name.IndexOf((byte)0);
                    groups[i] = new(Encoding.Latin1.GetString(end < 0 ? name : name[..end]), parent);
                    for (int child = start; child < start + length; child++)
                    {
                        if (children[child] >= 0)
                            throw new InvalidDataException("A Max Payne 3 fragment child is listed in multiple groups.");
                        children[child] = i;
                    }
                }
                return (groups, children);
            }
            catch (InvalidDataException)
            {
                // Keep the existing component list when optional group data is malformed.
                return ([], []);
            }
        }

        Skeleton? ReadVehicleSkeleton(uint pointer, Matrix4x4[] pose)
        {
            if (pose.Length == 0)
                return null;
            try
            {
                var header = Resolve(pointer, 0x16);
                const int boneSize = 0xE0;
                var rows = ResolveArray(Word(header, 0), pose.Length, boneSize);
                string rootName = ReadBoneName(Word(rows, 0));
                if (rootName is not ("chassis" or "bodyshell"))
                    return null;

                // Creature4 rebuilds the viewer's child/sibling links from the 32-bit parent table.
                uint parentPointer = Word(header, 4);
                var parents = Assigned(parentPointer) ? ResolveArray(parentPointer, pose.Length, 4) : [];
                var result = new Skeleton();
                for (int index = 0; index < pose.Length; index++)
                {
                    var row = rows.Slice(index * boneSize, boneSize);
                    uint parent = index == 0 || parents.IsEmpty ? uint.MaxValue : Word(parents, index * 4);
                    result.Bones.Add(new Bone(index == 0 ? rootName : ReadBoneName(Word(row, 0)),
                        Half(row, 0x16), parent < (uint)pose.Length ? (int)parent : -1, ReadLocalBonePose(row))
                    {
                        Global = pose[index],
                    });
                }
                return result;
            }
            catch (InvalidDataException)
            {
                // Bad optional names should not prevent viewing a drawable with a usable pose.
                return null;
            }

            string ReadBoneName(uint namePointer)
            {
                if (!Assigned(namePointer))
                    return "";
                var bytes = Resolve(namePointer, length: null);
                int end = bytes[..Math.Min(bytes.Length, 4096)].IndexOf((byte)0);
                if (end < 0)
                    throw new InvalidDataException("A Max Payne 3 vehicle bone name has no terminator.");
                return Encoding.Latin1.GetString(bytes[..end]);
            }
        }

        Matrix4x4[] ReadBonePose(uint pointer)
        {
            if (!Assigned(pointer))
                return [];
            var skeleton = Resolve(pointer, 0x16);
            int count = Half(skeleton, 0x14);
            uint bonesPointer = Word(skeleton, 0);
            if (count == 0 || !Assigned(bonesPointer))
                return [];

            // The on-disk arrays have no count prefix. Relocation supplies it from m_wBoneCount.
            const int boneSize = 0xE0;
            var bones = ResolveArray(bonesPointer, count, boneSize);
            uint parentPointer = Word(skeleton, 4);
            var parents = Assigned(parentPointer) ? ResolveArray(parentPointer, count, 4) : [];
            var pose = new Matrix4x4[count];
            var resolved = new bool[count];
            var pending = new Stack<int>();
            for (int index = 0; index < count; index++)
            {
                int current = index;
                while (current < count && !resolved[current])
                {
                    if (pending.Count == count)
                        throw new InvalidDataException("The Max Payne 3 fragment has a cyclic bone hierarchy.");
                    pending.Push(current);
                    uint parent = current == 0 || parents.IsEmpty ? uint.MaxValue : Word(parents, current * 4);
                    current = parent < (uint)count ? (int)parent : count;
                }

                var world = current < count ? pose[current] : Matrix4x4.Identity;
                while (pending.TryPop(out int boneIndex))
                {
                    var bone = bones.Slice(boneIndex * boneSize, boneSize);
                    world = ReadLocalBonePose(bone) * world;
                    pose[boneIndex] = world;
                    resolved[boneIndex] = true;
                }
            }
            return pose;
        }

        static Matrix4x4 ReadLocalBonePose(ReadOnlySpan<byte> bone)
        {
            var rotation = new Quaternion(Vector(bone[0x40..]), Float(bone, 0x4C));
            float squaredLength = rotation.LengthSquared();
            rotation = squaredLength > 0 && float.IsFinite(squaredLength) ? Quaternion.Normalize(rotation) : Quaternion.Identity;
            return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(Vector(bone[0x20..]));
        }
    }
}
