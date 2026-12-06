namespace OpenSix.Core.Archives.Rpf7;

public enum Rpf7Encryption : uint
{
    None = 0,
    Open = 0x4E45504F,
    Aes = 0x0FFFFFF9,
    Ng = 0x0FEFFFFF,
}

public abstract class Rpf7Entry
{
    public string Name { get; internal set; } = "";
    public Rpf7Directory? Parent { get; internal set; }
    public int Index { get; internal set; }
    public uint NameOffset { get; internal set; }

    /// <summary>Path inside the archive, backslash separated, empty for the root.</summary>
    public string Path => Parent == null ? "" : Parent.Parent == null ? Name : Parent.Path + "\\" + Name;

    public override string ToString() => Path;
}

public sealed class Rpf7Directory : Rpf7Entry
{
    internal const uint Marker = 0x7FFFFF00;

    public uint FirstChildIndex { get; internal set; }
    public uint ChildCount { get; internal set; }
    public List<Rpf7Entry> Children { get; } = [];
}

public abstract class Rpf7File : Rpf7Entry
{
    /// <summary>Offset of the data in 512-byte blocks from the start of the archive.</summary>
    public uint BlockOffset { get; internal set; }

    /// <summary>Size of the data as stored in the archive (0 for uncompressed binary files).</summary>
    public uint StoredSize { get; internal set; }

    public long DataOffset => (long)BlockOffset * Rpf7Archive.BlockSize;
}

public sealed class Rpf7BinaryFile : Rpf7File
{
    public uint UncompressedSize { get; internal set; }
    public bool IsEncrypted { get; internal set; }
    public bool IsCompressed => StoredSize != 0;
}

public sealed class Rpf7ResourceFile : Rpf7File
{
    internal const uint LargeSizeMarker = 0xFFFFFF;

    public uint SystemFlags { get; internal set; }
    public uint GraphicsFlags { get; internal set; }

    public int Version => (int)(((SystemFlags >> 28) & 0xF) << 4 | ((GraphicsFlags >> 28) & 0xF));

    /// <summary>Script resources are the only encrypted resources; nothing in the entry marks them.</summary>
    public bool IsEncrypted => Name.EndsWith(".ysc", StringComparison.OrdinalIgnoreCase);
}
