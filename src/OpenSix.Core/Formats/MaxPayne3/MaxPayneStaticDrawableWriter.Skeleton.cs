using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.GtaIv;
using static OpenSix.Core.Formats.MaxPayne3.MaxPayneSkeletonOpenFormats;
using Block = OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter.Block;

namespace OpenSix.Core.Formats.MaxPayne3;

internal sealed partial class MaxPayneStaticDrawableWriter
{
    const int BonePrefix = 16;
    const int BoneSize = 0xE0;

    uint WriteSkeleton(Skeleton skeleton)
    {
        int count = skeleton.Bones.Length;
        var header = system.Allocate(0x48);
        var bones = system.Allocate(BonePrefix + count * BoneSize);
        var parents = system.Allocate(count * 4);
        var local = system.Allocate(count * 64);
        bones.Data.AsSpan(0, BonePrefix).Fill(0xCD);
        bones.Word(0, (uint)count);
        header.Word(0, bones.Address + BonePrefix);
        header.Word(4, parents.Address);
        header.Word(0x10, local.Address);
        header.Half(0x14, count);
        header.Half(0x28, 1);

        var lastChild = new int[count];
        Array.Fill(lastChild, -1);
        uint idCrc = uint.MaxValue, dataCrc = uint.MaxValue;
        int translations = 0, rotations = 0, scales = 0;
        Span<byte> signature = stackalloc byte[8];
        for (int i = 0; i < count; i++)
        {
            var bone = skeleton.Bones[i];
            int offset = BonePrefix + i * BoneSize;
            bones.Word(offset, system.Store(Encoding.ASCII.GetBytes(bone.Name + '\0')).Address);
            bones.Word(offset + 4, bone.Flags);
            bones.Half(offset + 0x14, i);
            bones.Half(offset + 0x16, bone.Id);
            bones.Half(offset + 0x18, bone.MirrorIndex);
            int translationLocks = BitOperations.PopCount(bone.Flags >> 7 & 7);
            int rotationLocks = BitOperations.PopCount(bone.Flags >> 1 & 7);
            int scaleLocks = BitOperations.PopCount(bone.Flags >> 13 & 7);
            bones.Data[offset + 0x1A] = (byte)translationLocks;
            bones.Data[offset + 0x1B] = (byte)rotationLocks;
            bones.Data[offset + 0x1C] = (byte)scaleLocks;
            translations += translationLocks;
            rotations += rotationLocks;
            scales += scaleLocks;
            parents.Word(i * 4, bone.Parent < 0 ? ushort.MaxValue : (uint)bone.Parent);
            if (bone.Parent >= 0)
            {
                int parent = BonePrefix + bone.Parent * BoneSize;
                uint address = bones.Address + (uint)offset;
                bones.Word(offset + 0x10, bones.Address + (uint)parent);
                int previous = lastChild[bone.Parent];
                if (previous < 0)
                    bones.Word(parent + 0x0C, address);
                else
                    bones.Word(BonePrefix + previous * BoneSize + 8, address);
                lastChild[bone.Parent] = i;
            }
            for (int field = 0; field < bone.Vectors.Length; field++)
                bones.Vector(offset + 0x20 + field * 16, bone.Vectors[field]);
            var transform = GtaIvDrawableResourceWriter.EulerRotation(bone.Vectors[1]);
            transform.Translation = MaxPayneDrawableOpenFormats.Xyz(bone.Vectors[0]);
            WriteMatrix(local, i, transform);

            BinaryPrimitives.WriteUInt32LittleEndian(signature, bone.Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(signature[4..], bone.Id);
            idCrc = UpdateCrc(idCrc, signature);
            dataCrc = UpdateCrc(dataCrc, signature);
            dataCrc = UpdateCrc(dataCrc, bones.Data.AsSpan(offset + 0x20, 16));
            dataCrc = UpdateCrc(dataCrc, bones.Data.AsSpan(offset + 0x40, 32));
        }
        header.Half(0x16, translations);
        header.Half(0x18, rotations);
        header.Half(0x1A, scales);
        uint flags = skeleton.AuthoredOrientation ? 8u : 0;
        if (translations == 3 && rotations == count * 3 && scales == 0 && (skeleton.Bones[0].Flags & 0x380) == 0x380)
            flags |= 1;
        if (count > 1)
        {
            flags |= 2;
            WriteCollection(header, 0x20, skeleton.Bones.Select((bone, index) => (uint)index << 16 | bone.Id)
                .OrderBy(row => (ushort)row).ToArray());
        }
        if (BindMatrices(skeleton) is { } bind)
        {
            flags |= 4;
            var world = system.Allocate(count * 64);
            var inverse = system.Allocate(count * 64);
            header.Word(8, world.Address);
            header.Word(0x0C, inverse.Address);
            for (int i = 0; i < count; i++)
            {
                WriteMatrix(world, i, bind.World[i]);
                WriteMatrix(inverse, i, bind.Inverse[i]);
            }
        }
        header.Word(0x1C, flags);
        header.Word(0x2C, ~idCrc);
        header.Word(0x30, ~dataCrc);
        return header.Address;
    }

    static void WriteMatrix(Block target, int index, Matrix4x4 matrix)
    {
        int offset = index * 64;
        target.Vector(offset, new Vector3(matrix.M11, matrix.M12, matrix.M13));
        target.Vector(offset + 16, new Vector3(matrix.M21, matrix.M22, matrix.M23));
        target.Vector(offset + 32, new Vector3(matrix.M31, matrix.M32, matrix.M33));
        target.Vector(offset + 48, matrix.Translation);
        for (int row = 0; row < 4; row++)
            target.Word(offset + row * 16 + 12, PaddedFloat);
    }

    static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
        }
        return crc;
    }
}
