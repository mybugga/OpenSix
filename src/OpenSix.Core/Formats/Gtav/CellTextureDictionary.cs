using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>The supported 1D and 2D textures and their mip levels in a GTA V PlayStation 3 CTD.</summary>
public sealed class CellTextureDictionary
{
    public const uint ResourceVersion = 13;
    const uint VirtualBase = 0x50000000;
    const byte Linear = 0x20;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues => issues;
    readonly List<string> issues = [];

    public static CellTextureDictionary Load(byte[] file)
    {
        if (file.Length < 16 || U32(file) != Rsc7Resource.Magic || U32(file.AsSpan(4)) != ResourceVersion)
            throw new InvalidDataException("A PlayStation 3 CTD requires a big-endian RSC7 version 13 resource.");

        var resource = Rsc7Resource.LoadBigEndian(file);
        int fieldOffset = ConsoleDictionaryHeader.Read(resource, VirtualBase, allowShiftedLayout: true,
            out var hashes, out var pointers, "console texture dictionary");
        var result = new CellTextureDictionary();
        for (int offset = 0; offset < pointers.Length; offset += 4)
        {
            string name = $"0x{U32(hashes[offset..]):X8}";
            try
            {
                // The serialized grcTextureGCM embeds CellGcmTexture at +0x08.
                var descriptor = resource.Resolve(U32(pointers[offset..]), 0x24 + fieldOffset)[(0x08 + fieldOffset)..];
                uint namePointer = U32(descriptor[0x18..]);
                if (namePointer is not (0 or uint.MaxValue) && resource.ReadString(namePointer) is { Length: > 0 } storedName)
                    name = storedName;
                result.Dictionary.Textures.Add(ReadTexture(resource, descriptor, name));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                result.issues.Add($"{name}: {error.Message}");
            }
        }
        return result;
    }

    static Texture ReadTexture(Rsc7Resource resource, ReadOnlySpan<byte> descriptor, string name)
    {
        int width = U16(descriptor[8..]);
        int height = U16(descriptor[10..]);
        int levels = descriptor[1];
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || levels == 0 ||
            levels > BitOperations.Log2((uint)Math.Max(width, height)) + 1)
            throw new InvalidDataException("Invalid dimensions or mip count.");
        int dimension = descriptor[2];
        if (dimension is not (1 or 2) || descriptor[3] != 0 || U16(descriptor[12..]) > 1)
            throw new InvalidDataException("Only 1D and 2D PlayStation 3 textures are supported.");
        if (dimension == 1 && height != 1)
            throw new InvalidDataException("A one-dimensional PlayStation 3 texture requires a single row.");

        int colorFormat = descriptor[0] & 0x9F;
        bool linear = (descriptor[0] & Linear) != 0;
        var format = colorFormat switch
        {
            0x81 => TextureFormat.L8,
            0x82 => TextureFormat.A1R5G5B5,
            0x83 => TextureFormat.A4R4G4B4,
            0x84 => TextureFormat.R5G6B5,
            0x85 => TextureFormat.A8R8G8B8,
            0x86 => TextureFormat.DXT1,
            0x87 => TextureFormat.DXT3,
            0x88 => TextureFormat.DXT5,
            0x94 => TextureFormat.L16,
            _ => throw new InvalidDataException($"Unsupported Cell GCM color format 0x{colorFormat:X2}."),
        };
        // The native converter copies packed RGB words directly. Morton order matches row order for up to two columns or one row.
        if (!linear && width > 2 && height > 1 && format is (TextureFormat.A1R5G5B5 or TextureFormat.A4R4G4B4 or TextureFormat.R5G6B5))
            throw new InvalidDataException($"Swizzled {format} PlayStation 3 textures are unsupported.");

        int stride = Texture.ComputeStride(format, width);
        int pitch = linear ? checked((int)U32(descriptor[16..])) : 0;
        var source = resource.ResolveToEnd(U32(descriptor[20..]));
        byte[] pixels = ReadMipChain(source, format, width, height, levels, linear, pitch);
        return new Texture { Name = name, Width = width, Height = height, Levels = levels, Stride = stride, Format = format, Data = pixels };
    }

    static byte[] ReadMipChain(ReadOnlySpan<byte> source, TextureFormat format, int width, int height, int levels, bool linear, int pitch)
    {
        bool compressed = format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5;
        int blockEdge = compressed ? 4 : 1;
        int bytesPerPixel = compressed ? 1 : Texture.ComputeStride(format, width) / width;
        if (!linear && !compressed && (!BitOperations.IsPow2(width) || !BitOperations.IsPow2(height)))
            throw new InvalidDataException("A swizzled texture requires power-of-two dimensions.");
        if (linear && pitch == 0 && levels > 1)
            throw new InvalidDataException("A linear mip chain needs a stored row pitch.");

        int packedLength = 0;
        for (int level = 0; level < levels; level++)
            packedLength += Texture.GetLevelSize(format, width, height, level);
        var pixels = new byte[packedLength];

        // Cell uses the same row pitch for every linear mip. Tightly packed textures use each mip's dimensions.
        // The end of each level is the start of the next level, including the padding on linear rows.
        var destination = pixels.AsSpan();
        for (int level = 0; level < levels; level++)
        {
            int mipWidth = Math.Max(1, width >> level);
            int mipHeight = Math.Max(1, height >> level);
            int rowSize = Texture.ComputeStride(format, mipWidth) * blockEdge;
            int rows = (mipHeight + blockEdge - 1) / blockEdge;
            int storedPitch = pitch == 0 ? rowSize : pitch;
            if (storedPitch < rowSize)
                throw new InvalidDataException("The stored pitch is shorter than a texture row.");
            int storedLength = checked(level + 1 < levels ? storedPitch * rows : storedPitch * (rows - 1) + rowSize);
            if (storedLength > source.Length)
                throw new InvalidDataException($"Mip {level} extends past the end of its resource segment.");

            int size = rowSize * rows;
            var mip = destination[..size];
            if (!linear && !compressed)
                CopySwizzled(source, mip, mipWidth, mipHeight, bytesPerPixel);
            else if (storedPitch == rowSize)
                source[..size].CopyTo(mip);
            else
                for (int row = 0; row < rows; row++)
                    source.Slice(row * storedPitch, rowSize).CopyTo(mip[(row * rowSize)..]);
            source = source[storedLength..];
            destination = destination[size..];
        }

        // The native Cell converter swaps ARGB8 and L16. Packed 16-bit RGB and BC data take its direct-copy path.
        if (format is TextureFormat.A8R8G8B8 or TextureFormat.L16)
        {
            for (int at = 0; at < pixels.Length; at += bytesPerPixel)
                pixels.AsSpan(at, bytesPerPixel).Reverse();
        }
        return pixels;
    }

    static void CopySwizzled(ReadOnlySpan<byte> source, Span<byte> pixels, int width, int height, int bytesPerPixel)
    {
        int widthBits = BitOperations.Log2((uint)width);
        int heightBits = BitOperations.Log2((uint)height);
        var columns = new int[width];
        for (int x = 0; x < width; x++)
            columns[x] = MortonIndex(x, 0, widthBits, heightBits);
        for (int y = 0; y < height; y++)
        {
            int row = MortonIndex(0, y, widthBits, heightBits);
            for (int x = 0; x < width; x++)
                source.Slice((row | columns[x]) * bytesPerPixel, bytesPerPixel)
                    .CopyTo(pixels[((y * width + x) * bytesPerPixel)..]);
        }
    }

    static int MortonIndex(int x, int y, int widthBits, int heightBits)
    {
        int index = 0;
        int shift = 0;
        for (int bit = 0; bit < Math.Max(widthBits, heightBits); bit++)
        {
            if (bit < widthBits)
                index |= ((x >> bit) & 1) << shift++;
            if (bit < heightBits)
                index |= ((y >> bit) & 1) << shift++;
        }
        return index;
    }

    static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
    static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);
}
