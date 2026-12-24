using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Formats.Gta6.Port;

/// <summary>
/// The models, textures and archetypes of a GTA V installation, by file name, for object mods that use the game's own.
/// Files of its update folder are preferred, as they replace those of the other archives.
/// </summary>
sealed class Gta6ObjectStock
{
    static readonly string[] Extensions = [".ytd", ".ytyp", ".ydr", ".yft"];

    readonly GtaVKeys? keys;
    readonly Dictionary<string, string> paths;
    readonly ILookup<string, string> archetypes;

    public Gta6ObjectStock(string folder, GtaVKeys? keys)
    {
        if (!GtavAudioFolder.IsGtav(folder))
            throw new DirectoryNotFoundException($"{folder} is not a GTA V folder (it has no update\\update.rpf).");
        this.keys = keys;
        var found = new List<string>();
        ArchiveSearch.RunRpf7(folder, SearchArea.Everywhere, name => Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase),
            file => Rpf7Archive.Open(file, keys), hit => { if (hit.InArchive && !hit.IsFolder) found.Add(hit.FullPath); }, null, CancellationToken.None);
        string update = Path.Combine(folder, "update") + Path.DirectorySeparatorChar;
        paths = found.GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(same => same.Key, same => same.OrderByDescending(path => path.StartsWith(update, StringComparison.OrdinalIgnoreCase))
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).First(), StringComparer.OrdinalIgnoreCase);
        archetypes = found.Where(path => path.EndsWith(".ytyp", StringComparison.OrdinalIgnoreCase))
            .ToLookup(path => Path.GetDirectoryName(path)!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The files' names, with extension.</summary>
    public IEnumerable<string> Names => paths.Keys;

    /// <summary>A file by its name with extension; null when the game has none.</summary>
    public byte[]? Read(string name) => paths.TryGetValue(name, out string? path) ? Extract(path) : null;

    /// <summary>The archetype files next to the game's model of this name, where its archetype is.</summary>
    public IEnumerable<(string Name, byte[] Data)> ArchetypesOf(string model) =>
        (paths.GetValueOrDefault(model + ".ydr") ?? paths.GetValueOrDefault(model + ".yft")) is { } path
            ? archetypes[Path.GetDirectoryName(path)!].Select(file => (Path.GetFileName(file), Extract(file))) : [];

    byte[] Extract(string path)
    {
        using var location = Rpf7Path.Open(path, keys);
        return location.Archive.Extract((Rpf7File)location.Entry!);
    }
}
