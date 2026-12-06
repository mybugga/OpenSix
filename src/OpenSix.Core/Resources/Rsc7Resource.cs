using System.Buffers.Binary;
using System.Text;

namespace OpenSix.Core.Resources;

/// <summary>
/// A decompressed RSC7 resource (GTA V). The payload is a "virtual" (system memory) segment followed by a
/// "physical" (graphics memory) segment; pointers inside it are 0x5xxxxxxx (virtual) or 0x6xxxxxxx (physical).
/// </summary>
public sealed class Rsc7Resource
{
    public const uint Magic = 0x37435352; // "RSC7"
    const int LegacyTextureDictionaryVersion = 13;
    const int LegacyCollisionDictionaryVersion = 40;
    const ulong VirtualBase = 0x50000000;
    const ulong PhysicalBase = 0x60000000;

    public int Version { get; }
    public uint SystemFlags { get; }
    public uint GraphicsFlags { get; }
    public byte[] Virtual { get; }
    public byte[] Physical { get; }

    Rsc7Resource(int version, uint systemFlags, uint graphicsFlags, byte[] virtualData, byte[] physicalData)
    {
        Version = version;
        SystemFlags = systemFlags;
        GraphicsFlags = graphicsFlags;
        Virtual = virtualData;
        Physical = physicalData;
    }

    /// <summary>Size of a segment from its page flags.</summary>
    public static int GetSegmentSize(uint flags)
    {
        // Page counts per size class, from the largest (base << 8) down to base << 0.
        long total =
            ((flags >> 4) & 0x1) * 256L +
            ((flags >> 5) & 0x3) * 128L +
            ((flags >> 7) & 0xF) * 64L +
            ((flags >> 11) & 0x3F) * 32L +
            ((flags >> 17) & 0x7F) * 16L +
            ((flags >> 24) & 0x1) * 8L +
            ((flags >> 25) & 0x1) * 4L +
            ((flags >> 26) & 0x1) * 2L +
            ((flags >> 27) & 0x1) * 1L;
        long baseSize = 0x200L << (int)(flags & 0xF);
        return checked((int)(total * baseSize));
    }

    /// <summary>Parses a standalone RSC7 file (header + raw DEFLATE payload).</summary>
    public static Rsc7Resource Load(byte[] file) => Load(file, bigEndian: false);

    /// <summary>Parses a PlayStation 3 RSC7 resource with a big-endian header and raw DEFLATE payload.</summary>
    public static Rsc7Resource LoadBigEndian(byte[] file) => Load(file, bigEndian: true);

    /// <summary>Parses an Xbox 360 RSC7 resource with a big-endian header and XMem/LZX payload.</summary>
    public static Rsc7Resource LoadXbox360(byte[] file) => Load(file, bigEndian: true, xmem: true);

    static Rsc7Resource Load(byte[] file, bool bigEndian, bool xmem = false)
    {
        uint ReadWord(int offset) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset)) :
            BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));

        if (file.Length < 16 || ReadWord(0) != Magic)
            throw new InvalidDataException("Not an RSC7 resource.");
        int version = (int)ReadWord(4);
        uint systemFlags = ReadWord(8);
        uint graphicsFlags = ReadWord(12);
        int virtualSize = GetSegmentSize(systemFlags);
        int physicalSize = GetSegmentSize(graphicsFlags);
        if (bigEndian && (long)virtualSize + physicalSize > 512 * 1024 * 1024)
            throw new InvalidDataException("The console RSC7 segments exceed the supported size.");

        int size = checked(virtualSize + physicalSize);
        var data = xmem
            ? Compression.XMemLzx.Inflate(file.AsSpan(16), (uint)size)
            : Compression.Inflater.InflateResource(file, 16, size,
                allowLegacyPrefix: !bigEndian && version is LegacyTextureDictionaryVersion or LegacyCollisionDictionaryVersion);
        return new Rsc7Resource(version, systemFlags, graphicsFlags, data[..virtualSize], data[virtualSize..]);
    }

    /// <summary>Resolves a resource pointer to its segment and offset.</summary>
    public ReadOnlySpan<byte> Resolve(ulong pointer, int length)
    {
        var (segment, offset) = Locate(pointer);
        if (length < 0 || length > segment.Length - offset)
            throw new InvalidDataException($"Pointer 0x{pointer:X} reads past the end of its segment.");
        return segment.AsSpan(offset, length);
    }

    public ReadOnlySpan<byte> ResolveToEnd(ulong pointer)
    {
        var (segment, offset) = Locate(pointer);
        return segment.AsSpan(offset);
    }

    (byte[] Segment, int Offset) Locate(ulong pointer)
    {
        if (pointer >= VirtualBase && pointer < PhysicalBase && pointer - VirtualBase < (ulong)Virtual.Length)
            return (Virtual, (int)(pointer - VirtualBase));
        // Physical data bigger than 256 MB (some Enhanced menu textures) carries on past 0x6FFFFFFF.
        if (pointer >= PhysicalBase && pointer - PhysicalBase < (ulong)Physical.Length)
            return (Physical, (int)(pointer - PhysicalBase));
        throw new InvalidDataException($"Invalid resource pointer 0x{pointer:X}.");
    }

    public string ReadString(ulong pointer)
    {
        var rest = ResolveToEnd(pointer);
        int end = rest.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]);
    }
}
