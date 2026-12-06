namespace OpenSix.App.Browsing;

/// <summary>Groups entries from a flat archive table under their listed and inferred directories.</summary>
sealed class FlatArchiveTree<T>(Func<T, string> path, Func<T, bool> isArchive)
{
    readonly Dictionary<string, FlatArchiveTree<T>> directories = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Name, T Entry)> files = [];

    public void Add(T entry, bool isDirectory = false)
    {
        var folder = this;
        var parts = path(entry).Split('/');
        int folderCount = isDirectory ? parts.Length : parts.Length - 1;
        foreach (string name in parts.AsSpan(0, folderCount))
        {
            if (!folder.directories.TryGetValue(name, out var child))
                folder.directories.Add(name, child = new FlatArchiveTree<T>(path, isArchive));
            folder = child;
        }
        if (!isDirectory)
            folder.files.Add((parts[^1], entry));
    }

    public IEnumerable<BrowserNode> Wrap(BrowserNode parent, Func<T, string, BrowserNode, BrowserNode> makeFile)
    {
        foreach (var (name, directory) in directories.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            yield return new FlatArchiveFolderNode(name, parent, node => directory.Wrap(node, makeFile));
        foreach (var (name, entry) in files.OrderBy(file => !isArchive(file.Entry))
                     .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
            yield return makeFile(entry, name, parent);
    }
}

sealed class FlatArchiveFolderNode(string name, BrowserNode parent, Func<BrowserNode, IEnumerable<BrowserNode>> children)
    : BrowserNode(parent)
{
    public override string Name => name;
    public override bool IsContainer => true;
    public override NodeIcon Icon => FileTypes.FolderIcon(Name, inGameFolder: false);
    public override string TypeName => FileTypes.FolderTypeName;
    public override string Attributes => FileTypes.FolderTypeName;
    public override int? ItemCount => Children.Count;
    protected override IEnumerable<BrowserNode> LoadChildren() => children(this);
}
