// Block decoders ported from bcdec by Sergii Kudlai (https://github.com/iOrange/bcdec),
// used under its MIT / Unlicense dual licence. See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Imaging;

/// <summary>Decodes a texture mip level to 32-bit BGRA pixels (the layout WPF and GDI use).</summary>
public static partial class BcDecoder
{
    // Images with at least this many blocks (or pixels, for uncompressed formats) are decoded on several threads, a
    // band of rows each; every pixel is computed the same way, so the result does not depend on the split.
    const int ParallelBlocks = 4096;
    const int ParallelPixels = 1 << 18;
    const int BlocksPerBand = 2048;

    public static byte[] DecodeToBgra(Texture texture, int level = 0) => DecodeToBgra(texture, level, surface: 0);

    /// <summary>Decodes one surface and mip level to BGRA pixels.</summary>
    public static byte[] DecodeToBgra(Texture texture, int level, int surface)
    {
        int offset = texture.GetLevelOffset(level, surface), size = texture.GetLevelSize(level);
        if (size > texture.Data.Length - offset)
            throw new ArgumentOutOfRangeException(nameof(level), "The texture data ends before this mip level.");
        int width = Math.Max(1, texture.Width >> level);
        int height = Math.Max(1, texture.Height >> level);
        var dst = new byte[width * height * 4];
        if (texture.IsBlockCompressed)
            DecodeBlocks(texture, texture.Data, offset, dst, width, height);
        else
            DecodeLinear(texture.Format, texture.Data, offset, size, dst, width, height);
        return dst;
    }

    /// <summary>The size <see cref="DecodeThumbnail"/> gives a texture's thumbnail within the bounds.</summary>
    public static (int Width, int Height) ThumbnailSize(Texture texture, int maxWidth, int maxHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHeight);
        int width = Math.Max(1, texture.Width), height = Math.Max(1, texture.Height);
        double scale = Math.Min(1, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Samples a mip level into a bounded BGRA thumbnail without expanding the full source image.</summary>
    public static TexturePixels DecodeThumbnail(Texture texture, int maxWidth, int maxHeight)
    {
        var (targetWidth, targetHeight) = ThumbnailSize(texture, maxWidth, maxHeight);

        int level = 0;
        while (level + 1 < texture.Levels && Math.Max(1, texture.Width >> (level + 1)) >= targetWidth &&
            Math.Max(1, texture.Height >> (level + 1)) >= targetHeight)
            level++;
        int width = Math.Max(1, texture.Width >> level);
        int height = Math.Max(1, texture.Height >> level);
        if (width == targetWidth && height == targetHeight)
            return new TexturePixels(width, height, DecodeToBgra(texture, level));

        int sourceOffset = texture.GetLevelOffset(level), sourceSize = texture.GetLevelSize(level);
        if (sourceSize > texture.Data.Length - sourceOffset)
            throw new ArgumentOutOfRangeException(nameof(texture), "The texture data ends before the sampled mip level.");
        var output = new byte[checked(targetWidth * targetHeight * 4)];
        var columns = new int[targetWidth];
        for (int x = 0; x < targetWidth; x++)
            columns[x] = SampleCoordinate(x, targetWidth, width);
        int bands = Math.Clamp(targetWidth * targetHeight / 2048, 1, Math.Min(targetHeight, Environment.ProcessorCount * 2));
        if (bands == 1)
            SampleRows(texture, sourceOffset, sourceSize, width, height, columns, targetHeight, 0, targetHeight, output);
        else
            Parallel.For(0, bands, band => SampleRows(texture, sourceOffset, sourceSize, width, height, columns, targetHeight,
                band * targetHeight / bands, (band + 1) * targetHeight / bands, output));
        return new TexturePixels(targetWidth, targetHeight, output);
    }

    // Thumbnail rows [first, end). A compressed level's blocks are decoded once per block row: neighbouring samples, and
    // rows that fall in the same block row, share them.
    static void SampleRows(Texture texture, int sourceOffset, int sourceSize, int width, int height, int[] columns, int targetHeight,
        int first, int end, byte[] output)
    {
        var source = texture.Data.AsSpan(sourceOffset, sourceSize);
        int targetWidth = columns.Length;
        bool compressed = texture.IsBlockCompressed;
        int blockSize = texture.BlockSize, bytesPerPixel = texture.BytesPerPixel;
        int blocksPerRow = (width + 3) / 4;
        var blocks = compressed ? new byte[blocksPerRow * 64] : [];
        var decodedRow = compressed ? new int[blocksPerRow] : [];
        Array.Fill(decodedRow, -1);
        for (int y = first; y < end; y++)
        {
            int sy = SampleCoordinate(y, targetHeight, height);
            var row = output.AsSpan(y * targetWidth * 4, targetWidth * 4);
            for (int x = 0; x < targetWidth; x++)
            {
                int sx = columns[x];
                var pixel = row.Slice(x * 4, 4);
                if (compressed)
                {
                    int blockX = sx / 4, blockY = sy / 4;
                    var block = blocks.AsSpan(blockX * 64, 64);
                    if (decodedRow[blockX] != blockY)
                    {
                        DecodeBlock(texture, source.Slice((blockY * blocksPerRow + blockX) * blockSize, blockSize), block);
                        decodedRow[blockX] = blockY;
                    }
                    CopyBlockPixel(block, (sy % 4 * 4 + sx % 4) * 4, pixel);
                }
                else
                    DecodeLinearPixel(texture.Format, source.Slice((sy * width + sx) * bytesPerPixel, bytesPerPixel), pixel);
            }
        }
    }

    static int SampleCoordinate(int index, int targetSize, int sourceSize) =>
        (int)((2L * index + 1) * sourceSize / (2L * targetSize));

    static void DecodeBlocks(Texture texture, byte[] data, int offset, byte[] dst, int width, int height)
    {
        int blocksX = Math.Max(1, (width + 3) / 4), blocksY = Math.Max(1, (height + 3) / 4);
        if ((long)blocksX * blocksY < ParallelBlocks || blocksY == 1)
        {
            DecodeBlockRows(texture, data, offset, dst, width, height, 0, blocksY);
            return;
        }
        int rowsPerBand = Math.Max(1, BlocksPerBand / blocksX);
        int bands = (blocksY + rowsPerBand - 1) / rowsPerBand;
        Parallel.For(0, bands, band => DecodeBlockRows(texture, data, offset, dst, width, height,
            band * rowsPerBand, Math.Min(blocksY, (band + 1) * rowsPerBand)));
    }

    // Block rows [firstRow, endRow) of a level that starts at data[offset].
    static void DecodeBlockRows(Texture texture, byte[] data, int offset, byte[] dst, int width, int height, int firstRow, int endRow)
    {
        int blocksX = Math.Max(1, (width + 3) / 4);
        int blockSize = texture.BlockSize;
        Span<byte> rgba = stackalloc byte[64];
        var block = MemoryMarshal.Cast<byte, uint>(rgba);
        var pixels = MemoryMarshal.Cast<byte, uint>(dst.AsSpan());
        for (int by = firstRow; by < endRow; by++)
        {
            var row = data.AsSpan(offset + by * blocksX * blockSize, blocksX * blockSize);
            int rows = Math.Min(4, height - by * 4);
            for (int bx = 0; bx < blocksX; bx++)
            {
                DecodeBlock(texture, row.Slice(bx * blockSize, blockSize), rgba);
                int columns = Math.Min(4, width - bx * 4);
                for (int y = 0; y < rows; y++)
                {
                    int d = (by * 4 + y) * width + bx * 4;
                    for (int x = 0; x < columns; x++)
                        pixels[d + x] = RgbaToBgra(block[y * 4 + x]);
                }
            }
        }
    }

    // Swaps red and blue in a little-endian RGBA pixel.
    static uint RgbaToBgra(uint rgba) => (rgba & 0xFF00FF00) | ((rgba >> 16) & 0xFF) | ((rgba & 0xFF) << 16);

    static void CopyBlockPixel(ReadOnlySpan<byte> rgba, int index, Span<byte> bgra)
    {
        bgra[0] = rgba[index + 2];
        bgra[1] = rgba[index + 1];
        bgra[2] = rgba[index];
        bgra[3] = rgba[index + 3];
    }

    static void DecodeBlock(Texture texture, ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        rgba.Clear();
        switch (texture.Format)
        {
            case TextureFormat.DXT1:
                ColorBlock(block, rgba, opaqueOnly: false);
                break;
            case TextureFormat.DXT3:
                ColorBlock(block[8..], rgba, opaqueOnly: true);
                SharpAlpha(block, rgba);
                break;
            case TextureFormat.DXT5:
                ColorBlock(block[8..], rgba, opaqueOnly: true);
                SmoothAlpha(block, rgba, 3);
                break;
            case TextureFormat.ATI1:
                SmoothAlpha(block, rgba, 0);
                for (int i = 0; i < 16; i++)
                {
                    rgba[i * 4 + 1] = rgba[i * 4 + 2] = rgba[i * 4];
                    rgba[i * 4 + 3] = 255;
                }
                break;
            case TextureFormat.ATI2:
                SmoothAlpha(block, rgba, 0);
                SmoothAlpha(block[8..], rgba, 1);
                for (int i = 0; i < 16; i++)
                    rgba[i * 4 + 3] = 255;
                break;
            case TextureFormat.BC7:
                Bc7Block(block, rgba);
                break;
            case TextureFormat.BC6H:
                Bc6Block(block, rgba, signed: texture.DxgiFormat == 96);
                break;
        }
    }

    static void DecodeLinear(TextureFormat format, byte[] data, int offset, int size, byte[] dst, int width, int height)
    {
        if (format == TextureFormat.A8R8G8B8)
        {
            data.AsSpan(offset, size).CopyTo(dst);
            return;
        }
        int bytesPerPixel = size / (width * height);
        int bands = (long)width * height < ParallelPixels ? 1 : Math.Min(height, Environment.ProcessorCount * 2);
        if (bands == 1)
            DecodeLinearRows(format, data, offset, bytesPerPixel, dst, width, 0, height);
        else
            Parallel.For(0, bands, band => DecodeLinearRows(format, data, offset, bytesPerPixel, dst, width,
                band * height / bands, (band + 1) * height / bands));
    }

    static void DecodeLinearRows(TextureFormat format, byte[] data, int offset, int bytesPerPixel, byte[] dst, int width, int firstRow, int endRow)
    {
        var src = data.AsSpan(offset);
        for (int i = firstRow * width; i < endRow * width; i++)
            DecodeLinearPixel(format, src.Slice(i * bytesPerPixel, bytesPerPixel), dst.AsSpan(i * 4, 4));
    }

    static void DecodeLinearPixel(TextureFormat format, ReadOnlySpan<byte> src, Span<byte> dst)
    {
        switch (format)
        {
            case TextureFormat.A8R8G8B8:
                src.CopyTo(dst);
                break;
            case TextureFormat.X8R8G8B8:
                src[..3].CopyTo(dst);
                dst[3] = 255;
                break;
            case TextureFormat.A8B8G8R8:
                dst[0] = src[2];
                dst[1] = src[1];
                dst[2] = src[0];
                dst[3] = src[3];
                break;
            case TextureFormat.A1R5G5B5:
                ushort v = BinaryPrimitives.ReadUInt16LittleEndian(src);
                dst[0] = (byte)((v & 0x1F) * 255 / 31);
                dst[1] = (byte)(((v >> 5) & 0x1F) * 255 / 31);
                dst[2] = (byte)(((v >> 10) & 0x1F) * 255 / 31);
                dst[3] = (byte)((v & 0x8000) != 0 ? 255 : 0);
                break;
            case TextureFormat.A4R4G4B4:
                dst[0] = (byte)((src[0] & 0xF) * 17);
                dst[1] = (byte)((src[0] >> 4) * 17);
                dst[2] = (byte)((src[1] & 0xF) * 17);
                dst[3] = (byte)((src[1] >> 4) * 17);
                break;
            case TextureFormat.R5G6B5:
                ushort rgb = BinaryPrimitives.ReadUInt16LittleEndian(src);
                dst[0] = (byte)((rgb & 0x1F) * 255 / 31);
                dst[1] = (byte)(((rgb >> 5) & 0x3F) * 255 / 63);
                dst[2] = (byte)((rgb >> 11) * 255 / 31);
                dst[3] = 255;
                break;
            case TextureFormat.A8:
                dst[0] = dst[1] = dst[2] = 255;
                dst[3] = src[0];
                break;
            case TextureFormat.L8:
                dst[0] = dst[1] = dst[2] = src[0];
                dst[3] = 255;
                break;
            case TextureFormat.L16:
                dst[0] = dst[1] = dst[2] = src[1];
                dst[3] = 255;
                break;
        }
    }

    // Writes RGBA into a 4x4 block (16 pixels x 4 bytes).
    static void ColorBlock(ReadOnlySpan<byte> block, Span<byte> rgba, bool opaqueOnly)
    {
        uint c0 = BinaryPrimitives.ReadUInt16LittleEndian(block), c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        uint r0 = (c0 >> 11) & 0x1F, g0 = (c0 >> 5) & 0x3F, b0 = c0 & 0x1F;
        uint r1 = (c1 >> 11) & 0x1F, g1 = (c1 >> 5) & 0x3F, b1 = c1 & 0x1F;
        Span<uint> colors = stackalloc uint[4];
        colors[0] = Pack((r0 * 527 + 23) >> 6, (g0 * 259 + 33) >> 6, (b0 * 527 + 23) >> 6, 255);
        colors[1] = Pack((r1 * 527 + 23) >> 6, (g1 * 259 + 33) >> 6, (b1 * 527 + 23) >> 6, 255);
        if (c0 > c1 || opaqueOnly)
        {
            colors[2] = Pack(((2 * r0 + r1) * 351 + 61) >> 7, ((2 * g0 + g1) * 2763 + 1039) >> 11, ((2 * b0 + b1) * 351 + 61) >> 7, 255);
            colors[3] = Pack(((r0 + 2 * r1) * 351 + 61) >> 7, ((g0 + 2 * g1) * 2763 + 1039) >> 11, ((b0 + 2 * b1) * 351 + 61) >> 7, 255);
        }
        else
        {
            colors[2] = Pack(((r0 + r1) * 1053 + 125) >> 8, ((g0 + g1) * 4145 + 1019) >> 11, ((b0 + b1) * 1053 + 125) >> 8, 255);
            colors[3] = 0;
        }
        uint indices = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        for (int i = 0; i < 16; i++, indices >>= 2)
            BinaryPrimitives.WriteUInt32LittleEndian(rgba[(i * 4)..], colors[(int)(indices & 3)]);
    }

    static uint Pack(uint r, uint g, uint b, uint a) => r | g << 8 | b << 16 | a << 24;

    internal static void SharpAlpha(ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        for (int y = 0; y < 4; y++)
        {
            int row = BinaryPrimitives.ReadUInt16LittleEndian(block[(y * 2)..]);
            for (int x = 0; x < 4; x++)
                rgba[(y * 4 + x) * 4 + 3] = (byte)(((row >> (4 * x)) & 0xF) * 17);
        }
    }

    // Interpolated 8-value channel block (DXT5 alpha, BC4, BC5) written to channel `channel` of each pixel.
    internal static void SmoothAlpha(ReadOnlySpan<byte> block, Span<byte> rgba, int channel, bool roundInterpolation = false)
    {
        ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(block);
        Span<int> a = stackalloc int[8];
        a[0] = (int)(bits & 0xFF);
        a[1] = (int)((bits >> 8) & 0xFF);
        if (a[0] > a[1])
        {
            int rounding = roundInterpolation ? 3 : 0;
            for (int i = 1; i <= 6; i++)
                a[i + 1] = ((7 - i) * a[0] + i * a[1] + rounding) / 7;
        }
        else
        {
            int rounding = roundInterpolation ? 2 : 0;
            for (int i = 1; i <= 4; i++)
                a[i + 1] = ((5 - i) * a[0] + i * a[1] + rounding) / 5;
            a[6] = 0;
            a[7] = 255;
        }
        ulong indices = bits >> 16;
        for (int i = 0; i < 16; i++, indices >>= 3)
            rgba[i * 4 + channel] = (byte)a[(int)(indices & 7)];
    }

    ref struct BitReader(ulong low, ulong high)
    {
        ulong low = low, high = high;

        public int Read(int count)
        {
            if (count == 0)
                return 0;
            ulong mask = (1UL << count) - 1;
            int value = (int)(low & mask);
            low = (low >> count) | ((high & mask) << (64 - count));
            high >>= count;
            return value;
        }
    }

    static readonly int[] Weight2 = [0, 21, 43, 64];
    static readonly int[] Weight3 = [0, 9, 18, 27, 37, 46, 55, 64];
    static readonly int[] Weight4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
    static readonly int[] ColorBits = [4, 6, 5, 7, 5, 7, 7, 5];
    static readonly int[] AlphaBits = [0, 0, 0, 0, 6, 8, 7, 5];
    const int ModesWithPBits = 0b11001011;

    static int Interpolate(int a, int b, int[] weights, int index) => (a * (64 - weights[index]) + b * weights[index] + 32) >> 6;

    static void Bc7Block(ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        var bits = new BitReader(BinaryPrimitives.ReadUInt64LittleEndian(block), BinaryPrimitives.ReadUInt64LittleEndian(block[8..]));
        int mode = 0;
        while (mode < 8 && bits.Read(1) == 0)
            mode++;
        if (mode >= 8)
            return; // reserved mode: transparent black

        int partitions = 1, partition = 0, rotation = 0, indexSelection = 0;
        if (mode is 0 or 1 or 2 or 3 or 7)
        {
            partitions = mode is 0 or 2 ? 3 : 2;
            partition = bits.Read(mode == 0 ? 4 : 6);
        }
        if (mode is 4 or 5)
        {
            rotation = bits.Read(2);
            if (mode == 4)
                indexSelection = bits.Read(1);
        }

        int endpointCount = partitions * 2;
        Span<int> ep = stackalloc int[6 * 4];
        for (int c = 0; c < 3; c++)
            for (int e = 0; e < endpointCount; e++)
                ep[e * 4 + c] = bits.Read(ColorBits[mode]);
        if (AlphaBits[mode] > 0)
            for (int e = 0; e < endpointCount; e++)
                ep[e * 4 + 3] = bits.Read(AlphaBits[mode]);

        if (mode is 0 or 1 or 3 or 6 or 7)
        {
            for (int i = 0; i < endpointCount * 4; i++)
                ep[i] <<= 1;
            if (mode == 1)
            {
                int p0 = bits.Read(1), p1 = bits.Read(1);
                for (int c = 0; c < 3; c++)
                {
                    ep[0 * 4 + c] |= p0;
                    ep[1 * 4 + c] |= p0;
                    ep[2 * 4 + c] |= p1;
                    ep[3 * 4 + c] |= p1;
                }
            }
            else if ((ModesWithPBits & (1 << mode)) != 0)
            {
                for (int e = 0; e < endpointCount; e++)
                {
                    int p = bits.Read(1);
                    for (int c = 0; c < 4; c++)
                        ep[e * 4 + c] |= p;
                }
            }
        }

        int pbit = (ModesWithPBits >> mode) & 1;
        for (int e = 0; e < endpointCount; e++)
        {
            int colorPrecision = ColorBits[mode] + pbit;
            for (int c = 0; c < 3; c++)
            {
                int v = ep[e * 4 + c] << (8 - colorPrecision);
                ep[e * 4 + c] = v | (v >> colorPrecision);
            }
            int alphaPrecision = AlphaBits[mode] + pbit;
            int va = ep[e * 4 + 3] << (8 - alphaPrecision);
            ep[e * 4 + 3] = AlphaBits[mode] == 0 ? 255 : va | (va >> alphaPrecision);
        }

        int indexBits = mode is 0 or 1 ? 3 : mode == 6 ? 4 : 2;
        int indexBits2 = mode == 4 ? 3 : mode == 5 ? 2 : 0;
        var weights = indexBits == 2 ? Weight2 : indexBits == 3 ? Weight3 : Weight4;
        var weights2 = indexBits2 == 2 ? Weight2 : Weight3;

        Span<int> indices = stackalloc int[16];
        for (int i = 0; i < 16; i++)
        {
            int set = SubsetOf(partitions, partition, i);
            indices[i] = bits.Read((set & 0x80) != 0 ? indexBits - 1 : indexBits);
        }

        for (int i = 0; i < 16; i++)
        {
            int subset = SubsetOf(partitions, partition, i) & 0x03;
            int e0 = subset * 2 * 4, e1 = (subset * 2 + 1) * 4;
            int index = indices[i];
            int r, g, b, a;
            if (indexBits2 == 0)
            {
                r = Interpolate(ep[e0], ep[e1], weights, index);
                g = Interpolate(ep[e0 + 1], ep[e1 + 1], weights, index);
                b = Interpolate(ep[e0 + 2], ep[e1 + 2], weights, index);
                a = Interpolate(ep[e0 + 3], ep[e1 + 3], weights, index);
            }
            else
            {
                int index2 = bits.Read(i == 0 ? indexBits2 - 1 : indexBits2);
                if (indexSelection == 0)
                {
                    r = Interpolate(ep[e0], ep[e1], weights, index);
                    g = Interpolate(ep[e0 + 1], ep[e1 + 1], weights, index);
                    b = Interpolate(ep[e0 + 2], ep[e1 + 2], weights, index);
                    a = Interpolate(ep[e0 + 3], ep[e1 + 3], weights2, index2);
                }
                else
                {
                    r = Interpolate(ep[e0], ep[e1], weights2, index2);
                    g = Interpolate(ep[e0 + 1], ep[e1 + 1], weights2, index2);
                    b = Interpolate(ep[e0 + 2], ep[e1 + 2], weights2, index2);
                    a = Interpolate(ep[e0 + 3], ep[e1 + 3], weights, index);
                }
            }
            switch (rotation)
            {
                case 1: (a, r) = (r, a); break;
                case 2: (a, g) = (g, a); break;
                case 3: (a, b) = (b, a); break;
            }
            rgba[i * 4] = (byte)r;
            rgba[i * 4 + 1] = (byte)g;
            rgba[i * 4 + 2] = (byte)b;
            rgba[i * 4 + 3] = (byte)a;
        }
    }

    static int SubsetOf(int partitions, int partition, int pixel) =>
        partitions == 1 ? (pixel == 0 ? 0x80 : 0) : PartitionSets[((partitions - 2) * 64 + partition) * 16 + pixel];

    // [subsets - 2][partition][y * 4 + x]: subset index in bits 0-1, 0x80 marks a fix-up (anchor) index.
    static readonly byte[] PartitionSets =
    [
        128, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 129,
        128, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 129,
        128, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 129,
        128, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 129,
        128, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 129,
        128, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 129,
        128, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 129,
        128, 1, 129, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 0, 0, 0, 1, 1, 1, 0,
        128, 1, 129, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        128, 0, 129, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
        128, 0, 0, 0, 1, 0, 0, 0, 129, 1, 0, 0, 1, 1, 1, 0,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 0, 0, 0, 1, 1, 0, 0,
        128, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 129,
        128, 0, 129, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0,
        128, 0, 0, 0, 1, 0, 0, 0, 129, 0, 0, 0, 1, 1, 0, 0,
        128, 1, 129, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0,
        128, 0, 129, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0,
        128, 0, 0, 1, 0, 1, 1, 1, 129, 1, 1, 0, 1, 0, 0, 0,
        128, 0, 0, 0, 1, 1, 1, 1, 129, 1, 1, 1, 0, 0, 0, 0,
        128, 1, 129, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0,
        128, 0, 129, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0,
        128, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 129,
        128, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 129,
        128, 1, 0, 1, 1, 0, 129, 0, 0, 1, 0, 1, 1, 0, 1, 0,
        128, 0, 1, 1, 0, 0, 1, 1, 129, 1, 0, 0, 1, 1, 0, 0,
        128, 0, 129, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0,
        128, 1, 0, 1, 0, 1, 0, 1, 129, 0, 1, 0, 1, 0, 1, 0,
        128, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0, 0, 129,
        128, 1, 0, 1, 1, 0, 1, 0, 1, 0, 1, 0, 0, 1, 0, 129,
        128, 1, 129, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 1, 0,
        128, 0, 0, 1, 0, 0, 1, 1, 129, 1, 0, 0, 1, 0, 0, 0,
        128, 0, 129, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1, 0, 0,
        128, 0, 129, 1, 1, 0, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0,
        128, 1, 129, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 1, 1, 0,
        128, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 1, 129,
        128, 1, 1, 0, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 0, 129,
        128, 0, 0, 0, 0, 1, 129, 0, 0, 1, 1, 0, 0, 0, 0, 0,
        128, 1, 0, 0, 1, 1, 129, 0, 0, 1, 0, 0, 0, 0, 0, 0,
        128, 0, 129, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0,
        128, 0, 0, 0, 0, 0, 129, 0, 0, 1, 1, 1, 0, 0, 1, 0,
        128, 0, 0, 0, 0, 1, 0, 0, 129, 1, 1, 0, 0, 1, 0, 0,
        128, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 129,
        128, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 129,
        128, 1, 129, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 0,
        128, 0, 129, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 0,
        128, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 129,
        128, 1, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 129,
        128, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 129,
        128, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 129,
        128, 0, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 129,
        128, 0, 129, 1, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
        128, 0, 129, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0,
        128, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 129,
        128, 0, 1, 129, 0, 0, 1, 1, 0, 2, 2, 1, 2, 2, 2, 130,
        128, 0, 0, 129, 0, 0, 1, 1, 130, 2, 1, 1, 2, 2, 2, 1,
        128, 0, 0, 0, 2, 0, 0, 1, 130, 2, 1, 1, 2, 2, 1, 129,
        128, 2, 2, 130, 0, 0, 2, 2, 0, 0, 1, 1, 0, 1, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 1, 2, 2, 1, 1, 2, 130,
        128, 0, 1, 129, 0, 0, 1, 1, 0, 0, 2, 2, 0, 0, 2, 130,
        128, 0, 2, 130, 0, 0, 2, 2, 1, 1, 1, 1, 1, 1, 1, 129,
        128, 0, 1, 1, 0, 0, 1, 1, 130, 2, 1, 1, 2, 2, 1, 129,
        128, 0, 0, 0, 0, 0, 0, 0, 129, 1, 1, 1, 2, 2, 2, 130,
        128, 0, 0, 0, 1, 1, 1, 1, 129, 1, 1, 1, 2, 2, 2, 130,
        128, 0, 0, 0, 1, 1, 129, 1, 2, 2, 2, 2, 2, 2, 2, 130,
        128, 0, 1, 2, 0, 0, 129, 2, 0, 0, 1, 2, 0, 0, 1, 130,
        128, 1, 1, 2, 0, 1, 129, 2, 0, 1, 1, 2, 0, 1, 1, 130,
        128, 1, 2, 2, 0, 129, 2, 2, 0, 1, 2, 2, 0, 1, 2, 130,
        128, 0, 1, 129, 0, 1, 1, 2, 1, 1, 2, 2, 1, 2, 2, 130,
        128, 0, 1, 129, 2, 0, 0, 1, 130, 2, 0, 0, 2, 2, 2, 0,
        128, 0, 0, 129, 0, 0, 1, 1, 0, 1, 1, 2, 1, 1, 2, 130,
        128, 1, 1, 129, 0, 0, 1, 1, 130, 0, 0, 1, 2, 2, 0, 0,
        128, 0, 0, 0, 1, 1, 2, 2, 129, 1, 2, 2, 1, 1, 2, 130,
        128, 0, 2, 130, 0, 0, 2, 2, 0, 0, 2, 2, 1, 1, 1, 129,
        128, 1, 1, 129, 0, 1, 1, 1, 0, 2, 2, 2, 0, 2, 2, 130,
        128, 0, 0, 129, 0, 0, 0, 1, 130, 2, 2, 1, 2, 2, 2, 1,
        128, 0, 0, 0, 0, 0, 129, 1, 0, 1, 2, 2, 0, 1, 2, 130,
        128, 0, 0, 0, 1, 1, 0, 0, 130, 2, 129, 0, 2, 2, 1, 0,
        128, 1, 2, 130, 0, 129, 2, 2, 0, 0, 1, 1, 0, 0, 0, 0,
        128, 0, 1, 2, 0, 0, 1, 2, 129, 1, 2, 2, 2, 2, 2, 130,
        128, 1, 1, 0, 1, 2, 130, 1, 129, 2, 2, 1, 0, 1, 1, 0,
        128, 0, 0, 0, 0, 1, 129, 0, 1, 2, 130, 1, 1, 2, 2, 1,
        128, 0, 2, 2, 1, 1, 0, 2, 129, 1, 0, 2, 0, 0, 2, 130,
        128, 1, 1, 0, 0, 129, 1, 0, 2, 0, 0, 2, 2, 2, 2, 130,
        128, 0, 1, 1, 0, 1, 2, 2, 0, 1, 130, 2, 0, 0, 1, 129,
        128, 0, 0, 0, 2, 0, 0, 0, 130, 2, 1, 1, 2, 2, 2, 129,
        128, 0, 0, 0, 0, 0, 0, 2, 129, 1, 2, 2, 1, 2, 2, 130,
        128, 2, 2, 130, 0, 0, 2, 2, 0, 0, 1, 2, 0, 0, 1, 129,
        128, 0, 1, 129, 0, 0, 1, 2, 0, 0, 2, 2, 0, 2, 2, 130,
        128, 1, 2, 0, 0, 129, 2, 0, 0, 1, 130, 0, 0, 1, 2, 0,
        128, 0, 0, 0, 1, 1, 129, 1, 2, 2, 130, 2, 0, 0, 0, 0,
        128, 1, 2, 0, 1, 2, 0, 1, 130, 0, 129, 2, 0, 1, 2, 0,
        128, 1, 2, 0, 2, 0, 1, 2, 129, 130, 0, 1, 0, 1, 2, 0,
        128, 0, 1, 1, 2, 2, 0, 0, 1, 1, 130, 2, 0, 0, 1, 129,
        128, 0, 1, 1, 1, 1, 130, 2, 2, 2, 0, 0, 0, 0, 1, 129,
        128, 1, 0, 129, 0, 1, 0, 1, 2, 2, 2, 2, 2, 2, 2, 130,
        128, 0, 0, 0, 0, 0, 0, 0, 130, 1, 2, 1, 2, 1, 2, 129,
        128, 0, 2, 2, 1, 129, 2, 2, 0, 0, 2, 2, 1, 1, 2, 130,
        128, 0, 2, 130, 0, 0, 1, 1, 0, 0, 2, 2, 0, 0, 1, 129,
        128, 2, 2, 0, 1, 2, 130, 1, 0, 2, 2, 0, 1, 2, 2, 129,
        128, 1, 0, 1, 2, 2, 130, 2, 2, 2, 2, 2, 0, 1, 0, 129,
        128, 0, 0, 0, 2, 1, 2, 1, 130, 1, 2, 1, 2, 1, 2, 129,
        128, 1, 0, 129, 0, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 130,
        128, 2, 2, 130, 0, 1, 1, 1, 0, 2, 2, 2, 0, 1, 1, 129,
        128, 0, 0, 2, 1, 129, 1, 2, 0, 0, 0, 2, 1, 1, 1, 130,
        128, 0, 0, 0, 2, 129, 1, 2, 2, 1, 1, 2, 2, 1, 1, 130,
        128, 2, 2, 2, 0, 129, 1, 1, 0, 1, 1, 1, 0, 2, 2, 130,
        128, 0, 0, 2, 1, 1, 1, 2, 129, 1, 1, 2, 0, 0, 0, 130,
        128, 1, 1, 0, 0, 129, 1, 0, 0, 1, 1, 0, 2, 2, 2, 130,
        128, 0, 0, 0, 0, 0, 0, 0, 2, 1, 129, 2, 2, 1, 1, 130,
        128, 1, 1, 0, 0, 129, 1, 0, 2, 2, 2, 2, 2, 2, 2, 130,
        128, 0, 2, 2, 0, 0, 1, 1, 0, 0, 129, 1, 0, 0, 2, 130,
        128, 0, 2, 2, 1, 1, 2, 2, 129, 1, 2, 2, 0, 0, 2, 130,
        128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 129, 1, 130,
        128, 0, 0, 130, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 129,
        128, 2, 2, 2, 1, 2, 2, 2, 0, 2, 2, 2, 129, 2, 2, 130,
        128, 1, 0, 129, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 130,
        128, 1, 1, 129, 2, 0, 1, 1, 130, 2, 0, 1, 2, 2, 2, 0,
    ];
}
