using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// A value in a <see cref="Gta6Pso"/>, read on demand: a structure (whose members <see cref="Field"/> finds by name hash),
/// a container (whose elements, or key/value pairs for maps, <see cref="Items"/> lists) or a single value. It walks the
/// data the way <see cref="Gta6PsoXml"/> writes it, without writing the whole file out, so code that needs a few members
/// of a large file (character kits, garment presets) reads only those.
/// </summary>
internal readonly struct Gta6PsoNode
{
    readonly Gta6Pso pso;
    readonly Gta6PsoMember? member;
    readonly Gta6PsoStruct? structure;
    readonly int block, at;

    Gta6PsoNode(Gta6Pso pso, Gta6PsoMember? member, Gta6PsoStruct? structure, int block, int at)
    {
        this.pso = pso;
        this.member = member;
        this.structure = structure;
        this.block = block;
        this.at = at;
    }

    /// <summary>The file's root structure.</summary>
    public static Gta6PsoNode Root(Gta6Pso pso) =>
        new(pso, null, pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash), pso.RootIndex, 0);

    public bool Exists => pso != null && (structure != null || member != null);

    /// <summary>The member this node is a value of (null for a structure node), and where its bytes are.</summary>
    public Gta6PsoMember? Member => member;
    public (int Block, int Offset) Location => (block, at);

    /// <summary>The structure this node is, or null for a container or single value.</summary>
    public Gta6PsoStruct? Structure => structure;

    // A member's value: structures and the structures pointers address become structure nodes.
    static Gta6PsoNode Of(Gta6Pso pso, Gta6PsoMember member, int block, int at)
    {
        switch (member.Type)
        {
            case Gta6PsoType.Struct:
                return new(pso, null, pso.Struct(member.Extra), block, at);
            case Gta6PsoType.Pointer:
            case Gta6PsoType.OwnedPointer:
                if (pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(block)[at..])) is not { } target)
                    return default;
                return new(pso, null, pso.Struct(pso.Blocks[target.Block - 1].TypeHash), target.Block, target.Offset);
            default:
                return new(pso, member, null, block, at);
        }
    }

    /// <summary>A structure's member with this name hash; a missing node when there is none.</summary>
    public Gta6PsoNode Field(uint nameHash)
    {
        if (structure == null)
            return default;
        foreach (var candidate in structure.Members)
            if (candidate.NameHash == nameHash)
                return Of(pso, candidate, block, at + candidate.Offset);
        return default;
    }

    /// <summary>Whether a structure has a member with this name hash.</summary>
    public bool Has(uint nameHash) => structure?.Members.Any(candidate => candidate.NameHash == nameHash) == true;

    /// <summary>A structure's members, each as a node.</summary>
    public IEnumerable<(uint Name, Gta6PsoNode Value)> Members()
    {
        if (structure == null)
            yield break;
        foreach (var candidate in structure.Members)
            yield return (candidate.NameHash, Of(pso, candidate, block, at + candidate.Offset));
    }

    /// <summary>A map entry's key and value (the two members of the pair structure).</summary>
    public Gta6PsoNode Key => structure is { Members.Count: 2 } pair ? Of(pso, pair.Members[0], block, at + pair.Members[0].Offset) : default;
    public Gta6PsoNode Value => structure is { Members.Count: 2 } pair ? Of(pso, pair.Members[1], block, at + pair.Members[1].Offset) : default;

    ReadOnlySpan<byte> Data => pso.Block(block)[at..];

    /// <summary>
    /// The elements of an array or set, or the key/value pairs of a map (read with <see cref="Key"/> and
    /// <see cref="Value"/>); nothing for other values.
    /// </summary>
    public IEnumerable<Gta6PsoNode> Items()
    {
        if (member == null)
            return [];
        var d = Data;
        switch (member.Type)
        {
            case Gta6PsoType.AtArray:
                return List(BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]));
            case Gta6PsoType.AtArrayLarge:
                return List(BinaryPrimitives.ReadUInt64LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[8..]));
            case Gta6PsoType.AtArray32:
            case Gta6PsoType.AtArray32Owned:
                return List(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d));
            case Gta6PsoType.SmallSet:
                return List(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]));
            case Gta6PsoType.ArrayMember:
                return Array(Gta6Pso.Element(member), block, at, (int)member.Extra);
            case Gta6PsoType.AtFixedArray:
            {
                var element = Gta6Pso.Element(member);
                int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d[checked((int)member.Extra * pso.SizeOf(element))..]), member.Extra);
                return Array(element, block, at, count);
            }
            case Gta6PsoType.AtRangeArray:
                return Array(Gta6Pso.Element(member), block, at + 8, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d[4..]), member.Extra));
            case Gta6PsoType.BinaryMap:
                return Pairs(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt16LittleEndian(d[16..]), skipEmpty: false);
            case Gta6PsoType.OpenHashMap:
                return Pairs(BinaryPrimitives.ReadUInt64LittleEndian(d[8..]), BinaryPrimitives.ReadUInt32LittleEndian(d), skipEmpty: true);
            case Gta6PsoType.SwissMap:
            case Gta6PsoType.SwissSet:
                return Swiss(BinaryPrimitives.ReadUInt32LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(d[8..]));
            default:
                return [];
        }
    }

    IEnumerable<Gta6PsoNode> List(ulong pointer, long count)
    {
        if (count <= 0 || pso.Resolve(pointer) is not { } target)
            return [];
        return Array(Gta6Pso.Element(member!), target.Block, target.Offset, checked((int)count));
    }

    IEnumerable<Gta6PsoNode> Array(Gta6PsoMember element, int arrayBlock, int start, int count)
    {
        int stride = pso.SizeOf(element);
        if (count < 0 || start < 0 || (long)stride * count > pso.Block(arrayBlock).Length - start)
            throw new InvalidDataException("A GTA VI PSO array extends beyond its data block.");
        var file = pso;
        return Enumerable.Range(0, count).Select(i => Of(file, element, arrayBlock, start + i * stride));
    }

    IEnumerable<Gta6PsoNode> Pairs(ulong pointer, long count, bool skipEmpty)
    {
        if (count <= 0 || pso.Resolve(pointer) is not { } target)
            yield break;
        var pair = pso.Struct(pso.Blocks[target.Block - 1].TypeHash);
        if (pair is not { Members.Count: 2 })
            throw new InvalidDataException("A GTA VI PSO map's storage is not a key/value pair.");
        var data = pso.Block(target.Block).Length;
        for (int i = 0, found = 0; found < count && target.Offset + (i + 1) * pair.Size <= data; i++)
        {
            int place = target.Offset + i * pair.Size;
            if (skipEmpty && pso.Block(target.Block).Slice(place, pair.Size).IndexOfAnyExcept((byte)0) < 0)
                continue;
            found++;
            yield return new(pso, null, pair, target.Block, place);
        }
    }

    IEnumerable<Gta6PsoNode> Swiss(uint groups, uint count, ulong pointer)
    {
        if (count == 0)
            return [];
        var (slot, used) = pso.SwissTableSlots(pointer, groups);
        var file = pso;
        if (member!.Type == Gta6PsoType.SwissMap)
        {
            var pair = pso.Struct(slot.Extra) ?? throw new InvalidDataException("A GTA VI PSO map's storage is not a key/value pair.");
            return used.Select(place => new Gta6PsoNode(file, null, pair, place.Block, place.Offset));
        }
        return used.Select(place => Of(file, slot, place.Block, place.Offset));
    }

    /// <summary>A whole-number or hash value (32 bits or less, sign-extended for signed types); zero otherwise.</summary>
    public uint UInt32
    {
        get
        {
            if (member == null)
                return 0;
            var d = Data;
            return member.Type switch
            {
                Gta6PsoType.Bool or Gta6PsoType.U8 or Gta6PsoType.Enum8 or Gta6PsoType.Bitset8 => d[0],
                Gta6PsoType.S8 => (uint)(sbyte)d[0],
                Gta6PsoType.U16 or Gta6PsoType.Enum16 or Gta6PsoType.Bitset16 => BinaryPrimitives.ReadUInt16LittleEndian(d),
                Gta6PsoType.S16 => (uint)BinaryPrimitives.ReadInt16LittleEndian(d),
                Gta6PsoType.S32 or Gta6PsoType.U32 or Gta6PsoType.StringHash or Gta6PsoType.PartialStringHash or Gta6PsoType.NamespacedHash or
                    Gta6PsoType.Enum32 or Gta6PsoType.Bitset32 or Gta6PsoType.HashInUInt64 => BinaryPrimitives.ReadUInt32LittleEndian(d),
                _ => (uint)UInt64,
            };
        }
    }

    /// <summary>A 64-bit value (texture and path hashes) or any smaller whole number; zero otherwise.</summary>
    public ulong UInt64
    {
        get
        {
            if (member == null)
                return 0;
            return member.Type switch
            {
                Gta6PsoType.S64 or Gta6PsoType.U64 or Gta6PsoType.UInt64Id or Gta6PsoType.NamespacedHash64 => BinaryPrimitives.ReadUInt64LittleEndian(Data),
                Gta6PsoType.Float or Gta6PsoType.Float16 or Gta6PsoType.Double or Gta6PsoType.StringMember or Gta6PsoType.StringPointer or
                    Gta6PsoType.AtString => 0,
                _ => UInt32,
            };
        }
    }

    /// <summary>Whether the value is 64 bits wide (a path-style MurmurHash3 name hash among them).</summary>
    public bool IsWide => member?.Type is Gta6PsoType.S64 or Gta6PsoType.U64 or Gta6PsoType.UInt64Id or Gta6PsoType.NamespacedHash64;

    /// <summary>A string value; null for other values.</summary>
    public string? Text => member?.Type switch
    {
        Gta6PsoType.StringMember => Gta6Pso.CString(Data[..(int)member.Extra]),
        Gta6PsoType.StringPointer => pso.PointedString(BinaryPrimitives.ReadUInt64LittleEndian(Data)),
        Gta6PsoType.AtString => pso.AtString(Data[..16]),
        _ => null,
    };
}
