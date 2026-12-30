using System.IO;
using System.Buffers.Binary;
using System.Collections.ObjectModel;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6.Port;

namespace OpenSix.App.Browsing;

/// <summary>An item in the explorer: a disk folder or file, an archive, or a folder or file inside an archive.</summary>
public abstract class BrowserNode(BrowserNode? parent) : ObservableObject
{
    static readonly BrowserNode Placeholder = new PlaceholderNode();

    List<BrowserNode>? children;
    ObservableCollection<BrowserNode>? folders;
    bool isExpanded;
    bool isSelected;

    public BrowserNode? Parent { get; } = parent;
    public abstract string Name { get; }
    public virtual bool IsContainer => false;
    public virtual NodeIcon Icon => NodeIcon.File;
    /// <summary>The Windows icon of a loose file that carries its own (GTA5.exe), shown in place of <see cref="Icon"/> once loaded.</summary>
    public virtual ShellIcon? ShellIcon => null;
    public virtual string TypeName => "";
    public virtual long? Size => null;
    public virtual long? StoredSize => null;
    /// <summary>OpenIV's Attributes column: "Folder", a semicolon-terminated flag list, or "No".</summary>
    public virtual string Attributes => FileTypes.NoValue;
    /// <summary>Whether a mod or the user changed the file; the file list marks it.</summary>
    public virtual bool IsChanged => false;
    /// <summary>OpenIV's Tags column. OpenSix has no item tags yet, so every item reads "No" as untagged items do there.</summary>
    public string Tags => FileTypes.NoValue;
    /// <summary>A folder's direct item count, shown in the Size column instead of a byte size.</summary>
    public virtual int? ItemCount => null;
    public string? LoadError { get; private set; }

    /// <summary>True for folders, as opposed to archives, which are containers that are also files.</summary>
    public bool IsFolder => IsContainer && this is not BrowserArchiveNode;

    public string SizeText => ItemCount is int count ? FileTypes.FormatItemCount(count)
        : Size is long s ? FileTypes.FormatListSize(s) : "";

    /// <summary>Full path shown in the address bar; archives are treated as folders.</summary>
    public virtual string DisplayPath => Parent == null ? Name : System.IO.Path.Combine(Parent.DisplayPath, Name);

    public IReadOnlyList<BrowserNode> Children => children ??= LoadChildrenSafe();

    /// <summary>
    /// False when the node is known to hold no folders or archives, so the tree shows no expander, as OpenIV does.
    /// Nodes that would have to be read to tell answer true.
    /// </summary>
    protected virtual bool MayHaveSubfolders => true;
    protected int? LoadedChildCount => children?.Count;

    /// <summary>Containers only, for the tree. A placeholder keeps the expander visible until first expanded.</summary>
    public ObservableCollection<BrowserNode> Folders
    {
        get
        {
            if (folders == null)
            {
                folders = [];
                if (IsContainer && MayHaveSubfolders)
                    folders.Add(Placeholder);
                // Expanded before the tree first asked (e.g. navigating straight to a deep path): fill it now.
                if (isExpanded)
                    RealizeFolders();
            }
            return folders;
        }
    }

    bool startsOpenedSection;

    /// <summary>The first tree root after the game's own roots, which carries the "Recently opened" divider above it.</summary>
    public bool StartsOpenedSection
    {
        get => startsOpenedSection;
        set => Set(ref startsOpenedSection, value);
    }

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (Set(ref isExpanded, value) && value)
                RealizeFolders();
        }
    }

    public bool IsSelected
    {
        get => isSelected;
        set => Set(ref isSelected, value);
    }

    void RealizeFolders()
    {
        if (folders is [var only] && ReferenceEquals(only, Placeholder))
        {
            folders.Clear();
            foreach (var child in Children.Where(c => c.IsContainer))
                folders.Add(child);
        }
    }

    protected void InsertContainer(int index, BrowserNode child)
    {
        int folderIndex = Children.Take(index).Count(node => node.IsContainer);
        children!.Insert(index, child);
        if (folders != null && !(folders is [var only] && ReferenceEquals(only, Placeholder)))
            folders.Insert(folderIndex, child);
    }

    protected abstract IEnumerable<BrowserNode> LoadChildren();

    List<BrowserNode> LoadChildrenSafe()
    {
        try
        {
            LoadError = null;
            return LoadChildren().ToList();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadError = e.Message;
            return [];
        }
    }

    static int resetDepth;

    /// <summary>
    /// True while nodes are reset. WPF selects a tree item whose selected descendant was removed, and such a selection
    /// must not navigate: the code that reset the nodes decides where to show next.
    /// </summary>
    public static bool IsResetting => resetDepth > 0;

    /// <summary>Drops loaded children so they are read again on next access.</summary>
    public virtual void Reset() => ResetChildren();

    /// <summary>The children read so far, or null when they have not been read.</summary>
    internal IReadOnlyList<BrowserNode>? LoadedChildren => children;

    /// <summary>Drops the loaded children (resetting each), keeping the node itself as it is.</summary>
    internal void ResetChildren()
    {
        resetDepth++;
        try
        {
            if (children != null)
                foreach (var child in children)
                    child.Reset();
            children = null;
            if (folders != null)
            {
                folders.Clear();
                if (IsContainer && MayHaveSubfolders)
                    folders.Add(Placeholder);
            }
            if (IsExpanded)
                RealizeFolders();
        }
        finally
        {
            resetDepth--;
        }
    }

    /// <summary>Releases archive handles without reloading expanded view nodes.</summary>
    public void CloseArchives() => CloseDetachedArchives();

    internal void CollapseBranch(IReadOnlySet<BrowserNode>? keepExpanded)
    {
        if (children != null)
            foreach (var child in children.Where(node => node.IsContainer))
                child.CollapseBranch(keepExpanded);
        if (keepExpanded?.Contains(this) != true)
            IsExpanded = false;
    }

    internal void CloseDetachedArchives()
    {
        if (children != null)
            foreach (var child in children)
                child.CloseDetachedArchives();
        if (this is BrowserArchiveNode archive)
            archive.ReleaseHandle();
    }

    internal IEnumerable<BrowserArchiveNode> OpenArchiveBranches()
    {
        if (this is BrowserArchiveNode archive)
        {
            if (Parent == null || archive.IsOpen || children != null)
                yield return archive;
            yield break;
        }

        if (children != null)
            foreach (var child in children)
                foreach (var branch in child.OpenArchiveBranches())
                    yield return branch;
    }

    /// <summary>False once an ancestor was reloaded (Reset) and this node is no longer one of its children.</summary>
    public bool IsAttached => Parent == null || (Parent.IsAttached && Parent.children?.Contains(this) == true);

    public IEnumerable<BrowserNode> Ancestors()
    {
        for (var n = Parent; n != null; n = n.Parent)
            yield return n;
    }

    public override string ToString() => Name;

    sealed class PlaceholderNode() : BrowserNode(null)
    {
        public override string Name => "Loading...";
        protected override IEnumerable<BrowserNode> LoadChildren() => [];
    }
}

public sealed class DiskFolderNode(string path, BrowserNode? parent, string? displayName = null,
    Rdr2ArchiveSession? archiveSession = null, LegacyArchiveSession? legacySession = null, string? consoleRoot = null) : BrowserNode(parent)
{
    public string FullPath { get; } = path;
    public Rdr2ArchiveSession? ArchiveSession { get; } = archiveSession;
    public LegacyArchiveSession? LegacySession { get; } = legacySession;
    internal string? ConsoleRoot { get; } = consoleRoot;
    public override string Name => displayName ?? (System.IO.Path.GetFileName(FullPath.TrimEnd('\\')) is { Length: > 0 } n ? n : FullPath);
    public override bool IsContainer => true;
    // Only the game folder's direct children get OpenIV's blue update and teal x64.
    public override NodeIcon Icon => FileTypes.FolderIcon(Name, Parent is DiskFolderNode { Parent: null });
    public override string TypeName => FileTypes.FolderTypeName;
    public override string Attributes => FileTypes.FolderTypeName;
    public override string DisplayPath => FullPath;

    int? itemCount;
    public override int? ItemCount => LoadedChildCount ?? (itemCount ??= CountEntries());

    int? CountEntries()
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(FullPath).Count();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public override void Reset()
    {
        itemCount = null;
        base.Reset();
    }

    internal DiskFolderNode? DiscoverFolder(string name)
    {
        string childPath = Path.Combine(FullPath, name);
        if (!Directory.Exists(childPath))
            return null;
        var child = CreateFolderNode(childPath);
        int index = Children.TakeWhile(node => node is DiskFolderNode &&
            StringComparer.OrdinalIgnoreCase.Compare(node.Name, name) < 0).Count();
        InsertContainer(index, child);
        return child;
    }

    DiskFolderNode CreateFolderNode(string path) =>
        new(path, this, archiveSession: ArchiveSession, legacySession: LegacySession, consoleRoot: ConsoleRoot);

    protected override IEnumerable<BrowserNode> LoadChildren()
    {
        var dir = new DirectoryInfo(FullPath);
        foreach (var d in dir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            yield return CreateFolderNode(d.FullName);
        foreach (var f in dir.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (LegacyArchive.IsArchiveName(f.Name))
                yield return OpenArchiveNode(f, this, ArchiveSession, LegacySession, ConsoleRoot);
            else
                yield return new DiskFileNode(f, this);
        }
    }

    internal static BrowserArchiveNode OpenArchiveNode(FileInfo file, BrowserNode? parent, Rdr2ArchiveSession? session,
        LegacyArchiveSession? legacy, string? consoleRoot = null)
    {
        string path = file.FullName;
        uint magic = 0;
        bool console = false;
        try
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> signature = stackalloc byte[16];
            int count = input.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
            if (count >= sizeof(uint))
                magic = BinaryPrimitives.ReadUInt32LittleEndian(signature);
            console = Rpf7Archive.IsConsoleHeader(signature[..count]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Let the archive node report the error when opened without losing the other files in this folder.
        }
        if (magic == Rpf9Archive.Magic)
            return new Rpf9ArchiveNode(file.Name, file.Length, parent, () => Gta6ModsArchive.Open(path, KeyStore.RequireRpf9(), KeyStore.Rpf9Names)) { DiskPath = path };
        if (magic == Rpf8Archive.Magic || (magic == 0 && session != null))
            return new Rpf8ArchiveNode(file.Name, file.Length, parent, () => session == null ? Rpf8Archive.Open(path) : session.Open(path)) { DiskPath = path };
        if (LegacyArchive.HasMagic(magic) || file.Extension.Equals(".img", StringComparison.OrdinalIgnoreCase) ||
            (!Rpf7Archive.HasMagic(magic) && legacy != null))
            return new LegacyArchiveNode(file.Name, file.Length, parent, () => legacy == null ? LegacyArchive.Open(path) : legacy.Open(path)) { DiskPath = path };
        return new ArchiveNode(file.Name, file.Length, parent, () => KeyStore.OpenArchive(path, consoleRoot), console) { DiskPath = path };
    }
}

public sealed class DiskFileNode(FileInfo info, BrowserNode parent) : BrowserNode(parent)
{
    public FileInfo Info { get; } = info;
    public override string Name => Info.Name;
    public override NodeIcon Icon => FileTypes.Describe(Info.Name).Icon;
    public override ShellIcon? ShellIcon => ShellIcons.For(Info.FullName, Info.LastWriteTimeUtc);
    public override string TypeName => FileTypes.Describe(Info.Name).Name;
    public override long? Size => Info.Length;
    public override string DisplayPath => Info.FullName;

    public override bool IsChanged => IsChangedByUser != null;

    /// <summary>For a texture database of GTA VI: whether the user changed it, or only mods did; null when nobody.</summary>
    internal bool? IsChangedByUser
    {
        get
        {
            if (!changed.Read)
                changed = (IsGta6TextureDatabase(Name) ? ReadChanged() : null, true);
            return changed.ByUser;
        }
    }
    (bool? ByUser, bool Read) changed;

    bool? ReadChanged()
    {
        try
        {
            return Gta6TextureEdits.IsChangedByUser(Info.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.WriteLine($"What is changed in {Name} could not be read. {error.Message}");
            return null;
        }
    }

    internal static bool IsGta6TextureDatabase(string name) => name.EndsWith(".ttpf", StringComparison.OrdinalIgnoreCase);

    public override string Attributes => IsChangedByUser is { } byUser ? FileTypes.FormatAttributes(false, null, false, false, FileTypes.ChangedText(byUser)) : FileTypes.NoValue;

    protected override IEnumerable<BrowserNode> LoadChildren() => [];
}

/// <summary>An archive on disk or nested inside another archive.</summary>
public abstract class BrowserArchiveNode(string name, long length, BrowserNode? parent) : BrowserNode(parent)
{
    long length = length;

    public string? DiskPath { get; init; }

    /// <summary>For a nested archive, reads its bytes from the parent archive.</summary>
    public Func<byte[]>? ReadRaw { get; init; }
    internal virtual Stream OpenRawStream() => new MemoryStream(ReadRaw!(), writable: false);

    public override string Name => name;
    public override bool IsContainer => true;
    public override NodeIcon Icon => NodeIcon.Archive;
    public override string TypeName => FileTypes.Describe(Name).Name;
    /// <summary>The archive's encryption, for the status bar and properties. The Attributes column describes the file.</summary>
    public virtual string EncryptionText => "";
    public override long? Size => length;
    public override string DisplayPath => Parent == null && DiskPath != null ? DiskPath : base.DisplayPath;
    public abstract bool IsOpen { get; }
    public virtual string ArchiveType => "RPF Archive";
    public abstract int ArchiveVersion { get; }
    public abstract int ArchiveItemCount { get; }
    internal abstract void ReleaseHandle();

    public override void Reset()
    {
        ReleaseHandle();
        // An archive on disk may have changed size (edited, defragmented).
        if (DiskPath != null && File.Exists(DiskPath))
        {
            length = new FileInfo(DiskPath).Length;
            OnPropertyChanged(nameof(Size));
            OnPropertyChanged(nameof(SizeText));
        }
        OnPropertyChanged(nameof(EncryptionText));
        base.Reset();
    }
}

/// <summary>A GTA V RPF7 archive opened on first use.</summary>
public sealed class ArchiveNode(string name, long length, BrowserNode? parent, Func<Rpf7Archive> open, bool console = false)
    : BrowserArchiveNode(name, length, parent)
{
    Rpf7Archive? archive;

    internal Func<Stream>? OpenStoredFile { get; init; }
    internal override Stream OpenRawStream() => OpenStoredFile?.Invoke() ?? base.OpenRawStream();

    public bool IsConsole => console || archive is { Platform: not Rpf7Platform.Pc };
    public override string ArchiveType => archive?.Platform switch
    {
        Rpf7Platform.PlayStation3 => "PlayStation 3 RPF Archive",
        Rpf7Platform.Xbox360 => "Xbox 360 RPF Archive",
        Rpf7Platform.PlayStation4 => "PlayStation 4 RPF Archive",
        _ => base.ArchiveType,
    };

    public override string EncryptionText => archive?.Encryption switch
    {
        Rpf7Encryption.Ng => "Encrypted (NG)",
        Rpf7Encryption.Aes => "Encrypted (AES)",
        Rpf7Encryption.Open => "Unencrypted (OPEN)",
        _ => "",
    };

    public Rpf7Archive Archive => archive ??= open();
    public override bool IsOpen => archive != null;
    public override int ArchiveVersion => 7;
    // OpenIV's "Items count" is the header's entry count, which includes the root directory.
    public override int ArchiveItemCount => Archive.Entries.Count;

    protected override IEnumerable<BrowserNode> LoadChildren()
    {
        var root = Archive.Root;
        OnPropertyChanged(nameof(EncryptionText));
        return ArchiveFolderNode.Wrap(this, root, this);
    }

    internal override void ReleaseHandle()
    {
        archive?.Dispose();
        archive = null;
    }
}

public sealed class ArchiveFolderNode(ArchiveNode owner, Rpf7Directory directory, BrowserNode parent) : BrowserNode(parent)
{
    public ArchiveNode Owner { get; } = owner;
    public Rpf7Directory Directory { get; } = directory;
    public override string Name => Directory.Name;
    public override bool IsContainer => true;
    public override NodeIcon Icon => FileTypes.FolderIcon(Name, inGameFolder: false);
    public override string TypeName => FileTypes.FolderTypeName;
    public override string Attributes => FileTypes.FolderTypeName;
    public override int? ItemCount => Directory.Children.Count;

    protected override bool MayHaveSubfolders =>
        Directory.Children.Any(c => c is Rpf7Directory || c is Rpf7BinaryFile b && Rpf7Archive.IsArchiveName(b.Name));

    protected override IEnumerable<BrowserNode> LoadChildren() => Wrap(Owner, Directory, this);

    internal static IEnumerable<BrowserNode> Wrap(ArchiveNode owner, Rpf7Directory dir, BrowserNode parent)
    {
        var ordered = dir.Children
            .OrderBy(c => c is Rpf7Directory ? 0 : c is Rpf7BinaryFile b && Rpf7Archive.IsArchiveName(b.Name) ? 1 : 2)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var child in ordered)
        {
            yield return child switch
            {
                Rpf7Directory d => new ArchiveFolderNode(owner, d, parent),
                Rpf7BinaryFile b when Rpf7Archive.IsArchiveName(b.Name) =>
                    new ArchiveNode(b.Name, b.UncompressedSize, parent, () => owner.Archive.OpenNested(b), owner.IsConsole)
                        { ReadRaw = () => owner.Archive.ReadBinary(b), OpenStoredFile = () => owner.Archive.OpenFile(b) },
                Rpf7File f => new ArchiveFileNode(owner, f, parent),
                _ => throw new InvalidDataException("Unknown entry type."),
            };
        }
    }
}

public abstract class ArchiveContentNode(BrowserNode parent) : BrowserNode(parent)
{
    public abstract byte[] Extract();
    internal virtual Stream OpenFile()
    {
        byte[] bytes = Extract();
        return new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
    }
    protected override IEnumerable<BrowserNode> LoadChildren() => [];
}

public sealed class ArchiveFileNode(ArchiveNode owner, Rpf7File file, BrowserNode parent) : ArchiveContentNode(parent)
{
    public ArchiveNode Owner { get; } = owner;
    public Rpf7File File { get; } = file;
    public override string Name => File.Name;
    public override NodeIcon Icon => FileTypes.Describe(File.Name).Icon;
    public override string TypeName => FileTypes.Describe(File.Name, File is Rpf7ResourceFile).Name;

    public override long? Size => File switch
    {
        Rpf7BinaryFile b => b.UncompressedSize,
        _ => Owner.Archive.GetStoredLength(File),
    };

    public override long? StoredSize => File is Rpf7BinaryFile { IsCompressed: true } b ? b.StoredSize : null;

    public override string Attributes => File switch
    {
        Rpf7ResourceFile r => FileTypes.FormatAttributes(true, r.Version, false, r.IsEncrypted),
        Rpf7BinaryFile b => FileTypes.FormatAttributes(false, null, b.IsCompressed, b.IsEncrypted),
        _ => FileTypes.NoValue,
    };

    public override byte[] Extract() => Owner.Archive.Extract(File);
}

/// <summary>The GTA V keys used by every archive opened in this session.</summary>
public static class KeyStore
{
    public static GtaVKeys? Current { get; set; }

    /// <summary>The GTA VI (Xbox Series) RPF9 keys, found in the game's executable or imported, or null.</summary>
    public static Rpf9Keys? Rpf9 { get; set; }

    static Rpf9Names? rpf9Names;
    static volatile Task<Rpf9Names>? rpf9NamesLoad;

    /// <summary>
    /// The real paths behind the GTA VI archive tables' hashes, found in the user's own game files: loaded from the saved
    /// list, added to as archives are opened and by the background build. Entries it has no path for keep offset names.
    /// While the saved list is still loading (see <see cref="LoadRpf9Names"/>), reading this waits for it.
    /// </summary>
    public static Rpf9Names? Rpf9Names
    {
        get => rpf9NamesLoad is { } load ? load.GetAwaiter().GetResult() : rpf9Names;
        set
        {
            rpf9NamesLoad = null;
            rpf9Names = value;
        }
    }

    /// <summary>The saved list being loaded in the background, or null.</summary>
    internal static Task<Rpf9Names>? PendingRpf9Names => rpf9NamesLoad;

    /// <summary>Uses the list a background task loads; <see cref="Rpf9Names"/> waits for it until it is set.</summary>
    internal static void LoadRpf9Names(Task<Rpf9Names> load)
    {
        rpf9Names = null;
        rpf9NamesLoad = load;
    }

    internal static Rpf9Keys RequireRpf9() => Rpf9 ?? throw new InvalidOperationException(InterfaceLocalization.Text("Ui.Gta6.KeysMissing"));

    internal static string ConsoleDirectory => Path.Combine(AppSettings.SettingsDirectory, "Keys");

    internal static Rpf7Archive OpenArchive(string path, string? consoleRoot = null) =>
        Rpf7Archive.OpenWithConsoleKeys(path, Current, ConsoleDirectory, ConsoleGameFolder.EncryptionKey(consoleRoot, path));
}
