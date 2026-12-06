using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using OpenSix.Core.Archives.Rpf8;

namespace OpenSix.Core.Resources;

/// <summary>Decoded PC RSC8 resource data, addressed with 64-bit RAGE pointers.</summary>
public sealed class Rsc8Resource
{
    public const uint Magic = 0x38435352;
    public const ulong VirtualBase = 0x50000000;
    const ulong PhysicalBase = 0x60000000;
    readonly byte[] data;

    public byte Version { get; }
    public int VirtualSize { get; }
    public int PhysicalSize => data.Length - VirtualSize;
    public ReadOnlyMemory<byte> Virtual => data.AsMemory(0, VirtualSize);
    public ReadOnlyMemory<byte> Physical => data.AsMemory(VirtualSize);

    public static bool HasSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Magic;

    Rsc8Resource(byte version, int virtualSize, byte[] data)
    {
        this.data = data;
        Version = version;
        VirtualSize = virtualSize;
    }

    public static Rsc8Resource Load(ReadOnlySpan<byte> file, Rpf8Keys? keys = null, string? oodleLibrary = null)
    {
        var header = ReadHeader(file);
        if (header.TotalSize > Array.MaxLength)
            throw new InvalidDataException("The RSC8 resource is too large to decode into memory.");

        long bodySize = header.BodySize(file.Length);
        byte[] body = file.Slice(HeaderSize, (int)bodySize).ToArray();
        if (header.KeyTag >= 0)
        {
            if (keys == null)
                throw new InvalidOperationException("This resource needs Red Dead Redemption 2 archive keys.");
            keys.DecryptFile(body, (byte)header.KeyTag, header.EncryptionConfig,
                header.Compression == 0 ? (int)header.TotalSize : 0x80000, HeaderSize);
        }

        return new Rsc8Resource(header.Version, (int)header.VirtualSize,
            Rpf8Archive.DecodePayload(body, (int)header.TotalSize, header.Compression, oodleLibrary));
    }

    /// <summary>Copies decoded RSC8 segments to their destinations, optionally also writing their concatenation.</summary>
    public static void CopySegments(Stream file, Stream virtualOutput, Stream physicalOutput, Stream? combinedOutput = null,
        Rpf8Keys? keys = null, string? oodleLibrary = null)
    {
        Span<byte> fileHeader = stackalloc byte[HeaderSize];
        file.ReadExactly(fileHeader);
        var header = ReadHeader(fileHeader);
        long bodySize = header.BodySize(file.Length - file.Position + HeaderSize);
        using var stored = Rpf8Keys.OpenPayload(file, bodySize, keys, header.KeyTag, header.EncryptionConfig,
            header.Compression == 0 ? header.TotalSize : 0x80000, HeaderSize);
        var buffer = new byte[64 * 1024];
        if (header.Compression == 2 && (bodySize >= Rpf8Archive.FileBackedDecodeThreshold ||
            header.TotalSize >= Rpf8Archive.FileBackedDecodeThreshold))
        {
            if (combinedOutput is FileStream { CanRead: true, CanWrite: true, Length: 0, Position: 0 } combined)
            {
                Rpf8Oodle.DecodeToFile(oodleLibrary, stored, header.TotalSize, combined);
                CopySegment(combined, virtualOutput, null, header.VirtualSize, buffer);
                CopySegment(combined, physicalOutput, null, header.PhysicalSize, buffer);
            }
            else
            {
                using var decoded = Rpf8Oodle.OpenDecodedFile(oodleLibrary, stored, header.TotalSize);
                CopySegment(decoded, virtualOutput, combinedOutput, header.VirtualSize, buffer);
                CopySegment(decoded, physicalOutput, combinedOutput, header.PhysicalSize, buffer);
            }
            return;
        }

        using var payload = header.Compression switch
        {
            0 => stored,
            1 => new DeflateStream(stored, CompressionMode.Decompress, leaveOpen: true),
            2 => new MemoryStream(ReadOodlePayload(stored, header.TotalSize, oodleLibrary), writable: false),
            _ => throw new InvalidDataException($"Unsupported RPF8 compression {header.Compression}."),
        };
        CopySegment(payload, virtualOutput, combinedOutput, header.VirtualSize, buffer);
        CopySegment(payload, physicalOutput, combinedOutput, header.PhysicalSize, buffer);
        if (header.Compression == 1 && payload.ReadByte() != -1)
            throw new InvalidDataException("The RSC8 payload expands beyond its declared size.");
    }

    static void CopySegment(Stream source, Stream destination, Stream? combined, long length, byte[] buffer)
    {
        while (length > 0)
        {
            var chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, length));
            source.ReadExactly(chunk);
            destination.Write(chunk);
            combined?.Write(chunk);
            length -= chunk.Length;
        }
    }

    static byte[] ReadOodlePayload(Stream stored, long totalSize, string? library)
    {
        if (totalSize > Array.MaxLength || stored.Length > Array.MaxLength)
            throw new InvalidDataException("The Oodle RSC8 resource is too large to decode into memory.");

        var body = new byte[(int)stored.Length];
        stored.ReadExactly(body);
        return Rpf8Archive.DecodePayload(body, (int)totalSize, 2, library);
    }

    const int HeaderSize = 16;

    static ResourceHeader ReadHeader(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize || !HasSignature(file))
            throw new InvalidDataException("Not an RSC8 resource.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(file[4..]);
        long virtualSize = BinaryPrimitives.ReadUInt32LittleEndian(file[8..]) & 0xFFFFFFF0;
        long physicalSize = BinaryPrimitives.ReadUInt32LittleEndian(file[12..]) & 0xFFFFFFF0;
        return new ResourceHeader(flags, virtualSize, physicalSize);
    }

    readonly record struct ResourceHeader(uint Flags, long VirtualSize, long PhysicalSize)
    {
        internal byte Version => (byte)Flags;
        internal int Compression => ((int)(Flags >> 8 & 31) + 1) & 31;
        internal int KeyTag => (byte)(Flags >> 16) - 1;
        internal byte EncryptionConfig => (byte)(Flags >> 24);
        internal long TotalSize => VirtualSize + PhysicalSize;

        internal long BodySize(long fileSize)
        {
            long size = fileSize - HeaderSize - ((Flags & (1 << 15)) != 0 ? 256 : 0);
            if (size < 0 || (Compression == 0 && size < TotalSize))
                throw new InvalidDataException("The RSC8 payload is truncated.");
            return size;
        }
    }

    public ReadOnlySpan<byte> Resolve(ulong pointer, int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        ReadOnlySpan<byte> bytes = ResolveToEnd(pointer);
        if (length > bytes.Length)
            throw new InvalidDataException($"RSC8 pointer 0x{pointer:X} reads past its segment.");
        return bytes[..length];
    }

    public string ReadString(ulong pointer)
    {
        ReadOnlySpan<byte> text = ResolveToEnd(pointer);
        int end = text.IndexOf((byte)0);
        if (end < 0)
            throw new InvalidDataException($"RSC8 string at 0x{pointer:X} has no terminator.");
        return Encoding.UTF8.GetString(text[..end]);
    }

    internal ReadOnlySpan<byte> ResolveToEnd(ulong pointer)
    {
        if (pointer >= VirtualBase && pointer < PhysicalBase && pointer - VirtualBase <= (ulong)VirtualSize)
        {
            int offset = (int)(pointer - VirtualBase);
            return data.AsSpan(offset, VirtualSize - offset);
        }
        if (pointer >= PhysicalBase && pointer - PhysicalBase <= (ulong)PhysicalSize)
            return data.AsSpan(VirtualSize + (int)(pointer - PhysicalBase));
        throw new InvalidDataException($"RSC8 pointer 0x{pointer:X} refers outside its segment.");
    }
}
