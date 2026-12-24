using System.IO.Compression;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.Core.Tests;

public class Gta6FileChainTests
{
    // How the pieces were packed until 2026-12-24: one after the other. Not to be changed.
    static (byte[] Chain, byte[] Items) OneAfterTheOther(byte[] data)
    {
        var output = new MemoryStream();
        var items = new List<byte>();
        for (int at = 0; at < data.Length; at += 0x10000)
        {
            int count = Math.Min(0x10000, data.Length - at);
            long start = output.Length;
            var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
                zlib.Write(data, at, count);
            bool compressed = packed.Length < count;
            if (compressed)
                packed.WriteTo(output);
            else
                output.Write(data, at, count);
            items.AddRange(Rpf9Redirect.FileChunkItem(start, output.Length - start, count, compressed));
            output.Write(new byte[(16 - output.Length % 16) % 16]);
        }
        return (output.ToArray(), [.. items]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0x10000)]
    [InlineData(0x10001)]
    [InlineData(1_500_000)]
    public void PiecesPackedSideBySideAreTheSameAsOneAfterTheOther(int length)
    {
        // Every third piece is noise, which doesn't get smaller.
        var data = new byte[length];
        var random = new Random(length);
        for (int i = 0; i < length; i++)
            data[i] = (byte)(i / 0x10000 % 3 == 2 ? random.Next(256) : i / 7 % 90 + random.Next(3));
        var (chain, items) = Gta6AddonParts.FileChain(data);
        var (expected, expectedItems) = OneAfterTheOther(data);
        Assert.Equal(expected, chain);
        Assert.Equal(expectedItems, items);
    }
}
