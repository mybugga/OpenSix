using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The one step that puts the installed addons' items into the game's item database, in a mods copy of the story pack: the
/// weapons' and the vehicles' items share one file, so whichever installer runs, the file is made from the game's own with
/// the items of both, and what one removes leaves the other's as they were. The items come from the installers' own lists of
/// what is installed. An edited file is ready before anything in the mods folder is touched, and a rebuild that fails puts
/// the one before back.
/// </summary>
public static class Gta6ItemInstaller
{
    public const string Owner = "items:catalog";
    /// <summary>The weapon installer's owner of the catalog when only weapons had items.</summary>
    const string WeaponsOwner = Gta6WeaponPort.OwnerPrefix + "catalog";

    /// <summary>
    /// Rebuilds the item database for all installed addons, or takes the edited one out when none has an item.
    /// </summary>
    /// <param name="weapons">The weapons' items; null for those of the weapons installed (for the weapon installer, which saves its list last).</param>
    /// <param name="copyForVehicles">Whether to copy the story pack (19 GB) for vehicles alone. Weapons can't do without it;
    /// vehicles can only not be registered, so they wait until it is there or asked for.</param>
    public static IReadOnlyList<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyList<Gta6CatalogItem>? weapons = null,
        bool copyForVehicles = false)
    {
        var log = new List<string>(Gta6ModsLayout.Prepare(modsFolder));
        log.AddRange(Rebuild(gameFolder, modsFolder, keys, weapons ?? Gta6WeaponPort.CatalogItems(gameFolder, modsFolder, keys),
            Gta6VehicleInstaller.CatalogItems(gameFolder, modsFolder, keys, log), copyForVehicles));
        return log;
    }

    internal static List<string> Rebuild(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyList<Gta6CatalogItem> weapons,
        IReadOnlyList<Gta6CatalogItem> vehicles, bool copyForVehicles)
    {
        var log = new List<string>();
        if (vehicles.Count == 0 && copyForVehicles)
            log.Add("No addon vehicle with a name of its own is installed.");
        bool copied = File.Exists(Path.Combine(modsFolder, Gta6ItemCatalog.Archive));
        if (vehicles.Count > 0 && weapons.Count == 0 && !copied && !copyForVehicles)
        {
            log.Add("The addon vehicles drive and look as usual, but can't be registered as your own at a Pay 'n' Spray. To make that possible, run "
                + $"opensix gta6 vehicle-shops once: it copies a game archive of {Gta6ModsWriter.Size(Gta6ModsWriter.LengthOf(Path.Combine(gameFolder, Gta6ItemCatalog.Archive)))} into the mods folder.");
            vehicles = [];
        }
        IReadOnlyList<Gta6CatalogItem> items = [.. weapons, .. vehicles];
        if (items.Count == 0 && !copied)
        {
            Rpf9Manifest.Remove(modsFolder, Owner);
            Rpf9Manifest.Remove(modsFolder, WeaponsOwner);
            return log;
        }
        if (items.Count == 0 && !IsInstalled(modsFolder))
            return log;
        var files = Files(Path.Combine(gameFolder, Gta6ItemCatalog.Archive), keys, items, vehicles, log);
        string story = Gta6VehicleInstaller.ModsCopy(gameFolder, modsFolder, Gta6ItemCatalog.Archive, log);
        if (IsOutdated(modsFolder))
            log.Add("An older OpenSix tool has installed weapons here since: the item database is made anew for all addons. Don't use that tool any more.");
        TakeOver(modsFolder);
        using var rewind = Gta6ModsRewind.BeginKeepingOld(modsFolder, keys, story, Owner);
        // (The tables hold the hashes of paths without their extensions.)
        Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Items, Owner,
            [.. files.Select(file => file.Path == null ? Gta6AddonParts.RedirectFile(story, keys, Path.ChangeExtension(file.NestedPath, null), file.Data).Redirect
                : Gta6AddonParts.RedirectDeflatedFile(story, keys, file.NestedPath, file.Path, file.Data).Redirect)]);
        rewind.Finish();
        log.Add($"Catalog: {items.Count} item(s){(vehicles.Count > 0 ? $", {vehicles.Count} of them vehicles' with prices" : "")}.");
        return log;
    }

    // The item database's files that change with these items, made from the game's: a path of null is that of a file of the
    // story pack itself. Only the vehicles need prices and unlocks: the addon weapons aren't sold, and work without.
    static List<(string NestedPath, string? Path, byte[] Data)> Files(string storyPath, Rpf9Keys keys, IReadOnlyList<Gta6CatalogItem> items,
        IReadOnlyList<Gta6CatalogItem> vehicles, List<string> log)
    {
        var files = new List<(string NestedPath, string? Path, byte[] Data)>();
        if (items.Count > 0)
            files.Add((Gta6ItemCatalog.NestedPath, Gta6ItemCatalog.FilePath, Gta6ItemCatalog.AddItems(Gta6ItemCatalog.Extract(storyPath, keys), items)));
        if (vehicles.Count == 0)
            return files;
        files.Add((Gta6ItemPrices.NestedPath, Gta6ItemPrices.FilePath,
            Gta6ItemPrices.AddItems(Gta6ItemMaps.Extract(storyPath, keys, Gta6ItemPrices.NestedPath, Gta6ItemPrices.FilePath), vehicles)));
        var (list, awards, left) = Gta6ItemUnlocks.AddItems(Gta6ItemMaps.Extract(storyPath, keys, Gta6ItemUnlocks.ListPath),
            Gta6ItemMaps.Extract(storyPath, keys, Gta6ItemUnlocks.AwardsNestedPath, Gta6ItemUnlocks.AwardsPath), vehicles);
        if (left.Count < vehicles.Count)
        {
            files.Add((Gta6ItemUnlocks.ListPath, null, list));
            files.Add((Gta6ItemUnlocks.AwardsNestedPath, Gta6ItemUnlocks.AwardsPath, awards));
        }
        if (left.Count > 0)
            log.Add($"The game doesn't unlock the donors of {string.Join(", ", left.Select(item => item.Model!.Split('/')[0]))} at the start, so shops may refuse them.");
        return files;
    }

    /// <summary>Whether an older tool has installed weapons beside the shared item database, whose items the game doesn't see.</summary>
    public static bool IsOutdated(string modsFolder) => Rpf9Manifest.Find(modsFolder, Owner) != null && Rpf9Manifest.Find(modsFolder, WeaponsOwner) != null;

    static bool IsInstalled(string modsFolder) => Rpf9Manifest.Read(modsFolder).Any(file => file.Owner is Owner or WeaponsOwner);

    /// <summary>Makes the catalog the weapon installer wrote under its own name this step's, to be rebuilt with it.</summary>
    internal static void TakeOver(string modsFolder)
    {
        if (Rpf9Manifest.Find(modsFolder, WeaponsOwner) is not { } old)
            return;
        if (Rpf9Manifest.Find(modsFolder, Owner) == null)
            Rpf9Manifest.Write(modsFolder, Rpf9ManifestLayer.Items, Owner, [new Rpf9ManifestSection(Owner, [.. old.Lines])]);
        Rpf9Manifest.Remove(modsFolder, WeaponsOwner);
    }
}
