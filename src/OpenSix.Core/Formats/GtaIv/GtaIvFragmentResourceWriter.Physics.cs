using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using static OpenSix.Core.Formats.GtaIv.GtaIvDrawableResourceWriter;
using static OpenSix.Core.Formats.GtaIv.WftOpenFormats;

namespace OpenSix.Core.Formats.GtaIv;

internal sealed partial class GtaIvFragmentResourceWriter
{
    FragmentPhysics WritePhysics(Block root, FragmentGroup[] groups, Matrix4x4[] matrices, Block model,
        Matrix4x4[] boneMatrices, uint skeleton)
    {
        var names = System.Allocate((groups.Length + 1) * 4);
        root.Word(0xCC, names.Address);
        if (groups.Length == 0)
            return new FragmentPhysics(0, 1, []);

        var groupTable = System.Allocate(groups.Length * 4);
        var groupBlocks = new Block[groups.Length];
        root.Word(0xD0, groupTable.Address);
        root.Data[0x1F2] = (byte)groups.Length;
        root.Data[0x1F3] = (byte)matrices.Length;
        root.Data[0x1F4] = (byte)groups.Count(group => group.Parent == byte.MaxValue);
        root.Data[0x1F6] = (byte)matrices.Length;
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var block = System.Object(0x148, "fragTypeGroup");
            groupBlocks[i] = block;
            groupTable.Word(i * 4, block.Address);
            names.Word(i * 4, block.Address + 0x11C);
            block.Word(0xC0, 1);
            block.Word(0xC4, 0xCDCDCDCD);
            block.Word(0xC8, 0xCDCDCDCD);
            block.Float(0x104, group.Children.Sum(child => child.Mass));
            block.Data[0x10C] = group.FirstSubgroup;
            block.Data[0x10D] = group.Parent;
            block.Data[0x10F] = (byte)group.Children.Length;
            block.Data[0x110] = group.SubgroupCount;
            block.Data[0x113] = group.DisappearsWhenDead;
            block.Float(0x114, group.MinDamageForce);
            block.Float(0x118, group.DamageHealth);
            Encoding.ASCII.GetBytes(group.Name.AsSpan(), block.Data.AsSpan(0x11C));
            for (int field = 0; field < group.Scalars.Length; field++)
                block.Float(0xD0 + field * 4, group.Scalars[field]);
        }

        if (matrices.Length == 0)
            return new FragmentPhysics(0, 1, []);

        int count = matrices.Length;
        var children = System.Allocate(count * 4);
        var normalInertia = System.Allocate(count * 16);
        var damagedInertia = System.Allocate(count * 16);
        var transforms = System.Allocate(count * 64);
        root.Word(0xD4, children.Address);
        root.Word(0xF0, normalInertia.Address);
        root.Word(0xF4, damagedInertia.Address);
        root.Word(0xF8, transforms.Address);
        root.Word(0x204, System.Allocate(count * 4).Address);
        uint shaders = BinaryPrimitives.ReadUInt32LittleEndian(model.Data.AsSpan(8));
        var collisions = new ChildCollision[count];
        float mass = 0;
        float maxChildInertia = 1;
        int childIndex = 0;
        for (int i = 0; i < groups.Length && groups[i].Parent == byte.MaxValue; i++)
            WriteChildren(i);
        return new FragmentPhysics(mass, maxChildInertia, collisions);

        void WriteChildren(int groupIndex)
        {
            var group = groups[groupIndex];
            int firstChild = childIndex;
            groupBlocks[groupIndex].Data[0x10E] = (byte)firstChild;
            foreach (var child in group.Children)
            {
                var written = WriteChild(child, (byte)groupIndex, skeleton, shaders, boneMatrices[child.BoneIndex]);
                if (childIndex == firstChild && group.Children.Length > 1)
                {
                    WriteGroupCollisionCache(written.Intact, group.Children.Skip(1).Select(item => item.Normal));
                    if (written.Damaged != null)
                        WriteGroupCollisionCache(written.Damaged, group.Children.Skip(1).Select(item => item.Damaged));
                }
                children.Word(childIndex * 4, written.Child.Address);
                var collision = written.Collision;
                var alternateInertia = written.DamagedInertia;
                var pristineInertia = collision.Bound.Address != 0 ? child.Mass * collision.Bound.Inertia : Vector3.One;
                if (!IsFinite(pristineInertia) || child.Damaged?.Bound?.Type != FragmentBoundType.Composite && !IsFinite(alternateInertia))
                    throw new InvalidDataException("An OFT physical child's inertia is too large.");
                maxChildInertia = MathF.Max(maxChildInertia, MaxComponent(Vector3.Max(pristineInertia, alternateInertia)));
                normalInertia.Vector(childIndex * 16, new Vector4(pristineInertia, MatrixPadding));
                damagedInertia.Vector(childIndex * 16, new Vector4(alternateInertia, MatrixPadding));
                WriteMatrix(transforms, childIndex * 64, matrices[childIndex], padded: true);
                mass += child.Mass;
                collisions[childIndex++] = collision;
            }
            for (int i = 0; i < group.SubgroupCount; i++)
                WriteChildren(group.FirstSubgroup + i);
        }
    }

    WrittenChild WriteChild(FragmentChild child, byte groupIndex, uint skeleton, uint shaders, Matrix4x4 boneMatrix)
    {
        var block = System.Object(0x310, "fragTypeChild");
        block.Float(4, child.Mass);
        block.Float(8, child.DamagedMass);
        block.Data[0x0C] = groupIndex;
        block.Half(0x0E, child.BoneIndex);
        var pose = child.Normal.Transform * boneMatrix;
        if (!Matrix4x4.Invert(pose, out var inverse) || !float.IsFinite(inverse.GetDeterminant()))
            throw new InvalidDataException("An OFT child collision transform is singular or non-finite.");
        WriteMatrix(block, 0x10, inverse, padded: true);
        WriteMatrix(block, 0x50, child.Matrix, padded: true);
        var intact = WriteChildDrawable(child.Normal, skeleton, shaders, true, out var bound);
        block.Word(0x90, intact.Address);
        var collision = new ChildCollision(bound, pose, Xyz(child.Normal.Bound?.Center ?? Vector4.Zero));
        var alternateInertia = Vector3.One;
        Block? damagedDrawable = null;
        if (child.Damaged is { } damaged)
        {
            damagedDrawable = WriteChildDrawable(damaged, skeleton, shaders, false, out var damagedBound);
            block.Word(0x94, damagedDrawable.Address);
            if (damagedBound.Address != 0)
                alternateInertia = child.DamagedMass * damagedBound.Inertia;
        }
        foreach (int offset in new[] { 0x98, 0x9C, 0xA0, 0xA4, 0xB8, 0x184, 0x250 })
            block.Word(offset, System.Object(0x18, "evtSet").Address);
        foreach (int offset in new[] { 0x16C, 0x238, 0x304 })
            block.Word(offset, 0xCDCDCDCD);
        return new WrittenChild(block, intact, damagedDrawable, collision, alternateInertia);
    }

    void WriteGroupCollisionCache(Block first, IEnumerable<FragmentChildDrawable?> siblings)
    {
        var matrices = siblings.OfType<FragmentChildDrawable>().Where(sibling => sibling.Bound != null)
            .Select(sibling => sibling.Transform).ToArray();
        if (matrices.Length == 0)
            return;

        // The native importer reserves the bound slots and fills only the authored local transform table.
        const int boundSlots = 64;
        first.Word(0xC4, System.Allocate(boundSlots * 4).Address);
        first.Half(0xC8, boundSlots);
        first.Half(0xCA, boundSlots);
        var transforms = System.Allocate(matrices.Length * 64);
        first.Word(0xCC, transforms.Address);
        first.Half(0xD0, matrices.Length);
        for (int i = 0; i < matrices.Length; i++)
            WriteMatrix(transforms, i * 64, matrices[i], padded: true);
    }

    Block WriteChildDrawable(FragmentChildDrawable child, uint skeleton, uint shaders, bool pristine, out WrittenBound written)
    {
        var block = writer.WriteDrawable(child.Drawable, System.Object(0xF0, "fragDrawable"), child.HasOwnShaders ? 0 : shaders);
        block.Word(0x0C, skeleton);
        WriteMatrix(block, 0x80, child.Transform, padded: true);
        written = default;
        if (child.Bound is { Embedded: { } payload } embedded)
        {
            var bound = GtaIvCollisionOpenFormats.WriteEmbeddedBound(writer, payload, pristine);
            block.Word(0xC0, bound.Address);
            var data = bound.Data.AsSpan();
            float volume = BinaryPrimitives.ReadSingleLittleEndian(data[0x6C..]);
            var inertia = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(data[0x60..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[0x64..]), BinaryPrimitives.ReadSingleLittleEndian(data[0x68..]));
            // The composite's native virtual calculator leaves volume and inertia inactive.
            if (embedded.Type != FragmentBoundType.Composite)
                ValidateBoundPhysics("phBoundCurvedGeometry", volume, inertia);
            written = new WrittenBound(bound.Address, volume, inertia, embedded.Min, embedded.Max);
            return block;
        }
        if (child.Bound is { } shape)
        {
            var (size, name, material) = shape.Type switch
            {
                FragmentBoundType.Sphere => (0xA0, "phBoundSphere", 0x90),
                FragmentBoundType.Capsule => (0xE0, "phBoundCapsule", 0xD0),
                FragmentBoundType.Box => (0x240, "phBoundBox", 0x220),
                FragmentBoundType.Geometry => (0xE0, "phBoundGeometry", -1),
                FragmentBoundType.Bvh => (0xF0, "phBoundBVH", -1),
                _ => throw new InvalidDataException("Unknown OFT child collision type."),
            };
            var bound = System.Object(size, name);
            block.Word(0xC0, bound.Address);
            bound.Data[4] = (byte)shape.Type;
            bound.Data[5] = shape.Centroid.HasValue ? (byte)1 : (byte)0;
            bound.Data[6] = shape.Center.HasValue ? (byte)1 : (byte)0;
            bound.Float(8, shape.Radius);
            bound.Float(0x0C, shape.WorldRadius);
            bound.Vector(0x10, shape.Max);
            bound.Vector(0x20, shape.Min);
            bound.Vector(0x30, shape.Centroid ?? new Vector4(0, 0, 0, MatrixPadding));
            bound.Float(0x4C, MatrixPadding);
            bound.Vector(0x50, shape.Center ?? new Vector4(0, 0, 0, MatrixPadding));
            bound.Word(0x7C, pristine ? 2u : 1u);
            if (shape.Margin is { } margin)
                bound.Vector(0x70, Xyz(margin));
            var min = shape.Min;
            var max = shape.Max;
            float volume;
            Vector3 inertia;
            if (shape.Type == FragmentBoundType.Bvh)
                (volume, inertia, min, max) = GtaIvCollisionOpenFormats.WriteEmbeddedBvh(writer, bound, shape.Geometry!, min, max);
            else
                (volume, inertia) = WriteBoundGeometry(bound, shape);
            ValidateBoundPhysics(name, volume, inertia);
            bound.Vector(0x60, inertia);
            bound.Float(0x6C, volume);
            if (material >= 0)
            {
                bound.Data[material] = shape.Material;
                bound.Data[material + 1] = shape.MaterialFlags;
                bound.Half(material + 2, shape.MaterialUserData);
            }
            written = new WrittenBound(bound.Address, volume, inertia, min, max);
        }
        return block;
    }

    (float Volume, Vector3 Inertia) WriteBoundGeometry(Block bound, FragmentBound shape)
    {
        if (shape.Capsule is { } capsule)
        {
            bound.Vector(0x70, new Vector3(0.04f));
            GtaIvCollisionOpenFormats.WriteCapsuleShape(bound, capsule.Radius, capsule.Height);
            return GtaIvCollisionOpenFormats.CapsulePhysics(capsule.Radius, capsule.Height);
        }
        if (shape.Box is { } box)
            return GtaIvCollisionOpenFormats.WriteBoxGeometry(writer, bound, shape.Min, shape.Max, box.Scale, box.Offset);
        if (shape.Geometry is { } geometry)
            return GtaIvCollisionOpenFormats.WriteEmbeddedGeometry(writer, bound, geometry);
        float radius = shape.Radius;
        return (4f / 3f * MathF.PI * radius * radius * radius, new Vector3(0.4f * radius * radius));
    }

    static bool IsFinite(Vector3 vector) => float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z);
    static float MaxComponent(Vector3 vector) => MathF.Max(vector.X, MathF.Max(vector.Y, vector.Z));

    static void ValidateBoundPhysics(string name, float volume, Vector3 inertia)
    {
        if (!(volume > 0) || !float.IsFinite(volume) || !IsFinite(inertia))
            throw new InvalidDataException($"An OFT {name} has invalid volume or inertia.");
    }

    readonly record struct WrittenBound(uint Address, float Volume, Vector3 Inertia, Vector4 Min, Vector4 Max);
    sealed record ChildCollision(WrittenBound Bound, Matrix4x4 Pose, Vector3 CenterOfMass);
    sealed record WrittenChild(Block Child, Block Intact, Block? Damaged, ChildCollision Collision, Vector3 DamagedInertia);
    sealed record FragmentPhysics(float Mass, float MaxChildInertia, ChildCollision[] Collisions);
}
