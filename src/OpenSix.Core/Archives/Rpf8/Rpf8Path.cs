namespace OpenSix.Core.Archives.Rpf8;

/// <summary>Resolves an archive, inferred folder, or file through one or more RPF8 archives.</summary>
public sealed class Rpf8Path : IDisposable
{
    readonly List<Rpf8Archive> opened = [];
    readonly bool ownsArchives;

    Rpf8Path(string diskPath, bool ownsArchives)
    {
        DiskPath = diskPath;
        this.ownsArchives = ownsArchives;
    }

    public string DiskPath { get; }
    public Rpf8Archive Archive => opened[^1];
    public Rpf8Entry? Entry { get; private set; }
    /// <summary>The path in the innermost archive, empty at the archive root.</summary>
    public string RelativePath { get; private set; } = "";

    public static byte[] Extract(string fullPath, Func<string, Rpf8Archive> open)
    {
        using var location = Open(fullPath, open, enterArchive: false);
        var entry = location.Entry ?? throw new FileNotFoundException("The selected RPF8 path is not a file.", fullPath);
        return location.Archive.Extract(entry);
    }

    /// <summary>Opens an exported file and keeps its containing archives alive until the stream is disposed.</summary>
    public static Stream OpenFile(string fullPath, Func<string, Rpf8Archive> open, out bool isResource)
    {
        var location = Open(fullPath, open, enterArchive: false);
        try
        {
            var entry = location.Entry ?? throw new FileNotFoundException("The selected RPF8 path is not a file.", fullPath);
            isResource = entry.IsResource;
            return location.Archive.OpenFile(entry, location.Dispose);
        }
        catch
        {
            location.Dispose();
            throw;
        }
    }

    /// <summary>Opens a virtual archive path. Set enterArchive to false to read a nested archive as a file.</summary>
    public static Rpf8Path Open(string fullPath, Func<string, Rpf8Archive> open, bool enterArchive = true) =>
        Open(fullPath, open, static (archive, entry) => archive.OpenNested(entry), enterArchive, ownsArchives: true);

    internal static Rpf8Path Open(string fullPath, Func<string, Rpf8Archive> open,
        Func<Rpf8Archive, Rpf8Entry, Rpf8Archive> openNested, bool enterArchive, bool ownsArchives)
    {
        string absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath.Replace('\\', Path.DirectorySeparatorChar)));
        string? disk = absolute;
        while (disk != null && !(Rpf8Archive.IsArchiveName(disk) && File.Exists(disk)))
            disk = Path.GetDirectoryName(disk);
        if (disk == null)
            throw new FileNotFoundException("The containing RPF8 archive is no longer available.", fullPath);

        var result = new Rpf8Path(disk, ownsArchives);
        try
        {
            result.opened.Add(open(disk));
            string relative = absolute.Length == disk.Length ? "" : absolute[(disk.Length + 1)..].Replace('\\', '/');
            while (relative.Length != 0)
            {
                var archive = result.Archive;
                var entry = archive.Entries.FirstOrDefault(item => item.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    entry = FindHashAlias(archive, relative);
                if (entry != null)
                {
                    if (entry.IsArchive && enterArchive)
                        result.opened.Add(openNested(archive, entry));
                    else
                    {
                        result.Entry = entry;
                        result.RelativePath = entry.Path;
                    }
                    return result;
                }

                var parent = archive.Entries.FirstOrDefault(item => item.IsArchive &&
                    relative.Length > item.Path.Length && relative[item.Path.Length] == '/' &&
                    relative.StartsWith(item.Path, StringComparison.OrdinalIgnoreCase));
                int parentLength = parent?.Path.Length ?? relative.IndexOf('/');
                if (parent == null && parentLength >= 0)
                    parent = FindHashAlias(archive, relative.AsSpan(0, parentLength), archiveOnly: true);
                if (parent != null)
                {
                    result.opened.Add(openNested(archive, parent));
                    relative = relative[(parentLength + 1)..];
                    continue;
                }

                string prefix = relative + '/';
                var child = archive.Entries.FirstOrDefault(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (child == null)
                    throw new FileNotFoundException("The selected RPF8 path is no longer available.", fullPath);
                result.RelativePath = child.Path[..relative.Length];
                return result;
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Resolves a hash-based name in an opened RPF8 archive. An ambiguous alias is an invalid path.</summary>
    public static Rpf8Entry? FindHashAlias(Rpf8Archive archive, ReadOnlySpan<char> name, bool archiveOnly = false)
    {
        if (Rpf8HashAlias.Parse(name) is not { } alias)
            return null;
        Rpf8Entry? found = null;
        foreach (var entry in archive.Entries)
        {
            if (!alias.Matches(entry) || (archiveOnly && !entry.IsArchive))
                continue;
            if (found != null)
                throw new InvalidDataException($"'{name}' matches multiple files in {archive.Name}. Use the path shown in the archive.");
            found = entry;
        }
        return found;
    }

    public void Dispose()
    {
        if (ownsArchives)
            for (int index = opened.Count - 1; index >= 0; index--)
                opened[index].Dispose();
        opened.Clear();
    }
}
