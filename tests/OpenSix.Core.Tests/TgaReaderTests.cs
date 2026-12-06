using System.Buffers.Binary;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Tests;

public class TgaReaderTests
{
    [Theory]
    [InlineData(0x00, 3, 4, 1, 2)]
    [InlineData(0x10, 4, 3, 2, 1)]
    [InlineData(0x20, 1, 2, 3, 4)]
    [InlineData(0x30, 2, 1, 4, 3)]
    public void ReadsTrueColorFromEachOrigin(byte descriptor, byte a, byte b, byte c, byte d)
    {
        byte[] header = Header(2, 24, 2, 2, descriptor);
        header[0] = 3;
        var image = Read(header, [1, 2, 3], [a, 8, 9, b, 8, 9, c, 8, 9, d, 8, 9]);

        Assert.Equal((2, 2), (image.Width, image.Height));
        Assert.Equal([1, 8, 9, 255, 2, 8, 9, 255, 3, 8, 9, 255, 4, 8, 9, 255], image.Bgra);
    }

    [Fact]
    public void DecodesPackedAndExplicitTransparency()
    {
        var packed = Read(Header(2, 16, 2, 1, 0x21), [0x00, 0x7C, 0xE0, 0x83]);
        Assert.Equal([0, 0, 255, 0, 0, 255, 0, 255], packed.Bgra);

        var bgra = Read(Header(2, 32, 2, 1, 0x28), [10, 20, 30, 0, 80, 90, 100, 0]);
        Assert.Equal([10, 20, 30, 0, 80, 90, 100, 0], bgra.Bgra);
        var bgrx = Read(Header(2, 32, 1, 1, 0x20), [10, 20, 30, 0]);
        Assert.Equal([10, 20, 30, 255], bgrx.Bgra);
    }

    [Fact]
    public void DecodesBothPacketKindsInGrayscaleAlphaImage()
    {
        var image = Read(Header(11, 16, 2, 2, 0x28), [0x81, 64, 192, 0x01, 128, 10, 255, 255]);

        Assert.Equal([64, 64, 64, 192, 64, 64, 64, 192, 128, 128, 128, 10, 255, 255, 255, 255], image.Bgra);
    }

    [Fact]
    public void ReadsIndexedImagesWithNonzeroPaletteStarts()
    {
        byte[] narrow = Header(1, 8, 2, 1, 0x20, mapStart: 7, mapLength: 2, mapDepth: 24);
        var raw = Read(narrow, [0, 0, 255, 255, 0, 0], [8, 7]);
        Assert.Equal([255, 0, 0, 255, 0, 0, 255, 255], raw.Bgra);

        byte[] wide = Header(9, 16, 2, 1, 0x38, mapStart: 300, mapLength: 2, mapDepth: 32);
        var compressed = Read(wide, [8, 16, 32, 64, 90, 91, 92, 93], [0x01, 0x2D, 0x01, 0x2C, 0x01]);
        Assert.Equal([8, 16, 32, 64, 90, 91, 92, 93], compressed.Bgra);
    }

    [Fact]
    public void SkipsColorMapOnDirectColorImages()
    {
        byte[] header = Header(2, 24, 1, 1, 0x20, mapStart: 0, mapLength: 1, mapDepth: 15);
        var image = Read(header, [0x00, 0x80], [1, 2, 3]);
        Assert.Equal([1, 2, 3, 255], image.Bgra);
    }

    [Theory]
    [InlineData(1, 32, 64, 96, 255)]
    [InlineData(3, 32, 64, 96, 128)]
    [InlineData(4, 64, 128, 191, 128)]
    public void InterpretsOptionalAlphaMetadata(byte attributes, byte blue, byte green, byte red, byte alpha)
    {
        byte[] prefix = [0xCC, 0xCC, 0xCC];
        byte[] header = Header(2, 32, 1, 1, 0x28);
        byte[] pixel = [32, 64, 96, 128];
        var extension = new byte[495];
        BinaryPrimitives.WriteUInt16LittleEndian(extension, (ushort)extension.Length);
        extension[^1] = attributes;
        var footer = new byte[26];
        BinaryPrimitives.WriteInt32LittleEndian(footer, header.Length + pixel.Length);
        "TRUEVISION-XFILE.\0"u8.CopyTo(footer.AsSpan(8));
        using var stream = new MemoryStream([.. prefix, .. header, .. pixel, .. extension, .. footer]);
        stream.Position = prefix.Length;

        var image = TgaReader.Read(stream);
        Assert.Equal([blue, green, red, alpha], image.Bgra);
        Assert.Equal(prefix.Length + header.Length + pixel.Length, stream.Position);
    }

    [Fact]
    public void RejectsTruncatedHeadersPixelsAndPackets()
    {
        Assert.Throws<InvalidDataException>(() => Read([0, 0, 2]));
        Assert.Throws<InvalidDataException>(() => Read(Header(2, 24, 1, 1, 0), [1, 2]));
        Assert.Throws<InvalidDataException>(() => Read(Header(2, 32, 16384, 16384, 0)));
        Assert.Throws<InvalidDataException>(() => Read(Header(10, 24, 2, 1, 0), [0x01, 1, 2, 3, 1, 2]));
    }

    [Fact]
    public void RejectsPacketOverrunsAndMissingPaletteEntries()
    {
        Assert.Throws<InvalidDataException>(() => Read(Header(10, 24, 2, 1, 0), [0x82, 1, 2, 3]));
        byte[] header = Header(1, 8, 1, 1, 0, mapStart: 7, mapLength: 1, mapDepth: 24);
        Assert.Throws<InvalidDataException>(() => Read(header, [1, 2, 3], [6]));
        Assert.Throws<InvalidDataException>(() => Read(Header(1, 8, 1, 1, 0), [0]));
    }

    static byte[] Header(byte imageType, byte depth, ushort width, ushort height, byte descriptor,
        ushort mapStart = 0, ushort mapLength = 0, byte mapDepth = 0)
    {
        var bytes = new byte[18];
        bytes[1] = mapLength > 0 ? (byte)1 : (byte)0;
        bytes[2] = imageType;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(3), mapStart);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(5), mapLength);
        bytes[7] = mapDepth;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), width);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), height);
        bytes[16] = depth;
        bytes[17] = descriptor;
        return bytes;
    }

    static TexturePixels Read(params byte[][] sections)
    {
        using var stream = new MemoryStream(sections.SelectMany(section => section).ToArray());
        return TgaReader.Read(stream);
    }
}
