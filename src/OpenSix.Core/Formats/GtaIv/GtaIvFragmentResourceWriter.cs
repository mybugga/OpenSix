using System.Numerics;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;
using Drawable = OpenSix.Core.Formats.GtaIv.GtaIvDrawableImportText.Drawable;
using Skeleton = OpenSix.Core.Formats.GtaIv.GtaIvSkeletonImport.Skeleton;

namespace OpenSix.Core.Formats.GtaIv;

internal sealed partial class GtaIvFragmentResourceWriter
{
    static readonly float MatrixPadding = BitConverter.UInt32BitsToSingle(0xFFC00000);
    readonly GtaIvDrawableResourceWriter writer = new();
    Segment System => writer.System;

    public byte[] Write(string name, FragmentProperties properties, Drawable drawable, FragmentGroup[] groups, Matrix4x4[] matrices, byte[] lights)
    {
        // These are the PC resource layouts, after the Delphi runtime object header is removed.
        var root = System.Object(0x220, "gtaFragType");
        var pageMap = System.Allocate(0x210);
        pageMap.Data.AsSpan(4).Fill(0xCD);
        root.Word(4, pageMap.Address);
        root.Vector(0x10, new Vector3(drawable.Center.X, drawable.Center.Y, drawable.Center.Z));
        root.Float(0x1C, drawable.Radius);
        root.Vector(0x20, properties.CenterOfMass);
        root.Vector(0x30, properties.CenterOfMass);
        for (int i = 0; i < properties.Vectors.Length; i++)
            root.Vector(0x40 + i * 16, properties.Vectors[i]);

        uint nameAddress = writer.WriteString("pack:/" + name);
        root.Word(0xB0, nameAddress);
        var skeleton = drawable.Skeleton!;
        uint skeletonAddress = writer.WriteSkeleton(skeleton, fragment: true);
        var model = writer.WriteDrawable(drawable, System.Object(0xF0, "fragDrawable"));
        WriteMatrix(model, 0x80, Matrix4x4.Identity, padded: true);
        model.Word(0xE0, writer.WriteString("skel"));
        root.Word(0xB4, model.Address);
        var (local, world) = BoneMatrices(skeleton);
        var physics = WritePhysics(root, groups, matrices, model, world, skeletonAddress);
        root.Float(0x08, 0.0001f * physics.MaxChildInertia);
        root.Float(0x0C, physics.MaxChildInertia);
        var (collision, inertia) = WriteComposite(properties.CenterOfMass, physics);
        root.Word(0xE4, WriteArchetype(nameAddress + 6, collision.Address, properties, physics.Mass, inertia).Address);
        root.Word(0xEC, collision.Address);
        var eventSet = System.Object(0x18, "evtSet");
        root.Word(0x108, eventSet.Address);
        root.Word(0x11C, eventSet.Address);

        root.Word(0x1D0, 0xCDCDCDCD);
        root.Word(0x1DC, WriteFragmentSkeleton(skeletonAddress, skeleton, local, world));
        root.Word(0x1E0, WriteFragmentSkeleton(skeletonAddress, skeleton, local, world));
        root.Word(0x1E4, WriteBoneTransforms(skeleton));
        root.Word(0x1E8, properties.EstimatedCacheSize);
        root.Word(0x1EC, properties.EstimatedArticulatedCacheSize);
        root.Data[0x1F7] = properties.Flags;
        root.Data[0x1F9] = properties.BecomeRope;
        root.Data[0x1FA] = unchecked((byte)properties.ArtAssetId);
        root.Data[0x1FB] = properties.AttachBottomEnd;
        root.Float(0x200, properties.MinMoveForce);
        writer.WriteLights(root, 0x210, lights);
        return writer.WriteResource(WftFragment.ResourceType);
    }

    (Block Block, Vector3 Inertia) WriteComposite(Vector4 center, FragmentPhysics physics)
    {
        var block = System.Object(0xA0, "phBoundComposite");
        block.Data[4] = 12;
        block.Data[5] = 1;
        block.Data[6] = 1;
        const float emptyExtent = 9999.999f;
        var aabbMin = new Vector3(emptyExtent);
        var aabbMax = new Vector3(-emptyExtent);
        var inertia = Vector3.Zero;
        if (physics.Collisions.Length != 0)
        {
            int count = physics.Collisions.Length;
            var children = System.Allocate(count * 4);
            var poses = System.Allocate(count * 64);
            var lastPoses = System.Allocate(count * 64);
            var bounds = System.Allocate(count * 32);
            float volume = physics.Collisions.Sum(collision => collision.Bound.Volume);
            if (volume <= 0 || !float.IsFinite(volume) || !float.IsFinite(physics.Mass))
                throw new InvalidDataException("The OFT fragment collision volume or mass is outside the supported range.");
            for (int i = 0; i < count; i++)
            {
                var collision = physics.Collisions[i];
                children.Word(4 * i, collision.Bound.Address);
                WriteMatrix(poses, 64 * i, collision.Pose, padded: true);
                WriteMatrix(lastPoses, 64 * i, collision.Pose, padded: true);
                bounds.Vector(32 * i, collision.Bound.Min);
                bounds.Vector(32 * i + 16, collision.Bound.Max);
                var min = Vector3.Transform(Xyz(collision.Bound.Min), collision.Pose);
                var max = Vector3.Transform(Xyz(collision.Bound.Max), collision.Pose);
                aabbMin = Vector3.Min(aabbMin, Vector3.Min(min, max));
                aabbMax = Vector3.Max(aabbMax, Vector3.Max(min, max));
                // The root keeps a zero AABB and the authored pose for a child with no intact bound.
                if (collision.Bound.Address == 0)
                    continue;
                var relativeCenter = Vector3.Transform(collision.CenterOfMass, collision.Pose) - Xyz(center);
                var square = relativeCenter * relativeCenter;
                float mass = physics.Mass * (collision.Bound.Volume / volume);
                inertia += mass * (collision.Bound.Inertia +
                    new Vector3(square.Y + square.Z, square.X + square.Z, square.X + square.Y));
            }
            if (!float.IsFinite(inertia.LengthSquared()) || !float.IsFinite(aabbMin.LengthSquared()) || !float.IsFinite(aabbMax.LengthSquared()))
                throw new InvalidDataException("The OFT fragment collision dimensions or inertia are too large.");
            block.Word(0x80, children.Address);
            block.Word(0x84, poses.Address);
            block.Word(0x88, lastPoses.Address);
            block.Word(0x8C, bounds.Address);
            block.Half(0x90, count);
            block.Half(0x92, count);
        }
        var centroid = (aabbMin + aabbMax) / 2;
        float radius = Vector3.Distance(aabbMax, centroid);
        float worldRadius = aabbMax.Length();
        block.Float(8, radius);
        block.Float(0x0C, worldRadius);
        block.Vector(0x10, new Vector4(aabbMax, MatrixPadding));
        block.Vector(0x20, new Vector4(aabbMin, MatrixPadding));
        block.Vector(0x30, new Vector4(centroid, MatrixPadding));
        block.Float(0x4C, MatrixPadding);
        block.Vector(0x50, center);
        block.Vector(0x60, inertia / physics.Mass);
        block.Word(0x6C, 0xFF7FFFFF);
        block.Float(0x70, 0.04f);
        block.Float(0x74, 0.04f);
        block.Float(0x78, 0.04f);
        block.Word(0x7C, 2);
        return (block, inertia);
    }

    Block WriteArchetype(uint nameAddress, uint collisionAddress, FragmentProperties properties, float mass, Vector3 inertia)
    {
        var block = System.Object(0xC0, "phArchetypeGta");
        block.Word(4, 2);
        block.Word(8, nameAddress);
        block.Word(0x0C, collisionAddress);
        block.Word(0x10, 1);
        block.Word(0x14, uint.MaxValue);
        block.Half(0x1A, 1);
        block.Float(0x1C, mass);
        block.Float(0x20, 1 / mass);
        block.Float(0x24, properties.GravityFactor);
        block.Float(0x28, properties.BuoyancyFactor);
        block.Word(0x2C, 1086918619);
        block.Vector(0x30, new Vector4(inertia, MatrixPadding));
        block.Vector(0x40, new Vector4(Vector3.One / inertia, MatrixPadding));
        return block;
    }

    static Vector3 Xyz(Vector4 vector) => new(vector.X, vector.Y, vector.Z);

    static (Matrix4x4[] Local, Matrix4x4[] World) BoneMatrices(Skeleton skeleton)
    {
        var local = new Matrix4x4[skeleton.Bones.Length];
        var world = new Matrix4x4[skeleton.Bones.Length];
        foreach (var bone in skeleton.Bones)
        {
            var translation = new Vector3(bone.LocalOffset.X, bone.LocalOffset.Y, bone.LocalOffset.Z);
            local[bone.Index] = EulerRotation(bone.RotationEuler);
            local[bone.Index].Translation = translation;
            var rotation = bone.Vectors[2];
            var quaternion = new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W);
            var matrix = quaternion.LengthSquared() == 0 || !float.IsFinite(quaternion.LengthSquared())
                ? Matrix4x4.Identity : Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(quaternion));
            matrix.Translation = translation;
            world[bone.Index] = bone.Parent < 0 ? matrix : matrix * world[bone.Parent];
        }
        return (local, world);
    }

    uint WriteFragmentSkeleton(uint skeletonAddress, Skeleton skeleton, Matrix4x4[] local, Matrix4x4[] world)
    {
        const int boneSize = 0x50;
        int count = skeleton.Bones.Length;
        var data = System.Allocate(0x28);
        var bones = System.Allocate(count * boneSize);
        var matrices = System.Allocate(count * 64);
        var collection = System.Allocate(8);
        data.Word(4, skeletonAddress);
        data.Word(0x0C, bones.Address);
        data.Word(0x10, (uint)count);
        data.Word(0x14, matrices.Address);
        data.Word(0x18, collection.Address);
        data.Half(0x1C, 1);
        data.Half(0x1E, 1);
        collection.Word(0, matrices.Address);
        collection.Half(4, count);
        collection.Half(6, count);
        foreach (var bone in skeleton.Bones)
        {
            int offset = bone.Index * boneSize;
            WriteMatrix(bones, offset, local[bone.Index], padded: false);
            bones.Word(offset + 0x40, data.Address);
            bones.Word(offset + 0x44, bone.Index);
            bones.Word(offset + 0x48, bone.Flags);
            WriteMatrix(matrices, bone.Index * 64, world[bone.Index], padded: true);
        }
        return data.Address;
    }

    uint WriteBoneTransforms(Skeleton skeleton)
    {
        var table = System.Allocate(0x20 + skeleton.Bones.Length * 48);
        table.Word(0, (uint)skeleton.Bones.Length);
        table.Word(0x1C, 1325334528);
        foreach (var bone in skeleton.Bones)
        {
            int offset = 0x20 + bone.Index * 48;
            var world = bone.Vectors[4];
            table.Vector(offset, new Vector4(1, 0, 0, world.X));
            table.Vector(offset + 16, new Vector4(0, 1, 0, world.Y));
            table.Vector(offset + 32, new Vector4(0, 0, 1, world.Z));
        }
        return table.Address;
    }

    static void WriteMatrix(Block block, int offset, Matrix4x4 matrix, bool padded)
    {
        block.Vector(offset, new Vector4(matrix.M11, matrix.M12, matrix.M13, padded ? MatrixPadding : matrix.M14));
        block.Vector(offset + 0x10, new Vector4(matrix.M21, matrix.M22, matrix.M23, padded ? MatrixPadding : matrix.M24));
        block.Vector(offset + 0x20, new Vector4(matrix.M31, matrix.M32, matrix.M33, padded ? MatrixPadding : matrix.M34));
        block.Vector(offset + 0x30, new Vector4(matrix.M41, matrix.M42, matrix.M43, padded ? MatrixPadding : matrix.M44));
    }
}
