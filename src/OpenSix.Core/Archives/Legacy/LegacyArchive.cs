using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace OpenSix.Core.Archives.Legacy;

public enum LegacyArchiveFormat
{
    Img3,
    Rpf2,
    Rpf3,
    Rpf4,
}

public sealed class LegacyArchiveEntry
{
    internal LegacyArchiveEntry(LegacyArchive owner, string path) => (Owner, Path) = (owner, path);

    internal LegacyArchive Owner { get; }
    public string Path { get; }
    public bool IsDirectory { get; internal init; }
    public bool IsResource { get; internal init; }
    public bool IsEncrypted { get; internal init; }
    public bool IsCompressed { get; internal init; }
    public bool IsArchive => !IsDirectory && !IsResource && LegacyArchive.IsArchiveName(Path);
    public long Offset { get; internal init; }
    public long Size { get; internal init; }
    public long StoredSize { get; internal init; }
    public uint? Hash { get; internal init; }
    public uint ResourceVersion { get; internal init; }
    public uint ResourceFlags { get; internal init; }
    internal byte[]? TableRow { get; init; }
}

/// <summary>Read-only access to the GTA IV, EFLC, and Max Payne 3 PC archives.</summary>
public sealed partial class LegacyArchive : IDisposable
{
    public const uint Img3Magic = 0xA94E2A52;
    public const uint Rpf2Magic = 0x32465052;
    public const uint Rpf3Magic = 0x33465052;
    public const uint Rpf4Magic = 0x34465052;

    readonly Stream stream;
    readonly long start;
    readonly bool ownsStream;
    readonly object streamLock;
    readonly byte[]? key;
    readonly IReadOnlyDictionary<uint, string>? names;

    public LegacyArchiveFormat Format { get; }
    public string Name { get; }
    public long Length { get; }
    public bool IsEncrypted { get; }
    public IReadOnlyList<LegacyArchiveEntry> Entries { get; }
    internal byte[] RootTableRow { get; private set; } = [];

    internal byte[] ReadStoredHeader() => Read(0, Format == LegacyArchiveFormat.Img3 || Format == LegacyArchiveFormat.Rpf4 ? 20 : 24);

    public static bool IsArchiveName(string name) =>
        name.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".img", StringComparison.OrdinalIgnoreCase);

    public static bool HasMagic(uint littleEndianMagic) => littleEndianMagic is Img3Magic or Rpf2Magic or Rpf3Magic or Rpf4Magic;

    public static LegacyArchive Open(string path, byte[]? key = null, IReadOnlyDictionary<uint, string>? names = null)
    {
        if (key != null && key.Length != 32)
            throw new ArgumentException("The legacy archive key must be 32 bytes.", nameof(key));
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return OpenOwned(stream, Path.GetFileName(path), key?.ToArray(), names);
    }

    internal static LegacyArchive OpenBorrowed(Stream stream, string name, byte[]? key, IReadOnlyDictionary<uint, string>? names) =>
        new(stream, 0, stream.Length, name, false, new object(), key, names);

    static LegacyArchive OpenOwned(Stream stream, string name, byte[]? key, IReadOnlyDictionary<uint, string>? names)
    {
        try
        {
            return new LegacyArchive(stream, 0, stream.Length, name, true, new object(), key, names);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    LegacyArchive(Stream stream, long start, long length, string name, bool ownsStream, object streamLock,
        byte[]? key, IReadOnlyDictionary<uint, string>? names)
    {
        this.stream = stream;
        this.start = start;
        this.ownsStream = ownsStream;
        this.streamLock = streamLock;
        this.key = key;
        this.names = names;
        Name = name;
        Length = length;

        uint magic = Word(Read(0, 4), 0);
        Format = magic switch
        {
            Img3Magic => LegacyArchiveFormat.Img3,
            Rpf2Magic => LegacyArchiveFormat.Rpf2,
            Rpf3Magic => LegacyArchiveFormat.Rpf3,
            Rpf4Magic => LegacyArchiveFormat.Rpf4,
            _ when name.EndsWith(".img", StringComparison.OrdinalIgnoreCase) => LegacyArchiveFormat.Img3,
            _ => throw new InvalidDataException($"{name} is not a supported legacy archive."),
        };
        (IsEncrypted, Entries) = Format == LegacyArchiveFormat.Img3 ? ReadImg() : ReadRpf();
    }

    public LegacyArchive OpenNested(LegacyArchiveEntry entry)
    {
        RequireFile(entry);
        if (!entry.IsArchive)
            throw new ArgumentException("The selected file is not a nested legacy archive.", nameof(entry));
        string name = Path.GetFileName(entry.Path);
        if (!entry.IsCompressed && !entry.IsEncrypted)
            return new LegacyArchive(stream, start + entry.Offset, entry.StoredSize, name, false, streamLock, key, names);
        return OpenOwned(new MemoryStream(Extract(entry), writable: false), name, key, names);
    }

    /// <summary>Returns ordinary file contents or the complete standalone resource bytes.</summary>
    public byte[] Extract(LegacyArchiveEntry entry)
    {
        RequireFile(entry);
        byte[] bytes = Read(entry.Offset, ArraySize(entry.StoredSize));
        if (entry.IsEncrypted)
            Decrypt(bytes);
        return entry.IsCompressed && !entry.IsResource ? Inflate(bytes, ArraySize(entry.Size)) : bytes;
    }

    internal byte[] ReadPlainBinaryRange(LegacyArchiveEntry entry, long offset, int count)
    {
        RequireFile(entry);
        if (entry.IsResource || entry.IsCompressed || entry.IsEncrypted || count < 0 ||
            offset < 0 || offset > entry.StoredSize - count)
            throw new InvalidDataException("The requested range lies outside the uncompressed archive file.");
        return Read(entry.Offset + offset, count);
    }

    internal void CopyStoredTo(LegacyArchiveEntry entry, Stream output)
    {
        RequireFile(entry);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            lock (streamLock)
            {
                stream.Position = start + entry.Offset;
                for (long remaining = entry.StoredSize; remaining > 0;)
                {
                    int length = (int)Math.Min(buffer.Length, remaining);
                    stream.ReadExactly(buffer.AsSpan(0, length));
                    output.Write(buffer, 0, length);
                    remaining -= length;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    void RequireFile(LegacyArchiveEntry entry)
    {
        if (!ReferenceEquals(entry.Owner, this) || entry.IsDirectory)
            throw new ArgumentException("The selected entry is not a file in this archive.", nameof(entry));
    }

    byte[] Read(long offset, int count)
    {
        if (offset < 0 || offset > Length - count)
            throw new InvalidDataException($"Data in {Name} lies outside the legacy archive.");
        var bytes = new byte[count];
        lock (streamLock)
        {
            stream.Position = start + offset;
            stream.ReadExactly(bytes);
        }
        return bytes;
    }

    static int ArraySize(long size) => size >= 0 && size <= Array.MaxLength ? (int)size :
        throw new InvalidDataException("The selected archive data is too large to load into memory.");

    static byte[] Inflate(byte[] bytes, int size)
    {
        using var input = new DeflateStream(new MemoryStream(bytes, writable: false), CompressionMode.Decompress);
        var output = new byte[size];
        input.ReadExactly(output);
        if (input.ReadByte() != -1)
            throw new InvalidDataException("A legacy archive entry exceeds its declared uncompressed size.");
        return output;
    }

    void Decrypt(Span<byte> bytes)
    {
        if (key == null)
            throw new InvalidOperationException($"{Name} needs a key from the game executable.");
        Span<byte> blocks = bytes[..(bytes.Length & ~15)];
        if (blocks.Length == 0)
            return;
        using var aes = Aes.Create();
        aes.Key = key;
        for (int i = 0; i < 16; i++)
            aes.DecryptEcb(blocks, blocks, PaddingMode.None);
    }

    static uint Word(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

    public void Dispose()
    {
        if (ownsStream)
            stream.Dispose();
    }
}
