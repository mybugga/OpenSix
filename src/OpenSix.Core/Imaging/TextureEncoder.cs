using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.Core.Imaging;

/// <summary>Encodes regular, tightly packed BGRA pixels into a GTA V texture and its mip chain.</summary>
public static class TextureEncoder
{
    public const int MaximumDimension = 16384;

    public static Texture Encode(string name, int width, int height, ReadOnlySpan<byte> bgra, TextureFormat format, int levels)
    {
        if (width is < 1 or > MaximumDimension || height is < 1 or > MaximumDimension)
            throw new InvalidDataException("Invalid texture size.");
        if (bgra.Length != width * height * 4)
            throw new InvalidDataException("The BGRA pixel data does not match the texture size.");
        if (levels < 1 || levels > BitOperations.Log2((uint)Math.Max(width, height)) + 1)
            throw new InvalidDataException("The requested mip count does not fit the texture dimensions.");

        bool blockCompressed = format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5
            or TextureFormat.ATI1 or TextureFormat.ATI2 or TextureFormat.BC7;
        if (!blockCompressed && format is not (TextureFormat.A8R8G8B8 or TextureFormat.X8R8G8B8 or TextureFormat.A8B8G8R8 or
            TextureFormat.R5G6B5 or TextureFormat.A1R5G5B5 or TextureFormat.A8 or TextureFormat.L8 or TextureFormat.L16))
            throw new InvalidDataException($"The {format} texture format cannot be encoded from an image.");

        int length = 0;
        for (int level = 0; level < levels; level++)
            length = checked(length + Texture.GetLevelSize(format, width, height, level));
        var data = new byte[length];
        int offset = 0, mipWidth = width, mipHeight = height;
        ReadOnlySpan<byte> pixels = bgra;
        bool useAlpha = format is not (TextureFormat.ATI1 or TextureFormat.ATI2 or TextureFormat.X8R8G8B8 or
            TextureFormat.R5G6B5 or TextureFormat.L8 or TextureFormat.L16);
        for (int level = 0; level < levels; level++)
        {
            int size = Texture.GetLevelSize(format, width, height, level);
            if (blockCompressed)
                EncodeBlocks(pixels, mipWidth, mipHeight, format, data.AsSpan(offset, size));
            else
                EncodeLinear(pixels, format, data.AsSpan(offset, size));
            offset += size;

            if (level + 1 < levels)
            {
                int nextWidth = Math.Max(1, mipWidth / 2), nextHeight = Math.Max(1, mipHeight / 2);
                pixels = Downsample(pixels, mipWidth, mipHeight, nextWidth, nextHeight, useAlpha);
                mipWidth = nextWidth;
                mipHeight = nextHeight;
            }
        }

        return new Texture
        {
            Name = name, Width = width, Height = height, Levels = levels, Format = format,
            Stride = Texture.ComputeStride(format, width), Data = data,
        };
    }

    /// <summary>Changes the format and mip count of a regular texture, preserving existing levels wherever possible.</summary>
    public static Texture Reformat(Texture texture, TextureFormat format, int levels)
    {
        if (texture.SurfaceCount != 1 || texture.IsCubeMap || texture.IsVolume || texture.Width is < 1 or > MaximumDimension ||
            texture.Height is < 1 or > MaximumDimension)
            throw new InvalidDataException("The requested properties do not fit a regular texture.");
        int maximumLevels = BitOperations.Log2((uint)Math.Max(texture.Width, texture.Height)) + 1;
        if (texture.Levels < 1 || texture.Levels > maximumLevels || levels < 1 || levels > maximumLevels)
            throw new InvalidDataException("The requested mip count does not fit the texture dimensions.");

        bool sameFormat = format == texture.Format;
        if (sameFormat && levels == texture.Levels)
            return texture;
        int length = 0;
        for (int level = 0; level < levels; level++)
            length = checked(length + Texture.GetLevelSize(format, texture.Width, texture.Height, level));
        var data = new byte[length];
        int available = Math.Min(levels, texture.Levels);
        int offset = 0;
        for (int level = 0; level < available; level++)
        {
            int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
            int size = Texture.GetLevelSize(format, width, height, 0);
            bool extend = level == available - 1 && available < levels;
            if (sameFormat)
                texture.Data.AsSpan(texture.GetLevelOffset(level), size).CopyTo(data.AsSpan(offset));
            if (extend || !sameFormat)
            {
                int encodeCount = extend ? 1 + levels - available : 1;
                var pixels = BcDecoder.DecodeToBgra(texture, level);
                var encoded = Encode(texture.Name, width, height, pixels, format, encodeCount);
                int skip = sameFormat ? size : 0;
                encoded.Data.AsSpan(skip).CopyTo(data.AsSpan(offset + skip));
            }
            offset += size;
        }
        return texture with
        {
            Data = data,
            Format = format,
            DxgiFormat = sameFormat ? texture.DxgiFormat : null,
            Levels = levels,
            Stride = Texture.ComputeStride(format, texture.Width),
        };
    }

    static void EncodeLinear(ReadOnlySpan<byte> pixels, TextureFormat format, Span<byte> data)
    {
        if (format == TextureFormat.A8R8G8B8)
        {
            pixels.CopyTo(data);
            return;
        }
        for (int i = 0, p = 0; p < pixels.Length; i++, p += 4)
        {
            int b = pixels[p], g = pixels[p + 1], r = pixels[p + 2], a = pixels[p + 3];
            switch (format)
            {
                case TextureFormat.X8R8G8B8:
                    data[p] = (byte)b;
                    data[p + 1] = (byte)g;
                    data[p + 2] = (byte)r;
                    data[p + 3] = 255;
                    break;
                case TextureFormat.A8B8G8R8:
                    data[p] = (byte)r;
                    data[p + 1] = (byte)g;
                    data[p + 2] = (byte)b;
                    data[p + 3] = (byte)a;
                    break;
                case TextureFormat.A1R5G5B5:
                    var packed = (ushort)((a >= 128 ? 0x8000 : 0) | Scale(r, 31) << 10 | Scale(g, 31) << 5 | Scale(b, 31));
                    BinaryPrimitives.WriteUInt16LittleEndian(data[(i * 2)..], packed);
                    break;
                case TextureFormat.R5G6B5:
                    var rgb565 = (ushort)(Scale(r, 31) << 11 | Scale(g, 63) << 5 | Scale(b, 31));
                    BinaryPrimitives.WriteUInt16LittleEndian(data[(i * 2)..], rgb565);
                    break;
                case TextureFormat.A8:
                    data[i] = (byte)a;
                    break;
                case TextureFormat.L8:
                    data[i] = (byte)((77 * r + 150 * g + 29 * b + 128) >> 8);
                    break;
                case TextureFormat.L16:
                    int luminance = (77 * r + 150 * g + 29 * b) * 257;
                    BinaryPrimitives.WriteUInt16LittleEndian(data[(i * 2)..], (ushort)((luminance + 128) >> 8));
                    break;
            }
        }
    }

    static int Scale(int value, int max) => (value * max + 127) / 255;

    // A box filter with exact overlap weights also handles mip levels of odd-sized images.
    // Alpha-bearing color is filtered in premultiplied form and stored as straight BGRA again.
    static byte[] Downsample(ReadOnlySpan<byte> pixels, int width, int height, int nextWidth, int nextHeight, bool useAlpha)
    {
        var result = new byte[nextWidth * nextHeight * 4];
        for (int y = 0; y < nextHeight; y++)
            for (int x = 0; x < nextWidth; x++)
            {
                int left = x * width, right = left + width;
                int top = y * height, bottom = top + height;
                long weightSum = 0, alpha = 0;
                long b = 0, g = 0, r = 0, premultBlue = 0, premultGreen = 0, premultRed = 0;
                for (int sy = top / nextHeight; sy <= (bottom - 1) / nextHeight; sy++)
                {
                    int weighY = Math.Min(bottom, (sy + 1) * nextHeight) - Math.Max(top, sy * nextHeight);
                    for (int sx = left / nextWidth; sx <= (right - 1) / nextWidth; sx++)
                    {
                        int weighX = Math.Min(right, (sx + 1) * nextWidth) - Math.Max(left, sx * nextWidth);
                        long weight = (long)weighX * weighY;
                        int p = (sy * width + sx) * 4;
                        long weightedAlpha = pixels[p + 3] * weight;
                        weightSum += weight;
                        alpha += weightedAlpha;
                        b += pixels[p] * weight;
                        g += pixels[p + 1] * weight;
                        r += pixels[p + 2] * weight;
                        if (useAlpha)
                        {
                            premultBlue += pixels[p] * weightedAlpha;
                            premultGreen += pixels[p + 1] * weightedAlpha;
                            premultRed += pixels[p + 2] * weightedAlpha;
                        }
                    }
                }
                int dest = (y * nextWidth + x) * 4;
                bool premultiplied = useAlpha && alpha != 0;
                long colorWeight = premultiplied ? alpha : weightSum;
                result[dest] = Average(premultiplied ? premultBlue : b, colorWeight);
                result[dest + 1] = Average(premultiplied ? premultGreen : g, colorWeight);
                result[dest + 2] = Average(premultiplied ? premultRed : r, colorWeight);
                result[dest + 3] = Average(alpha, weightSum);
            }
        return result;
    }

    static byte Average(long sum, long weight) => (byte)((sum + weight / 2) / weight);

    // Rows of blocks are independent: large textures (vehicle atlases of 8192 pixels) are encoded on every core.
    static void EncodeBlocks(ReadOnlySpan<byte> pixels, int width, int height, TextureFormat format, Span<byte> output)
    {
        int blockSize = format is TextureFormat.DXT1 or TextureFormat.ATI1 ? 8 : 16;
        int rowBytes = (width + 3) / 4 * blockSize, rows = (height + 3) / 4;
        if (rows * rowBytes < 1 << 20)
        {
            for (int row = 0; row < rows; row++)
                EncodeBlockRow(pixels, width, height, format, row, output.Slice(row * rowBytes, rowBytes));
            return;
        }
        var source = pixels.ToArray();
        var target = new byte[rows * rowBytes];
        Parallel.For(0, rows, row => EncodeBlockRow(source, width, height, format, row, target.AsSpan(row * rowBytes, rowBytes)));
        target.CopyTo(output);
    }

    static void EncodeBlockRow(ReadOnlySpan<byte> pixels, int width, int height, TextureFormat format, int row, Span<byte> output)
    {
        int blockSize = format is TextureFormat.DXT1 or TextureFormat.ATI1 ? 8 : 16;
        Span<Vector4> block = stackalloc Vector4[16];
        int by = row * 4;
        for (int bx = 0, offset = 0; bx < width; bx += 4, offset += blockSize)
        {
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                {
                    int p = (Math.Min(by + y, height - 1) * width + Math.Min(bx + x, width - 1)) * 4;
                    block[y * 4 + x] = new Vector4(pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]);
                }

            var encoded = output.Slice(offset, blockSize);
            switch (format)
            {
                case TextureFormat.DXT1:
                    EncodeColorBlock(block, encoded, allowTransparency: true);
                    break;
                case TextureFormat.DXT3:
                    ulong alpha = 0;
                    for (int i = 0; i < 16; i++)
                        alpha |= (ulong)Scale((int)block[i].W, 15) << (i * 4);
                    BinaryPrimitives.WriteUInt64LittleEndian(encoded, alpha);
                    EncodeColorBlock(block, encoded[8..], allowTransparency: false);
                    break;
                case TextureFormat.DXT5:
                    EncodeChannelBlock(block, 3, encoded);
                    EncodeColorBlock(block, encoded[8..], allowTransparency: false);
                    break;
                case TextureFormat.ATI1:
                    EncodeChannelBlock(block, 2, encoded);
                    break;
                case TextureFormat.ATI2:
                    EncodeChannelBlock(block, 2, encoded);
                    EncodeChannelBlock(block, 1, encoded[8..]);
                    break;
                case TextureFormat.BC7:
                    EncodeBc7Block(block, encoded);
                    break;
            }
        }
    }

    static void EncodeColorBlock(ReadOnlySpan<Vector4> block, Span<byte> output, bool allowTransparency)
    {
        bool transparent = false;
        if (allowTransparency)
            foreach (var pixel in block)
                transparent |= pixel.W < 128;
        var (low, high) = FindEndpoints(block, includeAlpha: false, skipTransparent: transparent);
        ushort a = Rgb565(low), b = Rgb565(high);
        if ((a > b) == transparent)
            (a, b) = (b, a);

        Vector4 p0 = Expand565(a), p1 = Expand565(b);
        Span<Vector4> palette = stackalloc Vector4[4];
        palette[0] = p0;
        palette[1] = p1;
        palette[2] = transparent ? (p0 + p1) * 0.5f : (2 * p0 + p1) / 3;
        palette[3] = (p0 + 2 * p1) / 3;

        uint indices = 0;
        for (int i = 0; i < block.Length; i++)
        {
            int index = transparent && block[i].W < 128
                ? 3 : FindClosest(block[i], palette[..(transparent ? 3 : 4)]);
            indices |= (uint)index << (i * 2);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(output, a);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], b);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], indices);
    }

    static ushort Rgb565(Vector4 bgra) =>
        (ushort)(Scale((int)bgra.Z, 31) << 11 | Scale((int)bgra.Y, 63) << 5 | Scale((int)bgra.X, 31));

    static Vector4 Expand565(ushort packed)
    {
        int b = packed & 31, g = (packed >> 5) & 63, r = packed >> 11;
        return new Vector4((b << 3) | (b >> 2), (g << 2) | (g >> 4), (r << 3) | (r >> 2), 255);
    }

    // Project onto the dominant direction of the block's color covariance to pick its endpoint samples.
    static (Vector4 Low, Vector4 High) FindEndpoints(ReadOnlySpan<Vector4> block, bool includeAlpha, bool skipTransparent = false)
    {
        Vector4 min = new(255), max = Vector4.Zero, mean = Vector4.Zero;
        int count = 0;
        foreach (var pixel in block)
        {
            if (skipTransparent && pixel.W < 128)
                continue;
            min = Vector4.Min(min, pixel);
            max = Vector4.Max(max, pixel);
            mean += pixel;
            count++;
        }
        if (count == 0)
            return default;

        mean /= count;
        var spread = max - min;
        int component = spread.X >= spread.Y ? 0 : 1;
        if (spread.Z > spread[component])
            component = 2;
        if (includeAlpha && spread.W > spread[component])
            component = 3;
        if (spread[component] == 0)
            return (min, min);

        var direction = Vector4.Zero;
        direction[component] = 1;
        for (int pass = 0; pass < 3; pass++)
        {
            var next = Vector4.Zero;
            foreach (var pixel in block)
            {
                if (skipTransparent && pixel.W < 128)
                    continue;
                var centered = pixel - mean;
                if (!includeAlpha)
                    centered.W = 0;
                next += centered * Vector4.Dot(centered, direction);
            }
            direction = Vector4.Normalize(next);
        }

        Vector4 low = min, high = max;
        float lowScore = float.PositiveInfinity, highScore = float.NegativeInfinity;
        foreach (var pixel in block)
        {
            if (skipTransparent && pixel.W < 128)
                continue;
            float score = Vector4.Dot(pixel, direction);
            if (score < lowScore)
            {
                low = pixel;
                lowScore = score;
            }
            if (score > highScore)
            {
                high = pixel;
                highScore = score;
            }
        }
        return (low, high);
    }

    static int FindClosest(Vector4 pixel, ReadOnlySpan<Vector4> palette)
    {
        int closest = 0;
        float leastError = float.PositiveInfinity;
        for (int i = 0; i < palette.Length; i++)
        {
            float error = Vector4.DistanceSquared(palette[i], pixel);
            if (error < leastError)
            {
                closest = i;
                leastError = error;
            }
        }
        return closest;
    }

    static void EncodeChannelBlock(ReadOnlySpan<Vector4> block, int channel, Span<byte> output)
    {
        int min = 255, max = 0, innerMin = 255, innerMax = 0;
        foreach (var pixel in block)
        {
            int value = (int)pixel[channel];
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            if (value is > 0 and < 255)
            {
                innerMin = Math.Min(innerMin, value);
                innerMax = Math.Max(innerMax, value);
            }
        }

        var best = ChannelCandidate(block, channel, max, min);
        if ((min == 0 || max == 255) && innerMin <= innerMax)
        {
            var other = ChannelCandidate(block, channel, innerMin, innerMax);
            if (other.Error < best.Error)
                best = other;
        }
        BinaryPrimitives.WriteUInt64LittleEndian(output, best.Bits);
    }

    static (int Error, ulong Bits) ChannelCandidate(ReadOnlySpan<Vector4> block, int channel, int first, int second)
    {
        Span<int> palette = stackalloc int[8];
        palette[0] = first;
        palette[1] = second;
        int divisor = first > second ? 7 : 5;
        for (int step = 1; step < divisor; step++)
            palette[step + 1] = ((divisor - step) * first + step * second) / divisor;
        if (divisor == 5)
        {
            palette[6] = 0;
            palette[7] = 255;
        }

        ulong bits = (ulong)(first | second << 8);
        int error = 0;
        for (int i = 0; i < block.Length; i++)
        {
            int value = (int)block[i][channel];
            int closest = 0, delta = 256;
            for (int j = 0; j < palette.Length; j++)
            {
                int candidate = Math.Abs(palette[j] - value);
                if (candidate < delta)
                {
                    closest = j;
                    delta = candidate;
                }
            }
            error += delta * delta;
            bits |= (ulong)closest << (16 + i * 3);
        }
        return (error, bits);
    }

    // BC7 mode 6 encodes one subset with RGBA endpoints and 4-bit selectors.
    static void EncodeBc7Block(ReadOnlySpan<Vector4> block, Span<byte> output)
    {
        ReadOnlySpan<int> weights = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
        int minAlpha = 255, maxAlpha = 0;
        foreach (var pixel in block)
        {
            minAlpha = Math.Min(minAlpha, (int)pixel.W);
            maxAlpha = Math.Max(maxAlpha, (int)pixel.W);
        }
        var (low, high) = FindEndpoints(block, includeAlpha: true);
        bool fixedAlpha = minAlpha is 0 or 255 && minAlpha == maxAlpha;
        Vector4 first = QuantizeBc7Endpoint(low, fixedAlpha), second = QuantizeBc7Endpoint(high, fixedAlpha);
        Span<Vector4> palette = stackalloc Vector4[16];
        for (int i = 0; i < weights.Length; i++)
            palette[i] = InterpolateBc7(first, second, weights[i]);
        Span<int> indices = stackalloc int[16];
        float error = 0;
        for (int i = 0; i < block.Length; i++)
        {
            indices[i] = FindClosest(block[i], palette);
            error += Vector4.DistanceSquared(block[i], palette[indices[i]]);
        }

        if (minAlpha != maxAlpha && error > 0)
        {
            var (separateBits, separateError) = EncodeBc7SeparateAlpha(block, minAlpha, maxAlpha);
            if (separateError < error)
            {
                BinaryPrimitives.WriteUInt128LittleEndian(output, separateBits);
                return;
            }
        }

        // The first texel stores only the low three selector bits. Reverse the endpoints if needed.
        if (indices[0] >= 8)
        {
            (first, second) = (second, first);
            for (int i = 0; i < indices.Length; i++)
                indices[i] = 15 - indices[i];
        }

        UInt128 bits = 1 << 6;
        int offset = 7;
        for (int channel = 2; channel >= 0; channel--)
        {
            WriteBits(ref bits, ref offset, (int)first[channel] >> 1, 7);
            WriteBits(ref bits, ref offset, (int)second[channel] >> 1, 7);
        }
        WriteBits(ref bits, ref offset, (int)first.W >> 1, 7);
        WriteBits(ref bits, ref offset, (int)second.W >> 1, 7);
        WriteBits(ref bits, ref offset, (int)first.X & 1, 1);
        WriteBits(ref bits, ref offset, (int)second.X & 1, 1);
        for (int i = 0; i < indices.Length; i++)
            WriteBits(ref bits, ref offset, indices[i], i == 0 ? 3 : 4);
        BinaryPrimitives.WriteUInt128LittleEndian(output, bits);
    }

    // BC7 mode 5 gives color and alpha their own 2-bit selectors.
    static (UInt128 Bits, float Error) EncodeBc7SeparateAlpha(ReadOnlySpan<Vector4> block, int minAlpha, int maxAlpha)
    {
        ReadOnlySpan<int> weights = [0, 21, 43, 64];
        var (first, second) = FindEndpoints(block, includeAlpha: false);
        first.W = second.W = 0;
        for (int channel = 0; channel < 3; channel++)
        {
            int low = (int)first[channel] >> 1, high = (int)second[channel] >> 1;
            first[channel] = (low << 1) | (low >> 6);
            second[channel] = (high << 1) | (high >> 6);
        }
        Span<Vector4> colorPalette = stackalloc Vector4[4];
        Span<int> alphaPalette = stackalloc int[4];
        Span<int> colors = stackalloc int[16];
        Span<int> alphas = stackalloc int[16];
        for (int i = 0; i < weights.Length; i++)
        {
            colorPalette[i] = InterpolateBc7(first, second, weights[i]);
            alphaPalette[i] = (minAlpha * (64 - weights[i]) + maxAlpha * weights[i] + 32) / 64;
        }

        float error = 0;
        for (int i = 0; i < block.Length; i++)
        {
            var pixel = block[i];
            int alpha = (int)pixel.W;
            pixel.W = 0;
            colors[i] = FindClosest(pixel, colorPalette);
            error += Vector4.DistanceSquared(pixel, colorPalette[colors[i]]);
            int bestAlphaError = 256;
            for (int j = 0; j < alphaPalette.Length; j++)
            {
                int candidate = Math.Abs(alpha - alphaPalette[j]);
                if (candidate < bestAlphaError)
                {
                    bestAlphaError = candidate;
                    alphas[i] = j;
                }
            }
            error += bestAlphaError * bestAlphaError;
        }

        bool reverseColor = colors[0] >= 2, reverseAlpha = alphas[0] >= 2;
        if (reverseColor)
            (first, second) = (second, first);
        if (reverseAlpha)
            (minAlpha, maxAlpha) = (maxAlpha, minAlpha);

        UInt128 bits = 1 << 5;
        int offset = 8; // Rotation is zero, preserving the original alpha channel.
        for (int channel = 2; channel >= 0; channel--)
        {
            WriteBits(ref bits, ref offset, (int)first[channel] >> 1, 7);
            WriteBits(ref bits, ref offset, (int)second[channel] >> 1, 7);
        }
        WriteBits(ref bits, ref offset, minAlpha, 8);
        WriteBits(ref bits, ref offset, maxAlpha, 8);
        for (int i = 0; i < block.Length; i++)
            WriteBits(ref bits, ref offset, reverseColor ? 3 - colors[i] : colors[i], i == 0 ? 1 : 2);
        for (int i = 0; i < block.Length; i++)
            WriteBits(ref bits, ref offset, reverseAlpha ? 3 - alphas[i] : alphas[i], i == 0 ? 1 : 2);
        return (bits, error);
    }

    static Vector4 InterpolateBc7(Vector4 first, Vector4 second, int weight)
    {
        var value = (first * (64 - weight) + second * weight + new Vector4(32)) / 64;
        return new Vector4((int)value.X, (int)value.Y, (int)value.Z, (int)value.W);
    }

    static Vector4 QuantizeBc7Endpoint(Vector4 value, bool fixedAlpha)
    {
        int b = (int)value.X, g = (int)value.Y, r = (int)value.Z, a = (int)value.W;
        int odd = (b & 1) + (g & 1) + (r & 1) + (a & 1);
        int p = fixedAlpha || odd == 2 ? a & 1 : odd > 2 ? 1 : 0;
        return new Vector4((b & ~1) | p, (g & ~1) | p, (r & ~1) | p, (a & ~1) | p);
    }

    static void WriteBits(ref UInt128 bits, ref int offset, int value, int count)
    {
        bits |= (UInt128)(uint)value << offset;
        offset += count;
    }
}
