using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>An addon vehicle whose driver sits elsewhere than its donor's clips put them, and how far off (x, y, z in metres).</summary>
public sealed record Gta6SeatMove(string Name, string Donor, uint Layout, Vector3 Move)
{
    /// <summary>The addon's own layout, which its vehicleinfo names in place of its donor's (<see cref="Layout"/>).</summary>
    public uint OwnLayout => GtaHash.Joaat($"{Name.ToLowerInvariant()}/layout");
    public uint OwnSeat => GtaHash.Joaat($"{Name.ToLowerInvariant()}/seat");
}

/// <summary>
/// The driver's place of an addon that isn't moved to where its donor's clips sit the driver
/// (<see cref="Gta6VehicleResize.Shift"/>): a boat floats by its origin, so the Tecnomar's driver stood 2 m from its seat, and
/// the C2 bus's moved on with the bus (2026-12-22). A vehicle's layout (<see cref="LayoutsPath"/>) names a seat record for each of its seats
/// (<see cref="SeatsPath"/>), which holds an offset the driver is put at from there. Both are shared with other vehicles, so
/// the addon gets a copy of each: a seat with the offset, and a layout with that seat.
/// </summary>
public static class Gta6VehicleSeats
{
    public const string NestedPath = "packs/base/data/transport/transport_metadata", SeatsPath = "0006d000.psin", LayoutsPath = "0004b000.psin";
    /// <summary>A seat record's offset from the place its clips give, and the seat record a layout's seat names.</summary>
    public const uint OffsetMember = 0xA6E59CB7, SeatMember = 0xA320A21A;
    // (A record's C7445020, which 74 of the game's 411 give, is no place the body goes by: the C2 bus's and the Tecnomar's
    // drivers stayed at their clips' with the model's seat in it, 2026-12-23.)
    static readonly uint NameMember = GtaHash.JoaatCaseSensitive("Name");

    /// <summary>
    /// What brings the driver and the model's seat (<paramref name="fitted"/>, as the fit puts it) together: an aircraft moved
    /// about its origin, or, for a boat and a ground vehicle, a seat record of its own with an offset, when the model's seat is
    /// as far as <see cref="RecordReach"/> from where the donor's clips put the driver (<paramref name="clipSeat"/>).
    /// </summary>
    /// <remarks>
    /// The offset moves the first-person camera too, and that hangs on the seat's bone (2026-12-22: with the bone on the
    /// Tecnomar's seat the camera came 1.86 m under it, below the deck), so the bone stays where the donor's clips have it.
    /// </remarks>
    internal static (Vector3 Shift, Vector3 SeatMove) Reach(Vector3 fitted, Vector3 clipSeat, bool aircraft)
    {
        if (aircraft)
            return (Gta6VehicleResize.ToSeat(fitted, clipSeat), Vector3.Zero);
        return (Vector3.Zero, Vector3.Distance(fitted, clipSeat) < RecordReach ? Vector3.Zero : HeldFor(fitted, clipSeat) - clipSeat);
    }

    /// <summary>
    /// How far the model's seat must be from the clips' for a seat record of its own, in metres. Nearer, the driver sits that
    /// far off: the record's offset costs more, the first-person camera up to 2 m from the seat and a driver who gets in and
    /// out in an instant (2026-12-23).
    /// </summary>
    internal const float RecordReach = 1;

    // How far a seated body stays from its record's place, and from where that is measured: fitted to fifteen offsets of the
    // C2 bus's and the Tecnomar's records, which it gives to 22 cm (2026-12-22 and 23).
    const float BodyReach = 1.9f;
    static readonly Vector3 BodyLag = new(0, 0.15f, 0.2f);

    /// <summary>
    /// Where the game puts a seated body: where its clips have it (<paramref name="clip"/>), but with a seat record of its own
    /// only as far from the record's place (<paramref name="held"/>, its seat's bone and the offset) as it reaches.
    /// </summary>
    internal static Vector3 BodyAt(Vector3 clip, Vector3 held, bool ownRecord)
    {
        var from = clip - BodyLag - held;
        return !ownRecord || from.Length() <= BodyReach ? clip : held + BodyLag + Vector3.Normalize(from) * BodyReach;
    }

    /// <summary>The place a record needs for the body to come to <paramref name="seat"/>: past it, away from the clips' (see <see cref="BodyAt"/>).</summary>
    internal static Vector3 HeldFor(Vector3 seat, Vector3 clip) => seat - BodyLag + Vector3.Normalize(seat - clip) * BodyReach;

    /// <summary>The two files as an archive of the game's packs holds them.</summary>
    public static (byte[] Seats, byte[] Layouts) Read(string packsPath, Rpf9Keys keys)
    {
        var files = Read(packsPath, keys, SeatsPath, LayoutsPath);
        return (files[0], files[1]);
    }

    /// <summary>Files of <see cref="NestedPath"/>.</summary>
    internal static byte[][] Read(string packsPath, Rpf9Keys keys, params string[] paths)
    {
        using var packs = Rpf9Archive.Open(packsPath, keys, Rpf9Names.Shared());
        var nested = packs.Entries.FirstOrDefault(e => e.IsArchive && e.NameHash == Rpf9Names.Hash(NestedPath))
            ?? throw new InvalidDataException($"packs.rpf has no {NestedPath}.");
        using var archive = packs.OpenNested(nested);
        return [.. paths.Select(path => archive.Extract(archive.Find(path) is { IsArchive: false, IsResource: false } file ? file
            : throw new InvalidDataException($"{NestedPath} has no {path}.")))];
    }

    /// <summary>The layout a vehicleinfo names (one of <paramref name="layouts"/>' records); null unless it names exactly one.</summary>
    public static uint? LayoutOf(byte[] vehicleInfo, ulong flags, byte[] layouts)
    {
        var known = Records(Gta6Pso.Load(layouts)).Keys.ToHashSet();
        var pso = Gta6Pso.LoadResource(vehicleInfo, flags);
        var named = Gta6PsoFields.Of(pso).Where(f => f.Type == Gta6PsoType.StringHash).Select(f => U32(pso, f)).Where(known.Contains).Distinct().Take(2).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    /// <summary>Both files with a seat and a layout of its own for each of <paramref name="moves"/>, after the game's own.</summary>
    public static (byte[] Seats, byte[] Layouts) AddVehicles(byte[] seats, byte[] layouts, IReadOnlyList<Gta6SeatMove> moves, List<string>? log = null)
    {
        foreach (var move in moves)
        {
            uint seat = DriversSeat(layouts, move);
            seats = AddCopy(seats, seat, move.OwnSeat, (data, field) =>
            {
                if (field.Member.NameHash != OffsetMember)
                    return false;
                for (int k = 0; k < 3; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(data[(k * 4)..], BinaryPrimitives.ReadSingleLittleEndian(data[(k * 4)..]) + move.Move[k]);
                return true;
            });
            layouts = AddCopy(layouts, move.Layout, move.OwnLayout, (data, field) =>
            {
                if (field.Member.NameHash != SeatMember || BinaryPrimitives.ReadUInt32LittleEndian(data) != seat)
                    return false;
                BinaryPrimitives.WriteUInt32LittleEndian(data, move.OwnSeat);
                return true;
            });
            log?.Add(FormattableString.Invariant($"{move.Name}: a driver's seat of its own, {move.Move.X:F2} m right, {move.Move.Y:F2} m forward and {move.Move.Z:F2} m up from {move.Donor}'s (seat {move.OwnSeat:X8} from {seat:X8}, layout {move.OwnLayout:X8} from {move.Layout:X8})."));
        }
        return (seats, layouts);
    }

    // The seat record of the first seat of the donor's layout, the driver's.
    static uint DriversSeat(byte[] layouts, Gta6SeatMove move)
    {
        var pso = Gta6Pso.Load(layouts);
        if (!Records(pso).TryGetValue(move.Layout, out var layout))
            throw new InvalidDataException($"The game has no vehicle layout {move.Layout:X8} ({move.Donor}'s).");
        var info = pso.Struct(pso.Blocks[layout.Block - 1].TypeHash)!;
        foreach (var member in info.Members)
            if (ArrayAt(member) is var (pointerAt, _, _) && pso.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(pso.Block(layout.Block)[(layout.Offset + member.Offset + pointerAt)..])) is { } items
                && pso.Struct(pso.Blocks[items.Block - 1].TypeHash)?.Members.FirstOrDefault(m => m.NameHash == SeatMember) is { } seat)
                return BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(items.Block)[(items.Offset + seat.Offset)..]);
        throw new InvalidDataException($"{move.Donor}'s vehicle layout {move.Layout:X8} has no seat.");
    }

    delegate bool Edit(Span<byte> data, Gta6PsoField field);

    // A file with a copy of its record `from` named `name` at the end of its list; `edit` changes the copy's fields and says
    // which it changed (one at least).
    static byte[] AddCopy(byte[] file, uint from, uint name, Edit edit)
    {
        var pso = Gta6Pso.Load(file);
        if (pso.ChecksumValid != true)
            throw new InvalidDataException("The seat file's checksum does not match.");
        var records = Records(pso);
        if (records.ContainsKey(name))
            throw new InvalidOperationException($"The game already has a record {name:X8}.");
        if (!records.TryGetValue(from, out var record))
            throw new InvalidDataException($"The game has no record {from:X8}.");

        uint type = pso.Blocks[record.Block - 1].TypeHash;
        var growth = new Gta6PsoGrowth(pso);
        var copy = growth.DeepCopy(record.Block, record.Offset, type);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(NameAt(pso, type)), name);
        ulong added = growth.Append(record.Block, copy, like: record.Pointer);
        var (at, list, count) = RootList(pso);
        var target = pso.Resolve(list)!.Value;
        var pointer = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(pointer, added);
        ulong grownList = growth.Append(target.Block, [.. pso.Block(target.Block).Slice(target.Offset, count * 8), .. pointer], 8, list);

        var data = growth.Apply(file);
        var grown = Gta6Pso.Load(data);
        int root = grown.Blocks[grown.RootIndex - 1].Offset;
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(root + at.Pointer), grownList);
        foreach (int countAt in new[] { at.Count, at.Count + (at.Wide ? 4 : 2) })
            if (at.Wide)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(root + countAt), (uint)count + 1);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(root + countAt), checked((ushort)(count + 1)));

        // The copy's fields: those past the ends of the game's own blocks.
        grown = Gta6Pso.Load(data);
        int edited = 0;
        foreach (var field in Gta6PsoFields.Of(grown).Where(f => f.At >= pso.Blocks[f.Block - 1].Length))
            edited += edit(data.AsSpan(grown.Blocks[field.Block - 1].Offset + field.At), field) ? 1 : 0;
        Gta6Pso.UpdateChecksum(data);
        var check = Gta6Pso.Load(data);
        if (edited == 0 || check.ChecksumValid != true || Records(check).Count != records.Count + 1 || !Records(check).ContainsKey(name))
            throw new InvalidDataException($"The copy of record {from:X8} did not take its changes.");
        return data;
    }

    readonly record struct Place(ulong Pointer, int Block, int Offset);

    // A file's records, by name: the root's list of pointers.
    static Dictionary<uint, Place> Records(Gta6Pso pso)
    {
        var (_, list, count) = RootList(pso);
        var result = new Dictionary<uint, Place>();
        if (pso.Resolve(list) is not { } at)
            return result;
        var pointers = pso.Block(at.Block).Slice(at.Offset, count * 8);
        for (int i = 0; i < count; i++)
        {
            ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(pointers[(i * 8)..]);
            if (pso.Resolve(pointer) is { } target)
                result.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(target.Block)[(target.Offset + NameAt(pso, pso.Blocks[target.Block - 1].TypeHash))..]),
                    new Place(pointer, target.Block, target.Offset));
        }
        return result;
    }

    static int NameAt(Gta6Pso pso, uint type) => pso.Struct(type)?.Members.FirstOrDefault(m => m.NameHash == NameMember)?.Offset
        ?? throw new InvalidDataException($"Records of type {type:X8} have no name.");

    static ((int Pointer, int Count, bool Wide) At, ulong List, int Count) RootList(Gta6Pso pso)
    {
        var root = pso.Block(pso.RootIndex);
        foreach (var member in pso.Struct(pso.Blocks[pso.RootIndex - 1].TypeHash)!.Members)
            if (ArrayAt(member) is var (pointer, countAt, wide))
            {
                var at = (Pointer: member.Offset + pointer, Count: member.Offset + countAt, Wide: wide);
                return (at, BinaryPrimitives.ReadUInt64LittleEndian(root[at.Pointer..]),
                    wide ? (int)BinaryPrimitives.ReadUInt32LittleEndian(root[at.Count..]) : BinaryPrimitives.ReadUInt16LittleEndian(root[at.Count..]));
            }
        throw new InvalidDataException("The seat file's root has no list.");
    }

    // Where an array member keeps its pointer and its count (its capacity follows), and whether those are 32-bit.
    static (int Pointer, int Count, bool Wide)? ArrayAt(Gta6PsoMember member) => member.Type switch
    {
        Gta6PsoType.AtArray => (0, 8, false),
        Gta6PsoType.AtArrayLarge => (0, 8, true),
        Gta6PsoType.AtArray32 or Gta6PsoType.AtArray32Owned => (8, 0, true),
        _ => null,
    };

    static uint U32(Gta6Pso pso, Gta6PsoField field) => BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(field.Block)[field.At..]);
}
