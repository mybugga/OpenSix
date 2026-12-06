namespace OpenSix.Core.Archives.Rpf9;

/// <summary>Reads a file by its full path through a GTA VI archive and the archives nested in it, as the search lists it.</summary>
public static class Rpf9Path
{
    /// <summary>The inflated bytes of the entry at <paramref name="fullPath"/>, and whether it is a resource.</summary>
    public static byte[] Extract(string fullPath, Func<string, Rpf9Archive> open, out bool isResource)
    {
        string absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        string? disk = absolute;
        while (disk != null && !(Rpf9Archive.IsArchiveName(disk) && File.Exists(disk)))
            disk = Path.GetDirectoryName(disk);
        if (disk == null || disk.Length == absolute.Length)
            throw new FileNotFoundException("The containing RPF9 archive is no longer available.", fullPath);

        var opened = new List<Rpf9Archive>();
        try
        {
            opened.Add(open(disk));
            string relative = absolute[(disk.Length + 1)..].Replace('\\', '/');
            while (true)
            {
                var archive = opened[^1];
                if (archive.Entries.FirstOrDefault(item => item.Path.Equals(relative, StringComparison.OrdinalIgnoreCase)) is { } entry)
                {
                    isResource = entry.IsResource;
                    return archive.Extract(entry);
                }
                var parent = archive.Entries.FirstOrDefault(item => item.IsArchive && relative.Length > item.Path.Length &&
                    relative[item.Path.Length] == '/' && relative.StartsWith(item.Path, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException("The selected RPF9 path is no longer available.", fullPath);
                opened.Add(archive.OpenNested(parent));
                relative = relative[(parent.Path.Length + 1)..];
            }
        }
        finally
        {
            for (int index = opened.Count - 1; index >= 0; index--)
                opened[index].Dispose();
        }
    }
}
