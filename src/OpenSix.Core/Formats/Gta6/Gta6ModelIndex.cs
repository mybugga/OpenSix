using OpenSix.Core.Archives.Rpf9;

namespace OpenSix.Core.Formats.Gta6;

/// <summary>
/// Where the models of a set of archives are, by name: read from the archives' tables only, so that a cutscene's vehicles
/// and props (<c>levels/americas/vehicles/vehicles_planes_*</c>, <c>levels/americas/props/**</c>) can be found by the name
/// its animations give them. Entries are found by the hash of their names, whether or not the names are known.
/// </summary>
public sealed class Gta6ModelIndex
{
    readonly Dictionary<ulong, string> archives = [];

    /// <summary>The number of models indexed.</summary>
    public int Count => archives.Count;

    /// <summary>
    /// The archives a cutscene's vehicles and props are in, among archive paths (as the path list holds them, without
    /// <c>.rpf</c>): the vehicle and prop archives of <c>levels.rpf</c>, not their collision or metadata archives.
    /// </summary>
    public static IEnumerable<string> VehicleAndPropArchives(IEnumerable<string> paths) => paths.Where(path =>
        (path.StartsWith("levels/americas/vehicles/vehicles_", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("levels/americas/props/", StringComparison.OrdinalIgnoreCase)) &&
        !path.EndsWith("_bvh", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("_metadata", StringComparison.OrdinalIgnoreCase) &&
        !path.Contains("batchlod", StringComparison.OrdinalIgnoreCase) && !path.Contains("batchslod", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Indexes the models of nested archives given by path (<c>levels/americas/vehicles/vehicles_planes_large</c>), each in
    /// the archive of the game folder its first folder names (<c>levels.rpf</c>).
    /// </summary>
    public static Gta6ModelIndex Build(string gameFolder, Rpf9Keys keys, IEnumerable<string> archivePaths, CancellationToken token = default)
    {
        var index = new Gta6ModelIndex();
        foreach (var group in archivePaths.Distinct(StringComparer.OrdinalIgnoreCase).GroupBy(TopArchive, StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.Combine(gameFolder, group.Key);
            if (group.Key.Length == 0 || !File.Exists(file))
                continue;
            using var top = Rpf9Archive.Open(file, keys);
            var nested = top.Entries.Where(entry => entry.IsArchive && entry.NameHash != null).GroupBy(entry => entry.NameHash!.Value)
                .ToDictionary(entries => entries.Key, entries => entries.First());
            foreach (string path in group)
            {
                token.ThrowIfCancellationRequested();
                if (!nested.TryGetValue(Rpf9Names.Hash(path), out var entry))
                    continue;
                try
                {
                    using var archive = top.OpenNested(entry);
                    foreach (var model in archive.Entries)
                        if (model is { IsResource: true, NameHash: ulong hash } && Gta6DrawableFile.IsDrawableKind(model.Flags))
                            index.archives.TryAdd(hash, path);
                }
                catch (Exception error) when (error is IOException or InvalidDataException)
                {
                    System.Diagnostics.Trace.WriteLine($"{path} can't be indexed for models. {error.Message}");
                }
            }
        }
        return index;
    }

    static string TopArchive(string path)
    {
        int slash = path.IndexOf('/');
        return slash > 0 ? path[..slash] + ".rpf" : "";
    }

    /// <summary>The archive (by path) holding the model of a name, or null.</summary>
    public string? ArchiveOf(string name) => archives.GetValueOrDefault(Rpf9Names.Hash(name));

    /// <summary>
    /// Reads the model of a name, its detailed <c>_hi</c> model first: the fragment, drawable or drawable dictionary.
    /// Null when the index has neither.
    /// </summary>
    public (string Name, Gta6DrawableFile File)? Load(string gameFolder, Rpf9Keys keys, string name)
    {
        foreach (string candidate in (string[])[name + "_hi", name])
        {
            if (ArchiveOf(candidate) is not { } path)
                continue;
            using var top = Rpf9Archive.Open(Path.Combine(gameFolder, TopArchive(path)), keys);
            ulong archiveHash = Rpf9Names.Hash(path), modelHash = Rpf9Names.Hash(candidate);
            using var archive = top.OpenNested(top.Entries.First(entry => entry.IsArchive && entry.NameHash == archiveHash));
            // A fragment first: a model's fragment and drawable can share a name.
            var entry = archive.Entries.Where(entry => entry is { IsResource: true } && entry.NameHash == modelHash && Gta6DrawableFile.IsDrawableKind(entry.Flags))
                .OrderBy(entry => entry.Flags == Gta6DrawableFile.FragmentKind ? 0 : 1).First();
            return (candidate, Gta6DrawableFile.Load(archive.Extract(entry), entry.ResourceFlags!.Value, entry.Flags));
        }
        return null;
    }
}
