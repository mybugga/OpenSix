using System.Globalization;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The ped texture databases as they were before any addon textures went in, kept under backups\ttdb: a rebuild starts from
/// them. The folder looks like one that can be deleted, so what is missing of it is made again (<see cref="Recover"/>) before
/// an install writes anything; a database that has addon textures is never taken for the one before them.
/// </summary>
internal static class Gta6TextureBackups
{
    /// <summary>The databases' paths, by shard.</summary>
    public static string Database(int shard) => string.Format(CultureInfo.InvariantCulture, Gta6AddonParts.PedTextureShard, shard);

    /// <summary>Every shard, for a rebuild.</summary>
    public static IEnumerable<int> All => Enumerable.Range(0, Gta6AddonParts.PedTextureShards);

    /// <summary>
    /// Makes missing records of the databases' copies in the mods folder again, from a copy that has addon textures and the
    /// game's own file, which says what was added (<see cref="Gta6TexturePack.TakeOutAdded"/>; what else was changed in the
    /// copy stays). A copy that isn't the game's with textures added is refused, before anything is written.
    /// </summary>
    public static void Recover(string gameFolder, string modsFolder, List<string> log, params IEnumerable<int> shards)
    {
        var lost = new List<(string Relative, string? From, long Before, long Shift)>();
        foreach (string relative in shards.Distinct().Order().Select(Database))
        {
            string source = Path.Combine(gameFolder, relative), copy = Path.Combine(modsFolder, relative);
            string original = Record(modsFolder, relative, Gta6AddonParts.BeforeAddonsSuffix);
            // (An older OpenSix kept a copy with addon textures as the original when only that file was missing.)
            bool right = File.Exists(original) && Gta6TexturePack.BlocksAdded(source, original) == 0;
            string[] there = [.. new[] { copy, original }.Where(File.Exists)];
            if (there.Length == 0 || right && (there[0] == original || File.Exists(Record(modsFolder, relative, Gta6AddonParts.AddonShiftSuffix))))
                continue;
            string? from = there.FirstOrDefault(file => Gta6TexturePack.BlocksAdded(source, file) != null);
            if (from == null && !right)
                throw new InvalidDataException($"{there[0]} is not the game's {relative} with textures added: it is damaged or from another version of the game, " +
                    $"and OpenSix has no record of what it was before them. Nothing was changed. Delete {string.Join(" and ", there)}, then run opensix gta6 pack-rebuild: " +
                    "the file is made again from the game's own, with the textures of the peds and clothes installed.");
            if (from == null || Gta6TexturePack.BlocksAdded(source, from) == 0 && (right || there.Length == 1))
                continue;
            long before = Gta6AddonParts.DataStart(source);
            lost.Add((relative, right ? null : from, before, Gta6AddonParts.DataStart(from) - before));
        }
        Gta6ModsWriter.NeedRoom(modsFolder, new Gta6SpaceNeed([.. lost.Where(x => x.From != null)
            .Select(x => (Gta6ModsPaths.TextureBackup(x.Relative, Gta6AddonParts.BeforeAddonsSuffix), Gta6ModsWriter.LengthOf(Path.Combine(gameFolder, x.Relative))))]));
        foreach (var (relative, from, before, shift) in lost)
        {
            if (from != null)
            {
                Keep(modsFolder, relative, file => Gta6TexturePack.TakeOutAdded(Path.Combine(gameFolder, relative), from, file));
                log.Add($"{relative}: OpenSix's record of it before the addon textures was gone or not right, and was made again with the game's own file.");
            }
            File.WriteAllText(Gta6ModsPaths.TextureBackup(modsFolder, relative, Gta6AddonParts.AddonShiftSuffix), string.Create(CultureInfo.InvariantCulture, $"{before} {shift}"));
        }
    }

    /// <summary>Keeps a database's copy as it is before the first addon textures go in, once.</summary>
    public static void KeepOnce(string modsFolder, string relative)
    {
        if (!File.Exists(Record(modsFolder, relative, Gta6AddonParts.BeforeAddonsSuffix)))
            Keep(modsFolder, relative, file => File.Copy(Path.Combine(modsFolder, relative), file, overwrite: true));
    }

    // Under another name until it is whole: half of one would be taken for the original.
    static void Keep(string modsFolder, string relative, Action<string> write)
    {
        string original = Gta6ModsPaths.TextureBackup(modsFolder, relative, Gta6AddonParts.BeforeAddonsSuffix), temporary = original + Gta6ModsWriter.CopySuffix;
        write(temporary);
        File.Move(temporary, original, overwrite: true);
    }

    static string Record(string modsFolder, string relative, string suffix) => Path.Combine(modsFolder, Gta6ModsPaths.TextureBackup(relative, suffix));
}
