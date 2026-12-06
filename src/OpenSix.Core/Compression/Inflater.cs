using System.IO.Compression;

namespace OpenSix.Core.Compression;

/// <summary>Inflates RSC7 resource pages, including streams that use a zero-filled history window.</summary>
internal static class Inflater
{
    public static byte[] InflateResource(byte[] compressed, int offset, int size, bool allowLegacyPrefix)
    {
        var data = new byte[size];
        try
        {
            using var input = new MemoryStream(compressed, offset, compressed.Length - offset);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            deflate.ReadAtLeast(data, size, throwOnEndOfStream: false);
            return data;
        }
        catch (InvalidDataException)
        {
            // Some Legacy texture and collision dictionaries have eight extra bytes before raw DEFLATE.
            const int extraPrefixSize = 8;
            if (allowLegacyPrefix && compressed.Length - offset > extraPrefixSize &&
                TryInflatePrefixed(compressed, offset + extraPrefixSize, data))
                return data;
            if (TryInflateDeflate64(compressed.AsSpan(offset), data))
                return data;
            throw;
        }
    }

    static bool TryInflatePrefixed(byte[] compressed, int offset, byte[] output)
    {
        try
        {
            using var input = new MemoryStream(compressed, offset, compressed.Length - offset);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            return deflate.ReadAtLeast(output, output.Length, throwOnEndOfStream: false) == output.Length &&
                deflate.ReadByte() == -1;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    static bool TryInflateDeflate64(ReadOnlySpan<byte> compressed, Span<byte> output)
    {
        try
        {
            return Deflate64.Inflate(compressed, output) == output.Length;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
