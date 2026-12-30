using System.Buffers.Binary;

namespace OpenSix.Core.Archives.Rpf9;

/// <summary>The plain 64-byte header at the start of every RPF9 archive, top-level or nested.</summary>
/// <param name="ColumnCount">How many columns the table describes, <paramref name="TrailerColumnCount"/> of them kept in the trailer.</param>
public sealed record Rpf9Header(
    uint PayloadStart,
    uint Split,
    uint TrailerSize,
    ulong ArchiveId,
    uint GenerationWord,
    uint GenerationConstant,
    ushort ColumnCount,
    ushort TrailerColumnCount,
    uint EntryCount,
    uint KeyId,
    uint Flags,
    uint Alignment)
{
    public const uint Magic = 0x52504639;
    public const int Size = 0x40;

    public uint Generation => GenerationWord >> 16;

    /// <summary>8 plus the low byte of the flags (9 or 10 in the shipped archives).</summary>
    public int EntryStride => 8 + (int)(Flags & 0xFF);

    public static bool HasMagic(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Magic;

    public static Rpf9Header Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size)
            throw new InvalidDataException("The RPF9 header is truncated.");
        if (!HasMagic(data))
            throw new InvalidDataException("This is not an RPF9 archive.");
        return new Rpf9Header(U32(data, 0x04), U32(data, 0x08), U32(data, 0x0C), BinaryPrimitives.ReadUInt64LittleEndian(data[0x10..]),
            U32(data, 0x18), U32(data, 0x1C), BinaryPrimitives.ReadUInt16LittleEndian(data[0x20..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[0x22..]), U32(data, 0x24), U32(data, 0x28), U32(data, 0x2C), U32(data, 0x30));
    }

    static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
