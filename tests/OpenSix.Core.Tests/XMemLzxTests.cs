using System.Text;
using OpenSix.Core.Compression;

namespace OpenSix.Core.Tests;

public sealed class XMemLzxTests
{
    // Three frames from Windows MakeCab's LZX compressor, reframed as an Xbox XMem stream.
    // Two full frames are followed by a 464-byte frame with the extended header.
    static readonly byte[] MultiFrame = Convert.FromHexString(
        "00A05B80808D1020001D011100020000020050333400595E02EDFC7E85B8479AAD4828AB510420B4FBF7" +
        "B0FC0080000080000000C2C87923438CC218233CFFFF10FF00400000000048004186187FC6DFE337701D" +
        "33FE3EF19C56EDA223FCAF9F63855A1AA6F83C1D57FEDBDB84EDE3BBBE156D9DCB583E9B3A8DECB5BBDB" +
        "F72700000000000000000000000000000000000000000000000000000000000006000090002200000000" +
        "0000000000000000000000000000000000000000000000000000010000ECFF01D0000200100000000000");

    [Fact]
    public void DecodesMultipleFramesWithSharedHistory()
    {
        var expected = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(
            "Repeated CAB bytes with increasing window shifts 0123456789.", 1100)));
        Assert.Equal(expected, XMemLzx.Inflate(MultiFrame, (uint)expected.Length));
    }

    [Fact]
    public void RejectsTruncatedFramesAndMismatchedSizes()
    {
        Assert.Throws<InvalidDataException>(() => XMemLzx.Inflate(MultiFrame.AsSpan(0, 160), 66000));
        Assert.Throws<InvalidDataException>(() => XMemLzx.Inflate(MultiFrame, 65999));
        Assert.Throws<InvalidDataException>(() => XMemLzx.Inflate(MultiFrame, 66001));
    }

    [Fact]
    public void RejectsAdditionalBytesInsideAFrame()
    {
        const int firstFrameEnd = 2 + 0xA0;
        byte[] packed = [.. MultiFrame[..firstFrameEnd], 0, .. MultiFrame[firstFrameEnd..]];
        packed[1]++;
        Assert.Throws<InvalidDataException>(() => XMemLzx.Inflate(packed, 66000));
    }

    [Fact]
    public void ReadsConsecutiveUncompressedBlocksWithoutCabAlignmentBytes()
    {
        // Each block stores one byte. The second LZX header starts immediately after the first odd-sized block.
        var packed = Convert.FromHexString(
            "FF000200220030100001000000010000000100000041" +
            "0060200001000000010000000100000042");
        Assert.Equal("AB"u8.ToArray(), XMemLzx.Inflate(packed, 2));
    }
}
