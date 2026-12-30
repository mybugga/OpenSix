using OpenSix.Core.Formats.Gta6.Packages;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>Says for people whose a change is that a mods folder's lists make (<see cref="Archives.Rpf9.Rpf9ManifestFile.Owner"/>).</summary>
public static class Gta6ModsOwners
{
    /// <summary>The name of the mod package an owner is, if it is one that is installed.</summary>
    public static string? PackageName(string modsFolder, string owner) => !owner.StartsWith(Gta6PackageInstaller.OwnerPrefix, StringComparison.Ordinal) ? null
        : Gta6PackageInstaller.List(modsFolder).FirstOrDefault(package => Gta6PackageInstaller.Owner(package.Id) == owner)?.Name;

    /// <summary>What to put after "changed by".</summary>
    public static string Describe(string modsFolder, string owner) => PackageName(modsFolder, owner) ?? owner switch
    {
        Gta6ModsEdits.Owner or Gta6ModsEdits.LegacyOwner or Gta6AddonPeds.Owner => "you",
        Gta6PedImporter.Owner => "Ped Import",
        Gta6AddonInstaller.Owner => "installed peds and clothes",
        Gta6ItemInstaller.Owner => "installed weapons and vehicles",
        Gta6ObjectPort.Owner => "installed props",
        Gta6AssetAddons.Group => "installed asset addons",
        _ when owner.StartsWith(Gta6VehicleInstaller.OwnerPrefix, StringComparison.Ordinal) => "installed vehicles",
        _ when owner.StartsWith(Gta6WeaponPort.OwnerPrefix, StringComparison.Ordinal) => "installed weapons",
        _ when owner.StartsWith(Gta6AnimationImporter.GroupPrefix, StringComparison.Ordinal) => "installed animations",
        _ when owner.StartsWith(Gta6ParticleInstaller.GroupPrefix, StringComparison.Ordinal) => "installed particles",
        _ when owner.StartsWith(Gta6PackageInstaller.OwnerPrefix, StringComparison.Ordinal) => "a mod package",
        _ => owner,
    };
}
