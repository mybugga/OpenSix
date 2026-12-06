namespace OpenSix.Core.Archives.Legacy;

/// <summary>Reads files and folders sequentially, reusing the most recent IMG3 or RPF2–4 archive chain.</summary>
public sealed class LegacyReadBatch(Func<string, LegacyArchive> open) : IDisposable
{
    readonly ArchiveReadChain<LegacyArchive, LegacyArchiveEntry> chain = new(open, (archive, entry) => archive.OpenNested(entry));

    public byte[] Extract(string fullPath, out LegacyArchiveFormat containingFormat)
    {
        var result = Read(fullPath, folder: false, static (archive, entry, _) =>
            (Bytes: archive.Extract(entry!), archive.Format));
        containingFormat = result.Format;
        return result.Bytes;
    }

    /// <summary>Reads a folder while its containing legacy archives are open.</summary>
    public T ReadFolder<T>(string fullPath, Func<LegacyArchive, string, T> read) =>
        Read(fullPath, folder: true, (archive, _, path) => read(archive, path));

    T Read<T>(string fullPath, bool folder, Func<LegacyArchive, LegacyArchiveEntry?, string, T> read)
    {
        chain.BeginRead();
        try
        {
            string? disk = Path.GetDirectoryName(fullPath);
            while (disk != null)
            {
                if (LegacyArchive.IsArchiveName(disk) && File.Exists(disk))
                {
                    var archive = chain.OpenRoot(disk);
                    string relative = fullPath[(disk.Length + 1)..].Replace('\\', '/');
                    return Read(archive, relative, fullPath, folder, read);
                }
                disk = Path.GetDirectoryName(disk);
            }
            throw new FileNotFoundException("The containing archive is no longer available.", fullPath);
        }
        finally
        {
            chain.EndRead();
            chain.Trim();
        }
    }

    T Read<T>(LegacyArchive archive, string relative, string fullPath, bool folder,
        Func<LegacyArchive, LegacyArchiveEntry?, string, T> read)
    {
        var entry = archive.Entries.FirstOrDefault(item => item.IsDirectory == folder &&
            item.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
        if (entry != null)
            return read(archive, entry, entry.Path);

        var parent = archive.Entries.FirstOrDefault(item => item.IsArchive && !item.IsResource &&
            relative.Length > item.Path.Length && relative[item.Path.Length] == '/' &&
            relative.StartsWith(item.Path, StringComparison.OrdinalIgnoreCase));
        if (parent != null)
        {
            var nested = chain.OpenNested(archive, parent);
            return Read(nested, relative[(parent.Path.Length + 1)..], fullPath, folder, read);
        }
        if (folder)
        {
            string prefix = relative + '/';
            if (archive.Entries.FirstOrDefault(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is { } child)
                return read(archive, null, child.Path[..relative.Length]);
        }
        throw new FileNotFoundException("The selected archive entry is no longer available.", fullPath);
    }

    public void Dispose() => chain.Dispose();
}
