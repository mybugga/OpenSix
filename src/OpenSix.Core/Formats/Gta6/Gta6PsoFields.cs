using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A field of a GTA VI PSO's data: its member description and where it is (block, offset in the block).</summary>
public sealed record Gta6PsoField(Gta6PsoMember Member, int Block, int At)
{
    public Gta6PsoType Type => Member.Type;
}

/// <summary>
/// Every value field reachable from a GTA VI PSO's root (the traversal <see cref="Gta6PsoXml"/> writes, without the text):
/// structures, pointed structures, arrays and maps are followed, each place once. For editing values in place: a field's
/// bytes are at <see cref="Gta6Pso.Blocks"/>[block - 1].Offset + at in the file or resource the PSO was read from.
/// </summary>
public sealed class Gta6PsoFields
{
    readonly Gta6Pso pso;
    readonly List<Gta6PsoField> fields = [];
    readonly HashSet<(int, int, uint)> seen = [];
    // Where the walk read a pointer (block, offset), for PointerPlaces.
    readonly List<(int Block, int At)> pointers = [];

    Gta6PsoFields(Gta6Pso pso) => this.pso = pso;

    /// <summary>
    /// The file offsets of every 64-bit pointer the walk of <see cref="Of"/> reads (structure pointers, the data pointers
    /// of arrays, maps and sets, and string pointers), from the root and from <paramref name="more"/> (structures no field
    /// reaches yet, such as copies about to be listed): what <see cref="Gta6Pso.SpliceBlock"/> takes to move a block's data.
    /// </summary>
    public static IReadOnlyList<int> PointerPlaces(Gta6Pso pso, IEnumerable<(int Block, int At, uint Type)>? more = null)
    {
        var walker = new Gta6PsoFields(pso);
        var root = pso.Blocks[pso.RootIndex - 1];
        var info = pso.Struct(root.TypeHash) ?? throw new InvalidDataException($"The root type 0x{root.TypeHash:X8} is not a structure.");
        walker.Struct(info, pso.RootIndex, 0, 0);
        foreach (var (block, at, type) in more ?? [])
            walker.Struct(pso.Struct(type) ?? throw new InvalidDataException($"Unknown structure 0x{type:X8}."), block, at, 0);
        foreach (var field in walker.fields)
            if (field.Type == Gta6PsoType.StringPointer
                || field.Type == Gta6PsoType.AtString && (walker.Bytes(field.Block, field.At, 16)[15] & 0x80) == 0)
                walker.pointers.Add((field.Block, field.At));
        return [.. walker.pointers.Distinct().Select(p => pso.Blocks[p.Block - 1].Offset + p.At)];
    }

    public static IReadOnlyList<Gta6PsoField> Of(Gta6Pso pso)
    {
        var walker = new Gta6PsoFields(pso);
        var root = pso.Blocks[pso.RootIndex - 1];
        var info = pso.Struct(root.TypeHash) ?? throw new InvalidDataException($"The root type 0x{root.TypeHash:X8} is not a structure.");
        walker.Struct(info, pso.RootIndex, 0, 0);
        return walker.fields;
    }

    void Struct(Gta6PsoStruct info, int block, int at, int depth)
    {
        if (depth > 256 || !seen.Add((block, at, info.Hash)))
            return;
        foreach (var member in info.Members)
            Member(member, block, at + member.Offset, depth + 1);
    }

    ReadOnlySpan<byte> Bytes(int block, int at, int length)
    {
        var data = pso.Block(block);
        if (at < 0 || length < 0 || at > data.Length - length)
            throw new InvalidDataException("A field extends beyond its data block.");
        return data.Slice(at, length);
    }

    void Member(Gta6PsoMember member, int block, int at, int depth)
    {
        switch (member.Type)
        {
            case Gta6PsoType.Struct:
                Struct(pso.Struct(member.Extra) ?? throw new InvalidDataException($"Unknown structure 0x{member.Extra:X8}."), block, at, depth);
                return;
            case Gta6PsoType.Pointer:
            case Gta6PsoType.OwnedPointer:
                pointers.Add((block, at));
                Pointer(BinaryPrimitives.ReadUInt64LittleEndian(Bytes(block, at, 8)), depth);
                return;
            case Gta6PsoType.AtArray:
            {
                pointers.Add((block, at));
                var d = Bytes(block, at, 16);
                List(Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]), depth);
                return;
            }
            case Gta6PsoType.AtArrayLarge:
            {
                pointers.Add((block, at));
                var d = Bytes(block, at, 16);
                List(Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[8..]), depth);
                return;
            }
            case Gta6PsoType.AtArray32:
            case Gta6PsoType.AtArray32Owned:
            {
                pointers.Add((block, at + 8));
                var d = Bytes(block, at, 16);
                List(Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d), depth);
                return;
            }
            case Gta6PsoType.SmallSet:
            {
                pointers.Add((block, at + 8));
                var d = Bytes(block, at, 16);
                List(Gta6Pso.Element(member), BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]), depth);
                return;
            }
            case Gta6PsoType.ArrayMember:
                Array(Gta6Pso.Element(member), block, at, (int)member.Extra, depth);
                return;
            case Gta6PsoType.AtFixedArray:
            {
                var element = Gta6Pso.Element(member);
                int stride = pso.SizeOf(element);
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(block, checked(at + (int)member.Extra * stride), 4));
                Array(element, block, at, (int)Math.Min(count, member.Extra), depth);
                return;
            }
            case Gta6PsoType.AtRangeArray:
            {
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(Bytes(block, at + 4, 4));
                Array(Gta6Pso.Element(member), block, at + 8, (int)Math.Min(count, member.Extra), depth);
                return;
            }
            case Gta6PsoType.BinaryMap:
            {
                pointers.Add((block, at + 8));
                var d = Bytes(block, at, 24);
                Pairs(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt16LittleEndian(d[16..]), dense: true, depth);
                return;
            }
            case Gta6PsoType.OpenHashMap:
            {
                pointers.Add((block, at + 8));
                var d = Bytes(block, at, 16);
                Pairs(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d), dense: false, depth);
                return;
            }
            case Gta6PsoType.SwissMap:
            case Gta6PsoType.SwissSet:
            {
                pointers.Add((block, at + 8));
                var d = Bytes(block, at, 16);
                uint groups = BinaryPrimitives.ReadUInt32LittleEndian(d), count = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
                if (count == 0)
                    return;
                var (slot, used) = pso.SwissTableSlots(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), groups);
                var pair = member.Type == Gta6PsoType.SwissMap ? pso.Struct(slot.Extra) : null;
                foreach (var (b, a) in used)
                {
                    if (pair is { Members.Count: 2 })
                        foreach (var m in pair.Members)
                            Member(m, b, a + m.Offset, depth + 1);
                    else
                        Member(slot, b, a, depth + 1);
                }
                return;
            }
            case Gta6PsoType.PointerWithCounter:
                return;   // its count lives in another member; not followed (no field of interest here so far)
            default:
                fields.Add(new Gta6PsoField(member, block, at));
                return;
        }
    }

    void Pointer(ulong pointer, int depth)
    {
        if (pso.Resolve(pointer) is not { } target)
            return;
        uint type = pso.Blocks[target.Block - 1].TypeHash;
        if (pso.Struct(type) is { } info)
            Struct(info, target.Block, target.Offset, depth);
    }

    void List(Gta6PsoMember element, ulong pointer, long count, int depth)
    {
        if (count <= 0 || pso.Resolve(pointer) is not { } target)
            return;
        Array(element, target.Block, target.Offset, checked((int)count), depth);
    }

    void Array(Gta6PsoMember element, int block, int at, int count, int depth)
    {
        int stride = pso.SizeOf(element);
        for (int i = 0; i < count; i++)
            Member(element, block, at + i * stride, depth + 1);
    }

    void Pairs(ulong pointer, uint count, bool dense, int depth)
    {
        if (count == 0 || pso.Resolve(pointer) is not { } target)
            return;
        if (pso.Struct(pso.Blocks[target.Block - 1].TypeHash) is not { Members.Count: 2 } pair)
            return;
        // A binary map holds count pairs; an open map count slots, the empty ones all zero.
        for (int i = 0; i < count; i++)
        {
            int at = target.Offset + i * pair.Size;
            if (!dense && Bytes(target.Block, at, pair.Size).IndexOfAnyExcept((byte)0) < 0)
                continue;
            foreach (var m in pair.Members)
                Member(m, target.Block, at + m.Offset, depth + 1);
        }
    }
}
