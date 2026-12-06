using System.Buffers.Binary;

namespace OpenSix.Core.Imaging;

/// <summary>Decodes a Targa image into straight BGRA32 pixels in top-left row order.</summary>
public static class TgaReader
{
    const int HeaderSize = 18;
    const int PacketPixels = 128;

    enum PixelLayout { Indexed = 1, Color, Gray }
    enum AlphaMode { Opaque, Straight, Premultiplied }

    public static TexturePixels Read(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            return ReadImage(input);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The TGA image is truncated.", ex);
        }
    }

    static TexturePixels ReadImage(Stream input)
    {
        long fileStart = input.CanSeek ? input.Position : 0;
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        int imageType = header[2];
        if (imageType is not (1 or 2 or 3 or 9 or 10 or 11))
            throw new InvalidDataException($"Unsupported TGA image type {imageType}.");
        bool encoded = imageType >= 9;
        var layout = (PixelLayout)(encoded ? imageType - 8 : imageType);

        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        if (width is < 1 or > TextureEncoder.MaximumDimension || height is < 1 or > TextureEncoder.MaximumDimension)
            throw new InvalidDataException("The TGA dimensions do not fit a texture.");

        int depth = header[16], descriptor = header[17];
        bool depthSupported = layout switch
        {
            PixelLayout.Indexed => depth is 8 or 15 or 16,
            PixelLayout.Color => IsColorDepth(depth),
            PixelLayout.Gray => depth is 8 or 16,
            _ => false,
        };
        if (!depthSupported)
            throw new InvalidDataException($"Unsupported {depth}-bit TGA pixel layout.");
        if ((descriptor & 0xC0) != 0)
            throw new InvalidDataException("Interleaved TGA images are unsupported.");

        int mapType = header[1];
        int mapStart = BinaryPrimitives.ReadUInt16LittleEndian(header[3..]);
        int mapLength = BinaryPrimitives.ReadUInt16LittleEndian(header[5..]);
        int mapDepth = header[7], mapEntryBytes = (mapDepth + 7) / 8;
        if (mapType > 1 || (layout == PixelLayout.Indexed && mapType == 0) ||
            (mapType == 1 && (mapLength == 0 || mapStart + mapLength > 65536 || !IsColorDepth(mapDepth))))
            throw new InvalidDataException("The TGA color map is invalid.");

        Span<byte> packet = stackalloc byte[PacketPixels * 4];
        input.ReadExactly(packet[..header[0]]);
        byte[] palette = mapType == 1 ? new byte[mapLength * mapEntryBytes] : [];
        input.ReadExactly(palette);

        var alpha = (descriptor & 0xF) != 0 ? AlphaMode.Straight : AlphaMode.Opaque;
        long remainingBytes = input.CanSeek ? ReadImageTail(input, fileStart, ref alpha) : long.MaxValue;
        int sampleBytes = (depth + 7) / 8;
        int pixelCount = width * height;
        int minimumBytes = encoded
            ? ((pixelCount + PacketPixels - 1) / PacketPixels) * (1 + sampleBytes)
            : pixelCount * sampleBytes;
        if (remainingBytes < minimumBytes)
            throw new EndOfStreamException();

        uint[]? colors = null;
        if (layout == PixelLayout.Indexed)
        {
            colors = new uint[mapLength];
            for (int i = 0; i < colors.Length; i++)
                colors[i] = DecodePixel(palette.AsSpan(i * mapEntryBytes, mapEntryBytes), PixelLayout.Color, mapDepth, alpha);
        }

        var pixels = GC.AllocateUninitializedArray<byte>(pixelCount * 4);
        bool fromRight = (descriptor & 0x10) != 0, fromTop = (descriptor & 0x20) != 0;
        for (int index = 0; index < pixelCount;)
        {
            int packetHeader = 0;
            if (encoded)
            {
                ReadImageBytes(input, packet[..1], ref remainingBytes);
                packetHeader = packet[0];
            }
            int count = encoded ? (packetHeader & 0x7F) + 1 : Math.Min(PacketPixels, pixelCount - index);
            if (count > pixelCount - index)
                throw new InvalidDataException("A TGA packet extends past the last pixel.");

            bool repeated = (packetHeader & 0x80) != 0;
            ReadImageBytes(input, packet[..((repeated ? 1 : count) * sampleBytes)], ref remainingBytes);
            uint color = 0;
            for (int i = 0; i < count; i++, index++)
            {
                if (!repeated || i == 0)
                {
                    var sample = packet.Slice(i * sampleBytes, sampleBytes);
                    color = colors == null ? DecodePixel(sample, layout, depth, alpha) : ReadIndexedPixel(sample, depth, colors, mapStart);
                }

                int column = index % width, row = index / width;
                if (fromRight)
                    column = width - 1 - column;
                if (!fromTop)
                    row = height - 1 - row;
                BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan((row * width + column) * 4), color);
            }
        }
        return new TexturePixels(width, height, pixels);
    }

    static bool IsColorDepth(int depth) => depth is 15 or 16 or 24 or 32;

    static void ReadImageBytes(Stream input, Span<byte> buffer, ref long remaining)
    {
        if (buffer.Length > remaining)
            throw new EndOfStreamException();
        input.ReadExactly(buffer);
        remaining -= buffer.Length;
    }

    static long ReadImageTail(Stream input, long fileStart, ref AlphaMode alpha)
    {
        const int FooterSize = 26, ExtensionSize = 495;
        long imageStart = input.Position, imageEnd = input.Length;
        long footerPosition = imageEnd - FooterSize;
        if (footerPosition < imageStart)
            return imageEnd - imageStart;

        Span<byte> footer = stackalloc byte[FooterSize];
        try
        {
            input.Position = footerPosition;
            input.ReadExactly(footer);
            if (!footer[8..].SequenceEqual("TRUEVISION-XFILE.\0"u8))
                return imageEnd - imageStart;

            imageEnd = footerPosition;
            uint extensionOffset = BinaryPrimitives.ReadUInt32LittleEndian(footer);
            uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]);
            if (directoryOffset >= imageStart - fileStart && directoryOffset < footerPosition - fileStart)
                imageEnd = fileStart + directoryOffset;

            if (extensionOffset >= imageStart - fileStart && extensionOffset <= footerPosition - fileStart - ExtensionSize)
            {
                long extensionStart = fileStart + extensionOffset;
                input.Position = extensionStart;
                Span<byte> extension = stackalloc byte[ExtensionSize];
                input.ReadExactly(extension);
                if (BinaryPrimitives.ReadUInt16LittleEndian(extension) == ExtensionSize)
                {
                    imageEnd = Math.Min(imageEnd, extensionStart);
                    alpha = extension[^1] switch
                    {
                        0 or 1 => AlphaMode.Opaque,
                        2 or 3 => AlphaMode.Straight,
                        4 => AlphaMode.Premultiplied,
                        _ => alpha,
                    };
                }
            }

            return imageEnd - imageStart;
        }
        finally
        {
            input.Position = imageStart;
        }
    }

    static uint ReadIndexedPixel(ReadOnlySpan<byte> sample, int depth, uint[] colors, int mapStart)
    {
        int index = depth == 8 ? sample[0] : BinaryPrimitives.ReadUInt16LittleEndian(sample);
        if (depth == 15)
            index &= 0x7FFF;
        index -= mapStart;
        if ((uint)index >= (uint)colors.Length)
            throw new InvalidDataException("A TGA pixel references a missing color map entry.");
        return colors[index];
    }

    static uint DecodePixel(ReadOnlySpan<byte> sample, PixelLayout layout, int depth, AlphaMode alpha)
    {
        int b, g, r, a = 255;
        if (layout == PixelLayout.Gray)
        {
            b = g = r = sample[0];
            if (depth == 16 && alpha != AlphaMode.Opaque)
                a = sample[1];
        }
        else if (depth is 15 or 16)
        {
            ushort packed = BinaryPrimitives.ReadUInt16LittleEndian(sample);
            b = ExpandFiveBits(packed & 31);
            g = ExpandFiveBits((packed >> 5) & 31);
            r = ExpandFiveBits((packed >> 10) & 31);
            if (depth == 16 && alpha != AlphaMode.Opaque && (packed & 0x8000) == 0)
                a = 0;
        }
        else
        {
            b = sample[0];
            g = sample[1];
            r = sample[2];
            if (depth == 32 && alpha != AlphaMode.Opaque)
                a = sample[3];
        }

        if (alpha == AlphaMode.Premultiplied && a is > 0 and < 255)
        {
            b = Math.Min(255, (b * 255 + a / 2) / a);
            g = Math.Min(255, (g * 255 + a / 2) / a);
            r = Math.Min(255, (r * 255 + a / 2) / a);
        }
        return (uint)b | (uint)g << 8 | (uint)r << 16 | (uint)a << 24;
    }

    static int ExpandFiveBits(int value) => (value << 3) | (value >> 2);
}
