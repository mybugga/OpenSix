namespace OpenSix.Core.Archives;

/// <summary>Expands source paths for one volume and makes them relative to their common parent.</summary>
public static class DiskImportPaths
{
    public static IReadOnlyList<(string Full, string Relative)> Expand(IEnumerable<string> paths, bool includeDroppedFolders)
    {
        var entries = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(full))
            {
                entries.Add(full);
                continue;
            }
            if (includeDroppedFolders)
                entries.Add(full);
            entries.UnionWith(Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories));
        }
        if (entries.Min is not { } first)
            return [];

        string prefix = Prefix(Path.GetDirectoryName(first));
        while (prefix.Length > 0 && !entries.All(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            prefix = Prefix(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(prefix)));
        return entries.Select(p => (Full: p, Relative: p[prefix.Length..])).Where(p => p.Relative.Length > 0).ToList();
    }

    static string Prefix(string? path) => path == null || Path.EndsInDirectorySeparator(path)
        ? path ?? ""
        : path + Path.DirectorySeparatorChar;
}
