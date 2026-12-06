namespace OpenSix.Core.Archives.Rpf7;

/// <summary>Reads files and folders sequentially, reusing the most recent RPF7 archive chain.</summary>
public sealed class Rpf7ReadBatch(Func<string, Rpf7Archive> open) : IDisposable
{
    readonly ArchiveReadChain<Rpf7Archive, Rpf7BinaryFile> chain = new(open, (archive, entry) => archive.OpenNested(entry));

    /// <summary>Opens an extracted file. Dispose it before reading the next entry.</summary>
    public Stream OpenFile(string path, out bool isResource, out Rpf7Platform platform)
    {
        chain.BeginRead();
        try
        {
            using var location = OpenPath(path);
            if (location.Entry is not Rpf7File file)
                throw new FileNotFoundException("The selected RPF7 path is not a file.", path);
            isResource = file is Rpf7ResourceFile;
            platform = location.Archive.Platform;
            return location.Archive.OpenFile(file, chain.EndRead);
        }
        catch
        {
            chain.EndRead();
            chain.Trim();
            throw;
        }
    }

    /// <summary>Reads an archive folder within the callback. Finish consuming entry streams before returning.</summary>
    public T ReadFolder<T>(string path, Func<Rpf7Archive, Rpf7Directory, T> read)
    {
        chain.BeginRead();
        try
        {
            using var location = OpenPath(path);
            if (location.Entry is not Rpf7Directory { Parent: not null } directory)
                throw new DirectoryNotFoundException($"'{path}' is not a folder inside an RPF7 archive.");
            return read(location.Archive, directory);
        }
        finally
        {
            chain.EndRead();
            chain.Trim();
        }
    }

    Rpf7Path OpenPath(string path)
    {
        var location = Rpf7Path.OpenCore(path, chain.OpenRoot, enterArchive: false, openNested: chain.OpenNested, ownsArchives: false);
        chain.Trim();
        return location;
    }

    public void Dispose() => chain.Dispose();
}
