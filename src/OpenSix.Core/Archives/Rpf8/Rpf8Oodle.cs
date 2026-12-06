using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSix.Core.Archives.Rpf8;

static class Rpf8Oodle
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint Decompress(byte[] source, nint sourceLength, [Out] byte[] destination, nint destinationLength,
        int fuzzSafe, int crc, int verbosity, nint decodeBufferBase, nint decodeBufferSize,
        nint callback, nint callbackContext, nint decoderMemory, nint decoderMemorySize, int threadPhase);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint DecompressMapped(SafeMemoryMappedViewHandle source, nint sourceLength,
        SafeMemoryMappedViewHandle destination, nint destinationLength,
        int fuzzSafe, int crc, int verbosity, nint decodeBufferBase, nint decodeBufferSize,
        nint callback, nint callbackContext, nint decoderMemory, nint decoderMemorySize, int threadPhase);

    public static byte[] Decode(string? library, byte[] data, int size)
    {
        var (handle, address) = OpenDecoder(library);
        try
        {
            var decode = Marshal.GetDelegateForFunctionPointer<Decompress>(address);
            var output = new byte[size];
            nint decoded = decode(data, data.Length, output, size, 1, 0, 0, 0, 0, 0, 0, 0, 0, 3);
            CheckDecodedLength(decoded, size);
            return output;
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    internal static FileStream OpenDecodedFile(string? library, Stream source, long size)
    {
        var output = Rpf8Archive.CreateTemporaryPayload();
        try
        {
            DecodeToFile(library, source, size, output);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    internal static void DecodeToFile(string? library, Stream source, long size, FileStream output)
    {
        if (source.Length == 0 || size == 0)
            throw new InvalidDataException("This Oodle payload has no compressed bytes or decoded output.");
        var (handle, address) = OpenDecoder(library);
        try
        {
            using var compressed = Rpf8Archive.CreateTemporaryPayload();
            source.CopyTo(compressed);
            compressed.Flush();
            output.SetLength(size);
            output.Flush();
            using var inputMap = MemoryMappedFile.CreateFromFile(compressed, null, 0, MemoryMappedFileAccess.Read,
                HandleInheritability.None, leaveOpen: true);
            using var outputMap = MemoryMappedFile.CreateFromFile(output, null, 0, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, leaveOpen: true);
            using var inputView = inputMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            using var outputView = outputMap.CreateViewAccessor();
            var decode = Marshal.GetDelegateForFunctionPointer<DecompressMapped>(address);
            nint decoded = decode(inputView.SafeMemoryMappedViewHandle, checked((nint)compressed.Length),
                outputView.SafeMemoryMappedViewHandle, checked((nint)size), 1, 0, 0, 0, 0, 0, 0, 0, 0, 3);
            CheckDecodedLength(decoded, size);
            outputView.Flush();
            output.Position = 0;
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint Compress(int compressor, byte[] source, nint sourceLength, [Out] byte[] destination, int level,
        nint options, nint dictionaryBase, nint longRangeMatcher, nint scratch, nint scratchSize);

    const int Kraken = 8;
    const int NormalLevel = 4;

    /// <summary>Compresses a resource payload with Kraken, the compressor of the stock RSC8 resources.</summary>
    public static byte[] Encode(string library, byte[] data)
    {
        if (!Path.IsPathFullyQualified(library) || !NativeLibrary.TryLoad(library, out var handle))
            throw new InvalidOperationException("The Oodle library from the Red Dead Redemption 2 installation could not be loaded.");
        try
        {
            if (!NativeLibrary.TryGetExport(handle, "OodleLZ_Compress", out var address))
                throw new InvalidOperationException("The installed Oodle library cannot compress resources.");
            var compress = Marshal.GetDelegateForFunctionPointer<Compress>(address);
            // Oodle's documented worst case adds a few hundred bytes for each 256 KiB block.
            var output = new byte[checked(data.Length + data.Length / 8 + 65536)];
            nint length = compress(Kraken, data, data.Length, output, NormalLevel, 0, 0, 0, 0, 0);
            if (length <= 0 || length > output.Length)
                throw new InvalidDataException("Oodle could not compress the resource.");
            return output[..(int)length];
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    static (nint Handle, nint Address) OpenDecoder(string? library)
    {
        if (library == null || !Path.IsPathFullyQualified(library) || !NativeLibrary.TryLoad(library, out var handle))
            throw new InvalidOperationException("The Oodle library from the Red Dead Redemption 2 installation is required to extract this file.");
        if (NativeLibrary.TryGetExport(handle, "OodleLZ_Decompress", out var address))
            return (handle, address);
        NativeLibrary.Free(handle);
        throw new InvalidOperationException("The installed Oodle library cannot decompress this RPF8 entry.");
    }

    static void CheckDecodedLength(nint decoded, long expected)
    {
        if (decoded != expected)
            throw new InvalidDataException("Oodle could not decode the RPF8 entry to its declared size.");
    }
}
