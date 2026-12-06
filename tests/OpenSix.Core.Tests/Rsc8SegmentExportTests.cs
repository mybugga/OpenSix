using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public class Rsc8SegmentExportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopiesBothSegmentsAndSkipsTheSignature(bool compress)
    {
        byte[] system = new byte[0x13000];
        byte[] graphics = new byte[0x23000];
        var random = new Random(71);
        random.NextBytes(system);
        random.NextBytes(graphics);
        byte[] raw = [.. system, .. graphics];
        using var resource = MakeResource(raw, system.Length, graphics.Length, compress);
        using var systemOutput = new MemoryStream();
        using var graphicsOutput = new MemoryStream();
        using var combined = new MemoryStream();

        Rsc8Resource.CopySegments(resource, systemOutput, graphicsOutput, combined);

        Assert.Equal(system, systemOutput.ToArray());
        Assert.Equal(graphics, graphicsOutput.ToArray());
        Assert.Equal(raw, combined.ToArray());
    }

    [Fact]
    public void RejectsDeflateDataThatExpandsBeyondTheDeclaredSegments()
    {
        using var resource = MakeResource(new byte[0x110], 0x80, 0x80, compress: true);

        Assert.Throws<InvalidDataException>(() => Rsc8Resource.CopySegments(resource, Stream.Null, Stream.Null));
    }

    [Theory]
    [InlineData(654321, 125, 0, 0, 4096, 262144, 131072, 653297)]
    [InlineData(65982, 4, 65536, 16, 0, 0, 0, 65520)]
    public void KeepsCipherStateAcrossChoppedEncryptedRegions(int length, byte config, int chunkSize, int prefixLength,
        int head, int stripesStart, int stripesLength, int tailStart)
    {
        const byte tag = 9;
        byte[] iv = new byte[16];
        byte[] cipher = new byte[length];
        var random = new Random(337);
        random.NextBytes(iv);
        random.NextBytes(cipher);
        // A zero cipher context returns the prior encrypted block (or the IV) for each decrypted block.
        var keys = new Rpf8Keys(new byte[Rpf8Keys.ContextSize], iv, new Dictionary<ushort, byte[]> { [tag] = new byte[Rpf8Keys.KeySize] });
        byte[] expected = (byte[])cipher.Clone();
        byte[] previousBlock = (byte[])iv.Clone();
        ApplyReferenceDecrypt(0, head);
        ApplyReferenceDecrypt(stripesStart, stripesLength);
        ApplyReferenceDecrypt(tailStart, length - tailStart);

        using var input = new MemoryStream(cipher);
        using var decoded = Rpf8Keys.OpenPayload(input, length, keys, tag, config, chunkSize, prefixLength);
        using var copy = new MemoryStream();
        decoded.CopyTo(copy, 113);
        Assert.Equal(expected, copy.ToArray());

        void ApplyReferenceDecrypt(int start, int count)
        {
            for (int position = start; position <= start + count - 16; position += 16)
            {
                previousBlock.CopyTo(expected, position);
                cipher.AsSpan(position, 16).CopyTo(previousBlock);
            }
        }
    }

    static MemoryStream MakeResource(byte[] decoded, int systemLength, int graphicsLength, bool compress)
    {
        var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc8Resource.Magic);
        uint flags = 47 | (1u << 15) | (compress ? 0 : 31u << 8);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], flags);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], systemLength);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], graphicsLength);
        stream.Write(header);
        if (compress)
        {
            using var deflate = new DeflateStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            deflate.Write(decoded);
        }
        else
        {
            stream.Write(decoded);
        }
        stream.Write(Enumerable.Repeat((byte)0xFF, 256).ToArray());
        stream.Position = 0;
        return stream;
    }
}
