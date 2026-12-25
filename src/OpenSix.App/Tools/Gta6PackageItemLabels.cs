using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.App.Tools;

/// <summary>
/// A GTA VI package item in plain words for the installer and the builder ("Vehicle: kim4 (BMW M4)"). The names inside
/// packs are read first, off the interface thread (<see cref="PackName"/>); the words are made on it.
/// </summary>
static class Gta6PackageItemLabels
{
    /// <summary>
    /// The name a pack gives itself or what is in it ("kim4 (BMW M4)"), from the pack's own manifest, or null for other items
    /// and packs that can't be read. <paramref name="fileOnDisk"/> gives an item file as a file on disk (or null).
    /// </summary>
    public static string? PackName(Gta6ModPackageItem item, Func<string, string?> fileOnDisk)
    {
        try
        {
            switch (item)
            {
                case Gta6PackagePedItem ped when fileOnDisk(ped.File) is { } file:
                    using (var pack = Gta6ModelPack.Open(file))
                        return pack.Manifest.Name;
                case Gta6PackageVehicleItem vehicle when fileOnDisk(vehicle.File) is { } file:
                    using (var zip = ZipFile.OpenRead(file))
                    {
                        if (zip.GetEntry("manifest.json") is not { } entry)
                            return null;
                        using var stream = entry.Open();
                        var manifest = JsonSerializer.Deserialize<Gta6VehiclePackManifest>(stream, Gta6PortOptions.Json);
                        if (manifest == null)
                            return null;
                        string shown = string.Join(" ", new[] { manifest.MakeName, manifest.DisplayName }.Where(part => !string.IsNullOrWhiteSpace(part)));
                        return shown.Length > 0 ? $"{manifest.Name} ({shown})" : manifest.Name;
                    }
                case Gta6PackagePropItem prop when fileOnDisk(prop.File) is { } file:
                    return Some(Gta6ObjectPack.List(file).Select(o => o.Replaces == null ? o.Name : Format("Ui.Package.Item.InsteadOf", o.Name, o.Replaces)));
                case Gta6PackageWeaponItem weapon when fileOnDisk(weapon.File) is { } file:
                    return Some(Gta6WeaponPack.List(file).Select(w => w.DisplayName));
                default:
                    return null;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The first few names, and how many more there are.
    static string Some(IEnumerable<string> names)
    {
        const int shown = 4;
        var all = names.ToList();
        string first = string.Join(", ", all.Take(shown));
        return all.Count <= shown ? first : Format("Ui.Package.Item.AndMore", first, all.Count - shown);
    }

    /// <summary>Whether a ped pack holds clothes.</summary>
    public static bool IsClothes(string file)
    {
        try
        {
            using var pack = Gta6ModelPack.Open(file);
            return pack.Manifest.Garments.Count > 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The item in plain words, using the name its pack gives itself when there is one.</summary>
    public static string Label(Gta6ModPackageItem item, string? packName) => item switch
    {
        Gta6PackagePedItem ped => Format(ped.Clothes == true ? "Ui.Package.Item.Clothes" : "Ui.Package.Item.Ped", packName ?? Path.GetFileNameWithoutExtension(ped.File)),
        Gta6PackageVehicleItem vehicle => Format("Ui.Package.Item.Vehicle", packName ?? Path.GetFileNameWithoutExtension(vehicle.File)),
        Gta6PackagePropItem prop => Format("Ui.Package.Item.Prop", packName ?? Path.GetFileNameWithoutExtension(prop.File)),
        Gta6PackageWeaponItem weapon => Format("Ui.Package.Item.Weapon", packName ?? Path.GetFileNameWithoutExtension(weapon.File)),
        Gta6PackageReplaceItem replace => Format("Ui.Package.Item.Replace", $"{replace.Archive}/{replace.Path}"),
        Gta6PackageTextureItem texture => Format("Ui.Package.Item.Texture", texture.Texture, texture.Pack),
        Gta6PackageAnimationItem animation => Format(animation.Scene == null ? "Ui.Package.Item.Animation" : "Ui.Package.Item.Scene", animation.Dictionary, animation.Clips?.Count ?? 0),
        Gta6PackageParticlesItem particles => Format("Ui.Package.Item.Particles", particles.Label ?? particles.Dictionary),
        Gta6PackageAsiItem asi => asi.Extras is { Count: > 0 } extras
            ? Format("Ui.Package.Item.AsiExtras", Path.GetFileName(asi.File), extras.Count)
            : Format("Ui.Package.Item.Asi", Path.GetFileName(asi.File)),
        Gta6PackageSoundsItem sounds => Format("Ui.Package.Item.Sounds", sounds.Banks?.Count ?? 0),
        Gta6PackageAssetItem asset => Format("Ui.Package.Item.Asset", asset.Manifest),
        _ => item.Describe(),
    };

    static string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text(key), values);
}
