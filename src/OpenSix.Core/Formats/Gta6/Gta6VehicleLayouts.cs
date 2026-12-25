using System.Buffers.Binary;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// What the game says of the seats of its vehicles. A vehicle's info names a layout, which lists seats: each names the bone it
/// is at and the record of how people sit there. These names are hashes, such as of LAYOUT_PLANE_JUMBO and
/// SEAT_ANIM_SUPERCAR_FRONT_LEFT, made of the same words as the names of the clips for the seat.
/// </summary>
public sealed class Gta6VehicleLayouts(string gameFolder, Rpf9Keys keys)
{
    const string BonesPath = "00077000.psin";
    // The vehicle info's own layout: some also list further ones, for when they are something special.
    const uint LayoutMember = 0x2F19C989, BoneRecordMember = 0x196DE9AD;
    static readonly uint DataMember = GtaHash.JoaatCaseSensitive("Data"), NameMember = GtaHash.JoaatCaseSensitive("Name"),
        SeatsMember = GtaHash.JoaatCaseSensitive("Seats"), BoneMember = GtaHash.JoaatCaseSensitive("SeatBoneName");

    // By a layout's name the bone and the way to sit of each of its seats.
    readonly Lazy<Dictionary<uint, (uint Bone, uint Sits)[]>> layouts = new(() =>
    {
        var files = Gta6VehicleSeats.Read(Path.Combine(gameFolder, "packs.rpf"), keys, Gta6VehicleSeats.LayoutsPath, BonesPath);
        var bones = Records(files[1]).ToDictionary(record => record.Field(NameMember).UInt32, record => record.Field(BoneMember).UInt32);
        return Records(files[0]).ToDictionary(record => record.Field(NameMember).UInt32, record => record.Field(SeatsMember).Items()
            .Select(seat => (bones.GetValueOrDefault(seat.Field(BoneRecordMember).UInt32), seat.Field(Gta6VehicleSeats.SeatMember).UInt32)).ToArray());
    });

    readonly Dictionary<string, uint?> layoutOf = [];

    static IEnumerable<Gta6PsoNode> Records(byte[] file) => Gta6PsoNode.Root(Gta6Pso.Load(file)).Field(DataMember).Items();

    uint? Of(string vehicle)
    {
        lock (layoutOf)
            return layoutOf.TryGetValue(vehicle, out var known) ? known : layoutOf[vehicle] = Read(vehicle);
    }

    /// <summary>The hashes of a vehicle's layout and of how people sit at one of its bones; null when the game says nothing of it.</summary>
    public (uint Layout, uint Sits)? Of(string vehicle, string bone)
    {
        uint at = GtaHash.Joaat(bone);
        return Of(vehicle) is { } layout && layouts.Value[layout].FirstOrDefault(seat => seat.Bone == at) is { Bone: not 0 } found ? (layout, found.Sits) : null;
    }

    /// <summary>The bones and ways to sit of a vehicle's seats, by their hashes, the driver's first.</summary>
    public IReadOnlyList<(uint Bone, uint Sits)> Seats(string vehicle) => Of(vehicle) is { } layout ? layouts.Value[layout] : [];

    /// <summary>The layouts that have a seat in which people sit like this.</summary>
    public IReadOnlyList<uint> With(uint sits) => [.. layouts.Value.Where(layout => layout.Value.Any(seat => seat.Sits == sits)).Select(layout => layout.Key)];

    uint? Read(string vehicle)
    {
        try
        {
            var (info, flags, _, _) = Gta6VehicleMetadata.Extract(Path.Combine(gameFolder, "packs.rpf"), keys, $"{vehicle.ToLowerInvariant()}/vehicleinfo");
            var pso = Gta6Pso.LoadResource(info, flags);
            return Gta6PsoFields.Of(pso).Where(field => field.Member.NameHash == LayoutMember).Select(field => (uint?)BinaryPrimitives.ReadUInt32LittleEndian(pso.Block(field.Block)[field.At..]))
                .FirstOrDefault(layout => layouts.Value.ContainsKey(layout!.Value));
        }
        catch (InvalidDataException)
        {
            // Some that are only towed or stand about have none.
            return null;
        }
    }
}
