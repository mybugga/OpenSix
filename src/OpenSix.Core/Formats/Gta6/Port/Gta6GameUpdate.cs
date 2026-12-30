using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Packages;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// What an update of the game does to mods. Their data and lists are made for one version of each of its archives and texture
/// databases, so the mod loader leaves out what is for another one (plugins/larp/larp_overlay_files.cpp). A mod stays listed
/// as installed then, but is out of the game until it is installed again. Those that are made together (peds and clothes,
/// vehicles, weapons, props) all come back once one of their kind is installed or taken out. Files and textures that were
/// replaced one by one are known by their names, and can be put in again as they are (<see cref="PutBack"/>). The same goes
/// for what was in a Legacy copy that somebody deleted, as they have to for one of another version of the game.
/// </summary>
public static class Gta6GameUpdate
{
    const int MostNames = 8;

    /// <summary>
    /// Lets go of mods' data in archives that the game has other versions of now, so that these can be changed again: that data
    /// is in the way of any other, and a list that is written while it is there no longer says which version it was for. The
    /// game had left all of it out already. Gives what there is to tell. Safe to run again after an interruption.
    /// </summary>
    internal static IReadOnlyList<string> LetGo(string modsFolder)
    {
        var outdated = Rpf9Overlay.Outdated(modsFolder);
        if (outdated.Count == 0)
            return [];
        string names = string.Join(", ", outdated.Order(StringComparer.OrdinalIgnoreCase)), none = outdated.All(archive => Rpf9Overlay.IsReadable(Path.Combine(modsFolder, archive))) ? "" : ", or none";
        string changed = $"{names}: the game has another version of {(outdated.Count == 1 ? "it" : "them")} now{none} (an update?).";
        var waiting = Gta6ModsEdits.Wait(modsFolder).Where(edit => outdated.Contains(edit.Archive)).ToList();
        var lists = Rpf9Manifest.Read(modsFolder).Where(file => IsOut(file, outdated)).ToList();
        foreach (var list in lists.Where(list => !list.IsEmptied))
            Rpf9Manifest.Empty(list, $"{changed} Nothing of this is in the game until it is installed again.");
        Rpf9Overlay.Collect(modsFolder);
        var mods = Describe(modsFolder, lists.Select(list => list.Owner).Concat(waiting.Select(Gta6ModsEdits.OwnerOf))).Names;
        var own = waiting.Where(edit => Gta6ModsEdits.IsUsers(Gta6ModsEdits.OwnerOf(edit))).Select(edit => edit.Name).Distinct().ToList();
        return
        [
            .. mods.Count == 0 ? Array.Empty<string>() : [$"{changed} Out of the game until they are installed again: {string.Join(", ", mods)}."],
            .. own.Count == 0 ? Array.Empty<string>() : [$"{changed} {own.Count} file(s) that you changed wait to be put in again: {string.Join(", ", own.Take(MostNames))}{(own.Count > MostNames ? ", ..." : "")}."],
        ];
    }

    /// <summary>
    /// Lets go of what mods have in Legacy copies of these archives that are gone, so that nothing takes it for what is added to
    /// the archives from now on. (Until then it is only told of: the copies may come back.)
    /// </summary>
    internal static void LetGo(string gameFolder, string modsFolder, Rpf9Keys keys, params IEnumerable<string> archives)
    {
        foreach (var (list, archive) in Gta6LegacyCopies.Missing(gameFolder, modsFolder, keys, Rpf9Manifest.Read(modsFolder), archives))
            Rpf9Manifest.Empty(list, $"The copy of {archive} that this was in is gone. Nothing of this is in the game until it is installed again.");
        Gta6ModsEdits.Wait(modsFolder);
    }

    // The game's archives, by their names in the game folder.
    static IEnumerable<string> ArchivesOf(string gameFolder)
    {
        string packs = Path.Combine(gameFolder, "pack");
        return Directory.EnumerateFiles(gameFolder, "*.rpf").Concat(Directory.Exists(packs) ? Directory.EnumerateFiles(packs, "*.rpf", SearchOption.AllDirectories) : [])
            .Select(path => Path.GetRelativePath(gameFolder, path));
    }

    /// <summary>How many files and textures that the user changed are out of the game until they are put in again.</summary>
    public static int Waiting(string modsFolder) =>
        Gta6ModsEdits.Users(modsFolder).Count(edit => edit.Waits) + Gta6TextureEdits.Users(modsFolder).Count(edit => edit.Waits);

    /// <summary>
    /// Puts the replaced files and textures in again that wait, the user's and those of mods that consist of them. A file that an
    /// update changed too, or may have, waits on unless it is among <paramref name="anyway"/>.
    /// </summary>
    public static Gta6PutBack PutBack(string gameFolder, string modsFolder, Rpf9Keys keys, IReadOnlyCollection<Gta6ModsEdit>? anyway = null)
    {
        Gta6ModsLayout.Prepare(modsFolder);
        Gta6ModsArchive.Need(modsFolder, Gta6ModsEdits.Waiting(modsFolder).Select(edit => edit.Archive).Concat(Gta6TextureEdits.Waiting(modsFolder).Select(edit => edit.Database)));
        LetGo(gameFolder, modsFolder, keys, ArchivesOf(gameFolder));
        var (textures, log) = Gta6TextureEdits.Renew(gameFolder, modsFolder);
        return new(Gta6ModsEdits.Renew(gameFolder, modsFolder, keys, anyway), textures, log);
    }

    /// <summary>The mods that are out of the game until they are installed again. (Without keys, what was in a deleted copy isn't known.)</summary>
    public static Gta6ModsOut ModsOut(string gameFolder, string modsFolder, Rpf9Keys? keys)
    {
        var (lists, outdated) = (Rpf9Manifest.Read(modsFolder), Rpf9Overlay.Outdated(modsFolder));
        var missing = keys == null ? [] : Gta6LegacyCopies.Missing(gameFolder, modsFolder, keys, lists, ArchivesOf(gameFolder));
        return Describe(modsFolder, [.. lists.Where(list => IsOut(list, outdated)).Concat(missing.Select(x => x.List)).Select(list => list.Owner),
            .. Gta6ModsEdits.Waiting(modsFolder).Select(Gta6ModsEdits.OwnerOf), .. Gta6TextureEdits.Waiting(modsFolder).Select(Gta6TextureEdits.OwnerOf),
            .. Gta6TextureBackups.OutdatedOwners(modsFolder)]);
    }

    static bool IsOut(Rpf9ManifestFile file, IReadOnlySet<string> outdated) => file.IsEmptied || (!file.IsByHand && file.Archives.Any(outdated.Contains));

    // Whether what a package made is among what an owner's list says. Those of a kind that is made together share lists.
    static bool IsOf(string owner, Gta6InstalledPackage package)
    {
        bool Starts(string prefix) => owner.StartsWith(prefix, StringComparison.Ordinal);
        return package.Records.Any(record => record.Type switch
        {
            "ped" => owner == Gta6AddonInstaller.Owner,
            "vehicle" => owner == Gta6ItemInstaller.Owner || Starts(Gta6VehicleInstaller.OwnerPrefix),
            "weapon" => owner == Gta6ItemInstaller.Owner || Starts(Gta6WeaponPort.OwnerPrefix),
            "prop" => owner == Gta6ObjectPort.Owner,
            "animation" => owner == Gta6AnimationImporter.GroupPrefix + record.Name,
            "particles" => owner == Gta6ParticleInstaller.GroupPrefix + record.Name,
            _ => owner == Gta6PackageInstaller.Owner(package.Id),
        });
    }

    static Gta6ModsOut Describe(string modsFolder, IEnumerable<string> owners)
    {
        var mods = owners.Where(owner => !Gta6ModsEdits.IsUsers(owner)).Distinct().ToList();
        var packages = Gta6PackageInstaller.List(modsFolder).Where(package => mods.Any(owner => IsOf(owner, package))).ToList();
        return new([.. packages.Select(package => package.Name), .. mods.Where(owner => !packages.Any(package => IsOf(owner, package))).Select(owner => Gta6ModsOwners.Describe(modsFolder, owner)).Distinct()],
            packages.Select(package => package.Id).ToHashSet());
    }
}

/// <summary>Mods that are out of the game until they are installed again (<see cref="Gta6GameUpdate.ModsOut"/>).</summary>
/// <param name="Names">Packages by their names, others in words.</param>
/// <param name="Packages">The ids of the installed packages among them.</param>
public sealed record Gta6ModsOut(IReadOnlyList<string> Names, IReadOnlySet<string> Packages);

/// <summary>What was put in again (<see cref="Gta6GameUpdate.PutBack"/>).</summary>
/// <param name="Textures">The replaced textures that are in again.</param>
/// <param name="Log">What there is to tell of those that go on waiting.</param>
public sealed record Gta6PutBack(Gta6RenewedEdits Files, IReadOnlyList<Gta6TextureEdit> Textures, IReadOnlyList<string> Log);
