using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

internal static class GtaIvCollisionTestFixture
{
    public static byte[] Create(bool dictionary = false, bool cycle = false, bool badMaterial = false,
        bool invalidDictionaryCapacity = false, bool badVertexPointer = false, bool boxMesh = false, bool includeBvh = true,
        bool shrunkGeometry = false)
    {
        const int composite = 0x40, geometry = 0x100, sphere = 0x200, capsule = 0x2A0, box = 0x380, bvh = 0x5C0;
        const int childTable = 0x6C0, matrices = 0x6E0, materials = 0x840, systemSize = 0x900, graphicsSize = 0x200;
        var sys = new byte[systemSize];
        var gpu = new byte[graphicsSize];
        if (dictionary)
        {
            Word(sys, 0x10, 0x50000870);
            Half(sys, 0x14, 4);
            Half(sys, 0x16, 4);
            Word(sys, 0x18, 0x50000880);
            Half(sys, 0x1C, 4);
            Half(sys, 0x1E, invalidDictionaryCapacity ? (ushort)3 : (ushort)4);
            Word(sys, 0x870, 0x01234567);
            Word(sys, 0x874, 0x23456789);
            Word(sys, 0x878, 0x456789AB);
            Word(sys, 0x87C, 0x6789ABCD);
            Word(sys, 0x880, Address(composite));
            Word(sys, 0x888, Address(geometry));
            if (includeBvh)
                Word(sys, 0x88C, Address(bvh));
        }
        else
        {
            Word(sys, 8, Address(composite));
        }

        SetBound(sys, composite, 12, new Vector3(-3), new Vector3(10), 9);
        Half(sys, composite + 0x90, 5);
        Half(sys, composite + 0x92, 5);
        Word(sys, composite + 0x80, Address(childTable));
        Word(sys, composite + 0x84, Address(matrices));
        Word(sys, childTable, Address(cycle ? composite : geometry));
        Word(sys, childTable + 8, Address(sphere));
        Word(sys, childTable + 12, Address(capsule));
        Word(sys, childTable + 16, Address(box));
        Matrix(sys, matrices, new Vector3(5, 6, 7), rotate: true);
        Matrix(sys, matrices + 128, new Vector3(2, 0, 0));
        Matrix(sys, matrices + 192, new Vector3(0, 3, 0));
        Matrix(sys, matrices + 256, new Vector3(0, 0, 4));

        Mesh(geometry, 4);
        Mesh(bvh, 10);
        sys[materials] = 31;
        sys[materials + 4] = 57;
        Vertex(gpu, 0, -2, 0, 4);
        Vertex(gpu, 6, 2, 0, 4);
        Vertex(gpu, 12, 2, 4, 4);
        Vertex(gpu, 18, -2, 4, 4);
        if (shrunkGeometry)
        {
            Word(sys, geometry + 0x84, Address(0x8A0));
            Vertex(sys, 0x8A0, -1, 1, 4);
            Vertex(sys, 0x8A6, 1, 1, 4);
            Vertex(sys, 0x8AC, 1, 3, 4);
            Vertex(sys, 0x8B2, -1, 3, 4);
        }
        Polygon(gpu, 0x40, badMaterial ? (byte)2 : (byte)1, 0, 1, 2, 3);
        Polygon(gpu, 0x60, 0xFF, 0, 2, 3, 0);

        SetBound(sys, sphere, 0, new Vector3(-2), new Vector3(2), 2);
        sys[sphere + 0x90] = 13;
        sys[sphere + 0x91] = 4;
        Half(sys, sphere + 0x92, 19);
        SetBound(sys, capsule, 1, new Vector3(-0.5f, -2.5f, -0.5f), new Vector3(0.5f, 2.5f, 0.5f), 2.5f);
        Float(sys, capsule + 0x80, 0.5f);
        Float(sys, capsule + 0x90, 4);
        sys[capsule + 0xD0] = 7;
        SetBound(sys, box, 3, new Vector3(-1, -2, -3), new Vector3(1, 2, 3), 4);
        sys[box + 0x220] = 9;
        Vector(sys, box + 0x90, new Vector3(2, 4, 6) / 65533f);
        Vector(sys, box + 0xA0, new Vector3(-1, -2, -3) / 65533f);
        if (boxMesh)
        {
            Word(sys, box + 0xB0, 0x60000080);
            Word(sys, box + 0x8C, 0x600000B0);
            Word(sys, box + 0xC8, 8);
            Word(sys, box + 0xCC, 6);
            const short low = -32766, high = 32767;
            Vertex(gpu, 0x80, high, high, high);
            Vertex(gpu, 0x86, low, high, high);
            Vertex(gpu, 0x8C, low, low, high);
            Vertex(gpu, 0x92, high, low, high);
            Vertex(gpu, 0x98, high, high, low);
            Vertex(gpu, 0x9E, low, high, low);
            Vertex(gpu, 0xA4, low, low, low);
            Vertex(gpu, 0xAA, high, low, low);
            Polygon(gpu, 0xB0, 0, 4, 0, 3, 7);
            Polygon(gpu, 0xD0, 0, 2, 1, 5, 6);
            Polygon(gpu, 0xF0, 0, 1, 0, 4, 5);
            Polygon(gpu, 0x110, 0, 7, 3, 2, 6);
            Polygon(gpu, 0x130, 0, 3, 0, 1, 2);
            Polygon(gpu, 0x150, 0, 5, 4, 7, 6);
        }

        return WriteResource(sys, gpu);

        void Mesh(int offset, byte type)
        {
            SetBound(sys, offset, type, new Vector3(9, 20, 31), new Vector3(11, 22, 31), 3);
            Word(sys, offset + 0xB0, badVertexPointer ? 0x600001FFu : 0x60000000u);
            Word(sys, offset + 0x8C, 0x60000040);
            Vector(sys, offset + 0x90, new Vector3(0.5f, 0.5f, 0.25f));
            Vector(sys, offset + 0xA0, new Vector3(10, 20, 30));
            Word(sys, offset + 0xC8, 4);
            Word(sys, offset + 0xCC, 2);
            Word(sys, offset + 0xD0, Address(materials));
            sys[offset + 0xD8] = 2;
        }
    }

    public static byte[] CreateGrid(bool dictionary, bool cycle = false, bool invalidCapacity = false)
    {
        var (virtualSegment, physicalSegment) = Rsc5Resource.ReadSegments(Create(dictionary: dictionary));
        byte[] system = virtualSegment.ToArray();
        const int grid = 0x40, geometry = 0x100, sphere = 0x200, ribbon = 0x2A0, surface = 0x380, pointers = 0x6C0;
        SetBound(system, grid, 8, new Vector3(0), new Vector3(32, 40, 35), 40);
        Word(system, grid + 0xA0, Address(pointers));
        Half(system, grid + 0xA4, 4);
        Half(system, grid + 0xA6, invalidCapacity ? (ushort)3 : (ushort)4);
        Word(system, pointers, Address(cycle ? grid : geometry));
        Word(system, pointers + 4, Address(sphere));
        Word(system, pointers + 8, Address(ribbon));
        Word(system, pointers + 12, Address(surface));
        system[ribbon + 4] = 9;
        system[surface + 4] = 11;
        return WriteResource(system, physicalSegment.Span);
    }

    public static byte[] CreateCurved(bool dictionary, bool invalidVertex = false)
    {
        var (virtualSegment, physicalSegment) = Rsc5Resource.ReadSegments(Create(dictionary: dictionary));
        byte[] system = virtualSegment.ToArray();
        const int mesh = 0x100, curves = 0x900;
        Array.Resize(ref system, 0xA00);
        if (dictionary)
        {
            Word(system, 0x880, Address(mesh));
            system.AsSpan(0x884, 12).Clear();
        }
        else
            Word(system, 8, Address(mesh));
        SetBound(system, mesh, 5, new Vector3(9, 20, 30), new Vector3(11, 22, 32), 3);
        Word(system, mesh + 0xE4, Address(curves));
        Word(system, mesh + 0xEC, 2);
        WriteEdge(curves, new Vector3(1, 2, 3), new Vector3(-1, 0.5f, 2), 0.75f, 0, invalidVertex ? 4u : 1u);
        WriteEdge(curves + 0x30, new Vector3(2, 3, 4), new Vector3(0, 1, 2), 1.25f, 2, 3);
        return WriteResource(system, physicalSegment.Span);

        void WriteEdge(int address, Vector3 first, Vector3 second, float value, uint a, uint b)
        {
            Vector(system, address, first);
            Word(system, address + 0x0C, 0xFFC00000);
            Vector(system, address + 0x10, second);
            Word(system, address + 0x1C, 0xFFC00000);
            Float(system, address + 0x20, value);
            Word(system, address + 0x24, a);
            Word(system, address + 0x28, b);
            Word(system, address + 0x2C, 0xCDCDCDCD);
        }
    }

    static byte[] WriteResource(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics)
    {
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        Word(header, 0, Rsc5Resource.Magic);
        Word(header, 4, CollisionBound.GtaIvResourceVersion);
        Word(header, 8, 0xC0000000u | ((uint)(graphics.Length / 256) << 15) | (uint)(system.Length / 256));
        output.Write(header);
        using (var compressed = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            compressed.Write(system);
            compressed.Write(graphics);
        }
        return output.ToArray();
    }

    static void SetBound(Span<byte> data, int offset, byte type, Vector3 min, Vector3 max, float radius)
    {
        data[offset + 4] = type;
        data[offset + 5] = 1;
        Float(data, offset + 8, radius);
        Vector(data, offset + 0x10, max);
        Vector(data, offset + 0x20, min);
        Vector(data, offset + 0x30, (min + max) * 0.5f);
        Float(data, offset + 0x70, 0.04f);
    }

    static void Matrix(Span<byte> data, int offset, Vector3 translation, bool rotate = false)
    {
        Vector(data, offset, rotate ? Vector3.UnitY : Vector3.UnitX);
        Vector(data, offset + 16, rotate ? -Vector3.UnitX : Vector3.UnitY);
        Vector(data, offset + 32, Vector3.UnitZ);
        Vector(data, offset + 48, translation);
        for (int row = 0; row < 4; row++)
            Word(data, offset + row * 16 + 12, 0xFFC00000);
    }

    static void Polygon(Span<byte> data, int offset, byte materialSlot, ushort a, ushort b, ushort c, ushort d)
    {
        data[offset + 0x0C] = materialSlot;
        Half(data, offset + 0x10, a);
        Half(data, offset + 0x12, b);
        Half(data, offset + 0x14, c);
        Half(data, offset + 0x16, d);
    }

    static void Vertex(Span<byte> data, int offset, short x, short y, short z)
    {
        BinaryPrimitives.WriteInt16LittleEndian(data[offset..], x);
        BinaryPrimitives.WriteInt16LittleEndian(data[(offset + 2)..], y);
        BinaryPrimitives.WriteInt16LittleEndian(data[(offset + 4)..], z);
    }

    static void Vector(Span<byte> data, int offset, Vector3 value)
    {
        Float(data, offset, value.X);
        Float(data, offset + 4, value.Y);
        Float(data, offset + 8, value.Z);
    }

    static uint Address(int offset) => 0x50000000 + (uint)offset;
    static void Word(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    static void Half(Span<byte> data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);
    static void Float(Span<byte> data, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(data[offset..], value);
}
