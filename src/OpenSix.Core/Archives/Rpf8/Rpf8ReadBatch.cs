namespace OpenSix.Core.Archives.Rpf8;

/// <summary>Reads files and folders sequentially, retaining the current RPF8 archive chain between reads.</summary>
public sealed class Rpf8ReadBatch(Func<string, Rpf8Archive> open) : IDisposable
{
    readonly ArchiveReadChain<Rpf8Archive, Rpf8Entry> chain = new(open, (archive, entry) => archive.OpenNested(entry));

    /// <summary>Opens one seekable file. Dispose its stream before requesting the next file.</summary>
    public Stream OpenFile(string path, out bool isResource)
    {
        chain.BeginRead();

        try
        {
            using var location = OpenPath(path);
            var entry = location.Entry ?? throw new FileNotFoundException("The selected RPF8 path is not a file.", path);
            isResource = entry.IsResource;
            return location.Archive.OpenFile(entry, chain.EndRead);
        }
        catch
        {
            chain.EndRead();
            chain.Trim();
            throw;
        }
    }

    /// <summary>Reads a folder within the callback. Finish consuming entry streams before returning.</summary>
    public T ReadFolder<T>(string path, Func<Rpf8Archive, string, T> read)
    {
        chain.BeginRead();
        try
        {
            using var location = OpenPath(path);
            if (location.Entry != null || location.RelativePath.Length == 0)
                throw new DirectoryNotFoundException($"'{path}' is not a folder inside an RPF8 archive.");
            return read(location.Archive, location.RelativePath);
        }
        finally
        {
            chain.EndRead();
            chain.Trim();
        }
    }

    Rpf8Path OpenPath(string path)
    {
        var location = Rpf8Path.Open(path, chain.OpenRoot, chain.OpenNested, enterArchive: false, ownsArchives: false);
        chain.Trim();
        return location;
    }

    public void Dispose() => chain.Dispose();
}
