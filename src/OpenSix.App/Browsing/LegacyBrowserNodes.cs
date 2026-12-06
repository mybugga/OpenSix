using System.IO;
using OpenSix.Core.Archives.Legacy;

namespace OpenSix.App.Browsing;

sealed class LegacyArchiveNode(string name, long length, BrowserNode? parent, Func<LegacyArchive> open)
    : BrowserArchiveNode(name, length, parent)
{
    LegacyArchive? archive;

    public LegacyArchive Archive => archive ??= open();
    internal LegacyArchive OpenIndependent() => open();
    public LegacyArchiveFormat? LoadedFormat => archive?.Format;
    public override bool IsOpen => archive != null;
    public override int ArchiveVersion => archive?.Format switch
    {
        LegacyArchiveFormat.Rpf2 => 2,
        LegacyArchiveFormat.Img3 or LegacyArchiveFormat.Rpf3 => 3,
        LegacyArchiveFormat.Rpf4 => 4,
        _ => 0,
    };
    public override string ArchiveType => Name.EndsWith(".img", StringComparison.OrdinalIgnoreCase) ? "IMG Archive" : base.ArchiveType;
    public override int ArchiveItemCount => Archive.Entries.Count;
    public override string EncryptionText => archive?.IsEncrypted switch
    {
        true => "Encrypted (AES)",
        false => "Unencrypted",
        null => "",
    };

    protected override IEnumerable<BrowserNode> LoadChildren()
    {
        var entries = Archive.Entries;
        OnPropertyChanged(nameof(EncryptionText));
        var contents = new FlatArchiveTree<LegacyArchiveEntry>(entry => entry.Path, entry => entry.IsArchive);
        foreach (var entry in entries)
            contents.Add(entry, entry.IsDirectory);
        return contents.Wrap(this, (entry, childName, parent) => entry.IsArchive
            ? new LegacyArchiveNode(childName, entry.Size, parent, () => Archive.OpenNested(entry)) { ReadRaw = () => Archive.Extract(entry) }
            : new LegacyArchiveFileNode(this, entry, parent));
    }

    internal override void ReleaseHandle()
    {
        archive?.Dispose();
        archive = null;
    }
}

sealed class LegacyArchiveFileNode(LegacyArchiveNode owner, LegacyArchiveEntry entry, BrowserNode parent) : ArchiveContentNode(parent)
{
    public override string Name { get; } = Path.GetFileName(entry.Path);
    public override NodeIcon Icon => FileTypes.Describe(Name).Icon;
    public override string TypeName => FileTypes.Describe(Name, entry.IsResource).Name;
    public override long? Size => entry.Size;
    public override long? StoredSize => entry.IsCompressed ? entry.StoredSize : null;
    internal bool IsResource => entry.IsResource;
    internal bool IsRpf3File => owner.LoadedFormat == LegacyArchiveFormat.Rpf3 && !entry.IsResource;
    public override string Attributes =>
        FileTypes.FormatAttributes(entry.IsResource, (int)entry.ResourceVersion, entry.IsCompressed, entry.IsEncrypted);

    public override byte[] Extract() => owner.Archive.Extract(entry);
}
