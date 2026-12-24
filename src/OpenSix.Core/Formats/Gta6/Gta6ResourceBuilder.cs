using System.Buffers.Binary;
using System.Numerics;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Lays out a new GTA VI resource from blocks that point at each other: the system blocks one after another (16-byte
/// aligned, the root first), the graphics blocks after them (textures on 4 KB), then the pointers and the page map.
/// </summary>
sealed class Gta6ResourceBuilder
{
    const uint SystemBase = 0x5000_0000, GraphicsBase = 0x6000_0000;
    const int MemoryChunk = 0x10000;
    // The low nibbles of the page flags' words, the same in every stock prop drawable read.
    const ulong SystemNibble = 0xB, GraphicsNibble = 1;

    readonly List<Block> system = [], graphics = [];

    /// <summary>A piece of the resource, and where it goes once the resource is laid out.</summary>
    public sealed class Block(byte[] data, int alignment)
    {
        internal readonly List<(int At, Block Target, int Offset, uint Tag)> Links = [];
        internal uint Address;

        public byte[] Data { get; } = data;
        internal int Alignment { get; } = alignment;

        public void U8(int at, byte value) => Data[at] = value;
        public void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(Data.AsSpan(at), checked((ushort)value));
        public void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(at), value);
        public void U64(int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Data.AsSpan(at), value);
        public void F32(int at, float value) => BinaryPrimitives.WriteSingleLittleEndian(Data.AsSpan(at), value);

        public void Vector(int at, Vector3 value, float w = 0)
        {
            F32(at, value.X);
            F32(at + 4, value.Y);
            F32(at + 8, value.Z);
            F32(at + 12, w);
        }

        /// <summary>Points the field at <paramref name="at"/> to <paramref name="target"/>, whose address is known at the end.</summary>
        public void Link(int at, Block target, int offset = 0, uint tag = 0)
        {
            Links.RemoveAll(link => link.At == at);
            Links.Add((at, target, offset, tag));
        }
    }

    public Block System(int size) => System(new byte[size]);

    public Block System(byte[] data)
    {
        var block = new Block(data, 16);
        system.Add(block);
        return block;
    }

    public Block Graphics(byte[] data, int alignment = 16)
    {
        var block = new Block(data, alignment);
        graphics.Add(block);
        return block;
    }

    /// <summary>An array of pointers to <paramref name="targets"/>.</summary>
    public Block Pointers(IReadOnlyList<Block> targets)
    {
        var array = System(targets.Count * 8);
        for (int i = 0; i < targets.Count; i++)
            array.Link(i * 8, targets[i]);
        return array;
    }

    /// <summary>Writes a pointer, count and capacity at <paramref name="at"/> of <paramref name="owner"/>.</summary>
    public static void Array(Block owner, int at, Block items, int count)
    {
        owner.Link(at, items);
        owner.U16(at + 8, count);
        owner.U16(at + 10, count);
    }

    /// <summary>The resource's data and page flags. <paramref name="pageMap"/> gets each section's number of memory chunks.</summary>
    public (byte[] Data, ulong Flags) Build(Block pageMap)
    {
        int systemSize = Place(system, SystemBase);
        int graphicsSize = Place([.. graphics.OrderByDescending(block => block.Alignment)], GraphicsBase);
        pageMap.U8(8, (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(systemSize).Count);
        pageMap.U8(9, (byte)Archives.Rpf9.Rpf9Archive.ResourceChunks(graphicsSize).Count);
        var data = new byte[systemSize + graphicsSize];
        foreach (var block in system)
        {
            foreach (var (at, target, offset, tag) in block.Links)
                block.U64(at, (target.Address + (uint)offset) | tag);
            block.Data.CopyTo(data, block.Address - SystemBase);
        }
        foreach (var block in graphics)
            block.Data.CopyTo(data, systemSize + (block.Address - GraphicsBase));
        return (data, ((ulong)(uint)graphicsSize | GraphicsNibble) << 32 | (uint)systemSize | SystemNibble);
    }

    // The section's size with its blocks placed. The game loads a section as its largest multiple of 64 KB and then the
    // rest, and nothing may lie across the two: a section over 64 KB is made a whole multiple, which is one chunk.
    static int Place(IReadOnlyList<Block> blocks, uint start)
    {
        int at = 0;
        foreach (var block in blocks)
        {
            at = Align(at, block.Alignment);
            block.Address = start + (uint)at;
            at = checked(at + block.Data.Length);
        }
        return Align(at, at > MemoryChunk ? MemoryChunk : 16);
    }

    static int Align(int value, int alignment) => checked(value + alignment - 1) / alignment * alignment;
}
