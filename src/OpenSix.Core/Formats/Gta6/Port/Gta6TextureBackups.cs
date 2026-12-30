using System.Globalization;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The texture databases as they were before mods added textures to them, kept under backups\ttdb: the ped databases before the
/// addon peds' and clothes', the UI one before the weapons' pictures (<see cref="Gta6WeaponPictures"/>). A rebuild starts from
/// them. The folder looks like one that can be deleted, so what is missing of the ped databases' is made again
/// (<see cref="Recover"/>) before an install writes anything; a database that has addon textures is never taken for the one
/// before them.
/// </summary>
internal static class Gta6TextureBackups
{
    /// <summary>What the names of those end with.</summary>
    public static readonly IReadOnlyList<string> Suffixes = [Gta6AddonParts.BeforeAddonsSuffix, Gta6WeaponPictures.BeforeSuffix];

    /// <summary>The ped databases' paths, by shard.</summary>
    public static string Database(int shard) => string.Format(CultureInfo.InvariantCulture, Gta6AddonParts.PedTextureShard, shard);

    /// <summary>Every shard, for a rebuild.</summary>
    public static IEnumerable<int> All => Enumerable.Range(0, Gta6AddonParts.PedTextureShards);

    /// <summary>What a database was before mods added to it, relative to the mods folder, whether it is there or not.</summary>
    public static IEnumerable<string> Of(string database) => Suffixes.Select(suffix => Gta6ModsPaths.TextureBackup(database, suffix));

    /// <summary>
    /// The owners of the installed mods whose textures were added to a database that is another one in the game now. (Where
    /// one's own textures were put in again since, what it was before the mods' still tells.)
    /// </summary>
    public static IEnumerable<string> OutdatedOwners(string modsFolder)
    {
        bool IsOutdated(string database) => Of(database).Prepend(database).Any(name => Gta6LooseFile.IsOutdated(Path.Combine(modsFolder, name)));
        if (Gta6AddonInstaller.Load(modsFolder).Packs.Count > 0 && All.Select(Database).Any(IsOutdated))
            yield return Gta6AddonInstaller.Owner;
        if (Gta6WeaponPort.Load(modsFolder).Weapons.Any(weapon => weapon.Pictures) && IsOutdated(Gta6WeaponPictures.Database))
            yield return Gta6WeaponPort.MetadataOwner;
    }

    /// <summary>
    /// Deletes a database, and what it was before mods added to it, when the game's own file isn't the one any more that they
    /// are made of (a game update): nothing can read them. Gives whether that was so.
    /// </summary>
    public static bool DropOutdated(string modsFolder, string database)
    {
        bool dropped = Gta6TextureEdits.LetGo(modsFolder, database);
        foreach (string earlier in Of(database).Select(name => Path.Combine(modsFolder, name)).Where(Gta6LooseFile.IsOutdated))
        {
            Gta6LooseFile.Delete(earlier);
            dropped = true;
        }
        return dropped;
    }

    /// <summary>
    /// Makes missing records of the databases in the mods folder again, from one that has addon textures and the game's own
    /// file, which says what was added (<see cref="Gta6TexturePack.TakeOutAdded"/>; what else was changed in it stays). One
    /// that isn't the game's with textures added is refused, before anything is written. Databases that were made of another
    /// version of the game's go, whichever <paramref name="shards"/> are asked for, and the textures that were replaced in
    /// them are put in again.
    /// </summary>
    public static void Recover(string gameFolder, string modsFolder, List<string> log, params IEnumerable<int> shards)
    {
        foreach (string relative in All.Select(Database))
        {
            if (DropOutdated(modsFolder, relative))
                log.Add($"{relative}: the game has another version of it now (an update?), so the mods' changes are made anew.");
            Gta6TextureEdits.Renew(gameFolder, modsFolder, relative, log);
        }
        var lost = new List<(string Relative, string From)>();
        foreach (string relative in shards.Distinct().Order().Select(Database))
        {
            string source = Path.Combine(gameFolder, relative), copy = Path.Combine(modsFolder, relative), original = Record(modsFolder, relative);
            string[] there = [.. new[] { copy, original }.Where(Gta6LooseFile.Exists)];
            // (An older OpenSix kept a copy with addon textures as the original when only that file was missing.)
            if (there.Length == 0 || Gta6LooseFile.Exists(original) && Gta6TexturePack.BlocksAdded(source, original) == 0)
                continue;
            string from = there.FirstOrDefault(file => Gta6TexturePack.BlocksAdded(source, file) != null)
                ?? throw new InvalidDataException($"{there[0]} is not the game's {relative} with textures added: it is damaged or from another version of the game, " +
                    $"and OpenSix has no record of what it was before them. Nothing was changed. Delete {string.Join(" and ", there)}, then run opensix gta6 pack-rebuild: " +
                    "the file is made again from the game's own, with the textures of the peds and clothes installed.");
            if (there.Length > 1 || Gta6TexturePack.BlocksAdded(source, from) > 0)
                lost.Add((relative, from));
        }
        Gta6ModsRoom.Need(modsFolder, new Gta6SpaceNeed([.. lost.Where(x => !Gta6LooseFile.IsDirect(x.From))
            .Select(x => (Gta6ModsPaths.TextureBackup(x.Relative, Gta6AddonParts.BeforeAddonsSuffix), Gta6ModsRoom.LengthOf(Path.Combine(gameFolder, x.Relative))))]));
        foreach (var (relative, from) in lost)
        {
            Gta6TexturePack.TakeOutAdded(Path.Combine(gameFolder, relative), from, Gta6ModsPaths.TextureBackup(modsFolder, relative, Gta6AddonParts.BeforeAddonsSuffix));
            log.Add($"{relative}: OpenSix's record of it before the addon textures was gone or not right, and was made again with the game's own file.");
        }
    }

    /// <summary>Keeps a database as it is before the first addon textures go in, once.</summary>
    public static void KeepOnce(string modsFolder, string relative)
    {
        if (!IsKept(modsFolder, relative))
            Gta6LooseFile.Copy(Path.Combine(modsFolder, relative), Gta6ModsPaths.TextureBackup(modsFolder, relative, Gta6AddonParts.BeforeAddonsSuffix));
    }

    /// <summary>
    /// Puts a database back to what it was before any addon textures went in, so adding them again replaces them. The textures
    /// that were replaced in it since are put in again.
    /// </summary>
    public static void Restore(string gameFolder, string modsFolder, string relative, List<string> log)
    {
        if (!IsKept(modsFolder, relative))
            return;
        Gta6LooseFile.Copy(Record(modsFolder, relative), Path.Combine(modsFolder, relative));
        Gta6TextureEdits.PutIn(gameFolder, modsFolder, relative, log);
    }

    // (What another version of the game's was before them says nothing of this one, which has none of them yet.)
    static bool IsKept(string modsFolder, string relative) => Record(modsFolder, relative) is var record && Gta6LooseFile.Exists(record) && !Gta6LooseFile.IsOutdated(record);

    static string Record(string modsFolder, string relative) => Path.Combine(modsFolder, Gta6ModsPaths.TextureBackup(relative, Gta6AddonParts.BeforeAddonsSuffix));
}
