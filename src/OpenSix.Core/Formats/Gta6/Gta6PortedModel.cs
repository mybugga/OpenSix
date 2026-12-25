using System.Numerics;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>A vehicle or prop that was ported to the game and is installed in its mods folder.</summary>
/// <param name="Name">What it is spawned by: for a prop shown instead of one of the game's, that one's name.</param>
/// <param name="File">A vehicle's pack or a prop's drawable.</param>
/// <param name="Written">When the file was: ported anew, it is another model.</param>
/// <param name="IsNew">Whether the game has none of its name without it.</param>
/// <param name="Donor">The game's vehicle that a vehicle is built on; people sit in it as in that one.</param>
/// <param name="Flags">A prop's page flags. A vehicle's are in its pack.</param>
sealed record Gta6PortedModel(Gta6ObjectKind Kind, string Name, string File, DateTime Written, bool IsNew = true, string? Donor = null, ulong Flags = 0)
{
    /// <summary>Those of a mods folder.</summary>
    public static IReadOnlyList<Gta6PortedModel> In(string modsFolder)
    {
        Gta6PortedModel Of(Gta6ObjectKind kind, string name, string file) => new(kind, name, file, System.IO.File.GetLastWriteTimeUtc(file));
        return
        [
            .. Gta6VehicleInstaller.Load(modsFolder).Vehicles.Select(vehicle => Of(Gta6ObjectKind.Vehicle, vehicle.Name, Path.Combine(modsFolder, vehicle.File)) with { Donor = vehicle.Donor.ToLowerInvariant() }),
            .. Gta6ObjectPort.Load(modsFolder).Objects.Select(prop => Of(Gta6ObjectKind.Prop, prop.SpawnName, Gta6ObjectPort.ModelFile(modsFolder, prop.Name)) with { Flags = prop.Flags, IsNew = prop.Replaces == null }),
        ];
    }

    public Gta6SceneModel Read()
    {
        if (Kind == Gta6ObjectKind.Prop)
        {
            var prop = Gta6DrawableFile.Load(System.IO.File.ReadAllBytes(File), Flags, Gta6DrawableFile.DrawableKind);
            return Gta6SceneModel.From(Name, prop, prop);
        }
        var (pack, files) = Gta6VehiclePackManifest.Read(File);
        Gta6DrawableFile? Body(string detail) => pack.Entries.Find(entry => entry.Entry.Equals(pack.Donor + detail, StringComparison.OrdinalIgnoreCase)) is { } body
            ? Gta6DrawableFile.Load(files[body.File], body.Flags, body.Kind) : null;
        var far = Body("") ?? throw new InvalidDataException($"{File} has no body in it.");
        var model = Gta6SceneModel.From(Name, Body(Gta6SceneModels.Detailed) ?? far, far);
        // One that has a driver's seat record of its own has its driver there, and not at the seat's bone.
        if (pack is not { ClipSeat: { } clips, ModelSeat: { } own } || pack.SeatMove.All(off => off == 0) || Gta6SeatControls.Driver(model) is not { } seat)
            return model;
        var (bone, off) = (model.Spots[seat], Vector3.Transform(new Vector3(own) - new Vector3(clips), Gta6SceneModel.Facing));
        return model with { Spots = new Dictionary<string, Gta6Placement>(model.Spots, StringComparer.OrdinalIgnoreCase) { [seat] = bone with { Position = bone.Position + off } } };
    }
}
