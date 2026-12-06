namespace OpenSix.Core.Archives;

/// <summary>Retains the most recently used branch for sequential reads in an archive batch.</summary>
internal sealed class ArchiveReadChain<TArchive, TEntry>(Func<string, TArchive> open, Func<TArchive, TEntry, TArchive> openNested)
    : IDisposable where TArchive : class, IDisposable where TEntry : class
{
    readonly List<(TEntry Entry, TArchive Archive)> children = [];
    TArchive? root;
    string? rootPath;
    int depth;
    bool reading, disposed;

    public void BeginRead()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (reading)
            throw new InvalidOperationException("Finish reading the previous archive entry before opening another one.");
        reading = true;
        depth = 0;
    }

    public void EndRead() => reading = false;

    public void Trim() => CloseChildren(depth);

    public TArchive OpenRoot(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (root != null && path.Equals(rootPath, comparison))
            return root;
        CloseChildren(0);
        root?.Dispose();
        root = null;
        rootPath = null;
        root = open(path);
        rootPath = path;
        return root;
    }

    public TArchive OpenNested(TArchive parent, TEntry entry)
    {
        if (depth < children.Count && ReferenceEquals(children[depth].Entry, entry))
            return children[depth++].Archive;
        CloseChildren(depth);
        var archive = openNested(parent, entry);
        children.Add((entry, archive));
        depth++;
        return archive;
    }

    void CloseChildren(int keep)
    {
        for (int i = children.Count - 1; i >= keep; i--)
        {
            children[i].Archive.Dispose();
            children.RemoveAt(i);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        CloseChildren(0);
        root?.Dispose();
        root = null;
    }
}
