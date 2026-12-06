using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class Rsc7ResourceTests
{
    [Fact]
    public void ReadDeflate64MatchFromZeroInitializedWindowUpToPageBoundary()
    {
        // Fixed codes for one 'A', then a Deflate64 match of length 600 at distance 2.
        // The match starts one byte before the first literal and extends beyond the declared page.
        var resource = Rsc7Resource.Load(MakeResource([0x73, 0x1C, 0xAD, 0x12, 0x80, 0x00]));

        var expected = new byte[512];
        for (int i = 0; i < expected.Length; i += 2)
            expected[i] = (byte)'A';
        Assert.Equal(expected, resource.Virtual);
        Assert.Empty(resource.Physical);
    }

    [Fact]
    public void ReadLegacyTextureWithEightExtraBytesBeforeDeflate()
    {
        byte[] expected = Enumerable.Range(0, 512).Select(i => (byte)i).ToArray();
        using var payload = new MemoryStream();
        payload.Write([0xFF, 0x25, 0x33, 0x46, 0x10, 0x98, 0xAA, 0xD2]);
        using (var deflate = new DeflateStream(payload, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(expected);

        Assert.Equal(expected, Rsc7Resource.Load(MakeResource(payload.ToArray(), version: 13)).Virtual);
    }

    [Fact]
    public void ShortStandardDeflateKeepsDeclaredPagePadding()
    {
        // The standard stream expands to 259 'A' bytes and 12 zeros. Code 285 has another meaning in Deflate64.
        var resource = Rsc7Resource.Load(MakeResource(Convert.FromHexString("731C050C0C0C0C0C0C0C0C0C0C0C0C00")));

        var expected = new byte[512];
        expected.AsSpan(0, 259).Fill((byte)'A');
        Assert.Equal(expected, resource.Virtual);
    }

    static byte[] MakeResource(byte[] payload, uint version = 0)
    {
        byte[] file = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file, Rsc7Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), version);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 0x08000000);
        payload.CopyTo(file, 16);
        return file;
    }
}
