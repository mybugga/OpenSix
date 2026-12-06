using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>The supported 2D textures and their mip levels in a GTA V Xbox 360 XTD.</summary>
public sealed class XenonTextureDictionary
{
    public const uint ResourceVersion = 13;
    const uint VirtualBase = 0x50000000;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues => issues;
    readonly List<string> issues = [];

    public static XenonTextureDictionary Load(byte[] file)
    {
        if (file.Length < 16 || U32(file) != Rsc7Resource.Magic || U32(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("An Xbox 360 XTD requires a big-endian RSC7 version 13 resource.");

        return Read(Rsc7Resource.LoadXbox360(file), VirtualBase, allowShiftedLayout: true);
    }

    internal static XenonTextureDictionary ReadEmbedded(Rsc7Resource resource, uint pointer) =>
        Read(resource, pointer, allowShiftedLayout: false);

    static XenonTextureDictionary Read(Rsc7Resource resource, uint pointer, bool allowShiftedLayout)
    {
        int fieldOffset = ConsoleDictionaryHeader.Read(resource, pointer, allowShiftedLayout,
            out var hashes, out var pointers, "console texture dictionary");
        var result = new XenonTextureDictionary();
        for (int offset = 0; offset < pointers.Length; offset += 4)
        {
            string name = $"0x{U32(hashes[offset..]):X8}";
            try
            {
                var block = resource.Resolve(U32(pointers[offset..]), 0x3C + fieldOffset)[(0x20 + fieldOffset)..];
                uint namePointer = U32(block);
                if (namePointer is not (0 or uint.MaxValue) && resource.ReadString(namePointer) is { Length: > 0 } storedName)
                    name = storedName;
                result.Dictionary.Textures.Add(result.ReadTexture(resource, block, name));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                result.issues.Add($"{name}: {error.Message}");
            }
        }
        return result;
    }

    Texture ReadTexture(Rsc7Resource resource, ReadOnlySpan<byte> block, string name)
    {
        int width = U16(block[0x18..]);
        int height = U16(block[0x1A..]);
        if (width is < 1 or > 8192 || height is < 1 or > 8192)
            throw new InvalidDataException("Invalid texture dimensions.");

        // grcTextureXenonD3D9 points to a D3D texture whose fetch constant is at +0x20.
        var fetch = resource.Resolve(U32(block[0x14..]), 0x38)[0x20..];
        uint storage = U32(fetch);
        uint data = U32(fetch[4..]);
        uint mipStorage = U32(fetch[20..]);
        if ((mipStorage >> 9 & 3) != 1 || (data & 0x400) != 0)
            throw new InvalidDataException("Only regular 2D Xbox 360 textures are supported.");

        int colorFormat = (int)(data & 0x3F);
        var format = colorFormat switch
        {
            2 => TextureFormat.L8,
            3 => TextureFormat.A1R5G5B5,
            4 => TextureFormat.R5G6B5,
            6 => TextureFormat.A8R8G8B8,
            15 => TextureFormat.A4R4G4B4,
            18 => TextureFormat.DXT1,
            19 => TextureFormat.DXT3,
            20 => TextureFormat.DXT5,
            49 or 58 or 59 => TextureFormat.A8R8G8B8,
            _ => throw new InvalidDataException($"Unsupported Xbox 360 texture format 0x{colorFormat:X2}."),
        };
        int blockEdge = colorFormat is 18 or 19 or 20 or 49 or 58 or 59 ? 4 : 1;
        int stride = Texture.ComputeStride(format, width);
        int columns = (width + blockEdge - 1) / blockEdge;
        int rows = (height + blockEdge - 1) / blockEdge;
        int bytesPerBlock = colorFormat switch
        {
            49 => 16,
            58 or 59 => 8,
            _ => stride * blockEdge / columns,
        };

        int widthLog = 32 - BitOperations.LeadingZeroCount((uint)(width - 1));
        int heightLog = 32 - BitOperations.LeadingZeroCount((uint)(height - 1));
        int packedLevel = (mipStorage & 0x800) != 0 ? Math.Max(0, Math.Min(widthLog, heightLog) - 4) : int.MaxValue;
        var (sourceX, sourceY) = PackedMipPosition(0, packedLevel, widthLog, heightLog, blockEdge);
        int pitchTexels = (int)(storage >> 22 & 0x1FF) * 32;
        int pitchBlocks = pitchTexels == 0 ? columns + sourceX : pitchTexels / blockEdge;
        bool tiled = (storage & 0x80000000) != 0;
        if (tiled && colorFormat == 15)
            throw new InvalidDataException("Tiled A4R4G4B4 Xbox 360 textures are unsupported.");
        if (tiled)
            pitchBlocks = Align(pitchBlocks, 32);

        int byteSwap = (data >> 6 & 3) switch { 1 => 1, 2 => 3, 3 => 2, _ => 0 };
        var source = resource.ResolveToEnd(data & 0xFFFFF000);
        if (columns * rows * bytesPerBlock > source.Length)
            throw new InvalidDataException("The texture extends past the end of its resource segment.");
        byte[] pixels = new byte[Texture.GetLevelSize(format, width, height, 0)];
        ReadLevel(source, pixels, width, height, colorFormat, blockEdge, bytesPerBlock, pitchBlocks, sourceX, sourceY, byteSwap, tiled);
        var texture = new Texture { Name = name, Width = width, Height = height, Levels = 1, Stride = stride, Format = format, Data = pixels };

        uint mipAddress = mipStorage & 0xFFFFF000;
        int maxLevel = Math.Min((int)(U32(fetch[16..]) >> 6 & 15), BitOperations.Log2((uint)Math.Max(width, height)));
        if (mipAddress == 0 || maxLevel == 0)
            return texture;
        try
        {
            return ReadMipChain(resource.ResolveToEnd(mipAddress), texture, maxLevel, packedLevel, widthLog, heightLog,
                colorFormat, blockEdge, bytesPerBlock, byteSwap, tiled);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException)
        {
            issues.Add($"{name}: Only the base mip could be read. {error.Message}");
            return texture;
        }
    }

    static Texture ReadMipChain(ReadOnlySpan<byte> source, Texture texture, int maxLevel, int packedLevel,
        int widthLog, int heightLog, int colorFormat, int blockEdge, int blockSize, int byteSwap, bool tiled)
    {
        int lowerSize = 0, storedLowerSize = 0;
        for (int level = 1; level <= maxLevel; level++)
        {
            lowerSize = checked(lowerSize + texture.GetLevelSize(level));
            int width = Math.Max(1, texture.Width >> level);
            int height = Math.Max(1, texture.Height >> level);
            storedLowerSize = checked(storedLowerSize + BlockCount(width, blockEdge) * BlockCount(height, blockEdge) * blockSize);
        }
        if (storedLowerSize > source.Length)
            throw new InvalidDataException("The mip chain extends past the end of its resource segment.");
        byte[] pixels = new byte[checked(texture.Data.Length + lowerSize)];
        texture.Data.CopyTo(pixels, 0);
        int sourceOffset = 0;
        int outputOffset = texture.Data.Length;
        for (int level = 1; level <= maxLevel; level++)
        {
            // All levels in the tail use the first packed level's storage dimensions and offset.
            // Lower mips use power-of-two base dimensions, even when the texture is not a power of two.
            int storageLevel = Math.Min(level, packedLevel);
            int storageWidth = 1 << Math.Max(0, widthLog - storageLevel);
            int storageHeight = 1 << Math.Max(0, heightLog - storageLevel);
            int pitchBytes = Align((storageWidth + blockEdge - 1) / blockEdge, 32) * blockSize;
            if (!tiled)
                pitchBytes = Align(pitchBytes, 256);
            var (sourceX, sourceY) = PackedMipPosition(level, packedLevel, widthLog, heightLog, blockEdge);
            int width = Math.Max(1, texture.Width >> level);
            int height = Math.Max(1, texture.Height >> level);
            int outputSize = texture.GetLevelSize(level);
            if (sourceOffset >= source.Length)
                throw new InvalidDataException($"Mip {level} starts past the end of its resource segment.");
            ReadLevel(source[sourceOffset..], pixels.AsSpan(outputOffset, outputSize), width, height, colorFormat,
                blockEdge, blockSize, pitchBytes / blockSize, sourceX, sourceY, byteSwap, tiled);
            outputOffset += outputSize;

            if (level < packedLevel && level < maxLevel)
            {
                int storedRows = Align((storageHeight + blockEdge - 1) / blockEdge, 32);
                sourceOffset = checked(sourceOffset + Align(pitchBytes * storedRows, 4096));
            }
        }
        return texture with { Levels = maxLevel + 1, Data = pixels };
    }

    static void ReadLevel(ReadOnlySpan<byte> source, Span<byte> pixels, int width, int height, int colorFormat,
        int blockEdge, int blockSize, int pitchBlocks, int sourceX, int sourceY, int byteSwap, bool tiled)
    {
        int columns = BlockCount(width, blockEdge);
        int rows = BlockCount(height, blockEdge);
        if (colorFormat is not (49 or 58 or 59))
        {
            ReadPixels(source, pixels, columns, rows, blockSize, pitchBlocks, sourceX, sourceY, byteSwap, tiled);
            return;
        }

        byte[] blocks = new byte[columns * rows * blockSize];
        ReadPixels(source, blocks, columns, rows, blockSize, pitchBlocks, sourceX, sourceY, byteSwap, tiled);
        Span<byte> decoded = stackalloc byte[64];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                var block = blocks.AsSpan((row * columns + column) * blockSize, blockSize);
                ExpandBlock(block, decoded, colorFormat);
                int firstX = column * 4;
                int firstY = row * 4;
                int rowBytes = Math.Min(4, width - firstX) * 4;
                for (int y = 0; y < Math.Min(4, height - firstY); y++)
                {
                    int offset = ((firstY + y) * width + firstX) * 4;
                    decoded.Slice(y * 16, rowBytes).CopyTo(pixels[offset..]);
                }
            }
        }
    }

    static void ExpandBlock(ReadOnlySpan<byte> block, Span<byte> bgra, int colorFormat)
    {
        if (colorFormat == 49)
        {
            // DXN encodes X in the first block and Y in the second. The Xenon converter
            // expands them to unsigned RGB and reconstructs the positive normal Z.
            BcDecoder.SmoothAlpha(block, bgra, channel: 2, roundInterpolation: true);
            BcDecoder.SmoothAlpha(block[8..], bgra, channel: 1, roundInterpolation: true);
            for (int i = 0; i < bgra.Length; i += 4)
            {
                float x = bgra[i + 2] / 255f * 2 - 1;
                float y = bgra[i + 1] / 255f * 2 - 1;
                float z = (float)Math.Sqrt(Math.Max(0d, 1d - ((double)x * x + (double)y * y)));
                float expanded = z * 0.5f + 0.5f;
                bgra[i] = (byte)((double)expanded * 255);
                bgra[i + 3] = 255;
            }
            return;
        }

        // Standalone DXT3/DXT5 alpha expands to opaque grayscale.
        if (colorFormat == 59)
            BcDecoder.SmoothAlpha(block, bgra, channel: 3, roundInterpolation: true);
        else
            BcDecoder.SharpAlpha(block, bgra);
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra.Slice(i, 3).Fill(bgra[i + 3]);
            bgra[i + 3] = 255;
        }
    }

    static int BlockCount(int dimension, int edge) => (dimension + edge - 1) / edge;

    static (int X, int Y) PackedMipPosition(int level, int packedLevel, int widthLog, int heightLog, int blockEdge)
    {
        if (level < packedLevel)
            return (0, 0);
        int index = level - packedLevel;
        bool early = index < 3;
        int offset = early ? 16 >> index : (1 << (Math.Max(widthLog, heightLog) - packedLevel)) >> (index - 2);
        // The first three packed levels occupy one axis and the smallest levels occupy the other.
        return (widthLog <= heightLog) == early ? (offset / blockEdge, 0) : (0, offset / blockEdge);
    }

    static void ReadPixels(ReadOnlySpan<byte> source, Span<byte> pixels, int columns, int rows, int blockSize, int pitchBlocks,
        int sourceX, int sourceY, int byteSwap, bool tiled)
    {
        int rowSize = columns * blockSize;
        if (pitchBlocks < sourceX + columns)
            throw new InvalidDataException("The stored pitch is shorter than a texture row.");

        int blockSizeShift = BitOperations.Log2((uint)blockSize);
        for (int y = 0; y < rows; y++)
        {
            int sy = y + sourceY;
            var output = pixels.Slice(y * rowSize, rowSize);
            if (!tiled && byteSwap == 0)
            {
                int start = (sy * pitchBlocks + sourceX) * blockSize;
                if (start > source.Length - rowSize)
                    throw new InvalidDataException("The texture extends past the end of its resource segment.");
                source.Slice(start, rowSize).CopyTo(output);
                continue;
            }

            for (int x = 0; x < columns; x++)
            {
                int sx = x + sourceX;
                int offset = tiled ? TiledOffset(sx, sy, pitchBlocks, blockSizeShift) : (sy * pitchBlocks + sx) * blockSize;
                int lastByte = offset + blockSize - 1;
                if ((lastByte | byteSwap) >= source.Length)
                    throw new InvalidDataException("The texture extends past the end of its resource segment.");
                for (int i = 0; i < blockSize; i++)
                    output[x * blockSize + i] = source[(offset + i) ^ byteSwap];
            }
        }
    }

    // Xenos 2D surfaces are tiled in 32×32 blocks. The address interleaves the
    // bytes inside a tile with its memory pipe and bank selection.
    static int TiledOffset(int x, int y, int pitch, int blockSizeShift)
    {
        int tile = (y / 32) * (pitch / 32) + x / 32;
        int localBlock = (((y / 2) & 7) << 3) | (x & 7);
        int address = ((tile << 6) | localBlock) << blockSizeShift;
        int bank = (y / 16) & 1;
        int pipe = ((x / 8) & 3) ^ (((y / 8) & 1) << 1);
        return (address & 15) | ((address & 16) << 1) | ((address & 224) << 3) |
            ((address & ~255) << 4) | ((y & 1) << 4) | (pipe << 6) | (bank << 11);
    }

    static int Align(int value, int alignment) => checked(value + alignment - 1) & -alignment;
    static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
    static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
}
