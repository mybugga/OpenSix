using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Tests;

public sealed class XenonDrawableBoundsTests
{
    const uint Base = 0x50000000;

    [Theory]
    [InlineData("prop.xdr")]
    [InlineData("prop.ydr")]
    public void ReadsAnEmbeddedXenonSphereWithBigEndianDimensions(string name)
    {
        byte[] system = new byte[2048];
        Word(system.AsSpan(0x8C), Base + 0x100);
        Sphere(system.AsSpan(0x100));

        var file = XenonDrawableBounds.Load(Pack(system), name);

        Assert.Empty(file.Issues);
        var bound = Assert.Single(file.Entries).Bound;
        Assert.Equal(CollisionBoundType.Sphere, bound.Type);
        Assert.Equal(1.5f, bound.SphereRadius);
        Assert.Equal(0.125f, bound.Margin);
        Assert.Equal(0x37, bound.MaterialId);
        Assert.Equal(new Vector3(-1.25f, 2.5f, 3.75f), bound.Center);
        Assert.Equal(new Vector3(-2.75f, 1, 2.25f), bound.BoundsMin);
    }

    [Theory]
    [InlineData("props.xdd", false)]
    [InlineData("props.ydd", false)]
    [InlineData("props.xdd", true)]
    public void ReadsXenonDictionaryCompoundsAndKeepsValidNeighborsWhenABoundIsInvalid(string name, bool cycle)
    {
        byte[] system = new byte[2048];
        Array(system.AsSpan(0x10), Base + 0x40, 3);
        Array(system.AsSpan(0x18), Base + 0x50, 3);
        Word(system.AsSpan(0x40), 0xA1122334);
        Word(system.AsSpan(0x44), 0xA1122335);
        Word(system.AsSpan(0x48), 0xA1122336);
        Word(system.AsSpan(0x50), Base + 0x100);
        Word(system.AsSpan(0x54), Base + 0x200);
        Word(system.AsSpan(0x58), Base + 0x300);
        Word(system.AsSpan(0x18C), Base + 0x400);
        Word(system.AsSpan(0x28C), Base + 0x500);
        Word(system.AsSpan(0x38C), Base + 0x800);

        system[0x408] = (byte)CollisionBoundType.Composite;
        Vector(system.AsSpan(0x410), new(6, 9, 12));
        Vector(system.AsSpan(0x420), new(-4, -5, -6));
        Word(system.AsSpan(0x460), Base + 0x600);
        Word(system.AsSpan(0x464), Base + 0x640);
        Half(system.AsSpan(0x478), 2);
        Word(system.AsSpan(0x600), uint.MaxValue);
        Word(system.AsSpan(0x604), Base + (cycle ? 0x400u : 0x700u));
        Vector(system.AsSpan(0x680), Vector3.UnitY);
        Vector(system.AsSpan(0x690), -Vector3.UnitX);
        Vector(system.AsSpan(0x6A0), Vector3.UnitZ);
        Vector(system.AsSpan(0x6B0), new(4, 2, 1));
        Single(system.AsSpan(0x6BC), float.NaN);
        Sphere(system.AsSpan(0x700));

        system[0x508] = (byte)CollisionBoundType.Box;
        Vector(system.AsSpan(0x510), new(2, 3, 4));
        Vector(system.AsSpan(0x520), new(-2, -3, -4));

        var file = XenonDrawableBounds.Load(Pack(system), name);

        Assert.Contains(file.Issues, issue => issue.StartsWith("0xA1122336:", StringComparison.Ordinal));
        if (cycle)
        {
            Assert.Contains(file.Issues, issue => issue.Contains("cycle", StringComparison.Ordinal));
            Assert.Equal(0xA1122335u, Assert.Single(file.Entries).Hash);
        }
        else
        {
            Assert.Single(file.Issues);
            Assert.Equal(2, file.Entries.Count);
            Assert.Equal(0xA1122334u, file.Entries[0].Hash);
            var composite = file.Entries[0].Bound;
            Assert.Equal(CollisionBoundType.Composite, composite.Type);
            var child = Assert.Single(composite.Children);
            Assert.Equal(1, child.SourceIndex);
            Assert.Equal(CollisionBoundType.Sphere, child.Bound.Type);
            Assert.Equal(new Vector3(4, 3, 1), Vector3.Transform(Vector3.UnitX, child.Transform));
            Assert.Equal(CollisionBoundType.Box, file.Entries[1].Bound.Type);
        }
    }

    [Fact]
    public void RejectsThePlayStation4ResourceVersionForXbox360Drawables()
    {
        var file = Pack(new byte[2048]);
        Word(file.AsSpan(4), 165);
        Assert.Throws<InvalidDataException>(() => XenonDrawableBounds.Load(file, "model.xdr"));
    }

    internal static byte[] Pack(byte[] system, byte[]? graphics = null)
    {
        // One Xbox XMem frame carries a standard LZX uncompressed block.
        int length = system.Length + (graphics?.Length ?? 0);
        byte[] file = new byte[16 + 5 + 16 + length];
        "7CSR"u8.CopyTo(file);
        Word(file.AsSpan(4), 164);
        Word(file.AsSpan(8), system.Length == 4096 ? 0xA1000000u : 0xA2000000u);
        Word(file.AsSpan(12), graphics == null ? 0x40000000u : 0x48000000u);
        file[16] = 0xFF;
        Half(file.AsSpan(17), (ushort)length);
        Half(file.AsSpan(19), (ushort)(length + 16));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(21), (ushort)(0x3000 | length >> 12));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(23), unchecked((ushort)(length << 4)));
        for (int i = 0; i < 3; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(25 + i * 4), 1);
        system.CopyTo(file, 37);
        graphics?.CopyTo(file, 37 + system.Length);
        return file;
    }

    static void Sphere(Span<byte> data)
    {
        Single(data[0x0C..], 1.5f);
        Vector(data[0x10..], new(0.25f, 4, 5.25f));
        Single(data[0x1C..], 0.125f);
        Vector(data[0x20..], new(-2.75f, 1, 2.25f));
        Vector(data[0x30..], new(-1.25f, 2.5f, 3.75f));
        Word(data[0x3C..], 0x12340037);
    }

    static void Array(Span<byte> data, uint pointer, ushort count)
    {
        Word(data, pointer);
        Half(data[4..], count);
        Half(data[6..], count);
    }

    static void Vector(Span<byte> data, Vector3 value)
    {
        Single(data, value.X);
        Single(data[4..], value.Y);
        Single(data[8..], value.Z);
    }

    static void Half(Span<byte> data, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(data, value);
    static void Word(Span<byte> data, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data, value);
    static void Single(Span<byte> data, float value) => BinaryPrimitives.WriteSingleBigEndian(data, value);
}
