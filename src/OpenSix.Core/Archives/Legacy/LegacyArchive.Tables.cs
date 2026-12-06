using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Archives.Legacy;

public sealed partial class LegacyArchive
{
    const int RpfTableOffset = 0x800;
    const int ImgTableOffset = 0x14;
    const int EntrySize = 16;
    const uint DirectoryFlag = 0x80000000;
    const uint CompressedFlag = 0x40000000;
    const uint ResourceFlagsMask = 0xC0000000;

    (bool Encrypted, IReadOnlyList<LegacyArchiveEntry> Entries) ReadRpf()
    {
        bool isRpf4 = Format == LegacyArchiveFormat.Rpf4;
        bool hashed = Format == LegacyArchiveFormat.Rpf3;
        byte[] header = Read(0, isRpf4 ? 20 : 24);
        uint tableSize = Word(header, 4);
        uint count = Word(header, 8);
        uint tag = Word(header, 16);
        bool encrypted = tag != 0;
        if (tag != 0 && tag != uint.MaxValue && !(isRpf4 && tag == 0xFFFFFFFC))
            throw new InvalidDataException($"{Name} uses unsupported legacy RPF encryption tag 0x{tag:X8}.");
        if (count == 0 || Word(header, 12) != 0 || (long)count * EntrySize > tableSize)
            throw new InvalidDataException($"{Name} has an invalid legacy RPF table header.");

        byte[] table = Read(RpfTableOffset, ArraySize(tableSize));
        if (encrypted)
            Decrypt(table);
        if ((Word(table, 8) & DirectoryFlag) == 0)
            throw new InvalidDataException($"The root directory in {Name} is invalid. Check the archive key if its table is encrypted.");
        RootTableRow = table.AsSpan(0, EntrySize).ToArray();
        bool encryptedFiles = !isRpf4 && Word(header, 20) == uint.MaxValue;
        long payloadStart = RpfTableOffset + (long)tableSize;
        int namesStart = checked((int)count * EntrySize);
        int remaining = (int)count - 1;
        var entries = new List<LegacyArchiveEntry>(remaining);
        var pending = new Stack<(uint Index, string Parent)>();
        var visited = new bool[count];
        visited[0] = true;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddChildren(table.AsSpan(0, EntrySize), "");

        while (pending.TryPop(out var item))
        {
            var row = table.AsSpan(checked((int)item.Index * EntrySize), EntrySize);
            uint nameOrHash = Word(row, 0);
            uint offsetOrFolder = Word(row, 8);
            uint flags = Word(row, 12);
            string label = hashed ? HashName(nameOrHash) : ReadName(table.AsSpan(namesStart), nameOrHash);
            ValidatePath(label, componentOnly: true);
            string path = item.Parent.Length == 0 ? label : $"{item.Parent}/{label}";
            if (!paths.Add(path))
                throw new InvalidDataException($"{Name} contains a duplicate archive path: {path}.");

            if ((offsetOrFolder & DirectoryFlag) != 0)
            {
                entries.Add(new LegacyArchiveEntry(this, path)
                    { IsDirectory = true, Hash = hashed ? nameOrHash : null, TableRow = row.ToArray() });
                AddChildren(row, path);
                continue;
            }

            bool resource = (flags & ResourceFlagsMask) == ResourceFlagsMask;
            bool compressed = !resource && (flags & CompressedFlag) != 0;
            long size = Word(row, 4);
            long stored = compressed ? flags & ~CompressedFlag : size;
            long offset = resource ? offsetOrFolder & 0x7FFFFF00 : offsetOrFolder;
            if (isRpf4)
                offset *= 8;
            ValidatePayload(path, offset, stored, payloadStart);
            entries.Add(new LegacyArchiveEntry(this, path)
            {
                Hash = hashed ? nameOrHash : null,
                Offset = offset,
                Size = size,
                StoredSize = stored,
                IsResource = resource,
                IsCompressed = compressed,
                IsEncrypted = encryptedFiles,
                ResourceVersion = resource ? offsetOrFolder & 0xFF : 0,
                ResourceFlags = resource ? flags : 0,
                TableRow = row.ToArray(),
            });
        }
        return (encrypted, entries);

        void AddChildren(ReadOnlySpan<byte> directory, string parent)
        {
            uint first = Word(directory, 8) & ~DirectoryFlag;
            uint length = Word(directory, 12);
            if (hashed)
                length &= 0xFFFFFF;
            if (first > count || length > count - first || length > remaining)
                throw new InvalidDataException($"{Name} contains an invalid directory entry range.");
            remaining -= (int)length;
            for (uint i = first + length; i > first;)
            {
                uint child = --i;
                if (visited[child])
                    throw new InvalidDataException($"{Name} contains a repeated directory reference.");
                visited[child] = true;
                pending.Push((child, parent));
            }
        }
    }

    (bool Encrypted, IReadOnlyList<LegacyArchiveEntry> Entries) ReadImg()
    {
        byte[] header = Read(0, ImgTableOffset);
        bool encrypted = Word(header, 0) != Img3Magic;
        if (encrypted)
            Decrypt(header.AsSpan(0, 16));
        uint count = Word(header, 8);
        uint tableSize = Word(header, 12);
        ushort rowSize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(16));
        ushort layout = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(18));
        if (Word(header, 0) != Img3Magic || Word(header, 4) != 3 || rowSize != EntrySize || layout is not (0xC5 or 0xE9) ||
            (long)count * EntrySize > tableSize)
            throw new InvalidDataException($"{Name} has an invalid PC IMG3 header. Check the archive key if its header is encrypted.");

        byte[] table = Read(ImgTableOffset, ArraySize(tableSize));
        if (encrypted)
            Decrypt(table);
        int namesStart = checked((int)count * EntrySize);
        uint nameAt = 0;
        long payloadStart = ImgTableOffset + (long)tableSize;
        var entries = new List<LegacyArchiveEntry>((int)count);
        var existing = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            var row = table.AsSpan(i * EntrySize, EntrySize);
            var path = ReadName(table.AsSpan(namesStart), nameAt, out int nameLength).Replace('\\', '/');
            nameAt += (uint)nameLength + 1;
            ValidatePath(path, componentOnly: false);
            int slash = path.IndexOf('/');
            while (slash >= 0)
            {
                string parent = path[..slash];
                if (existing.TryAdd(parent, true))
                    entries.Add(new LegacyArchiveEntry(this, parent) { IsDirectory = true });
                else if (!existing[parent])
                    throw new InvalidDataException($"{Name} contains conflicting archive paths: {path}.");
                slash = path.IndexOf('/', slash + 1);
            }
            if (!existing.TryAdd(path, false))
                throw new InvalidDataException($"{Name} contains a duplicate archive path: {path}.");

            uint sizeOrFlags = Word(row, 0);
            ushort sectors = BinaryPrimitives.ReadUInt16LittleEndian(row[12..]);
            ushort fileFlags = BinaryPrimitives.ReadUInt16LittleEndian(row[14..]);
            bool resource = (sizeOrFlags & ResourceFlagsMask) == ResourceFlagsMask;
            long offset = (long)Word(row, 8) * 2048;
            long stored = resource ? sectors * 2048L - (fileFlags & 0xDFFF) : sizeOrFlags;
            ValidatePayload(path, offset, stored, payloadStart);
            entries.Add(new LegacyArchiveEntry(this, path)
            {
                Offset = offset,
                Size = stored,
                StoredSize = stored,
                IsResource = resource,
                ResourceVersion = resource ? Word(row, 4) : 0,
                ResourceFlags = resource ? sizeOrFlags : 0,
                TableRow = row.ToArray(),
            });
        }
        return (encrypted, entries);
    }

    string HashName(uint hash)
    {
        string? name = LegacyArchiveNames.Resolve(names, Name, hash)?.Replace('\\', '/');
        return name != null && IsSafePath(name, componentOnly: false) ? name[(name.LastIndexOf('/') + 1)..] : $"0x{hash:X8}";
    }

    void ValidatePayload(string path, long offset, long stored, long payloadStart)
    {
        if (stored < 0 || offset > Length - stored || (stored != 0 && offset < payloadStart))
            throw new InvalidDataException($"{path} has an invalid payload range in {Name}.");
    }

    string ReadName(ReadOnlySpan<byte> names, uint offset) => ReadName(names, offset, out _);

    string ReadName(ReadOnlySpan<byte> names, uint offset, out int length)
    {
        if (offset >= names.Length)
            throw new InvalidDataException($"A name offset lies outside the name table in {Name}.");
        var row = names[(int)offset..];
        length = row.IndexOf((byte)0);
        if (length < 0)
            throw new InvalidDataException($"A name in {Name} has no terminator.");
        return Encoding.Latin1.GetString(row[..length]);
    }

    void ValidatePath(string path, bool componentOnly)
    {
        if (!IsSafePath(path, componentOnly))
            throw new InvalidDataException($"{Name} contains an invalid archive path.");
    }

    internal static bool IsSafePath(string path, bool componentOnly) => path.Length != 0 &&
        !path.Any(c => char.IsControl(c) || "<>:\"|?*\\".Contains(c) || (componentOnly && c == '/')) &&
        !path.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' '));
}
