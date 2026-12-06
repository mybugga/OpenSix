using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gtav;

public sealed partial class XenonDrawableFile
{
    sealed record BindPose(Skeleton Skeleton, uint InverseMatrices);
    sealed record SkinPalette(ushort[] BoneIndices, Matrix4x4[] Transforms);
    readonly record struct RigidBinding(int BoneIndex, Matrix4x4 World);

    sealed partial class Reader
    {
        BindPose? ReadBindPose(uint address, string name)
        {
            if (address is 0 or uint.MaxValue)
                return null;
            try
            {
                var header = resource.Resolve(address, 0x3C);
                int count = Half(header[0x3A..]);
                if (count == 0)
                    return null;

                // The renderer uses the packed crBone quaternions and offsets, with a
                // separate array providing parent indices for the world-space chain.
                var bones = resource.Resolve(Word(header[0x14..]), count * 0x40);
                var parents = count > 1 ? resource.Resolve(Word(header[0x20..]), count * 2) : [];
                var skeleton = new Skeleton();
                for (int i = 0; i < count; i++)
                {
                    var bone = bones[(i * 0x40)..];
                    int parent = i == 0 ? -1 : BinaryPrimitives.ReadInt16BigEndian(parents[(i * 2)..]);
                    if (parent < -1 || parent >= count)
                        throw new InvalidDataException("An Xbox 360 bone has an invalid parent index.");
                    var rotation = new Quaternion(Float(bone), Float(bone[4..]), Float(bone[8..]), Float(bone[12..]));
                    var offset = Vector(bone[0x10..]);
                    float length = rotation.LengthSquared();
                    if (!float.IsFinite(length) || !Finite(offset))
                        throw new InvalidDataException("An Xbox 360 bone has a non-finite local transform.");
                    rotation = length == 0 ? Quaternion.Identity : Quaternion.Normalize(rotation);
                    uint namePointer = Word(bone[0x34..]);
                    string boneName = namePointer is 0 or uint.MaxValue ? "" : resource.ReadString(namePointer);
                    var local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(offset);
                    skeleton.Bones.Add(new Bone(boneName, Half(bone[0x3C..]), parent, local));
                }
                ResolveBoneGlobals(skeleton);
                return new(skeleton, Word(header[0x18..]));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                issues.Add($"{name}, skeleton: {error.Message}");
                return null;
            }
        }

        static void ResolveBoneGlobals(Skeleton skeleton)
        {
            var bones = skeleton.Bones;
            var visited = new byte[bones.Count];
            var path = new int[bones.Count];
            for (int i = 0; i < bones.Count; i++)
            {
                int depth = 0, current = i;
                while (current >= 0 && visited[current] == 0)
                {
                    visited[current] = 1;
                    path[depth++] = current;
                    current = bones[current].Parent;
                }
                if (current >= 0 && visited[current] == 1)
                    throw new InvalidDataException("The Xbox 360 bone hierarchy contains a cycle.");
                while (depth > 0)
                {
                    int index = path[--depth];
                    var bone = bones[index];
                    bone.Global = bone.Parent < 0 ? bone.Local : bone.Local * bones[bone.Parent].Global;
                    visited[index] = 2;
                }
            }
        }

        SkinPalette ReadSkinPalette(uint address, BindPose pose)
        {
            var header = resource.Resolve(address, 0x40);
            int count = Half(header[0x3E..]);
            if (count == 0)
                return new([], []);
            if (count > 48)
                throw new InvalidDataException("The Xbox 360 geometry exceeds the blend shader's 48-bone palette.");
            var mapping = resource.Resolve(Word(header[0x38..]), count * 2);
            var inverses = resource.Resolve(pose.InverseMatrices, pose.Skeleton.Bones.Count * 64);
            var bones = new ushort[count];
            var transforms = new Matrix4x4[count];
            for (int i = 0; i < count; i++)
            {
                ushort bone = Half(mapping[(i * 2)..]);
                if (bone >= pose.Skeleton.Bones.Count)
                    throw new InvalidDataException("The Xbox 360 geometry palette references a missing skeleton bone.");
                bones[i] = bone;
                transforms[i] = ReadMatrix(inverses[(bone * 64)..]) * pose.Skeleton.Bones[bone].Global;
            }
            return new(bones, transforms);
        }

        static RigidBinding? GetRigidBinding(BindPose? pose, byte index)
        {
            if (pose == null || index == byte.MaxValue || index >= pose.Skeleton.Bones.Count)
                return null;
            return new RigidBinding(index, pose.Skeleton.Bones[index].Global);
        }

        static void ApplyRigidTransform(Span<byte> target, bool hasNormal, Matrix4x4 world)
        {
            // The model's rigid branch passes GetBoneMatrix straight to the draw shader.
            WriteOutputVector(target, Vector3.Transform(ReadOutputVector(target), world));
            if (hasNormal)
            {
                var normal = Vector3.TransformNormal(ReadOutputVector(target[12..]), world);
                WriteOutputVector(target[12..], normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : normal);
            }
        }

        static Matrix4x4 ReadMatrix(ReadOnlySpan<byte> bytes)
        {
            Span<float> values = stackalloc float[16];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = Float(bytes[(i * 4)..]);
                if (!float.IsFinite(values[i]))
                    throw new InvalidDataException("An Xbox 360 inverse-bind matrix contains a non-finite value.");
            }
            return new Matrix4x4(values[0], values[1], values[2], values[3],
                values[4], values[5], values[6], values[7],
                values[8], values[9], values[10], values[11],
                values[12], values[13], values[14], values[15]);
        }

        static void ApplySkin(Span<byte> target, ReadOnlySpan<byte> source, int weightsOffset, int jointsOffset,
            bool hasNormal, SkinPalette skin)
        {
            var weights = target.Slice(12, 4);
            var joints = target.Slice(16, 4);
            UnpackD3dColor(source[weightsOffset..], weights);
            UnpackD3dColor(source[jointsOffset..], joints);
            // The default shader bypasses skinning above 0.996070802 in the first normalized joint channel.
            if (joints[0] >= 254)
                return;

            var position = ReadOutputVector(target);
            var normal = hasNormal ? ReadOutputVector(target[20..]) : Vector3.Zero;
            var skinnedPosition = Vector3.Zero;
            var skinnedNormal = Vector3.Zero;
            for (int i = 0; i < 4; i++)
            {
                if (weights[i] == 0)
                    continue;
                int joint = joints[i];
                if (joint >= skin.Transforms.Length)
                    throw new InvalidDataException("An Xbox 360 vertex references a joint outside its geometry palette.");
                var matrix = skin.Transforms[joint];
                float weight = weights[i] / 255f;
                skinnedPosition += Vector3.Transform(position, matrix) * weight;
                skinnedNormal += Vector3.TransformNormal(normal, matrix) * weight;
            }
            WriteOutputVector(target, skinnedPosition);
            if (hasNormal)
                WriteOutputVector(target[20..], skinnedNormal.LengthSquared() > 0 ? Vector3.Normalize(skinnedNormal) : normal);
        }

        // ConvertXenonBuffer byte-swaps the color word before D3D supplies its RGBA components to the shader.
        static void UnpackD3dColor(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            source.Slice(1, 3).CopyTo(destination);
            destination[3] = source[0];
        }

        static Vector3 ReadOutputVector(ReadOnlySpan<byte> bytes) => new(BinaryPrimitives.ReadSingleLittleEndian(bytes),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));

        static void WriteOutputVector(Span<byte> bytes, Vector3 value)
        {
            WriteFloat(bytes, value.X);
            WriteFloat(bytes[4..], value.Y);
            WriteFloat(bytes[8..], value.Z);
        }

        static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
