using System.Numerics;
using static OpenSix.Core.Formats.GtaIv.GtaIvSkeletonImport;

namespace OpenSix.Core.Formats.GtaIv;

internal sealed partial class GtaIvDrawableResourceWriter
{
    const int BoneSize = 0xE0;
    const int BoneArrayPrefix = 16;
    readonly Dictionary<string, uint> writtenSkeletons = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal uint WriteSkeleton(Skeleton skeleton, bool fragment = false)
    {
        if (writtenSkeletons.TryGetValue(skeleton.SourcePath, out uint address))
            return address;

        int count = skeleton.Bones.Length;
        var header = system.Allocate(0x40);
        var bones = system.Allocate(BoneArrayPrefix + count * BoneSize);
        uint boneAddress = bones.Address + BoneArrayPrefix;
        var parents = system.Allocate(count * 4);
        var local = system.Allocate(count * 64);
        bones.Word(0, (uint)count);
        bones.Data.AsSpan(4, BoneArrayPrefix - 4).Fill(0xCD);
        header.Word(0, boneAddress);
        header.Word(4, parents.Address);
        header.Word(0x10, local.Address);
        header.Half(0x14, count);
        header.Word(0x1C, skeleton.Flags);
        header.Half(0x28, fragment ? 3 : 1);
        header.Word(0x2C, skeleton.Signature);

        int[] lastChildren = Enumerable.Repeat(-1, count).ToArray();
        foreach (var bone in skeleton.Bones)
        {
            int offset = BoneArrayPrefix + bone.Index * BoneSize;
            bones.Word(offset, WriteString(bone.Name));
            bones.Word(offset + 4, bone.Flags);
            bones.Half(offset + 0x14, bone.Index);
            bones.Half(offset + 0x16, bone.Id);
            bones.Half(offset + 0x18, bone.Mirror);
            for (int i = 0; i < bone.Vectors.Length; i++)
                bones.Vector(offset + 0x20 + i * 16, bone.Vectors[i]);
            parents.Word(bone.Index * 4, (uint)Math.Max(0, bone.Parent));

            if (bone.Parent >= 0)
            {
                uint pointer = boneAddress + (uint)bone.Index * BoneSize;
                bones.Word(offset + 0x10, boneAddress + (uint)bone.Parent * BoneSize);
                int previous = lastChildren[bone.Parent];
                if (previous < 0)
                    bones.Word(BoneArrayPrefix + bone.Parent * BoneSize + 0x0C, pointer);
                else
                    bones.Word(BoneArrayPrefix + previous * BoneSize + 8, pointer);
                lastChildren[bone.Parent] = bone.Index;
            }

            var matrix = EulerRotation(bone.RotationEuler);
            matrix.Translation = new Vector3(bone.LocalOffset.X, bone.LocalOffset.Y, bone.LocalOffset.Z);
            WriteSkeletonMatrix(local, bone.Index, matrix);
        }

        if ((skeleton.Flags & HaveBoneMappings) != 0)
            WriteCollection(header, 0x20, skeleton.Bones.OrderBy(bone => bone.Id)
                .Select(bone => (uint)bone.Index << 16 | bone.Id).ToArray());
        if ((skeleton.Flags & HaveBoneWorldOrient) != 0)
            WriteWorldOrientation(header, skeleton.Bones);

        writtenSkeletons.Add(skeleton.SourcePath, header.Address);
        return header.Address;
    }

    void WriteWorldOrientation(Block header, Bone[] bones)
    {
        var world = system.Allocate(bones.Length * 64);
        var inverse = system.Allocate(bones.Length * 64);
        header.Word(8, world.Address);
        header.Word(0x0C, inverse.Address);
        var orientations = new Matrix4x4[bones.Length];
        foreach (var bone in bones)
        {
            var orientation = EulerRotation(bone.SOrient) * EulerRotation(bone.Orient);
            if (bone.Parent >= 0)
                orientation *= orientations[bone.Parent];
            orientations[bone.Index] = orientation;
            if (!Matrix4x4.Invert(orientation, out var inverseOrientation))
                throw new InvalidDataException($"The IV skeleton has a singular world orientation for '{bone.Name}'.");
            WriteSkeletonMatrix(world, bone.Index, orientation);
            WriteSkeletonMatrix(inverse, bone.Index, inverseOrientation);
        }
    }

    internal static Matrix4x4 EulerRotation(Vector4 euler) =>
        Matrix4x4.CreateRotationX(euler.X) * Matrix4x4.CreateRotationY(euler.Y) * Matrix4x4.CreateRotationZ(euler.Z);

    static void WriteSkeletonMatrix(Block table, int index, Matrix4x4 matrix)
    {
        int offset = index * 64;
        table.Vector(offset, new Vector3(matrix.M11, matrix.M12, matrix.M13));
        table.Vector(offset + 16, new Vector3(matrix.M21, matrix.M22, matrix.M23));
        table.Vector(offset + 32, new Vector3(matrix.M31, matrix.M32, matrix.M33));
        table.Vector(offset + 48, matrix.Translation);
        for (int row = 0; row < 4; row++)
            table.Word(offset + row * 16 + 12, PaddedFloat);
    }
}
