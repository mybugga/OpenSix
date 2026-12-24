using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An addon vehicle whose body was made another size than its donor's, or moved about its origin.</summary>
public sealed record Gta6HandlingMove(string Name, string Donor, float Size, Vector3 Shift);

/// <summary>
/// The game's handling (<c>data.rpf/data/vehiclehandling.psin</c>; the archive names it without its extension): one entry per vehicle, found by the joaat of its name,
/// with a parent entry (<see cref="ParentAt"/>) that gives every section the entry has none of (bus2's is bus: its own
/// centre of mass, bus's floating). An addon uses its donor's entry as it is, unless its body was resized or moved
/// (<see cref="Gta6VehicleResize"/>): the entry's places are metres from the vehicle's origin, so they stayed behind. The
/// c2bus, moved 2.29 m forward to its driver's seat, stood on its tail as soon as it drove, the Cessna 182 tipped onto its
/// tail, and the Tecnomar, 1.86 m up, floated with its propeller out of the water (2026-12-22). Such an addon gets an entry
/// of its own, its donor's child, with only the sections that hold places, theirs resized and moved as the body was.
/// </summary>
public static class Gta6VehicleHandling
{
    public const string EntryPath = "data/vehiclehandling";
    public const uint EntryType = 0x90779A14;
    /// <summary>The sections that hold places: mass and balance, wings and engines (aircraft), floating.</summary>
    public const uint MassType = 0xB4E0F8B0, FlightType = 0x76C01D33, FloatingType = 0x0D1B158A;
    /// <summary>The centre of mass (<see cref="MassType"/>), from the vehicle's origin.</summary>
    public const uint CentreOfMassMember = 0x9044A6A6;
    /// <summary>
    /// The lowest and highest corner of a box that floats (<see cref="FloatingType"/>); an axis at 0 is the body's own
    /// (calder's reaches 2.75 m up, its bottom and length are its hull's).
    /// </summary>
    public const uint FloatLowMember = 0x20266472, FloatHighMember = 0x1C7E11A3;
    // A wing's, tail's or fin's place and an engine's or rotor's (FlightType); a further floating box's centre and size.
    const uint WingMember = 0x1CDBC6D3, EngineMember = 0x6D629B08, BoxSizeMember = 0x4DBA32F6;
    static readonly uint BoxCentreMember = GtaHash.Joaat("centre");
    const int NameAt = 0x08, ParentAt = 0x0C, SectionsAt = 0x10;

    /// <summary>The least change of size and the shortest move that need an entry of their own.</summary>
    const float SizeSlack = 0.01f, ShiftSlack = 0.05f;

    public static bool NeedsOwn(float size, Vector3 shift) => Math.Abs(size - 1) > SizeSlack || shift.Length() > ShiftSlack;

    /// <summary>The handling file with an entry for each of <paramref name="moves"/>, after the game's own.</summary>
    public static byte[] AddVehicles(byte[] file, IReadOnlyList<Gta6HandlingMove> moves, List<string>? log = null)
    {
        foreach (var move in moves)
            file = Add(file, move, log);
        return file;
    }

    static byte[] Add(byte[] file, Gta6HandlingMove move, List<string>? log)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The handling file's checksum does not match.");
        uint name = GtaHash.Joaat(move.Name.ToLowerInvariant()), donor = GtaHash.Joaat(move.Donor.ToLowerInvariant());
        var entries = Entries(pso);
        if (entries.ContainsKey(name))
            throw new InvalidOperationException($"The game already has handling for {move.Name}.");
        if (!entries.TryGetValue(donor, out var donorEntry))
            throw new InvalidDataException($"The game has no handling for {move.Donor}.");

        // The donor's sections (its own or, where it has none, its nearest parent's) that hold a place, copied.
        var growth = new Gta6PsoGrowth(pso);
        var sections = new List<ulong>();
        foreach (uint type in new[] { MassType, FlightType, FloatingType })
            if (Section(pso, entries, donor, type) is { } section)
                sections.Add(growth.Append(section.Block, growth.DeepCopy(section.Block, section.Offset, type), like: section.Pointer));
        if (sections.Count == 0)
            throw new InvalidDataException($"{move.Donor}'s handling holds no centre of mass.");

        var entry = pso.Block(donorEntry.Block).Slice(donorEntry.Offset, pso.Struct(EntryType)!.Size).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(NameAt), name);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(ParentAt), donor);
        var (donorList, _) = Sections(pso, donorEntry);
        BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(SectionsAt + 8), growth.Append(pso.Resolve(donorList)!.Value.Block, Pointers(sections), 8, donorList));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(SectionsAt), (uint)sections.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(SectionsAt + 4), (uint)sections.Count);

        // The root's list again with the entry after the game's own (it doesn't end its block).
        var (list, count) = RootList(pso);
        var target = pso.Resolve(list)!.Value;
        var items = pso.Block(target.Block).Slice(target.Offset, count * 8);
        ulong added = growth.Append(donorEntry.Block, entry, like: donorEntry.Pointer);
        ulong grownList = growth.Append(target.Block, [.. items, .. Pointers([added])], 8, list);

        var data = growth.Apply(file);
        var grown = Gta6Pso.Load(data);
        int root = grown.Blocks[grown.RootIndex - 1].Offset;
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(root), grownList);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(root + 8), checked((ushort)(count + 1)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(root + 10), checked((ushort)(count + 1)));

        // The places in what was added (past the ends of the game's own blocks), moved as the body was.
        grown = Gta6Pso.Load(data);
        int moved = 0;
        foreach (var field in Gta6PsoFields.Of(grown).Where(f => f.Type is Gta6PsoType.Vec3V && f.At >= pso.Blocks[f.Block - 1].Length))
            moved += Move(data.AsSpan(grown.Blocks[field.Block - 1].Offset + field.At), field.Member.NameHash, move) ? 1 : 0;
        Gta6Pso.UpdateChecksum(data);

        var check = Gta6Pso.Load(data);
        if (check.ChecksumValid != true || !Entries(check).ContainsKey(name))
            throw new InvalidDataException($"The edited handling file does not list {move.Name}.");
        var from = CentreOfMass(check, move.Donor)!.Value;
        var to = CentreOfMass(check, move.Name)!.Value;
        log?.Add(FormattableString.Invariant($"{move.Name}: handling of its own, from {move.Donor}'s: {moved} places moved, centre of mass {from.Y:F2} m forward and {from.Z:F2} m up -> {to.Y:F2} and {to.Z:F2}."));
        return data;
    }

    // Whether the field holds a place and was changed.
    static bool Move(Span<byte> at, uint member, Gta6HandlingMove move)
    {
        bool corner = member is FloatLowMember or FloatHighMember, size = member == BoxSizeMember;
        if (!corner && !size && member != CentreOfMassMember && member != WingMember && member != EngineMember && member != BoxCentreMember)
            return false;
        bool changed = false;
        for (int k = 0; k < 3; k++)
        {
            float old = BinaryPrimitives.ReadSingleLittleEndian(at[(k * 4)..]);
            if (corner && old == 0)
                continue;
            float value = old * move.Size + (size ? 0 : move.Shift[k]);
            // (A corner that lands on the origin would read as the body's own.)
            if (corner && value == 0)
                value = 0.001f;
            BinaryPrimitives.WriteSingleLittleEndian(at[(k * 4)..], value);
            changed |= value != old;
        }
        return changed;
    }

    /// <summary>A vehicle's centre of mass, its own or its nearest parent's; null when the file has no such vehicle.</summary>
    public static Vector3? CentreOfMass(Gta6Pso pso, string vehicle)
    {
        var member = pso.Struct(MassType)?.Members.FirstOrDefault(m => m.NameHash == CentreOfMassMember);
        if (member == null || Section(pso, Entries(pso), GtaHash.Joaat(vehicle.ToLowerInvariant()), MassType) is not { } section)
            return null;
        var bytes = pso.Block(section.Block)[(section.Offset + member.Offset)..];
        return new Vector3(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
    }

    readonly record struct Place(ulong Pointer, int Block, int Offset);

    static (ulong List, int Count) RootList(Gta6Pso pso)
    {
        var root = pso.Block(pso.RootIndex);
        return (BinaryPrimitives.ReadUInt64LittleEndian(root), BinaryPrimitives.ReadUInt16LittleEndian(root[8..]));
    }

    static Dictionary<uint, Place> Entries(Gta6Pso pso)
    {
        var (list, count) = RootList(pso);
        var result = new Dictionary<uint, Place>();
        foreach (var place in Pointed(pso, list, count))
            if (pso.Blocks[place.Block - 1].TypeHash == EntryType)
                result.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(place.Block)[(place.Offset + NameAt)..]), place);
        return result;
    }

    static (ulong List, int Count) Sections(Gta6Pso pso, Place entry)
    {
        var bytes = pso.Block(entry.Block)[(entry.Offset + SectionsAt)..];
        return (BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes));
    }

    static Place? Section(Gta6Pso pso, Dictionary<uint, Place> entries, uint name, uint type)
    {
        var seen = new HashSet<uint>();
        while (seen.Add(name) && entries.TryGetValue(name, out var entry))
        {
            var (list, count) = Sections(pso, entry);
            foreach (var section in Pointed(pso, list, count))
                if (pso.Blocks[section.Block - 1].TypeHash == type)
                    return section;
            name = BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(entry.Block)[(entry.Offset + ParentAt)..]);
        }
        return null;
    }

    static List<Place> Pointed(Gta6Pso pso, ulong list, int count)
    {
        var result = new List<Place>();
        if (count == 0 || pso.Resolve(list) is not { } at)
            return result;
        var pointers = pso.Block(at.Block).Slice(at.Offset, count * 8);
        for (int i = 0; i < count; i++)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pointers[(i * 8)..]);
            if (pso.Resolve(pointer) is { } target)
                result.Add(new Place(pointer, target.Block, target.Offset));
        }
        return result;
    }

    static byte[] Pointers(IReadOnlyList<ulong> pointers)
    {
        var bytes = new byte[pointers.Count * 8];
        for (int i = 0; i < pointers.Count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), pointers[i]);
        return bytes;
    }
}
