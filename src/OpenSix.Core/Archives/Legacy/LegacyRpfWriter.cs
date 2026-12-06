using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives.Legacy;

internal static class LegacyRpfWriter
{
    const int BlockSize = 0x800;
    const int RowSize = 16;
    const uint DirectoryFlag = 0x80000000;
    const uint CompressedFlag = 0x40000000;
    const uint ResourceMask = 0xC0000000;
    const uint Rpf3ChildMask = 0x00FFFFFF;
    const string RootName = "/";

    public static void Write(Stream output, LegacyArchiveFormat format, IReadOnlyList<LegacyArchiveWriteEntry> entries,
        ReadOnlySpan<byte> originalHeader, byte[]? key, ReadOnlySpan<byte> originalRoot = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(entries);
        if (!output.CanWrite || !output.CanSeek)
            throw new ArgumentException("RPF output must be a seekable, writable stream.", nameof(output));

        uint magic = format switch
        {
            LegacyArchiveFormat.Rpf2 => LegacyArchive.Rpf2Magic,
            LegacyArchiveFormat.Rpf3 => LegacyArchive.Rpf3Magic,
            LegacyArchiveFormat.Rpf4 => LegacyArchive.Rpf4Magic,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        bool hashed = format == LegacyArchiveFormat.Rpf3;
        bool scaledOffsets = format == LegacyArchiveFormat.Rpf4;
        int headerSize = scaledOffsets ? 20 : 24;
        Span<byte> header = stackalloc byte[headerSize];
        header.Clear();
        if (!originalHeader.IsEmpty)
        {
            if (originalHeader.Length != headerSize || ReadWord(originalHeader, 0) != magic)
                throw new InvalidDataException("The original header does not match the RPF format being written.");
            originalHeader.CopyTo(header);
        }
        else if (key != null)
        {
            WriteWord(header, 16, scaledOffsets ? 0xFFFFFFFC : uint.MaxValue);
        }
        if (!originalRoot.IsEmpty && originalRoot.Length != RowSize)
            throw new InvalidDataException("The original RPF root record has an invalid size.");

        uint tableTag = ReadWord(header, 16);
        if (tableTag != 0 && tableTag != uint.MaxValue && !(scaledOffsets && tableTag == 0xFFFFFFFC))
            throw new InvalidDataException($"Unsupported RPF encryption tag 0x{tableTag:X8}.");
        if (tableTag != 0 && key is not { Length: 32 })
            throw new InvalidOperationException("Writing an encrypted RPF table requires a 32-byte archive key.");
        bool encryptedFiles = !scaledOffsets && ReadWord(header, 20) == uint.MaxValue;

        uint rootHash = hashed
            ? originalRoot.IsEmpty ? GetRpf3Hash(RootName) : ReadWord(originalRoot, 0)
            : 0;
        var rows = BuildRows(entries, hashed, rootHash);
        using var names = new MemoryStream();
        var offsets = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (!hashed)
        {
            // A name offset is relative to the byte immediately after the last fixed-size row.
            foreach (var node in scaledOffsets ? Rpf4NameOrder(rows[0]) : rows)
            {
                if (!offsets.ContainsKey(node.Name))
                {
                    offsets.Add(node.Name, checked((uint)names.Position));
                    names.Write(Encoding.Latin1.GetBytes(node.Name));
                    names.WriteByte(0);
                }
            }
        }
        int rowsLength = checked(rows.Count * RowSize);
        // RPF3 has no name pool. Its native writer reserves another row's worth of padding.
        long paddedSize = Align(rowsLength + (hashed ? RowSize : names.Length));
        if (paddedSize > Array.MaxLength)
            throw new InvalidDataException("The RPF table is too large.");
        var table = new byte[(int)paddedSize];
        if (!hashed)
            names.GetBuffer().AsSpan(0, (int)names.Length).CopyTo(table.AsSpan(rowsLength));

        long nextPayload = BlockSize + paddedSize;
        for (int i = 0; i < rows.Count; i++)
        {
            var node = rows[i];
            var row = table.AsSpan(i * RowSize, RowSize);
            ReadOnlySpan<byte> originalRow = i == 0 ? originalRoot : node.Entry!.TableRow;
            if (originalRow.Length == RowSize)
                originalRow.CopyTo(row);

            WriteWord(row, 0, hashed ? node.Hash : offsets[node.Name]);
            if (node.Children != null)
            {
                WriteWord(row, 8, DirectoryFlag | (uint)node.FirstChild);
                uint childCount = (uint)node.Children.Count;
                if (hashed)
                {
                    if (childCount > Rpf3ChildMask)
                        throw new InvalidDataException("An RPF3 directory has too many children.");
                    childCount |= ReadWord(row, 12) & ~Rpf3ChildMask;
                }
                WriteWord(row, 12, childCount);
                continue;
            }

            var entry = node.Entry!;
            if (entry.IsEncrypted != encryptedFiles)
                throw new InvalidDataException($"The stored encryption of {entry.Path} does not match the archive.");
            if (entry.Size < 0 || entry.Size > uint.MaxValue || entry.StoredSize < 0)
                throw new InvalidDataException($"The RPF file {entry.Path} has an invalid size.");
            if (!entry.IsCompressed && entry.Size != entry.StoredSize)
                throw new InvalidDataException($"The stored size of {entry.Path} does not match its file size.");

            long encodedOffset = scaledOffsets ? nextPayload / 8 : nextPayload;
            if (encodedOffset >= DirectoryFlag)
                throw new InvalidDataException($"The RPF file {entry.Path} starts beyond the archive's offset range.");
            uint location = (uint)encodedOffset;
            uint flags;
            if (entry.IsResource)
            {
                if (entry.IsCompressed || entry.ResourceVersion > byte.MaxValue ||
                    (entry.ResourceFlags & ResourceMask) != ResourceMask)
                    throw new InvalidDataException($"The RPF resource {entry.Path} has invalid resource metadata.");
                location |= entry.ResourceVersion;
                flags = entry.ResourceFlags;
            }
            else if (entry.IsCompressed)
            {
                if (entry.StoredSize >= CompressedFlag)
                    throw new InvalidDataException($"The compressed RPF file {entry.Path} exceeds the stored size limit.");
                flags = CompressedFlag | (uint)entry.StoredSize;
            }
            else
            {
                // The size word already describes a stored file. Leave the unused word free of the compression bit.
                flags = (uint)entry.Size & ~CompressedFlag;
                if (originalRow.Length == RowSize && ReadWord(originalRow, 4) == entry.Size &&
                    (ReadWord(originalRow, 8) & DirectoryFlag) == 0 &&
                    (ReadWord(originalRow, 12) & CompressedFlag) == 0)
                    flags = ReadWord(originalRow, 12);
            }
            WriteWord(row, 4, (uint)entry.Size);
            WriteWord(row, 8, location);
            WriteWord(row, 12, flags);
            node.PayloadOffset = nextPayload;
            nextPayload = Align(nextPayload + entry.StoredSize);
        }

        WriteWord(header, 0, magic);
        WriteWord(header, 4, (uint)table.Length);
        WriteWord(header, 8, (uint)rows.Count);
        WriteWord(header, 12, 0);
        if (tableTag != 0)
        {
            using var aes = Aes.Create();
            aes.Key = key!;
            for (int pass = 0; pass < 16; pass++)
                aes.EncryptEcb(table, table, PaddingMode.None);
        }

        output.Position = 0;
        output.SetLength(0);
        output.Write(header);
        WritePadding(output, BlockSize);
        output.Write(table);
        foreach (var node in rows)
        {
            if (node.Children != null)
                continue;
            var entry = node.Entry!;
            WritePadding(output, node.PayloadOffset);
            entry.CopyStoredTo(output);
            if (output.Position - node.PayloadOffset != entry.StoredSize)
                throw new InvalidDataException($"The stored payload of {entry.Path} has an unexpected length.");
        }
        WritePadding(output, nextPayload);
    }

    public static uint GetRpf3Hash(string name)
    {
        if (name.Length == 10 && name.StartsWith("0x", StringComparison.Ordinal) &&
            uint.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint literal))
            return literal;

        return GtaHash.JoaatUtf16(name);
    }

    static List<Node> BuildRows(IReadOnlyList<LegacyArchiveWriteEntry> entries, bool hashed, uint rootHash)
    {
        var root = new Node(RootName, null, rootHash);
        var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase) { [""] = root };
        foreach (var entry in entries)
        {
            if (!LegacyArchive.IsSafePath(entry.Path, componentOnly: false))
                throw new InvalidDataException($"Invalid RPF path {entry.Path}.");
            string name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..];
            if (!hashed && name.Any(character => character > byte.MaxValue))
                throw new InvalidDataException($"The RPF name {name} cannot be represented in its name table.");
            uint hash = hashed ? entry.Hash ?? GetRpf3Hash(name) : 0;
            if (!nodes.TryAdd(entry.Path, new Node(name, entry, hash)))
                throw new InvalidDataException($"Duplicate RPF path {entry.Path}.");
        }
        foreach (var entry in entries)
        {
            int slash = entry.Path.LastIndexOf('/');
            string parentPath = slash < 0 ? "" : entry.Path[..slash];
            if (!nodes.TryGetValue(parentPath, out var parent) || parent.Children == null)
                throw new InvalidDataException($"The RPF parent directory {parentPath} is missing.");
            parent.Children.Add(nodes[entry.Path]);
        }

        var rows = new List<Node>(nodes.Count) { root };
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            var children = folder.Children!;
            if (hashed)
            {
                children.Sort(static (left, right) => left.Hash.CompareTo(right.Hash));
                for (int i = 1; i < children.Count; i++)
                {
                    if (children[i - 1].Hash == children[i].Hash)
                        throw new InvalidDataException($"RPF3 names {children[i - 1].Name} and {children[i].Name} share the same hash.");
                }
            }
            else
            {
                children.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
            }
            folder.FirstChild = rows.Count;
            rows.AddRange(children);
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i].Children != null)
                    pending.Push(children[i]);
            }
        }
        return rows;
    }

    // RPF4 builds the name pool by visiting directories before files within each folder.
    static IEnumerable<Node> Rpf4NameOrder(Node root)
    {
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            yield return node;
            if (node.Children is not { } children)
                continue;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i].Children == null)
                    pending.Push(children[i]);
            }
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i].Children != null)
                    pending.Push(children[i]);
            }
        }
    }

    static void WritePadding(Stream output, long position)
    {
        Span<byte> padding = stackalloc byte[BlockSize];
        padding.Clear();
        int count = checked((int)(position - output.Position));
        output.Write(padding[..count]);
    }

    static long Align(long size) => (size + BlockSize - 1) & ~(BlockSize - 1L);
    static uint ReadWord(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static void WriteWord(Span<byte> data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);

    sealed class Node(string name, LegacyArchiveWriteEntry? entry, uint hash)
    {
        public string Name { get; } = name;
        public LegacyArchiveWriteEntry? Entry { get; } = entry;
        public uint Hash { get; } = hash;
        public List<Node>? Children { get; } = entry == null || entry.IsDirectory ? [] : null;
        public int FirstChild { get; set; }
        public long PayloadOffset { get; set; }
    }
}
