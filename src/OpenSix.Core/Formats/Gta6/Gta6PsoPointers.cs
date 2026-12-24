using System.Buffers.Binary;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>Where the data blocks of a GTA VI PSO file hold pointers (a block and an offset in it, <see cref="Gta6Pso.Resolve"/>).</summary>
public static class Gta6PsoPointers
{
    /// <summary>
    /// The places of the pointers in <paramref name="data"/>, the data of a block of <paramref name="type"/>: of all its
    /// entries, whether anything leads to them or not. Null pointers are left out.
    /// </summary>
    public static IReadOnlyList<int> In(Gta6Pso pso, uint type, ReadOnlySpan<byte> data)
    {
        var places = new List<int>();
        if (pso.Struct(type) is { } info)
        {
            if (info.Size == 0 || data.Length % info.Size != 0)
                throw new InvalidDataException($"A block of 0x{type:X8} doesn't hold whole entries.");
            for (int at = 0; at < data.Length; at += info.Size)
                OfStruct(pso, info, data, at, places);
            return places;
        }
        if (PointerAt((Gta6PsoType)type) is not { } offset)
            return places;
        if (offset != 0 || (Gta6PsoType)type is not (Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.StringPointer))
            throw new NotSupportedException($"Pointers in a block of {(Gta6PsoType)type} can't be told yet.");
        for (int at = 0; at + 8 <= data.Length; at += 8)
            Add(data, at, places);
        return places;
    }

    static void OfStruct(Gta6Pso pso, Gta6PsoStruct info, ReadOnlySpan<byte> data, int at, List<int> places)
    {
        foreach (var member in info.Members)
            OfMember(pso, member, data, at + member.Offset, places);
    }

    static void OfMember(Gta6Pso pso, Gta6PsoMember member, ReadOnlySpan<byte> data, int at, List<int> places)
    {
        switch (member.Type)
        {
            case Gta6PsoType.Struct:
                OfStruct(pso, pso.Struct(member.Extra) ?? throw new InvalidDataException($"Unknown structure 0x{member.Extra:X8}."), data, at, places);
                return;
            case Gta6PsoType.ArrayMember:
                Elements(data, at, (int)member.Extra);
                return;
            case Gta6PsoType.AtFixedArray:
                Elements(data, at, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[(at + (int)member.Extra * pso.SizeOf(Gta6Pso.Element(member)))..]), member.Extra));
                return;
            case Gta6PsoType.AtRangeArray:
                Elements(data, at + 8, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]), member.Extra));
                return;
            case Gta6PsoType.AtString when (data[at + 15] & 0x80) != 0:
                return;
        }
        if (PointerAt(member.Type) is { } offset)
            Add(data, at + offset, places);

        void Elements(ReadOnlySpan<byte> bytes, int first, int count)
        {
            var element = Gta6Pso.Element(member);
            int stride = pso.SizeOf(element);
            for (int i = 0; i < count; i++)
                OfMember(pso, element, bytes, first + i * stride, places);
        }
    }

    // Where a value of a type holds a pointer; null for one that holds none.
    static int? PointerAt(Gta6PsoType type) => type switch
    {
        Gta6PsoType.Pointer or Gta6PsoType.OwnedPointer or Gta6PsoType.StringPointer or Gta6PsoType.PointerWithCounter or Gta6PsoType.AtString or
            Gta6PsoType.AtArray or Gta6PsoType.AtArrayLarge or Gta6PsoType.AtBitset => 0,
        Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned or Gta6PsoType.BinaryMap => 8,
        // The empty slots of these would have to be told from the used ones.
        Gta6PsoType.OpenHashMap or Gta6PsoType.SwissMap or Gta6PsoType.SmallSet or Gta6PsoType.SwissSet =>
            throw new NotSupportedException($"Pointers in a file with a {type} can't be told yet."),
        _ => null,
    };

    static void Add(ReadOnlySpan<byte> data, int at, List<int> places)
    {
        if ((BinaryPrimitives.ReadUInt64LittleEndian(data[at..]) & ~(1UL << 63)) != 0)
            places.Add(at);
    }
}
