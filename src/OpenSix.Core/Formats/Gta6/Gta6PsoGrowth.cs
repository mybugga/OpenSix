using System.Buffers.Binary;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Data added to a GTA VI PSO file (<c>PSIN</c>, as the game reads it from an archive, not a resource) at the ends of its
/// blocks. A pointer is a block and an offset in it (<see cref="Gta6Pso.Resolve"/>), so nothing already in the file moves:
/// what is added is reached through the pointers <see cref="Append"/> gives, written into the copies that refer to it.
/// </summary>
/// <param name="newBlocks">
/// Whether a type whose blocks are all full gets another (<see cref="BlockLimit"/>). Its place is next to the last of its
/// type, as in the game's own files, so the blocks behind it get new numbers and every pointer in the file follows them.
/// </param>
public sealed class Gta6PsoGrowth(Gta6Pso pso, bool newBlocks = false)
{
    const ulong Owned = 1UL << 63;

    /// <summary>
    /// The size at which the game's own files start another block of a type: 1 MB. A block that starts with one long array
    /// is longer (up to 1.7 MB in the kit library, the decorations and the body blends), as an array can't be split.
    /// </summary>
    internal const int BlockLimit = 0x100000;

    readonly Dictionary<int, List<byte>> growth = [];

    // The types of the blocks started here. Until the file is written they are numbered on from the file's own.
    readonly List<uint> started = [];

    int LengthOf(int block) => block <= pso.Blocks.Count ? pso.Blocks[block - 1].Length : 0;

    uint TypeOf(int block) => block <= pso.Blocks.Count ? pso.Blocks[block - 1].TypeHash : started[block - pso.Blocks.Count - 1];

    /// <summary>
    /// The block to add <paramref name="size"/> bytes of block <paramref name="block"/>'s type to: itself, or, when that would
    /// pass the 1 MB the game's files keep blocks under, another block of the type with room. When none has any, a new one,
    /// or, without <c>newBlocks</c>, the block itself, which then grows past that; whether the game takes that hasn't been tried.
    /// </summary>
    int WithRoom(int block, int size)
    {
        bool Fits(int candidate) => LengthOf(candidate) + (growth.GetValueOrDefault(candidate)?.Count ?? 0) + size + 16 <= BlockLimit;
        if (Fits(block))
            return block;
        uint type = TypeOf(block);
        for (int other = pso.Blocks.Count + started.Count; other > 0; other--)
            if (TypeOf(other) == type && Fits(other))
                return other;
        if (!newBlocks)
            return block;
        started.Add(type);
        return pso.Blocks.Count + started.Count;
    }

    /// <summary>
    /// Adds <paramref name="bytes"/> at the end of block <paramref name="block"/> (1-based) and gives the pointer to them. A
    /// block of structures takes whole structures right after its last, with no padding: the game sets up the objects of
    /// such a block one after another by their size, so an object 8 bytes past that stride was never set up (weapons.psin's
    /// 0x38-byte archetype levels, padded to 16 bytes, crashed the game at start, 2026-12-21).
    /// </summary>
    /// <param name="like">A pointer whose owning bit (63) the new one takes: arrays of owned objects keep it.</param>
    public ulong Append(int block, ReadOnlySpan<byte> bytes, int alignment = 16, ulong like = 0)
    {
        if (!growth.TryGetValue(block, out var added))
            growth[block] = added = [];
        int length = LengthOf(block);
        bool structures = pso.Struct(TypeOf(block)) is { Size: > 0 } type
            && (length + added.Count) % type.Size == 0 && bytes.Length % type.Size == 0;
        while (!structures && (length + added.Count) % alignment != 0)
            added.Add(0);
        long at = length + added.Count;
        added.AddRange(bytes);
        return (ulong)block | ((ulong)at << 20) | (like & Owned);
    }

    /// <summary>
    /// A copy of the structure of type <paramref name="type"/> at <paramref name="offset"/> of block <paramref name="block"/>
    /// that shares nothing with it: every structure and array it points to, and theirs in turn, copied too (to the ends of
    /// their blocks), its pointers at the copies. Binary maps are copied too; strings are shared (the game reads, not
    /// owns, them). For a structure the game takes as its own when it loads the file, such as weapons.psin's archetypes,
    /// whose arrays two records must not share.
    /// </summary>
    public byte[] DeepCopy(int block, int offset, uint type)
    {
        var info = pso.Struct(type) ?? throw new InvalidDataException($"Unknown structure 0x{type:X8}.");
        var bytes = pso.Block(block).Slice(offset, info.Size).ToArray();
        CopyMembers(info, bytes, 0);
        return bytes;
    }

    /// <summary>The bytes of one member of a structure, what they point to copied as in <see cref="DeepCopy"/>.</summary>
    public byte[] DeepCopy(Gta6PsoMember member, ReadOnlySpan<byte> bytes)
    {
        var copy = bytes[..pso.SizeOf(member)].ToArray();
        CopyMember(member, copy, 0);
        return copy;
    }

    /// <summary>Adds a <see cref="DeepCopy(int, int, uint)"/> of the structure <paramref name="pointer"/> points to and gives the pointer to it; a pointer to anything else stays.</summary>
    public ulong Copy(ulong pointer)
    {
        if (pso.Resolve(pointer) is not { } target || pso.Struct(pso.Blocks[target.Block - 1].TypeHash) is not { } type)
            return pointer;
        return AppendLike(pointer, DeepCopy(target.Block, target.Offset, type.Hash));
    }

    /// <summary>Adds bytes of the type <paramref name="pointer"/> points to, in its block or another of the type with room, and gives the pointer to them.</summary>
    public ulong AppendLike(ulong pointer, ReadOnlySpan<byte> bytes) => Append(WithRoom((int)(pointer & 0xFFFFF), bytes.Length), bytes, like: pointer);

    /// <summary>The type of what <paramref name="pointer"/> points to, added data included.</summary>
    public uint TypeOf(ulong pointer) => TypeOf((int)(pointer & 0xFFFFF));

    /// <summary>The bytes at <paramref name="at"/> of what <paramref name="pointer"/> points to, added data included.</summary>
    public byte[] Read(ulong pointer, int at, int length)
    {
        int block = (int)(pointer & 0xFFFFF), offset = (int)((pointer & ~Owned) >> 20) + at, original = LengthOf(block);
        return offset >= original ? [.. growth[block].GetRange(offset - original, length)] : pso.Block(block).Slice(offset, length).ToArray();
    }

    /// <summary>Writes <paramref name="bytes"/> at <paramref name="at"/> of added data <paramref name="pointer"/> points to.</summary>
    public void Write(ulong pointer, int at, ReadOnlySpan<byte> bytes)
    {
        int block = (int)(pointer & 0xFFFFF), offset = (int)((pointer & ~Owned) >> 20) + at - LengthOf(block);
        if (offset < 0 || !growth.TryGetValue(block, out var added) || offset + bytes.Length > added.Count)
            throw new ArgumentException("Only added data can be written.", nameof(pointer));
        for (int i = 0; i < bytes.Length; i++)
            added[offset + i] = bytes[i];
    }

    /// <summary>The file with every block's added data; its checksum is not updated (<see cref="Gta6Pso.UpdateChecksum"/>).</summary>
    public byte[] Apply(byte[] file)
    {
        if (started.Count == 0)
            return Gta6VehicleRegistry.GrowBlocks(file, pso, growth);
        // Each new block after the last of its type, and the number each block has then.
        var order = Enumerable.Range(1, pso.Blocks.Count).ToList();
        for (int block = pso.Blocks.Count + 1; block <= pso.Blocks.Count + started.Count; block++)
            order.Insert(order.FindLastIndex(b => TypeOf(b) == TypeOf(block)) + 1, block);
        var numbers = order.Select((block, i) => (block, i)).ToDictionary(b => b.block, b => b.i + 1);
        var blocks = new List<(uint Type, byte[] Data)>();
        foreach (int block in order)
        {
            byte[] own = block <= pso.Blocks.Count ? file[pso.Blocks[block - 1].Offset..(pso.Blocks[block - 1].Offset + LengthOf(block))] : [];
            byte[] data = [.. own, .. growth.GetValueOrDefault(block) ?? []];
            foreach (int place in Gta6PsoPointers.In(pso, TypeOf(block), data))
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(place));
                if (!numbers.TryGetValue((int)(pointer & 0xFFFFF), out int number))
                    throw new InvalidDataException($"A pointer in a block of 0x{TypeOf(block):X8} leads to no block.");
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(place), pointer & ~0xFFFFFUL | (uint)number);
            }
            blocks.Add((TypeOf(block), data));
        }
        return Gta6Pso.WithBlocks(file, blocks, numbers[pso.RootIndex]);
    }

    void CopyMembers(Gta6PsoStruct info, byte[] bytes, int at)
    {
        foreach (var member in info.Members)
            CopyMember(member, bytes, at + member.Offset);
    }

    void CopyMember(Gta6PsoMember member, byte[] bytes, int at)
    {
        switch (member.Type)
        {
            case Gta6PsoType.Struct:
                CopyMembers(pso.Struct(member.Extra) ?? throw new InvalidDataException($"Unknown structure 0x{member.Extra:X8}."), bytes, at);
                return;
            case Gta6PsoType.Pointer:
            case Gta6PsoType.OwnedPointer:
            {
                BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(at), Copy(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at))));
                return;
            }
            case Gta6PsoType.AtArray:
                CopyArray(Gta6Pso.Element(member), bytes, at, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + 8)));
                return;
            case Gta6PsoType.AtArrayLarge:
                CopyArray(Gta6Pso.Element(member), bytes, at, (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 8)));
                return;
            case Gta6PsoType.AtArray32:
            case Gta6PsoType.AtArray32Owned:
                CopyArray(Gta6Pso.Element(member), bytes, at + 8, (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)));
                return;
            case Gta6PsoType.ArrayMember:
            {
                var element = Gta6Pso.Element(member);
                for (int i = 0; i < (int)member.Extra; i++)
                    CopyMember(element, bytes, at + i * pso.SizeOf(element));
                return;
            }
            case Gta6PsoType.AtFixedArray:
            {
                var element = Gta6Pso.Element(member);
                int stride = pso.SizeOf(element);
                int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + (int)member.Extra * stride)), member.Extra);
                for (int i = 0; i < count; i++)
                    CopyMember(element, bytes, at + i * stride);
                return;
            }
            case Gta6PsoType.AtRangeArray:
            {
                var element = Gta6Pso.Element(member);
                int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4)), member.Extra);
                for (int i = 0; i < count; i++)
                    CopyMember(element, bytes, at + 8 + i * pso.SizeOf(element));
                return;
            }
            case Gta6PsoType.BinaryMap:
                CopyPairs(bytes, at + 8, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at + 16)));
                return;
            case Gta6PsoType.SmallSet:
            case Gta6PsoType.OpenHashMap:
            case Gta6PsoType.SwissMap:
            case Gta6PsoType.SwissSet:
                if (BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at + 8)) != 0)
                    throw new NotSupportedException($"A {member.Type} with entries can't be copied yet.");
                return;
        }
    }

    // An array whose data pointer is at `pointerAt` of `bytes`: its elements copied (each deeply) to the end of its block.
    void CopyArray(Gta6PsoMember element, byte[] bytes, int pointerAt, int count)
    {
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(pointerAt));
        if (count <= 0 || pso.Resolve(pointer) is not { } target)
            return;
        int stride = pso.SizeOf(element);
        var data = pso.Block(target.Block).Slice(target.Offset, count * stride).ToArray();
        for (int i = 0; i < count; i++)
            CopyMember(element, data, i * stride);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(pointerAt), Append(WithRoom(target.Block, data.Length), data, Math.Min(16, Math.Max(4, stride)), pointer));
    }

    // A binary map's key/value pairs, whose data pointer is at `pointerAt` of `bytes`: their type is their block's.
    void CopyPairs(byte[] bytes, int pointerAt, int count)
    {
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(pointerAt));
        if (count <= 0 || pso.Resolve(pointer) is not { } target)
            return;
        if (pso.Struct(pso.Blocks[target.Block - 1].TypeHash) is not { Members.Count: 2 } pair)
            throw new InvalidDataException("A GTA VI PSO map's storage is not a key/value pair.");
        var data = pso.Block(target.Block).Slice(target.Offset, count * pair.Size).ToArray();
        for (int i = 0; i < count; i++)
            CopyMembers(pair, data, i * pair.Size);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(pointerAt), Append(WithRoom(target.Block, data.Length), data, like: pointer));
    }
}
