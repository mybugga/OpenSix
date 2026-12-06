using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class WftFragmentCollisionTests
{
    [Fact]
    public void ReadsIntactAndDamagedChildBoundsWithTheirOwnBoneRelativeTransforms()
    {
        var model = WftFragment.Load(Create(), "hinge.wft", out var collisions);
        var intact = Assert.Single(collisions.Intact);
        var damaged = Assert.Single(collisions.Damaged);
        Assert.Equal(0, collisions.Unreadable);
        Assert.Equal(Assert.Single(model.Parts).SourceIndex, intact.SourceIndex);
        Assert.Equal(Assert.Single(model.DamagedParts).SourceIndex, damaged.SourceIndex);
        Assert.Equal(1, intact.SourceIndex);
        Assert.Equal(CollisionBoundType.Sphere, intact.Bound.Type);
        Assert.Equal(0.25f, intact.Bound.SphereRadius);
        Assert.Equal(0.5f, damaged.Bound.SphereRadius);
        Assert.Equal(new Vector3(3, 4, 5), intact.Transform.Translation);
        Assert.Equal(new Vector3(3, 5, 5), Vector3.Transform(Vector3.UnitX, intact.Transform));
        Assert.Equal(new Vector3(0, 8, 1), damaged.Transform.Translation);
    }

    [Fact]
    public void PreservesMeshesAndIntactBoundsWhenDamagedCollisionIsUnreadable()
    {
        var model = WftFragment.Load(Create(badDamagedBound: true), "hinge.wft", out var collisions);
        Assert.Single(model.DamagedParts);
        Assert.Single(collisions.Intact);
        Assert.Empty(collisions.Damaged);
        Assert.Equal(1, collisions.Unreadable);
    }

    [Fact]
    public void ReadsAndComposesNestedRootBoundsWithoutAnyPhysicalChildren()
    {
        var model = WftFragment.Load(CreateWithComposite(), "hinge.wft", out var collisions);
        Assert.Empty(model.Parts);
        Assert.Empty(collisions.Intact);
        Assert.Null(collisions.RootError);
        var root = Assert.IsType<CollisionBound>(collisions.Root);
        var nested = Assert.Single(root.Children);
        var sphere = Assert.Single(nested.Bound.Children);
        Assert.Equal(CollisionBoundType.Composite, root.Type);
        Assert.Equal(CollisionBoundType.Composite, nested.Bound.Type);
        Assert.Equal(CollisionBoundType.Sphere, sphere.Bound.Type);
        Assert.Equal(0.25f, sphere.Bound.SphereRadius);
        Assert.Equal(new Vector3(8, 21, 5), (sphere.Transform * nested.Transform).Translation);
    }

    [Fact]
    public void ReportsCyclicRootBoundsWhileKeepingTheFragmentViewable()
    {
        var model = WftFragment.Load(CreateWithComposite(cyclic: true), "hinge.wft", out var collisions);
        Assert.NotEmpty(model.Lods[0]);
        Assert.Null(collisions.Root);
        Assert.Contains("cycle", collisions.RootError, StringComparison.OrdinalIgnoreCase);
    }

    internal static byte[] Create(bool badDamagedBound = false)
    {
        var (original, graphics) = Rsc5Resource.ReadSegments(WftTestFixture.Create(openFormatsData: true, leadingEmptyChild: true));
        var system = original.ToArray();
        const int normalDrawable = 0x350, damagedDrawable = 0x450, normalBound = 0x1300, damagedBound = 0x1400;
        Array.Resize(ref system, damagedBound + 0x100);
        system.AsSpan(normalBound, 0x94).CopyTo(system.AsSpan(damagedBound));
        Put(damagedDrawable + 0xB4, 8);
        Put(damagedDrawable + 0xB0, -2);
        Put(damagedDrawable + 0xB8, 1);
        Put(normalDrawable + 0x80, 0);
        Put(normalDrawable + 0x84, 1);
        Put(normalDrawable + 0x90, -1);
        Put(normalDrawable + 0x94, 0);
        Put(normalDrawable + 0xB0, 1);
        Put(normalDrawable + 0xB4, 4);
        Put(normalDrawable + 0xB8, 5);
        Put(damagedBound + 8, 0.5f);
        Put(damagedBound + 0x0C, 0.5f);
        for (int i = 0; i < 3; i++)
        {
            Put(damagedBound + 0x10 + i * 4, 0.5f);
            Put(damagedBound + 0x20 + i * 4, -0.5f);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(damagedDrawable + 0xC0), badDamagedBound ? 0x60100000u : 0x50001400u);
        return WriteResource(system, graphics);

        void Put(int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(offset), value);
    }

    internal static byte[] CreateWithComposite(bool cyclic = false)
    {
        var (original, graphics) = Rsc5Resource.ReadSegments(WftTestFixture.Create(openFormatsData: true, rootOnly: true));
        var system = original.ToArray();
        Array.Resize(ref system, 0x1600);
        const int root = 0x1100, sphere = 0x1300, nested = 0x1400;
        WriteComposite(root, nested, children: 0x14A0, transform: 0x14C0,
            new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 10, 20, 2, 1));
        WriteComposite(nested, cyclic ? root : sphere, children: 0x14B0, transform: 0x1500,
            Matrix4x4.CreateTranslation(1, 2, 3));
        return WriteResource(system, graphics);

        void WriteComposite(int address, int bound, int children, int transform, Matrix4x4 pose)
        {
            system[address + 4] = 12;
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(address + 0x80), (uint)(0x50000000 + children));
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(address + 0x84), (uint)(0x50000000 + transform));
            BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(address + 0x90), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(address + 0x92), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(children), (uint)(0x50000000 + bound));
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(transform + 16 * row + 4 * column), pose[row, column]);
        }
    }

    internal static byte[] CreateWithCapsules()
    {
        var (original, graphics) = Rsc5Resource.ReadSegments(WftTestFixture.Create(openFormatsData: true));
        var system = original.ToArray();
        Array.Resize(ref system, 0x1500);
        "hinge_bone\0"u8.CopyTo(system.AsSpan(0x800 + 0x11C));
        WriteCapsule(0x350, 0x1300, radius: 0.5f, height: 2, material: 13);
        WriteCapsule(0x450, 0x1400, radius: 0.25f, height: 1, material: 9);
        return WriteResource(system, graphics);

        void WriteCapsule(int drawable, int address, float radius, float height, byte material)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(system.AsSpan(drawable + 0xC0), (uint)(0x50000000 + address));
            system[address + 4] = 1;
            var extent = new Vector3(radius, radius + height * 0.5f, radius);
            Put(address + 8, extent.Y);
            Put(address + 0x0C, extent.Y);
            Put(address + 0x10, extent.X);
            Put(address + 0x14, extent.Y);
            Put(address + 0x18, extent.Z);
            Put(address + 0x20, -extent.X);
            Put(address + 0x24, -extent.Y);
            Put(address + 0x28, -extent.Z);
            Put(address + 0x80, radius);
            Put(address + 0x90, height);
            system[address + 0xD0] = material;
            system[address + 0xD1] = 7;
            BinaryPrimitives.WriteUInt16LittleEndian(system.AsSpan(address + 0xD2), 514);
        }

        void Put(int address, float value) => BinaryPrimitives.WriteSingleLittleEndian(system.AsSpan(address), value);
    }

    static byte[] WriteResource(byte[] system, ReadOnlyMemory<byte> graphics)
    {
        var header = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), WftFragment.ResourceType);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 0xC0000000u | (uint)(graphics.Length / 256 << 15) | (uint)(system.Length / 256));
        using var output = new MemoryStream();
        output.Write(header);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(system);
            zlib.Write(graphics.Span);
        }
        return output.ToArray();
    }
}
