using System.IO;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.App.Browsing;

/// <summary>A GTA VI (Xbox Series) archive opened on first use, as the game loads it: with what mods and the user changed.</summary>
public sealed class Rpf9ArchiveNode(string name, long length, BrowserNode? parent, Func<Rpf9Archive> open)
    : BrowserArchiveNode(name, length, parent)
{
    Rpf9Archive? archive;
    Func<Stream>? OpenPayload { get; init; }

    /// <summary>Raised when the archive's entries are listed, so its unnamed entries can be named in the background.</summary>
    public static event Action<Rpf9ArchiveNode>? Listed;

    /// <summary>For an archive nested in another, its entry there (the index stays when names change).</summary>
    public int? EntryIndex { get; private init; }

    /// <summary>A nested archive kept open across a renaming, with those kept open inside it.</summary>
    sealed record Kept(Rpf9Archive Archive, Dictionary<int, Kept> Nested);

    // Nested archives that were open when the entries were renamed, by entry, for the nodes listed in their place.
    Dictionary<int, Kept> kept = [];

    public Rpf9Archive Archive => archive ??= open();
    public override bool IsOpen => archive != null;
    public override int ArchiveVersion => 9;
    public override int ArchiveItemCount => Archive.Entries.Count;
    public override string ArchiveType => "Xbox Series RPF Archive";
    // Only the table is encrypted; the payloads are plain or compressed. When no key schedule decrypts the table, the
    // compressed files are still recovered from the plain data region, and the listing is a partial salvage.
    public override string EncryptionText => archive switch
    {
        null => "",
        { IsSalvaged: true } => "Encrypted (table, not decrypted – recovered files)",
        _ => "Encrypted (table)",
    };

    protected override IEnumerable<BrowserNode> LoadChildren()
    {
        // A nested archive kept open across a renaming of its parent has not seen the paths found since.
        Archive.ApplyNewNames();
        var entries = Archive.Entries;
        OnPropertyChanged(nameof(EncryptionText));
        var contents = new FlatArchiveTree<Rpf9Entry>(entry => entry.Path, entry => entry.IsArchive);
        foreach (var entry in entries)
            contents.Add(entry);
        Listed?.Invoke(this);
        return contents.Wrap(this, (entry, childName, parent) => entry.IsArchive ? NestedNode(entry, childName, parent) : new Rpf9FileNode(this, entry, parent));
    }

    Rpf9ArchiveNode NestedNode(Rpf9Entry entry, string name, BrowserNode parent)
    {
        var node = new Rpf9ArchiveNode(name, entry.Size, parent, () => Archive.OpenNested(entry))
            { ReadRaw = () => Archive.Extract(entry), OpenPayload = () => Archive.OpenFile(entry), EntryIndex = entry.Index };
        if (kept.Remove(entry.Index, out var open))
        {
            node.archive = open.Archive;
            node.kept = open.Nested;
        }
        return node;
    }

    /// <summary>
    /// Shows the paths the name list learned since the archive was opened: true when entries were renamed, and the
    /// children were dropped to be listed again.
    /// </summary>
    internal bool ApplyNewNames()
    {
        if (archive?.ApplyNewNames() != true)
            return false;
        // The nested archives open below keep their handles (opening one reads every entry), for the new nodes.
        foreach (var (index, open) in KeepOpenNested(this))
            kept[index] = open;
        ResetChildren();
        return true;
    }

    /// <summary>Takes the open nested archives under a node (in its folders, not in other archives) off their nodes.</summary>
    static Dictionary<int, Kept> KeepOpenNested(BrowserNode node)
    {
        var found = new Dictionary<int, Kept>();
        foreach (var child in node.LoadedChildren ?? [])
        {
            if (child is Rpf9ArchiveNode { archive: { } open, EntryIndex: int index } nested)
            {
                var inner = KeepOpenNested(nested);
                foreach (var (innerIndex, innerOpen) in nested.kept)
                    inner.TryAdd(innerIndex, innerOpen);
                nested.archive = null;
                nested.kept = [];
                found[index] = new Kept(open, inner);
            }
            else if (child.IsFolder)
                foreach (var (folderIndex, folderOpen) in KeepOpenNested(child))
                    found[folderIndex] = folderOpen;
        }
        return found;
    }

    internal override Stream OpenRawStream() => OpenPayload?.Invoke() ?? base.OpenRawStream();

    internal override void ReleaseHandle()
    {
        archive?.Dispose();
        archive = null;
        Dispose(kept);
        kept = [];

        static void Dispose(Dictionary<int, Kept> kept)
        {
            foreach (var open in kept.Values)
            {
                Dispose(open.Nested);
                open.Archive.Dispose();
            }
        }
    }
}

public sealed class Rpf9FileNode(Rpf9ArchiveNode owner, Rpf9Entry entry, BrowserNode parent) : ArchiveContentNode(parent)
{
    public override string Name { get; } = Path.GetFileName(entry.Path);
    internal Rpf9Entry Entry => entry;
    public override bool IsChanged => entry.ChangedBy != null;
    /// <summary>For a changed file, the game's own contents of it, to show beside the new ones; null for others.</summary>
    internal Rpf9FileNode? Original => entry.Original is { } original ? new Rpf9FileNode(owner, original, Parent!) { IsOriginal = true } : null;
    /// <summary>Whether this only shows what a changed file was: it can't be edited.</summary>
    internal bool IsOriginal { get; private init; }
    /// <summary>The archive the entry is in.</summary>
    internal Rpf9ArchiveNode Owner => owner;
    public override NodeIcon Icon => Type.Icon;
    public override string TypeName => Type.Name;
    // Read for every row as the list sorts and groups by type.
    (string Name, NodeIcon Icon)? type;
    (string Name, NodeIcon Icon) Type => type ??= entry.IsResource ? FileTypes.DescribeGtaViResource(Name) : FileTypes.Describe(Name);
    public override long? Size => entry.Size;
    public override long? StoredSize => entry.Compression != Rpf9Compression.None ? entry.StoredSize : null;
    public override string Attributes => FileTypes.FormatAttributes(false, null, entry.Compression != Rpf9Compression.None, false,
        changed: entry.ChangedBy == null ? null : FileTypes.ChangedText(Gta6ModsEdits.IsUsers(entry.ChangedBy)));

    public override byte[] Extract() => owner.Archive.Extract(entry);
    internal override Stream OpenFile() => owner.Archive.OpenFile(entry);

    /// <summary>A resource's system section (at most <paramref name="limit"/> bytes), without inflating its graphics section.</summary>
    internal byte[] ReadSystemData(int limit) => owner.Archive.ReadResourceSystemData(entry, limit);
}
