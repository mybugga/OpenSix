using System.Buffers.Binary;
using System.IO.Compression;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Tests;

public sealed class Rsc5ResourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitsSystemAndGraphicsSegments(bool compressed)
    {
        byte[] system = Enumerable.Repeat((byte)0x50, 256).ToArray();
        byte[] graphics = Enumerable.Repeat((byte)0x60, 1024).ToArray();
        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Rsc5Resource.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..],
            0x80000001 | (1U << 15) | (2U << 26) | (compressed ? 1U << 30 : 0));
        file.Write(header);
        if (compressed)
        {
            using var zlib = new ZLibStream(file, CompressionLevel.Fastest, leaveOpen: true);
            zlib.Write(system);
            zlib.Write(graphics);
        }
        else
        {
            file.Write(system);
            file.Write(graphics);
        }

        var segments = Rsc5Resource.ReadSegments(file.ToArray());
        Assert.Equal(system, segments.Virtual.ToArray());
        Assert.Equal(graphics, segments.Physical.ToArray());
    }
}
