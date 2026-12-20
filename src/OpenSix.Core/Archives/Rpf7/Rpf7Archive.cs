using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Compression;
using OpenSix.Core.Crypto;
using OpenSix.Core.Hashing;

namespace OpenSix.Core.Archives.Rpf7;

public enum Rpf7Platform
{
    Pc,
    PlayStation3,
    Xbox360,
    PlayStation4,
}

/// <summary>Read access to a GTA V RPF7 archive, including archives nested inside other archives.</summary>
public sealed class Rpf7Archive : IDisposable
{
    public const uint Magic = 0x52504637;
    public const uint ConsoleMagic = 0x37465052;
    public const int BlockSize = 512;
    const int HeaderSize = 16;
    const int EntrySize = 16;
    const int FileBackedDecodeThreshold = 64 * 1024 * 1024;
    const uint ResourceMagic = 0x37435352; // "RSC7"
    const uint PlayStation3Aes = 0x0FFFFFF8;
    const uint Xbox360Aes = 0x0FFFFFF7;
    const uint PlayStation4Aes = 0x0FFEFFFF;
    const uint XCompressed = 0x80000000;
    const int PlayStation4KeyCount = 101;

    readonly Stream stream;
    readonly long start;
    readonly bool ownsStream;
    readonly object streamLock;
    readonly byte[]? consoleKeys;
    readonly Func<Rpf7Platform, byte[]?>? findConsoleKey;

    public string Name { get; }
    public long Length { get; }
    public Rpf7Encryption Encryption { get; }
    public Rpf7Platform Platform { get; }
    public GtaVKeys? Keys { get; }
    public IReadOnlyList<Rpf7Entry> Entries { get; }
    public Rpf7Directory Root => (Rpf7Directory)Entries[0];

    public static Rpf7Archive Open(string path, GtaVKeys? keys) => Open(path, keys, default);

    /// <summary>Opens an archive with an optional AES-256 key for its big-endian console format.</summary>
    public static Rpf7Archive Open(string path, GtaVKeys? keys, ReadOnlyMemory<byte> consoleAesKey)
    {
        if (consoleAesKey.Length is not (0 or 32))
            throw new ArgumentException("A console RPF7 AES key must contain exactly 32 bytes.", nameof(consoleAesKey));
        byte[]? key = consoleAesKey.IsEmpty ? null : consoleAesKey.ToArray();
        return OpenFile(path, keys, key == null ? null : platform => platform == Rpf7Platform.PlayStation4 ? null : key);
    }

    /// <summary>Uses caller-supplied platform key files for encrypted console RPF7 archives.</summary>
    public static Rpf7Archive OpenWithConsoleKeys(string path, GtaVKeys? keys, string keyDirectory, string? gameEncryptionKeyPath = null) =>
        OpenFile(path, keys, platform => LoadConsoleKeys(keyDirectory, platform, gameEncryptionKeyPath));

    static Rpf7Archive OpenFile(string path, GtaVKeys? keys, Func<Rpf7Platform, byte[]?>? findConsoleKey)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            return new Rpf7Archive(fs, 0, fs.Length, System.IO.Path.GetFileName(path), keys,
                findConsoleKey, ownsStream: true, streamLock: new object());
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    Rpf7Archive(Stream stream, long start, long length, string name, GtaVKeys? keys,
        Func<Rpf7Platform, byte[]?>? findConsoleKey, bool ownsStream, object streamLock)
    {
        this.stream = stream;
        this.start = start;
        this.ownsStream = ownsStream;
        this.streamLock = streamLock;
        Name = name;
        Length = length;
        Keys = keys;

        var (platform, encryption, entries, consoleKey, _) = ReadArchiveToc(stream, start, length, name, keys, findConsoleKey, streamLock, allowConsole: true);
        consoleKeys = consoleKey;
        this.findConsoleKey = consoleKey == null ? findConsoleKey : requested =>
            requested == platform ? consoleKey : findConsoleKey?.Invoke(requested);
        Platform = platform;
        Encryption = encryption;
        Entries = entries;
    }

    /// <summary>Reads a PC table of contents for the archive editor.</summary>
    internal static (Rpf7Encryption Encryption, List<Rpf7Entry> Entries) ReadToc(Stream stream, long start, long length, string name, GtaVKeys? keys, object streamLock)
    {
        var (_, encryption, entries, _, _) = ReadArchiveToc(stream, start, length, name, keys, null, streamLock, allowConsole: false);
        return (encryption, entries);
    }

    /// <summary>Prepares the replacement encryption tag and table for a renamed PC NG archive.</summary>
    internal static byte[]? PrepareRenamedNgToc(Stream stream, long start, long length, string oldName,
        string newName, GtaVKeys? keys, bool preserveNg)
    {
        if (length < HeaderSize)
            return null;
        Span<byte> header = stackalloc byte[HeaderSize];
        stream.Position = start;
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != (uint)Rpf7Encryption.Ng)
            return null;

        var (_, _, _, _, toc) = ReadArchiveToc(stream, start, length, oldName, keys, null, new object(), allowConsole: false);
        if (preserveNg)
            NgCipher.Encrypt(toc, keys!.GetNgKey(newName, (uint)length), keys.NgDecryptTables);
        var replacement = new byte[sizeof(uint) + toc.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(replacement, (uint)(preserveNg ? Rpf7Encryption.Ng : Rpf7Encryption.Open));
        toc.CopyTo(replacement.AsSpan(sizeof(uint)));
        return replacement;
    }

    static (Rpf7Platform Platform, Rpf7Encryption Encryption, List<Rpf7Entry> Entries, byte[]? ConsoleKey, byte[] Table) ReadArchiveToc(
        Stream stream, long start, long length, string name, GtaVKeys? keys,
        Func<Rpf7Platform, byte[]?>? findConsoleKey, object streamLock, bool allowConsole)
    {
        byte[] Read(long offset, int count)
        {
            if (offset + count > length)
                throw new InvalidDataException($"{name} has an invalid table of contents.");
            var buffer = new byte[count];
            lock (streamLock)
            {
                stream.Position = start + offset;
                stream.ReadExactly(buffer);
            }
            return buffer;
        }

        var header = Read(0, HeaderSize);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (!HasMagic(magic))
            throw new InvalidDataException($"{name} is not an RPF7 archive.");
        bool bigEndian = magic == ConsoleMagic;
        uint entryCount = ReadUInt32(header.AsSpan(4), bigEndian);
        uint namesWord = ReadUInt32(header.AsSpan(8), bigEndian);
        uint tag = ReadUInt32(header.AsSpan(12), bigEndian);
        var platform = DetectPlatform(header) ?? (bigEndian
            ? throw new InvalidDataException($"The console RPF7 encryption tag 0x{tag:X8} is not supported.")
            : Rpf7Platform.Pc);
        bool console = platform != Rpf7Platform.Pc;
        if (console && !allowConsole)
            throw new InvalidOperationException($"{name} is a console RPF7 archive and cannot be edited.");
        uint namesLength = namesWord & 0x0FFFFFFF;
        int nameShift = (int)((namesWord >> 28) & 7);
        var encryption = console && tag != (uint)Rpf7Encryption.Open ? Rpf7Encryption.Aes : (Rpf7Encryption)tag;
        long tableLength = (long)entryCount * EntrySize + namesLength;
        long storedTableLength = console ? (tableLength + 15) & ~15L : tableLength;
        if (entryCount == 0 || entryCount >= 0x40000000 || storedTableLength > int.MaxValue || storedTableLength > length - HeaderSize)
            throw new InvalidDataException($"{name} has an invalid table of contents.");

        byte[]? consoleKey = console && encryption == Rpf7Encryption.Aes
            ? RequireConsoleKey(findConsoleKey?.Invoke(platform), name, platform) : null;
        var toc = Read(HeaderSize, (int)storedTableLength);
        switch (encryption)
        {
            case Rpf7Encryption.None:
            case Rpf7Encryption.Open:
                break;
            case Rpf7Encryption.Ng:
                var ngKeys = keys ?? throw new InvalidOperationException($"{name} is encrypted and no GTA V keys are loaded.");
                NgCipher.Decrypt(toc, ngKeys.GetNgKeyByIndex(FindTocKeyIndex(toc, name, length, ngKeys)), ngKeys.NgDecryptTables);
                break;
            case Rpf7Encryption.Aes:
                if (platform == Rpf7Platform.PlayStation4)
                    DecryptPlayStation4Toc(toc, name, (uint)length, consoleKey!);
                else if (consoleKey != null)
                    GtaAes.Decrypt(toc, consoleKey);
                else
                    GtaAes.Decrypt(toc, (keys ?? throw new InvalidOperationException($"{name} is encrypted and no GTA V keys are loaded.")).AesKey);
                break;
            default:
                throw new InvalidDataException($"{name} is not an archive OpenSix can open: its table uses an encryption OpenSix doesn't know (0x{(uint)encryption:X8}).");
        }
        var entries = ParseEntries(toc.AsSpan(0, (int)tableLength), (int)entryCount, nameShift, platform);
        if (entries[0] is not Rpf7Directory)
            throw new InvalidDataException(encryption == Rpf7Encryption.None || encryption == Rpf7Encryption.Open
                ? $"{name} has an invalid table of contents."
                : $"{name} could not be decrypted: the key is unknown, the archive may be for a different game or platform.");
        if (console)
            ValidateConsoleEntries(entries, HeaderSize + storedTableLength, length);
        return (platform, encryption, entries, consoleKey, toc);
    }

    /// <summary>Identifies an RPF7 platform from a complete 16-byte header and its encryption tag.</summary>
    public static Rpf7Platform? DetectPlatform(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize)
            return null;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint tag = ReadUInt32(header[12..], magic == ConsoleMagic);
        return (magic, tag) switch
        {
            (ConsoleMagic, PlayStation3Aes) => Rpf7Platform.PlayStation3,
            (ConsoleMagic, Xbox360Aes) => Rpf7Platform.Xbox360,
            (ConsoleMagic, (uint)Rpf7Encryption.Open) => (ReadUInt32(header[8..], true) & XCompressed) == 0
                ? Rpf7Platform.PlayStation3 : Rpf7Platform.Xbox360,
            (Magic, PlayStation4Aes) => Rpf7Platform.PlayStation4,
            (Magic, (uint)Rpf7Encryption.None or (uint)Rpf7Encryption.Open or (uint)Rpf7Encryption.Aes or (uint)Rpf7Encryption.Ng) => Rpf7Platform.Pc,
            _ => null,
        };
    }

    /// <summary>Recognizes old-generation magic or the little-endian PlayStation 4 tag.</summary>
    public static bool IsConsoleHeader(ReadOnlySpan<byte> header) =>
        (header.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32LittleEndian(header) == ConsoleMagic) ||
        DetectPlatform(header) == Rpf7Platform.PlayStation4;

    static byte[] RequireConsoleKey(byte[]? key, string name, Rpf7Platform platform) => key ?? throw new InvalidOperationException(platform switch
    {
        Rpf7Platform.PlayStation3 => $"{name} requires a GTA V PlayStation 3 AES key.",
        Rpf7Platform.Xbox360 => $"{name} requires a GTA V Xbox 360 AES key.",
        _ => $"{name} requires a GTA V PlayStation 4 AES key table.",
    });

    public static (string Name, int Length) GetConsoleKeyFile(Rpf7Platform platform) => platform switch
    {
        Rpf7Platform.PlayStation3 => ("gtav_ps3_aes_key.dat", GtaVKeys.AesKeyLength),
        Rpf7Platform.Xbox360 => ("gtav_xbox360_aes_key.dat", GtaVKeys.AesKeyLength),
        Rpf7Platform.PlayStation4 => ("gtav_ps4_aes_keys.dat", PlayStation4KeyCount * GtaVKeys.AesKeyLength),
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    static byte[] LoadConsoleKeys(string directory, Rpf7Platform platform, string? gameEncryptionKeyPath)
    {
        var (filename, size) = GetConsoleKeyFile(platform);
        string path = platform != Rpf7Platform.PlayStation4 && File.Exists(gameEncryptionKeyPath)
            ? gameEncryptionKeyPath! : Path.Combine(directory, filename);
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length != size)
                throw new InvalidDataException($"'{path}' must contain exactly {size} bytes.");
            var key = new byte[size];
            input.ReadExactly(key);
            return key;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            string material = platform == Rpf7Platform.PlayStation4 ? "AES key table" : "AES key";
            throw new InvalidOperationException($"Put the supplied console {material} at '{path}' to open this archive.", error);
        }
    }

    static bool IsBigEndian(Rpf7Platform platform) => platform is Rpf7Platform.PlayStation3 or Rpf7Platform.Xbox360;

    static uint ReadUInt32(ReadOnlySpan<byte> input, bool bigEndian) => bigEndian
        ? BinaryPrimitives.ReadUInt32BigEndian(input) : BinaryPrimitives.ReadUInt32LittleEndian(input);

    static void WriteUInt32(Span<byte> destination, uint value, bool bigEndian)
    {
        if (bigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(destination, value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
    }

    static void DecryptPlayStation4Toc(byte[] toc, string name, uint archiveLength, byte[] keys)
    {
        int expected = (int)(unchecked(GtaHash.JoaatUtf16(name) + archiveLength) % PlayStation4KeyCount);
        byte[] key = PlayStation4Key(keys, expected);
        if (!MatchesRoot(key))
        {
            // An archive renamed after creation still has a table encoded with its original key index.
            bool found = false;
            for (int i = 0; i < PlayStation4KeyCount; i++)
            {
                if (i == expected)
                    continue;
                key = PlayStation4Key(keys, i);
                if (MatchesRoot(key))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
                throw new InvalidDataException($"The supplied PlayStation 4 AES key table could not decrypt {name}.");
        }
        GtaAes.Decrypt(toc, key);

        bool MatchesRoot(byte[] candidate)
        {
            Span<byte> first = stackalloc byte[EntrySize];
            toc.AsSpan(0, EntrySize).CopyTo(first);
            GtaAes.Decrypt(first, candidate);
            return BinaryPrimitives.ReadUInt32LittleEndian(first) == 0 &&
                (BinaryPrimitives.ReadUInt32LittleEndian(first[4..]) & 0xFFFFFF00) == Rpf7Directory.Marker;
        }
    }

    static byte[] PlayStation4Key(byte[] table, int index) => table.AsSpan(index * GtaVKeys.AesKeyLength, GtaVKeys.AesKeyLength).ToArray();

    /// <summary>
    /// The NG table key comes from the archive's name and size, so a renamed or resized archive needs another key.
    /// Like OpenIV, when the expected key doesn't give a root entry whose name offset is 0, every key is tried on the
    /// first entry and the first that does is used (the expected one is kept if none does).
    /// </summary>
    static int FindTocKeyIndex(byte[] toc, string name, long length, GtaVKeys keys)
    {
        int expected = GtaVKeys.GetNgKeyIndex(name, (uint)length);
        if (toc.Length < EntrySize)
            return expected;
        var first = new byte[EntrySize];
        bool RootLooksValid(int index)
        {
            toc.AsSpan(0, EntrySize).CopyTo(first);
            NgCipher.Decrypt(first, keys.GetNgKeyByIndex(index), keys.NgDecryptTables);
            return BinaryPrimitives.ReadUInt32LittleEndian(first) == 0;
        }
        if (RootLooksValid(expected))
            return expected;
        for (int i = 0; i < GtaVKeys.NgKeyCount; i++)
            if (RootLooksValid(i))
                return i;
        return expected;
    }

    /// <summary>
    /// Decrypts a table of contents or an encrypted file. AES archives use AES; everything else uses NG, including
    /// encrypted files inside unencrypted ("OPEN") archives written by modding tools.
    /// </summary>
    void DecryptData(Span<byte> data, string name, uint length)
    {
        if (Platform == Rpf7Platform.PlayStation4)
        {
            int index = (int)(((ulong)GtaHash.JoaatUtf16(name) + length) % PlayStation4KeyCount);
            GtaAes.Decrypt(data, PlayStation4Key(consoleKeys!, index));
            return;
        }
        if (Platform != Rpf7Platform.Pc)
        {
            if (Encryption != Rpf7Encryption.Aes)
                throw new NotSupportedException($"'{name}' uses encrypted payload data inside an OPEN console archive.");
            GtaAes.Decrypt(data, RequireConsoleKey(consoleKeys, Name, Platform));
            return;
        }
        var keys = Keys ?? throw new InvalidOperationException($"{Name} contains encrypted data and no GTA V keys are loaded.");
        if (Encryption == Rpf7Encryption.Aes)
            GtaAes.Decrypt(data, keys.AesKey);
        else
            NgCipher.Decrypt(data, keys.GetNgKey(name, length), keys.NgDecryptTables);
    }

    static List<Rpf7Entry> ParseEntries(ReadOnlySpan<byte> toc, int count, int nameShift, Rpf7Platform platform)
    {
        bool console = platform != Rpf7Platform.Pc;
        bool bigEndian = IsBigEndian(platform);
        var namesBlock = toc[(count * EntrySize)..];
        var entries = new List<Rpf7Entry>(count);
        for (int i = 0; i < count; i++)
        {
            var e = toc.Slice(i * EntrySize, EntrySize);
            // Old-generation archives byte-swap the packed 64-bit field as one value.
            ulong v = bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(e) : BinaryPrimitives.ReadUInt64LittleEndian(e);
            uint w0 = (uint)v;
            uint w1 = (uint)(v >> 32);
            uint w2 = ReadUInt32(e[8..], bigEndian);
            uint w3 = ReadUInt32(e[12..], bigEndian);

            Rpf7Entry entry;
            if (console ? (w1 & 0xFFFFFF00) == Rpf7Directory.Marker : w1 == Rpf7Directory.Marker)
            {
                entry = new Rpf7Directory { NameOffset = w0, FirstChildIndex = w2, ChildCount = w3 };
            }
            else
            {
                uint nameOffset = (uint)(v & 0xFFFF);
                uint storedSize = (uint)((v >> 16) & 0xFFFFFF);
                uint blockOffset = (uint)((v >> 40) & 0x7FFFFF);
                entry = (w1 & 0x80000000) == 0
                    ? new Rpf7BinaryFile { NameOffset = nameOffset, StoredSize = storedSize, BlockOffset = blockOffset, UncompressedSize = w2, IsEncrypted = console ? w3 != 0 : w3 == 1 }
                    : new Rpf7ResourceFile { NameOffset = nameOffset, StoredSize = storedSize, BlockOffset = blockOffset, SystemFlags = w2, GraphicsFlags = w3 };
            }
            entry.Index = i;
            entry.Name = ReadName(namesBlock, (uint)((entry.NameOffset & 0xFFFF) << nameShift));
            entries.Add(entry);
        }

        foreach (var dir in entries.OfType<Rpf7Directory>())
        {
            long end = (long)dir.FirstChildIndex + dir.ChildCount;
            if (end > count)
                throw new InvalidDataException("Directory entry points outside the entry table.");
            for (int i = (int)dir.FirstChildIndex; i < end; i++)
            {
                entries[i].Parent = dir;
                dir.Children.Add(entries[i]);
            }
        }
        return entries;
    }

    static void ValidateConsoleEntries(List<Rpf7Entry> entries, long tableEnd, long length)
    {
        var root = (Rpf7Directory)entries[0];
        if (root.Parent != null || root.NameOffset != 0)
            throw new InvalidDataException("The console RPF7 table has an invalid root entry.");
        var visit = new Stack<Rpf7Directory>();
        visit.Push(root);
        int count = 1;
        while (visit.TryPop(out var folder))
        {
            foreach (var entry in folder.Children)
            {
                if (!ReferenceEquals(entry.Parent, folder) || string.IsNullOrEmpty(entry.Name))
                    throw new InvalidDataException("The console RPF7 table has an invalid child entry.");
                count++;
                if (entry is Rpf7Directory child)
                    visit.Push(child);
                if (entry is Rpf7File file)
                {
                    long size = file switch
                    {
                        Rpf7ResourceFile { StoredSize: Rpf7ResourceFile.LargeSizeMarker } => HeaderSize,
                        Rpf7BinaryFile { IsCompressed: false } binary => binary.UncompressedSize,
                        _ => file.StoredSize,
                    };
                    if (file.DataOffset < tableEnd || file.DataOffset + size > length)
                        throw new InvalidDataException($"'{file.Name}' points outside the console RPF7 data area.");
                }
            }
        }
        if (count != entries.Count)
            throw new InvalidDataException("The console RPF7 table contains unreachable entries.");
    }

    // Names are stored in the Windows ANSI code page (ASCII in every retail archive).
    static readonly Encoding NameEncoding = Packages.OivPackage.AnsiEncoding;

    static string ReadName(ReadOnlySpan<byte> namesBlock, uint offset)
    {
        if (offset >= namesBlock.Length)
            return "";
        var rest = namesBlock[(int)offset..];
        int end = rest.IndexOf((byte)0);
        return NameEncoding.GetString(end < 0 ? rest : rest[..end]);
    }

    /// <summary>Finds an entry by its path inside this archive (case-insensitive, / or \ separators).</summary>
    public Rpf7Entry? Find(string path)
    {
        Rpf7Entry current = Root;
        foreach (var part in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is not Rpf7Directory dir)
                return null;
            var next = dir.Children.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (next == null)
                return null;
            current = next;
        }
        return current;
    }

    /// <summary>Size of a file's data as stored in the archive.</summary>
    public long GetStoredLength(Rpf7File file) => file switch
    {
        Rpf7BinaryFile b => b.IsCompressed ? b.StoredSize : b.UncompressedSize,
        Rpf7ResourceFile r when r.StoredSize == Rpf7ResourceFile.LargeSizeMarker => ReadLargeResourceSize(r),
        _ => file.StoredSize,
    };

    uint ReadLargeResourceSize(Rpf7ResourceFile file)
    {
        var b = ReadAt(file.DataOffset, 16);
        return b[7] | (uint)b[14] << 8 | (uint)b[5] << 16 | (uint)b[2] << 24;
    }

    /// <summary>A file's bytes exactly as stored in the archive.</summary>
    public byte[] ReadStored(Rpf7File file) => ReadAt(file.DataOffset, checked((int)GetStoredLength(file)));

    /// <summary>A binary file's contents, decrypted and decompressed.</summary>
    public byte[] ReadBinary(Rpf7BinaryFile file)
    {
        var data = ReadStored(file);
        if (file.IsEncrypted)
            DecryptData(data, file.Name, file.UncompressedSize);
        if (!file.IsCompressed)
            return data;
        if (Platform == Rpf7Platform.Xbox360)
            return XMemLzx.Inflate(data, file.UncompressedSize);

        var output = new byte[file.UncompressedSize];
        using var deflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        deflate.ReadExactly(output);
        if (Platform != Rpf7Platform.Pc && deflate.ReadByte() != -1)
            throw new InvalidDataException($"'{file.Name}' expands beyond its console RPF7 size.");
        return output;
    }

    internal byte[] ReadPlainBinaryRange(Rpf7BinaryFile file, int offset, int count)
    {
        if (file.IsCompressed || file.IsEncrypted || offset < 0 || count < 0 || (long)offset + count > file.UncompressedSize)
            throw new InvalidDataException($"Invalid stored data range for '{file.Name}'.");
        return ReadAt((long)file.DataOffset + offset, count);
    }

    /// <summary>
    /// A resource as a standalone RSC7 file: a 16-byte header followed by the compressed payload. The first 16 bytes
    /// stored in the archive are not a usable header, so a fresh one is built from the entry.
    /// </summary>
    public byte[] ReadResource(Rpf7ResourceFile file)
    {
        var stored = ReadStored(file);
        if (stored.Length < HeaderSize)
            throw new InvalidDataException($"'{file.Name}' is shorter than an RSC7 header.");
        if (Platform == Rpf7Platform.Pc && file.IsEncrypted)
            DecryptData(stored.AsSpan(16), file.Name, (uint)stored.Length);
        WriteResourceHeader(stored, file);
        return stored;
    }

    void WriteResourceHeader(Span<byte> header, Rpf7ResourceFile file)
    {
        bool bigEndian = IsBigEndian(Platform);
        WriteUInt32(header, ResourceMagic, bigEndian);
        WriteUInt32(header[4..], (uint)file.Version, bigEndian);
        WriteUInt32(header[8..], file.SystemFlags, bigEndian);
        WriteUInt32(header[12..], file.GraphicsFlags, bigEndian);
    }

    /// <summary>The file as it would be saved to disk by an Extract command.</summary>
    public byte[] Extract(Rpf7File file) => file switch
    {
        Rpf7BinaryFile b => ReadBinary(b),
        Rpf7ResourceFile r => ReadResource(r),
        _ => throw new ArgumentException("Unknown entry type.", nameof(file)),
    };

    /// <summary>Opens the file as extracted to disk. Keep this archive open while consuming the stream.</summary>
    public Stream OpenFile(Rpf7File file) => OpenFile(file, null);

    internal Stream OpenFile(Rpf7File file, Action? closeArchive)
    {
        if (file is Rpf7BinaryFile { IsCompressed: false, IsEncrypted: false } binary)
        {
            CheckReadRange(file.DataOffset, binary.UncompressedSize);
            return new ArchiveEntryStream(ReadAt, file.DataOffset, binary.UncompressedSize, [], closeArchive);
        }
        if (file is Rpf7ResourceFile resource && (Platform != Rpf7Platform.Pc || !resource.IsEncrypted))
        {
            long storedLength = GetStoredLength(resource);
            if (storedLength < HeaderSize)
                throw new InvalidDataException($"'{file.Name}' is shorter than an RSC7 header.");
            CheckReadRange(file.DataOffset, storedLength);
            var header = new byte[HeaderSize];
            WriteResourceHeader(header, resource);
            return new ArchiveEntryStream(ReadAt, file.DataOffset, storedLength, header, closeArchive);
        }
        if (file is Rpf7BinaryFile { IsCompressed: true, UncompressedSize: >= FileBackedDecodeThreshold } compressed &&
            Platform != Rpf7Platform.Xbox360)
            return OpenFileBackedDeflate(compressed, closeArchive);

        byte[] bytes = Extract(file);
        closeArchive?.Invoke();
        return new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
    }

    Stream OpenFileBackedDeflate(Rpf7BinaryFile file, Action? closeArchive)
    {
        using var encoded = OpenDeflateSource(file);
        using var deflate = new DeflateStream(encoded, CompressionMode.Decompress);
        var output = new FileStream(Path.Combine(Path.GetTempPath(), $"opensix-rpf7-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        try
        {
            var buffer = new byte[64 * 1024];
            for (long remaining = file.UncompressedSize; remaining > 0;)
            {
                var slice = buffer.AsSpan(0, (int)Math.Min(remaining, buffer.Length));
                deflate.ReadExactly(slice);
                output.Write(slice);
                remaining -= slice.Length;
            }
            if (Platform != Rpf7Platform.Pc && deflate.ReadByte() != -1)
                throw new InvalidDataException($"'{file.Name}' expands beyond its console RPF7 size.");
            closeArchive?.Invoke();
            return new ArchiveEntryStream((offset, destination) =>
            {
                output.Position = offset;
                output.ReadExactly(destination);
            }, 0, file.UncompressedSize, [], output.Dispose);
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    Stream OpenDeflateSource(Rpf7BinaryFile file)
    {
        if (!file.IsEncrypted)
            return new ArchiveEntryStream(ReadAt, file.DataOffset, file.StoredSize, [], null);
        byte[] bytes = ReadStored(file);
        DecryptData(bytes, file.Name, file.UncompressedSize);
        return new MemoryStream(bytes, writable: false);
    }

    public static bool IsArchiveName(string name) => name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks magic read as a little-endian integer, regardless of archive byte order.</summary>
    public static bool HasMagic(uint magic) => magic is Magic or ConsoleMagic;

    /// <summary>Opens an archive stored inside this one.</summary>
    public Rpf7Archive OpenNested(Rpf7BinaryFile file)
    {
        if (file.IsCompressed || file.IsEncrypted)
            throw new InvalidDataException($"{file.Path} is not stored as a plain nested archive.");
        if (Platform != Rpf7Platform.Pc && file.DataOffset + file.UncompressedSize > Length)
            throw new InvalidDataException($"'{file.Name}' extends beyond its parent archive.");
        return new Rpf7Archive(stream, start + file.DataOffset, file.UncompressedSize, file.Name, Keys, findConsoleKey, ownsStream: false, streamLock);
    }

    byte[] ReadAt(long offset, int count)
    {
        CheckReadRange(offset, count);
        var buffer = new byte[count];
        ReadAt(offset, buffer);
        return buffer;
    }

    void ReadAt(long offset, Span<byte> buffer)
    {
        CheckReadRange(offset, buffer.Length);
        lock (streamLock)
        {
            stream.Position = start + offset;
            stream.ReadExactly(buffer);
        }
    }

    void CheckReadRange(long offset, long count)
    {
        if (offset < 0 || count < 0 || offset > Length - count)
            throw new InvalidDataException($"Read outside {Name} (offset {offset}, length {count}).");
    }

    public void Dispose()
    {
        if (ownsStream)
            stream.Dispose();
    }
}
