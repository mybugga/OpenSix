using System.IO;
using OpenSix.Core.Archives.Rpf8;

namespace OpenSix.App.Browsing;

/// <summary>A read-only RDR2 archive opened on first use.</summary>
public sealed class Rpf8ArchiveNode(string name, long length, BrowserNode? parent, Func<Rpf8Archive> open)
    : BrowserArchiveNode(name, length, parent)
{
    Rpf8Archive? archive;
    Func<Stream>? OpenPayload { get; init; }

    public Rpf8Archive Archive => archive ??= open();
    internal Rpf8Archive OpenIndependent() => open();
    public override bool IsOpen => archive != null;
    public override int ArchiveVersion => 8;
    public override int ArchiveItemCount => Archive.Entries.Count;
    public override string EncryptionText => archive?.EncryptionTag switch
    {
        null => "",
        0xFF => "Unencrypted",
        _ => "Encrypted (TFIT2)",
    };

    protected override IEnumerable<BrowserNode> LoadChildren()
    {
        var entries = Archive.Entries;
        OnPropertyChanged(nameof(EncryptionText));
        var contents = new FlatArchiveTree<Rpf8Entry>(entry => entry.Path, entry => entry.IsArchive);
        foreach (var entry in entries)
            contents.Add(entry);
        return contents.Wrap(this, (entry, childName, parent) => entry.IsArchive
            ? new Rpf8ArchiveNode(childName, entry.Size, parent, () => Archive.OpenNested(entry))
                { ReadRaw = () => Archive.Extract(entry), OpenPayload = () => Archive.OpenFile(entry) }
            : new Rpf8FileNode(this, entry, parent));
    }

    internal override Stream OpenRawStream() => OpenPayload?.Invoke() ?? base.OpenRawStream();

    internal BrowserNode? FindHashAlias(string name, bool archiveOnly)
    {
        if (archive == null)
            return null;
        Rpf8Entry? entry;
        try
        {
            entry = Rpf8Path.FindHashAlias(archive, name, archiveOnly);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        if (entry == null)
            return null;

        BrowserNode node = this;
        var parts = entry.Path.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            bool container = i + 1 < parts.Length || entry.IsArchive;
            string part = parts[i];
            var child = node.Children.FirstOrDefault(child => child.IsContainer == container &&
                child.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (child == null)
                return null;
            node = child;
        }
        return node;
    }

    internal override void ReleaseHandle()
    {
        archive?.Dispose();
        archive = null;
    }
}

public sealed class Rpf8FileNode(Rpf8ArchiveNode owner, Rpf8Entry entry, BrowserNode parent) : ArchiveContentNode(parent)
{
    public override string Name { get; } = Path.GetFileName(entry.Path);
    public override NodeIcon Icon => FileTypes.Describe(Name).Icon;
    public override string TypeName => FileTypes.Describe(Name, entry.IsResource).Name;
    public override long? Size => entry.Size;
    public override long? StoredSize => entry.Compression != 0 ? entry.StoredSize : null;
    internal bool IsResource => entry.IsResource;
    public override string Attributes =>
        FileTypes.FormatAttributes(entry.IsResource, null, entry.Compression != 0, entry.IsEncrypted);

    public override byte[] Extract() => owner.Archive.Extract(entry);
    internal override Stream OpenFile() => owner.Archive.OpenFile(entry);

    internal bool MatchesRawPrefix(ReadOnlySpan<byte> prefix) => owner.Archive.MatchesRawPrefix(entry, prefix);
}
