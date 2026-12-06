using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Text;
using OpenSix.Core.Crypto;

namespace OpenSix.Core.Archives.Rpf7;

public abstract class Rpf7Item
{
    public string Name { get; internal set; } = "";
    public Rpf7FolderItem? Parent { get; internal set; }
    internal uint Hash => Rpf7Editor.NameHash(Name);

    public string Path => Parent == null ? "" : Parent.Parent == null ? Name : Parent.Path + "\\" + Name;

    public override string ToString() => Path;
}

public sealed class Rpf7FolderItem : Rpf7Item
{
    public List<Rpf7Item> Children { get; } = [];

    public Rpf7Item? FindChild(string name)
    {
        uint hash = Rpf7Editor.NameHash(name);
        return Children.FirstOrDefault(c => c.Hash == hash);
    }
}

public sealed class Rpf7FileItem : Rpf7Item
{
    public long Offset { get; internal set; }
    public long StoredLength { get; internal set; }
    public long LogicalSize { get; internal set; }
    public bool IsResource { get; internal set; }
    public bool IsCompressed { get; internal set; }
    public bool IsEncrypted { get; internal set; }
    public uint SystemFlags { get; internal set; }
    public uint GraphicsFlags { get; internal set; }
    internal int EntryIndex { get; set; }

    public bool IsArchive => !IsResource && !IsCompressed && !IsEncrypted && Rpf7Archive.IsArchiveName(Name);
}

/// <summary>How an edited archive's table of contents is written (AES archives always stay AES).</summary>
public enum Rpf7TocMode
{
    /// <summary>Plain table with the "OPEN" tag, as OpenIV writes it. The game needs a plugin to read it.</summary>
    Open,

    /// <summary>
    /// NG-encrypted table, as the game's own archives. The unmodified game reads it. Needs the GTA V keys; without
    /// them the table is written as OPEN.
    /// </summary>
    Ng,
}

/// <summary>
/// Write-through editor for GTA V PC RPF7 archives: every operation updates
/// the archive on disk and rewrites the header and table of contents. New data is appended in 512-byte blocks.
/// The table is written per <see cref="Rpf7TocMode"/>; AES archives stay AES.
/// Archives inside archives are edited in place, growing inside their parent.
/// </summary>
public sealed class Rpf7Editor : IDisposable
{
    public const int BlockSize = 512;
    const int HeaderSize = 16;
    const int TocTagOffset = HeaderSize - sizeof(uint);
    const uint FolderMarker = 0x7FFFFF00;
    const uint OpenTag = (uint)Rpf7Encryption.Open;
    const int CompressionThreshold = 60;
    static readonly string[] StoredExtensions = [".rpf", ".awc", ".gxt", ".sco", ".zip", ".7z", ".rar", ".png", ".wav", ".bik", ".bk2"];
    static readonly Encoding NameEncoding = Packages.OivPackage.AnsiEncoding;

    readonly Stream stream;
    readonly bool ownsStream;
    readonly GtaVKeys? keys;
    readonly uint aesTag;

    public string Name { get; }
    public Rpf7FolderItem Root { get; } = new();

    /// <summary>The archive as opened: NG archives become OPEN on their first commit.</summary>
    public Rpf7Encryption OriginalEncryption { get; }

    bool IsAes => aesTag != 0;

    /// <summary>How the table is written on each commit.</summary>
    public Rpf7TocMode TocMode { get; }

    bool WritesNg => TocMode == Rpf7TocMode.Ng && keys != null && !IsAes;

    Rpf7Editor(Stream stream, bool ownsStream, string name, GtaVKeys? keys, bool create, Rpf7TocMode tocMode)
    {
        this.stream = stream;
        this.ownsStream = ownsStream;
        this.keys = keys;
        Name = name;
        TocMode = tocMode;
        if (create)
        {
            OriginalEncryption = Rpf7Encryption.Open;
            stream.SetLength(BlockSize);
            Commit();
            return;
        }
        var (encryption, entries) = Rpf7Archive.ReadToc(stream, 0, stream.Length, name, keys, new object());
        OriginalEncryption = encryption;
        if (encryption == Rpf7Encryption.Aes)
        {
            stream.Position = 12;
            Span<byte> tag = stackalloc byte[4];
            stream.ReadExactly(tag);
            aesTag = BinaryPrimitives.ReadUInt32LittleEndian(tag);
        }
        BuildTree(entries);
    }

    public static Rpf7Editor Open(string path, GtaVKeys? keys, Rpf7TocMode tocMode = Rpf7TocMode.Open)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            using (var input = File.OpenRead(path))
            {
                Span<byte> header = stackalloc byte[16];
                int size = input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
                if (Rpf7Archive.IsConsoleHeader(header[..size]))
                    throw new InvalidOperationException($"{System.IO.Path.GetFileName(path)} is a console RPF7 archive and cannot be edited.");
            }
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            return new Rpf7Editor(fs, ownsStream: true, System.IO.Path.GetFileName(path), keys, create: false, tocMode);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    /// <summary>Creates (or overwrites) an empty 512-byte archive on disk (OPEN, or NG when asked and keys are given).</summary>
    public static Rpf7Editor Create(string path, GtaVKeys? keys = null, Rpf7TocMode tocMode = Rpf7TocMode.Open)
    {
        var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        return new Rpf7Editor(fs, ownsStream: true, System.IO.Path.GetFileName(path), keys, create: true, tocMode);
    }

    /// <summary>Opens an archive stored inside this one for editing in place.</summary>
    public Rpf7Editor OpenNested(Rpf7FileItem item)
    {
        if (!item.IsArchive)
            throw new InvalidOperationException($"{item.Path} is not a nested archive.");
        var window = new WindowStream(stream, () => item.Offset, item.LogicalSize, length => MakeRoomAfter(item, length));
        return new Rpf7Editor(window, ownsStream: false, item.Name, keys, create: false, TocMode);
    }

    public void Dispose()
    {
        stream.Flush();
        if (ownsStream)
            stream.Dispose();
    }

    // ---------------------------------------------------------------- names and lookup

    /// <summary>Sibling key: a name of the form 0x12345678 is that hash; otherwise joaat over A-Z-folded text.</summary>
    public static uint NameHash(string name)
    {
        if (name.Length == 10 && name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(name.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out uint parsed))
            return parsed;
        uint h = 0;
        foreach (char c in name)
        {
            h += c is >= 'A' and <= 'Z' ? (uint)(c + 32) : c;
            h += h << 10;
            h ^= h >> 6;
        }
        h += h << 3;
        h ^= h >> 11;
        h += h << 15;
        return h;
    }

    static string[] SplitPath(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    public Rpf7Item? Find(string path)
    {
        Rpf7Item current = Root;
        foreach (var part in SplitPath(path))
        {
            if (current is not Rpf7FolderItem folder || folder.FindChild(part) is not { } next)
                return null;
            current = next;
        }
        return current;
    }

    IEnumerable<Rpf7FileItem> AllFiles() => Descendants(Root).OfType<Rpf7FileItem>();

    static IEnumerable<Rpf7Item> Descendants(Rpf7FolderItem folder)
    {
        foreach (var child in folder.Children)
        {
            yield return child;
            if (child is Rpf7FolderItem sub)
                foreach (var d in Descendants(sub))
                    yield return d;
        }
    }

    void BuildTree(List<Rpf7Entry> entries)
    {
        var items = new Rpf7Item[entries.Count];
        items[0] = Root;
        Root.Name = entries[0].Name;
        for (int i = 1; i < entries.Count; i++)
        {
            items[i] = entries[i] switch
            {
                Rpf7Directory => new Rpf7FolderItem(),
                Rpf7BinaryFile b => new Rpf7FileItem
                {
                    Offset = b.DataOffset,
                    LogicalSize = b.UncompressedSize,
                    StoredLength = b.IsCompressed ? b.StoredSize : b.UncompressedSize,
                    IsCompressed = b.IsCompressed,
                    IsEncrypted = b.IsEncrypted,
                },
                Rpf7ResourceFile r => new Rpf7FileItem
                {
                    Offset = r.DataOffset,
                    IsResource = true,
                    SystemFlags = r.SystemFlags,
                    GraphicsFlags = r.GraphicsFlags,
                },
                _ => throw new InvalidDataException("Unknown entry type."),
            };
            items[i].Name = entries[i].Name;
        }
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not Rpf7Directory dir || items[i] is not Rpf7FolderItem folder)
                continue;
            for (long c = dir.FirstChildIndex; c < dir.FirstChildIndex + dir.ChildCount && c < entries.Count; c++)
            {
                items[c].Parent = folder;
                folder.Children.Add(items[c]);
            }
        }
        // Resource sizes: the 24-bit field, or the size hidden in the data's first 16 bytes when it overflows.
        for (int i = 1; i < entries.Count; i++)
        {
            if (entries[i] is Rpf7ResourceFile r && items[i] is Rpf7FileItem file)
            {
                long size = r.StoredSize;
                if (size == Rpf7ResourceFile.LargeSizeMarker)
                {
                    var b = ReadAt(file.Offset, 16);
                    size = b[7] | (long)b[14] << 8 | (long)b[5] << 16 | (long)b[2] << 24;
                }
                file.StoredLength = file.LogicalSize = size;
            }
        }
    }

    // ---------------------------------------------------------------- raw I/O and space primitives

    byte[] ReadAt(long offset, long count)
    {
        var buffer = new byte[count];
        stream.Position = offset;
        stream.ReadExactly(buffer);
        return buffer;
    }

    void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        if (offset + data.Length > stream.Length)
            stream.SetLength(offset + data.Length);
        stream.Position = offset;
        stream.Write(data);
    }

    void ZeroFill(long offset, long count)
    {
        count = Math.Min(count, stream.Length - offset);
        if (count <= 0)
            return;
        var zeros = new byte[(int)Math.Min(count, 10 * 1024 * 1024)];
        stream.Position = offset;
        while (count > 0)
        {
            int n = (int)Math.Min(count, zeros.Length);
            stream.Write(zeros, 0, n);
            count -= n;
        }
    }

    /// <summary>BlockRound: at least one block, otherwise rounded up to whole blocks.</summary>
    static long BlockRound(long n) => n < BlockSize ? BlockSize : (n + BlockSize - 1) / BlockSize * BlockSize;

    /// <summary>Reserves space at the (block-aligned) end of the archive and returns its offset.</summary>
    long Append(long length)
    {
        long offset = (stream.Length + BlockSize - 1) / BlockSize * BlockSize;
        stream.SetLength(offset + BlockRound(length));
        return offset;
    }

    Rpf7FileItem? NextByOffset(Rpf7FileItem item) =>
        AllFiles().Where(f => f != item && (f.Offset > item.Offset || (f.Offset == item.Offset && f.EntryIndex > item.EntryIndex)))
            .OrderBy(f => f.Offset).ThenBy(f => f.EntryIndex).FirstOrDefault();

    void RelocateToEnd(Rpf7FileItem item)
    {
        long length = item.StoredLength;
        var data = length > 0 ? ReadAt(item.Offset, length) : [];
        long target = Append(length);
        if (length > 0)
        {
            ZeroFill(item.Offset, length);
            WriteAt(target, data);
        }
        item.Offset = target;
    }

    /// <summary>Gives an item (a nested archive) room for <paramref name="needed"/> bytes, moving later files to the end.</summary>
    void MakeRoomAfter(Rpf7FileItem item, long needed)
    {
        while (true)
        {
            var next = NextByOffset(item);
            long available = (next?.Offset ?? stream.Length) - item.Offset;
            if (available >= needed)
                break;
            if (next == null)
            {
                stream.SetLength(item.Offset + needed);
                break;
            }
            if (stream.Length - item.Offset < needed)
                stream.SetLength(item.Offset + needed);
            RelocateToEnd(next);
        }
        item.LogicalSize = item.StoredLength = needed;
        Commit();
    }

    void Trim(Rpf7FileItem highest)
    {
        long end = BlockRound(highest.Offset + highest.StoredLength);
        if (stream.Length > end)
            stream.SetLength(end);
    }

    // ---------------------------------------------------------------- commit

    sealed record TocImage(byte[] Bytes, uint NamesWord, List<Rpf7FileItem> FilesInEntryOrder, int EntryCount);

    TocImage BuildToc()
    {
        // Entries: each folder's children form one contiguous range, sorted ordinally (case-sensitive),
        // folders and files mixed; ranges appear in depth-first order of folders.
        var order = new List<Rpf7Item> { Root };
        var ranges = new Dictionary<Rpf7FolderItem, (int First, int Count)>();
        void Assign(Rpf7FolderItem folder)
        {
            var sorted = folder.Children.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            ranges[folder] = (order.Count, sorted.Count);
            order.AddRange(sorted);
            foreach (var sub in sorted.OfType<Rpf7FolderItem>())
                Assign(sub);
        }
        Assign(Root);

        // Names: folders before files, ordinal within each group, depth-first pre-order, de-duplicated.
        var preorder = new List<Rpf7Item>();
        void Visit(Rpf7Item item)
        {
            preorder.Add(item);
            if (item is Rpf7FolderItem folder)
                foreach (var child in folder.Children.OrderBy(c => c is Rpf7FolderItem ? 0 : 1).ThenBy(c => c.Name, StringComparer.Ordinal))
                    Visit(child);
        }
        Visit(Root);

        int shift = 0;
        MemoryStream names;
        Dictionary<string, int> values;
        while (true)
        {
            names = new MemoryStream();
            values = new Dictionary<string, int>(StringComparer.Ordinal);
            int max = 0;
            foreach (var item in preorder)
            {
                if (values.ContainsKey(item.Name))
                    continue;
                while (names.Length % (1 << shift) != 0)
                    names.WriteByte(0);
                int value = (int)(names.Length >> shift);
                values[item.Name] = value;
                names.Write(NameEncoding.GetBytes(item.Name));
                names.WriteByte(0);
                max = Math.Max(max, value);
            }
            if (max < 0xFFFF)
                break;
            shift++;
            if (shift > 7)
                throw new InvalidDataException("Too many names for an RPF7 archive.");
        }
        while (names.Length % 16 != 0)
            names.WriteByte(0);

        int entryCount = order.Count;
        var bytes = new byte[entryCount * 16 + names.Length];
        var files = new List<Rpf7FileItem>();
        for (int i = 0; i < entryCount; i++)
        {
            var e = bytes.AsSpan(i * 16, 16);
            var item = order[i];
            uint nameOffset = (uint)values[item.Name];
            switch (item)
            {
                case Rpf7FolderItem folder:
                    var (first, count) = ranges[folder];
                    BinaryPrimitives.WriteUInt32LittleEndian(e, nameOffset);
                    BinaryPrimitives.WriteUInt32LittleEndian(e[4..], FolderMarker);
                    BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)first);
                    BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)count);
                    break;
                case Rpf7FileItem file:
                    file.EntryIndex = i;
                    files.Add(file);
                    uint block = (uint)(file.Offset / BlockSize);
                    uint size24 = file.IsResource
                        ? (uint)Math.Min(file.LogicalSize, 0xFFFFFF)
                        : file.IsCompressed ? (uint)(file.StoredLength & 0xFFFFFF) : 0;
                    BinaryPrimitives.WriteUInt32LittleEndian(e, (size24 & 0xFFFF) << 16 | nameOffset);
                    BinaryPrimitives.WriteUInt32LittleEndian(e[4..], (file.IsResource ? 0x80000000 : 0) | block << 8 | ((size24 >> 16) & 0xFF));
                    BinaryPrimitives.WriteUInt32LittleEndian(e[8..], file.IsResource ? file.SystemFlags : (uint)file.LogicalSize);
                    BinaryPrimitives.WriteUInt32LittleEndian(e[12..], file.IsResource ? file.GraphicsFlags : file.IsEncrypted ? 1u : 0u);
                    break;
            }
        }
        names.ToArray().CopyTo(bytes, entryCount * 16);
        return new TocImage(bytes, (uint)names.Length | (uint)shift << 28, files, entryCount);
    }

    /// <summary>Writes the header and table of contents, relocating the first file if the table outgrew its space.</summary>
    public void Commit()
    {
        var toc = BuildToc();
        if (toc.EntryCount <= 1)
        {
            stream.SetLength(BlockSize);
        }
        else if (toc.FilesInEntryOrder.Count > 0)
        {
            while (true)
            {
                // Lowest/highest by offset; ties go to the last one in entry order.
                var lowest = toc.FilesInEntryOrder.OrderBy(f => f.Offset).ThenByDescending(f => f.EntryIndex).First();
                if (HeaderSize + toc.Bytes.Length <= lowest.Offset)
                    break;
                RelocateToEnd(lowest);
                toc = BuildToc();
            }
            var highest = toc.FilesInEntryOrder.OrderByDescending(f => f.Offset).ThenByDescending(f => f.EntryIndex).First();
            Trim(highest);
        }
        else if (stream.Length < BlockRound(HeaderSize + toc.Bytes.Length))
        {
            // Folders only: keep the table inside whole blocks so later appends stay aligned.
            stream.SetLength(BlockRound(HeaderSize + toc.Bytes.Length));
        }

        // Clear everything between the header and the first file's data (old tables included).
        long firstData = toc.FilesInEntryOrder.Count > 0 ? toc.FilesInEntryOrder.Min(f => f.Offset) : stream.Length;
        ZeroFill(HeaderSize, firstData - HeaderSize);

        // The NG key depends on the archive's name and final length, so encryption comes after every size change.
        var tocBytes = toc.Bytes;
        uint tag = OpenTag;
        if (IsAes)
        {
            GtaAes.Encrypt(tocBytes, (keys ?? throw new InvalidOperationException("GTA V keys are needed to write an AES archive.")).AesKey);
            tag = aesTag;
        }
        else if (WritesNg)
        {
            NgCipher.Encrypt(tocBytes, keys!.GetNgKey(Name, (uint)stream.Length), keys.NgDecryptTables);
            tag = (uint)Rpf7Encryption.Ng;
        }
        WriteAt(HeaderSize, tocBytes);

        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rpf7Archive.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)toc.EntryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], toc.NamesWord);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], tag);
        WriteAt(0, header);
        stream.Flush();
    }

    // ---------------------------------------------------------------- encoding

    sealed record Encoded(byte[] Stored, long LogicalSize, bool IsResource, bool IsCompressed, uint SystemFlags, uint GraphicsFlags);

    public static bool ShouldCompress(string name, long length)
    {
        int dot = name.LastIndexOf('.');
        string ext = dot < 0 ? "" : name[dot..].ToLowerInvariant();
        return length >= CompressionThreshold && !StoredExtensions.Contains(ext);
    }

    static bool IsResourceData(string decisionName, byte[] data) =>
        FileSystemName.MatchesSimpleExpression("*.y*", decisionName, ignoreCase: true)
        && data.Length >= 16 && data[0] == 'R' && data[1] == 'S' && data[2] == 'C' && data[3] == '7';

    static Encoded Encode(string decisionName, byte[] data)
    {
        if (IsResourceData(decisionName, data))
        {
            var stored = data;
            if (data.LongLength >= 0xFFFFFF)
            {
                // Sizes that overflow the 24-bit field are stored in four bytes of the data's 16-byte prefix.
                stored = (byte[])data.Clone();
                uint size = (uint)data.LongLength;
                stored[2] = (byte)(size >> 24);
                stored[5] = (byte)(size >> 16);
                stored[7] = (byte)size;
                stored[14] = (byte)(size >> 8);
            }
            return new Encoded(stored, data.LongLength, true, false,
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)));
        }
        if (ShouldCompress(decisionName, data.LongLength))
        {
            using var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
                deflate.Write(data);
            if (output.Length <= 0xFFFFFF)
                return new Encoded(output.ToArray(), data.LongLength, false, true, 0, 0);
        }
        return new Encoded(data, data.LongLength, false, false, 0, 0);
    }

    static void Apply(Rpf7FileItem item, Encoded encoded)
    {
        item.StoredLength = encoded.Stored.LongLength;
        item.LogicalSize = encoded.LogicalSize;
        item.IsResource = encoded.IsResource;
        item.IsCompressed = encoded.IsCompressed;
        item.IsEncrypted = false;
        item.SystemFlags = encoded.SystemFlags;
        item.GraphicsFlags = encoded.GraphicsFlags;
    }

    // ---------------------------------------------------------------- reading

    /// <summary>A file's bytes as stored in the archive (possibly compressed or encrypted).</summary>
    public byte[] ReadStored(Rpf7FileItem item) => item.StoredLength > 0 ? ReadAt(item.Offset, item.StoredLength) : [];

    /// <summary>A file's content: binaries decrypted and inflated, resources as standalone RSC7 files.</summary>
    public byte[] ReadContent(Rpf7FileItem item)
    {
        var data = ReadStored(item);
        if (item.IsResource)
        {
            if (data.Length >= 16)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(data, Rsc7Magic);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), ((item.SystemFlags >> 28) << 4) | (item.GraphicsFlags >> 28));
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), item.SystemFlags);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), item.GraphicsFlags);
            }
            return data;
        }
        if (item.IsEncrypted)
            DecryptFile(data, item.Name, item.LogicalSize);
        if (!item.IsCompressed)
            return data;
        var output = new byte[item.LogicalSize];
        using var inflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        inflate.ReadExactly(output);
        return output;
    }

    const uint Rsc7Magic = 0x37435352;

    void DecryptFile(Span<byte> data, string name, long logicalSize)
    {
        var k = keys ?? throw new InvalidOperationException($"{name} is encrypted and no GTA V keys are loaded.");
        if (IsAes)
            GtaAes.Decrypt(data, k.AesKey);
        else
            NgCipher.Decrypt(data, k.GetNgKey(name, (uint)logicalSize), k.NgDecryptTables);
    }

    // ---------------------------------------------------------------- operations

    Rpf7FolderItem EnsureFolders(Rpf7FolderItem start, IEnumerable<string> parts, out bool created)
    {
        created = false;
        var folder = start;
        foreach (var part in parts)
        {
            switch (folder.FindChild(part))
            {
                case Rpf7FolderItem existing:
                    folder = existing;
                    break;
                case null:
                    var made = new Rpf7FolderItem { Name = part, Parent = folder };
                    folder.Children.Add(made);
                    folder = made;
                    created = true;
                    break;
                default:
                    throw new InvalidOperationException($"\"{part}\" in {folder.Path} is a file, not a folder.");
            }
        }
        return folder;
    }

    Rpf7FileItem AppendNew(Rpf7FolderItem folder, string name, Encoded encoded)
    {
        var item = new Rpf7FileItem { Name = name, Parent = folder };
        Apply(item, encoded);
        item.Offset = Append(encoded.Stored.LongLength);
        WriteAt(item.Offset, encoded.Stored);
        folder.Children.Add(item);
        return item;
    }

    void ReplaceData(Rpf7FileItem item, Encoded encoded)
    {
        var next = NextByOffset(item);
        long available = next != null ? next.Offset - item.Offset : item.StoredLength;
        ZeroFill(item.Offset, available);
        long length = encoded.Stored.LongLength;
        if (length > available)
        {
            if (next != null)
                item.Offset = Append(length);
            else
                stream.SetLength(item.Offset + BlockRound(length));
        }
        WriteAt(item.Offset, encoded.Stored);
        Apply(item, encoded);
    }

    /// <summary>Adds or replaces one file at a path relative to the archive root (folders are created).</summary>
    public Rpf7FileItem AddFile(string path, byte[] data)
    {
        var parts = SplitPath(path);
        if (parts.Length == 0)
            throw new ArgumentException("Empty path.", nameof(path));
        if (Root.Children.Count == 0 && stream.Length < BlockSize)
            stream.SetLength(BlockSize);
        var folder = EnsureFolders(Root, parts[..^1], out _);
        var name = parts[^1];
        Rpf7FileItem result;
        switch (folder.FindChild(name))
        {
            case Rpf7FileItem existing:
                ReplaceData(existing, Encode(existing.Name, data));
                result = existing;
                break;
            case Rpf7FolderItem:
                throw new InvalidOperationException($"{path} is a folder.");
            default:
                result = AppendNew(folder, name, Encode(name, data));
                break;
        }
        Commit();
        return result;
    }

    /// <summary>
    /// Replaces a file's content (re-encoded with the add rules; the item keeps its name). The resource and
    /// compression decisions use <paramref name="decisionName"/>: the source path when replacing from a disk file,
    /// the item's own name otherwise.
    /// </summary>
    public void ReplaceFile(Rpf7FileItem item, byte[] data, string? decisionName = null)
    {
        ReplaceData(item, Encode(decisionName ?? item.Name, data));
        Commit();
    }

    /// <summary>Number of folders and files below the root.</summary>
    public int ItemCount => Descendants(Root).Count();

    /// <summary>
    /// Writes NG tables for this archive and every archive nested in it that has an unencrypted ("OPEN") table, so
    /// the unmodified game can read them. Data is not touched. Returns how many tables were encrypted.
    /// </summary>
    public int EncryptOpenTables()
    {
        if (!WritesNg)
            throw new InvalidOperationException("Encrypting tables needs the NG mode and the GTA V keys.");
        int count = 0;
        foreach (var nested in AllFiles().Where(f => f.IsArchive).ToList())
        {
            using var editor = OpenNested(nested);
            count += editor.EncryptOpenTables();
        }
        if (OriginalEncryption is Rpf7Encryption.Open or Rpf7Encryption.None)
        {
            Commit();
            count++;
        }
        return count;
    }

    /// <summary>Deletes files and folders (their data is zeroed; space is reclaimed only at the end of the archive).</summary>
    public void Delete(IEnumerable<Rpf7Item> items)
    {
        foreach (var item in items.ToList())
        {
            if (item.Parent == null)
                continue;
            foreach (var file in item is Rpf7FolderItem folder ? Descendants(folder).OfType<Rpf7FileItem>() : [(Rpf7FileItem)item])
                ZeroFill(file.Offset, file.StoredLength);
            item.Parent.Children.Remove(item);
            item.Parent = null;
        }
        Commit();
    }

    /// <summary>Renames a file or folder. Returns false if the name is empty or a sibling already uses it.</summary>
    public bool Rename(Rpf7Item item, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || item.Parent == null || item.Parent.FindChild(newName) != null)
            return false;
        if (item is Rpf7FileItem file)
            UpdateFileForRename(file, newName);
        item.Name = newName;
        Commit();
        return true;
    }

    void UpdateFileForRename(Rpf7FileItem file, string newName)
    {
        byte[]? decrypted = null;
        // NG file keys depend on the name, so clear encryption using the old name.
        if (file.IsEncrypted && !IsAes && file.StoredLength > 0)
        {
            decrypted = ReadStored(file);
            DecryptFile(decrypted, file.Name, file.LogicalSize);
        }

        // Validate a nested NG table before changing either the file bytes or the parent entry.
        byte[]? replacementToc = null;
        if (!file.IsResource && !file.IsCompressed && (!file.IsEncrypted || decrypted != null) &&
            Rpf7Archive.IsArchiveName(newName))
        {
            string storedName = NameEncoding.GetString(NameEncoding.GetBytes(newName));
            using var plainFile = decrypted == null ? null : new MemoryStream(decrypted, writable: false);
            replacementToc = Rpf7Archive.PrepareRenamedNgToc(plainFile ?? stream,
                decrypted == null ? file.Offset : 0, file.LogicalSize, file.Name, storedName, keys, TocMode == Rpf7TocMode.Ng);
        }

        if (decrypted != null)
        {
            if (replacementToc != null)
                replacementToc.CopyTo(decrypted.AsSpan(TocTagOffset));
            WriteAt(file.Offset, decrypted);
            file.IsEncrypted = false;
        }
        else if (replacementToc != null)
        {
            WriteAt(file.Offset + TocTagOffset, replacementToc);
        }
    }

    /// <summary>Creates a folder (and any missing parents). Returns null if it already exists.</summary>
    public Rpf7FolderItem? CreateFolder(string path)
    {
        var parts = SplitPath(path);
        if (parts.Length == 0)
            return null;
        var parent = EnsureFolders(Root, parts[..^1], out _);
        if (parent.FindChild(parts[^1]) != null)
            return null;
        var folder = new Rpf7FolderItem { Name = parts[^1], Parent = parent };
        parent.Children.Add(folder);
        Commit();
        return folder;
    }

    /// <summary>Creates an empty archive inside this one.</summary>
    public Rpf7FileItem CreateNestedArchive(string path)
    {
        var parts = SplitPath(path);
        if (parts.Length == 0)
            throw new ArgumentException("Empty path.", nameof(path));
        var parent = EnsureFolders(Root, parts[..^1], out _);
        if (parent.FindChild(parts[^1]) != null)
            throw new InvalidOperationException($"{path} already exists.");
        var item = AppendNew(parent, parts[^1], new Encoded(new byte[BlockSize], BlockSize, false, false, 0, 0));
        Commit();
        // Writing the empty archive's header and table inside the placeholder initialises it.
        new Rpf7Editor(new WindowStream(stream, () => item.Offset, item.LogicalSize, length => MakeRoomAfter(item, length)),
            ownsStream: false, item.Name, keys, create: true, TocMode).Dispose();
        return item;
    }

    // ---------------------------------------------------------------- bulk add from disk and defragmentation

    /// <summary>
    /// Adds files and folders from disk into a folder of the archive, like dropping them in: folders are expanded,
    /// everything is added in ordinal path order relative to the common parent, and existing files are replaced.
    /// In alternate drop mode the explicitly dropped folders are omitted before finding the common parent.
    /// </summary>
    public int AddFromDisk(Rpf7FolderItem target, IEnumerable<string> paths, Action<string>? onItem = null,
        bool includeDroppedFolders = true)
    {
        var items = DiskImportPaths.Expand(paths, includeDroppedFolders);
        if (items.Count == 0)
            return 0;

        if (Root.Children.Count == 0)
            stream.SetLength(Math.Max(stream.Length, EstimateHeaderSpace(items.Select(i => i.Relative).ToList())));

        int changed = 0;
        foreach (var (full, rel) in items)
        {
            bool isFile = File.Exists(full);
            if (!isFile && !Directory.Exists(full))
                continue;
            var parts = SplitPath(rel);
            Rpf7FolderItem folder;
            try
            {
                folder = EnsureFolders(target, parts[..^1], out bool made);
                if (made)
                    changed++;
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            var name = parts[^1];
            var existing = folder.FindChild(name);
            if (!isFile)
            {
                if (existing == null)
                {
                    folder.Children.Add(new Rpf7FolderItem { Name = name, Parent = folder });
                    changed++;
                }
                continue;
            }
            if (existing is Rpf7FolderItem)
                continue;
            var encoded = Encode(full, File.ReadAllBytes(full));
            if (existing is Rpf7FileItem file)
                ReplaceData(file, encoded);
            else
                AppendNew(folder, name, encoded);
            changed++;
            onItem?.Invoke(rel);
        }
        if (changed > 0)
            Commit();
        return changed;
    }

    /// <summary>Space reserved for the header and table before filling an empty archive (one block minimum).</summary>
    static long EstimateHeaderSpace(List<string> relativePaths)
    {
        // Count the tree nodes the paths create (the last component of every path is always a new node).
        var tree = new Dictionary<uint, object>();
        int count = 1;
        foreach (var path in relativePaths)
        {
            var parts = SplitPath(path);
            var level = tree;
            for (int i = 0; i < parts.Length; i++)
            {
                uint hash = NameHash(parts[i]);
                if (i < parts.Length - 1 && level.TryGetValue(hash, out var existing))
                {
                    level = (Dictionary<uint, object>)existing;
                    continue;
                }
                var child = new Dictionary<uint, object>();
                level[hash] = child;
                level = child;
                count++;
            }
        }

        long namesEstimate;
        int shift = 0;
        while (true)
        {
            long counter = 1;
            long max = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in relativePaths)
            {
                var name = path[(path.LastIndexOf('\\') + 1)..];
                if (!seen.Add(name))
                    continue;
                long unit = 1L << shift;
                counter = (counter + unit - 1) / unit * unit;
                counter += name.Length + 1;
                max = Math.Max(max, counter >> shift);
            }
            if (max < 0xFFFF || shift == 7)
            {
                namesEstimate = (counter + 15) / 16 * 16;
                break;
            }
            shift++;
        }
        long toc = (16L * count + namesEstimate + 15) / 16 * 16;
        return BlockRound(toc + 16);
    }

    /// <summary>
    /// Rebuilds the archive without gaps: extracts everything to a temporary folder, empties the archive and adds
    /// it all back in path order. Files are re-encoded (and lose any encryption); nested archives are copied as is.
    /// </summary>
    public void Defragment(string tempFolder, Action<string>? onItem = null)
    {
        if (Root.Children.Count == 0)
            return;
        if (Directory.Exists(tempFolder))
            Directory.Delete(tempFolder, recursive: true);
        Directory.CreateDirectory(tempFolder);
        try
        {
            ExtractTree(Root, tempFolder, onItem);
            Delete(Root.Children.ToList());
            AddFromDisk(Root, Directory.EnumerateFileSystemEntries(tempFolder), onItem);
        }
        finally
        {
            Directory.Delete(tempFolder, recursive: true);
        }
    }

    void ExtractTree(Rpf7FolderItem folder, string target, Action<string>? onItem)
    {
        foreach (var child in folder.Children)
        {
            var path = System.IO.Path.Combine(target, child.Name);
            if (child is Rpf7FolderItem sub)
            {
                Directory.CreateDirectory(path);
                ExtractTree(sub, path, onItem);
            }
            else
            {
                File.WriteAllBytes(path, ReadContent((Rpf7FileItem)child));
                onItem?.Invoke(child.Path);
            }
        }
    }
}

/// <summary>A read/write view of part of another stream; growing or shrinking it asks the owner for room first.</summary>
sealed class WindowStream(Stream parent, Func<long> start, long length, Action<long> resize) : Stream
{
    long length = length;
    long position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => length;

    public override long Position
    {
        get => position;
        set => position = value;
    }

    public override void Flush() => parent.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = (int)Math.Clamp(length - position, 0, count);
        if (n == 0)
            return 0;
        parent.Position = start() + position;
        int read = parent.Read(buffer, offset, n);
        position += read;
        return read;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (position + count > length)
            SetLength(position + count);
        parent.Position = start() + position;
        parent.Write(buffer, offset, count);
        position += count;
    }

    public override long Seek(long offset, SeekOrigin origin) => position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => position + offset,
        _ => length + offset,
    };

    public override void SetLength(long value)
    {
        if (value == length)
            return;
        resize(value);
        long old = length;
        length = value;
        // New space must read as zeros, even if the parent reused bytes there.
        if (value > old)
        {
            parent.Position = start() + old;
            var zeros = new byte[Math.Min(value - old, 1 << 20)];
            for (long left = value - old; left > 0; left -= zeros.Length)
                parent.Write(zeros, 0, (int)Math.Min(left, zeros.Length));
        }
    }
}
