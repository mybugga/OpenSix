using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives.Rpf8;

public sealed class Rpf8Entry
{
    public uint Hash { get; }
    public string Path { get; internal set; }
    public byte ExtensionId { get; }
    public byte KeyId { get; }
    public byte EncryptionConfig { get; }
    public bool IsEncrypted => KeyId != 0xFF;
    public bool IsResource { get; }
    public bool IsSigned { get; }
    public int Compression { get; }
    public long Offset { get; }
    public long StoredSize { get; }
    public long Size { get; }
    public bool IsArchive => !IsResource && (ExtensionId == 0 || Rpf8Archive.IsArchiveName(Path));
    internal ulong SizeOrFlags { get; }

    internal Rpf8Entry(ReadOnlySpan<byte> data)
    {
        ulong identity = BinaryPrimitives.ReadUInt64LittleEndian(data);
        ulong storage = BinaryPrimitives.ReadUInt64LittleEndian(data[8..]);
        SizeOrFlags = BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
        Hash = (uint)identity;
        EncryptionConfig = (byte)(identity >> 32);
        KeyId = (byte)(identity >> 40);
        ExtensionId = (byte)(identity >> 48);
        IsResource = (identity & (1UL << 56)) != 0;
        IsSigned = (identity & (1UL << 57)) != 0;
        Offset = (long)((storage >> 28) & 0x7FFFFFFF) * 16;
        StoredSize = (long)(storage & 0x0FFFFFFF) * 16;
        Compression = (int)(storage >> 59);
        Size = IsResource
            ? (long)(SizeOrFlags & 0xFFFFFFF0) + (long)((SizeOrFlags >> 32) & 0xFFFFFFF0)
            : checked((long)SizeOrFlags);
        Path = $"0x{Hash:X8}.{Rpf8HashAlias.FallbackExtension(ExtensionId)}";
    }
}

/// <summary>A read-only PC RPF8 table and its payloads. Nested uncompressed archives share the parent stream.</summary>
public sealed partial class Rpf8Archive : IDisposable
{
    public const uint Magic = 0x52504638;
    internal const int TableOffset = 16 + 256;
    internal const int EntrySize = 24;
    internal const ushort NoKey = 0xFF;
    const ushort Windows = 'y';
    static readonly string[] baseExtensions =
        ["rpf", "ymf", "ydr", "yft", "ydd", "ytd", "ybn", "ybd", "ypd", "ybs", "ysd", "ymt", "ysc", "ycs"];
    static readonly string[] extraExtensions =
        ["mrf", "cut", "gfx", "ycd", "yld", "ypmd", "ypm", "yed", "ypt", "ymap", "ytyp", "ych", "yldb", "yjd",
         "yad", "ynv", "yhn", "ypl", "ynd", "yvr", "ywr", "ynh", "yfd", "yas"];

    readonly Stream stream;
    readonly object streamLock;
    readonly long start;
    readonly bool ownsStream;
    readonly Rpf8Keys? keys;
    readonly IReadOnlyDictionary<(uint, byte), string>? knownNames;
    readonly string? oodleLibrary;

    public string Name { get; }
    public long Length { get; }
    public ushort EncryptionTag { get; }
    public IReadOnlyList<Rpf8Entry> Entries { get; }

    public static bool IsArchiveName(string name) => name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase);

    internal static string? Extension(byte id) => id switch
    {
        < 14 => baseExtensions[id],
        >= 64 and < 88 => extraExtensions[id - 64],
        _ => null,
    };

    public static bool HasMagic(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> magic = stackalloc byte[4];
        return stream.Length >= magic.Length && stream.ReadAtLeast(magic, magic.Length) == magic.Length &&
            BinaryPrimitives.ReadUInt32LittleEndian(magic) == Magic;
    }

    public static Rpf8Archive Open(string path, Rpf8Keys? keys = null, string? oodleLibrary = null,
        IReadOnlyDictionary<(uint, byte), string>? names = null)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return OpenOwned(stream, System.IO.Path.GetFileName(path), keys, oodleLibrary, names);
    }

    static Rpf8Archive OpenOwned(Stream stream, string name, Rpf8Keys? keys, string? oodleLibrary,
        IReadOnlyDictionary<(uint, byte), string>? names)
    {
        try
        {
            return new Rpf8Archive(stream, 0, stream.Length, name, true, new object(), keys, oodleLibrary, names);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    Rpf8Archive(Stream stream, long start, long length, string name, bool ownsStream, object streamLock, Rpf8Keys? keys,
        string? oodleLibrary, IReadOnlyDictionary<(uint, byte), string>? names)
    {
        this.stream = stream;
        this.start = start;
        this.ownsStream = ownsStream;
        this.streamLock = streamLock;
        this.keys = keys;
        this.oodleLibrary = oodleLibrary;
        knownNames = names;
        Name = name;
        Length = length;

        byte[] header = Read(0, 16);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
            throw new InvalidDataException($"{name} is not an RPF8 archive.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14)) != Windows)
            throw new InvalidDataException($"{name} is not a Windows RPF8 archive.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        uint namesLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        EncryptionTag = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(12));
        long tableSize = (long)count * EntrySize;
        long dataStart = TableOffset + tableSize;
        if (tableSize > Array.MaxLength || namesLength > Array.MaxLength || dataStart > length - namesLength)
            throw new InvalidDataException($"{name} has an invalid RPF8 entry table.");

        byte[] table = Read(TableOffset, (int)tableSize);
        if (EncryptionTag != NoKey)
            RequireKeys().DecryptTable(table, EncryptionTag);

        var localNames = EncryptionTag == NoKey && namesLength > 0
            ? IndexNames(Encoding.UTF8.GetString(Read(length - namesLength, (int)namesLength)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            : null;
        var entries = new List<Rpf8Entry>((int)count);
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int offset = 0; offset < table.Length; offset += EntrySize)
        {
            if (table[offset + 6] == 0xFE)
                continue;
            if (!TryReadEntry(table.AsSpan(offset, EntrySize), dataStart, length - namesLength, out var entry))
                throw new InvalidDataException($"{name} has an invalid RPF8 entry at index {offset / EntrySize}.");
            var id = (entry!.Hash, entry.ExtensionId);
            string? path = localNames?.GetValueOrDefault(id) ?? Rpf8Names.Resolve(knownNames, Name, entry);
            if (path != null && usedPaths.Add(path))
                entry.Path = path;
            else if (!usedPaths.Add(entry.Path))
            {
                string unique = $"0x{entry.Hash:X8}-{entry.ExtensionId:X2}-{offset / EntrySize:X}{System.IO.Path.GetExtension(entry.Path)}";
                if (!usedPaths.Add(unique))
                    throw new InvalidDataException($"{name} has a duplicate RPF8 entry path.");
                entry.Path = unique;
            }
            entries.Add(entry);
        }
        Entries = entries;
    }

    internal static bool TryReadEntry(ReadOnlySpan<byte> bytes, long dataStart, long dataEnd, out Rpf8Entry? entry)
    {
        entry = null;
        if ((bytes[7] & 0xFC) != 0 || ((bytes[7] & 1) == 0 && (bytes[23] & 0x80) != 0))
            return false;
        var candidate = new Rpf8Entry(bytes);
        if (candidate.StoredSize != 0 && (candidate.Offset < dataStart || candidate.Offset > dataEnd - candidate.StoredSize))
            return false;
        long overhead = (candidate.IsSigned ? 256 : 0) + (candidate.IsResource ? 16 : 0);
        if (candidate.StoredSize < overhead || (candidate.Compression == 0 && candidate.StoredSize - overhead < candidate.Size))
            return false;
        entry = candidate;
        return true;
    }

    /// <summary>Indexes loose lists of RPF8 archive paths without embedding a game name dictionary.</summary>
    public static Dictionary<(uint, byte), string> IndexNames(IEnumerable<string> names)
    {
        var result = new Dictionary<(uint, byte), string>();
        char[] invalid = ['<', '>', ':', '"', '|', '?', '*'];
        foreach (string value in names)
        {
            string path = value.Trim().Replace('\\', '/');
            if (path.Length == 0 || path[0] == '#' || path.Any(c => char.IsControl(c) || invalid.Contains(c)) ||
                path.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
                continue;
            string ext = System.IO.Path.GetExtension(path);
            int id = ext.Length == 0 ? -1 : Array.FindIndex(baseExtensions, e => ext.AsSpan(1).Equals(e, StringComparison.OrdinalIgnoreCase));
            if (id < 0 && ext.Length > 0)
            {
                int extra = Array.FindIndex(extraExtensions, e => ext.AsSpan(1).Equals(e, StringComparison.OrdinalIgnoreCase));
                if (extra >= 0)
                    id = extra + 64;
            }
            if (id < 0)
                result.TryAdd((GtaHash.Joaat(path), 0xFF), path);
            else
                result.TryAdd((GtaHash.Joaat(path[..^ext.Length]), (byte)id), path);
        }
        return result;
    }

    public Rpf8Archive OpenNested(Rpf8Entry entry)
    {
        if (!entry.IsArchive)
            throw new ArgumentException("The entry is not a nested RPF8 archive.", nameof(entry));
        if (entry.Compression == 0 && !entry.IsEncrypted)
            return new Rpf8Archive(stream, start + entry.Offset, entry.Size, System.IO.Path.GetFileName(entry.Path),
                false, streamLock, keys, oodleLibrary, knownNames);
        return OpenOwned(OpenFile(entry), System.IO.Path.GetFileName(entry.Path), keys, oodleLibrary, knownNames);
    }

    /// <summary>Checks the prefix of a stored, unencrypted binary entry without reading its entire payload.</summary>
    public bool MatchesRawPrefix(Rpf8Entry entry, ReadOnlySpan<byte> prefix) => !entry.IsResource && !entry.IsEncrypted &&
        entry.Compression == 0 && entry.Size >= prefix.Length && Read(entry.Offset, prefix.Length).AsSpan().SequenceEqual(prefix);

    internal byte[] ReadPlainBinaryRange(Rpf8Entry entry, int offset, int count)
    {
        if (entry.IsResource || entry.IsEncrypted || entry.Compression != 0 || offset < 0 || count < 0 || offset > entry.Size - count)
            throw new InvalidDataException("The requested range is outside a stored RPF8 binary entry.");
        return Read(entry.Offset + offset, count);
    }

    /// <summary>Exports binary files decoded and resources as standalone RSC8 files.</summary>
    public byte[] Extract(Rpf8Entry entry)
    {
        if (entry.IsResource)
        {
            // OpenIV preserves the encoded body and signature in exported resources.
            byte[] resource = Read(entry.Offset, EntryCount(entry.StoredSize));
            WriteResourceHeader(resource, entry);
            return resource;
        }

        int size = EntryCount(entry.Size);
        if (size == 0)
            return [];
        long stored = entry.StoredSize - (entry.IsSigned ? 256 : 0);
        int readCount = entry.IsEncrypted || entry.Compression != 0 ? EntryCount(stored) : size;
        byte[] data = Read(entry.Offset, readCount);
        if (entry.IsEncrypted)
            RequireKeys().DecryptFile(data, entry.KeyId, entry.EncryptionConfig);
        return DecodePayload(data, size, entry.Compression, oodleLibrary);
    }

    internal static byte[] DecodePayload(byte[] data, int size, int compression, string? oodleLibrary)
    {
        if (compression == 0)
        {
            if (data.Length < size)
                throw new InvalidDataException("The payload is shorter than its declared size.");
            return data.Length == size ? data : data[..size];
        }
        if (compression == 2)
            return Rpf8Oodle.Decode(oodleLibrary, data, size);
        if (compression != 1)
            throw new InvalidDataException($"Unsupported RPF8 compression {compression}.");

        using var deflate = new DeflateStream(new MemoryStream(data, writable: false), CompressionMode.Decompress);
        var decoded = new byte[size];
        deflate.ReadExactly(decoded);
        if (deflate.ReadByte() != -1)
            throw new InvalidDataException("The payload expands beyond its declared size.");
        return decoded;
    }

    Rpf8Keys RequireKeys() => keys ?? throw new InvalidOperationException($"{Name} needs Red Dead Redemption 2 archive keys.");

    byte[] Read(long offset, int count)
    {
        if (offset < 0 || offset > Length - count)
            throw new InvalidDataException($"Data in {Name} lies outside the RPF8 archive.");
        var data = new byte[count];
        Read(offset, data);
        return data;
    }

    void Read(long offset, Span<byte> data)
    {
        if (offset < 0 || offset > Length - data.Length)
            throw new InvalidDataException($"Data in {Name} lies outside the RPF8 archive.");
        lock (streamLock)
        {
            stream.Position = start + offset;
            stream.ReadExactly(data);
        }
    }

    static int EntryCount(long size) => size <= Array.MaxLength ? (int)size :
        throw new InvalidDataException("This RPF8 entry is too large to read into memory.");

    public void Dispose()
    {
        if (ownsStream)
            stream.Dispose();
    }
}
