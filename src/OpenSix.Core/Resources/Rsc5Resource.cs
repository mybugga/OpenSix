using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenSix.Core.Resources;

/// <summary>System and graphics segments of a PC RSC5 resource from GTA IV, EFLC or Max Payne 3.</summary>
public static class Rsc5Resource
{
    public const uint Magic = 0x05435352;
    const int HeaderSize = 12;
    const uint CompressedFlag = 1U << 30;

    public static (ReadOnlyMemory<byte> Virtual, ReadOnlyMemory<byte> Physical) ReadSegments(byte[] file)
    {
        if (file.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(file) != Magic)
            throw new InvalidDataException("Not an RSC5 resource.");

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8));
        long virtualSize = (flags & 0x7FFL) << ((int)(flags >> 11 & 15) + 8);
        long physicalSize = (flags >> 15 & 0x7FFL) << ((int)(flags >> 26 & 15) + 8);
        long total = virtualSize + physicalSize;
        if (total > Array.MaxLength)
            throw new InvalidDataException("The RSC5 resource is too large to decode into memory.");

        var segments = file.AsMemory(HeaderSize);
        if ((flags & CompressedFlag) != 0)
        {
            var decoded = new byte[(int)total];
            using var input = new MemoryStream(file, HeaderSize, segments.Length, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            zlib.ReadExactly(decoded);
            if (zlib.ReadByte() != -1)
                throw new InvalidDataException("The RSC5 payload expands beyond its declared segments.");
            segments = decoded;
        }
        else if (segments.Length < total)
        {
            throw new InvalidDataException("The RSC5 payload is shorter than its declared segments.");
        }

        return (segments[..(int)virtualSize], segments.Slice((int)virtualSize, (int)physicalSize));
    }
}
