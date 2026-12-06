using System.Buffers.Binary;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Rdr2;

/// <summary>A PC texture dictionary with its padded RSC8 mip rows repacked for preview and export.</summary>
public sealed class Rdr2TextureDictionary
{
    public const byte ResourceVersion = 2;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues { get; }

    Rdr2TextureDictionary(Rsc8Resource resource, ulong root)
    {
        if (resource.Version is not (ResourceVersion or TextureDictionary.Gen9ResourceVersion or TextureDictionary.ResourceVersion))
            throw new InvalidDataException($"Unsupported RDR2 texture dictionary version {resource.Version}.");

        var header = resource.Resolve(root, 0x40);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[0x38..]);
        if (count > 4096)
            throw new InvalidDataException("The RDR2 texture count exceeds the supported range.");
        var issues = new List<string>();
        Issues = issues;
        if (count == 0)
            return;
        var textures = resource.Resolve(BinaryPrimitives.ReadUInt64LittleEndian(header[0x30..]), count * 8);
        for (int i = 0; i < count; i++)
        {
            try
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(textures[(i * 8)..]);
                Dictionary.Textures.Add(resource.Version == TextureDictionary.ResourceVersion
                    ? ReadLegacy(resource, pointer) : ReadTexture(resource, pointer));
            }
            catch (InvalidDataException error)
            {
                issues.Add($"Texture {i + 1}. {error.Message}");
            }
        }
    }

    public static Rdr2TextureDictionary Load(Rsc8Resource resource, ulong root = Rsc8Resource.VirtualBase) => new(resource, root);

    static Texture ReadTexture(Rsc8Resource resource, ulong pointer)
    {
        var block = resource.Resolve(pointer, 0x48);
        string name = resource.ReadString(BinaryPrimitives.ReadUInt64LittleEndian(block[0x28..]));
        int width = BinaryPrimitives.ReadUInt16LittleEndian(block[0x18..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(block[0x1A..]);
        int depth = BinaryPrimitives.ReadUInt16LittleEndian(block[0x1C..]);
        bool native = resource.Version == ResourceVersion;
        byte dimension = block[0x1E];
        // Version 2 and the older Gen9 layout assign different values to the layered dimensions.
        if (dimension == (native ? 3 : 2) || dimension > 3)
            throw new InvalidDataException($"{name} uses an unsupported texture dimension {dimension}.");
        bool cube = dimension == (native ? 2 : 3);
        int surfaces = Math.Max(cube ? 6 : 1, depth);
        if (cube && surfaces % 6 != 0)
            throw new InvalidDataException($"{name} has an incomplete cube map.");
        byte format = block[0x1F];
        var texture = Describe(name, width, height, block[0x22], FromDxgi(format, name), surfaces, cube, format);
        ulong pixels = BinaryPrimitives.ReadUInt64LittleEndian(block[0x38..]);
        if (!native)
            return texture with { Data = resource.Resolve(pixels, DataSize(texture)).ToArray() };

        uint storedBlocks = BinaryPrimitives.ReadUInt32LittleEndian(block[0x08..]);
        uint bytesPerBlock = BinaryPrimitives.ReadUInt32LittleEndian(block[0x0C..]);
        return texture with { Data = ReadPaddedMips(resource, pixels, texture, storedBlocks, bytesPerBlock) };
    }

    static Texture ReadLegacy(Rsc8Resource resource, ulong pointer)
    {
        var block = resource.Resolve(pointer, 0x78);
        string name = resource.ReadString(BinaryPrimitives.ReadUInt64LittleEndian(block[0x28..]));
        uint code = BinaryPrimitives.ReadUInt32LittleEndian(block[0x58..]);
        byte? dxgi = Texture.IsKnownFormat(code) ? null : (byte)code;
        if (dxgi != null && code <= byte.MaxValue)
            throw new InvalidDataException($"{name} uses an unsupported legacy texture format {code}.");
        var texture = Describe(name, BinaryPrimitives.ReadUInt16LittleEndian(block[0x50..]),
            BinaryPrimitives.ReadUInt16LittleEndian(block[0x52..]), block[0x5D],
            dxgi is byte format ? FromDxgi(format, name) : (TextureFormat)code, 1, false, dxgi);
        ulong pixels = BinaryPrimitives.ReadUInt64LittleEndian(block[0x70..]);
        return texture with { Data = resource.Resolve(pixels, DataSize(texture)).ToArray() };
    }

    static TextureFormat FromDxgi(byte code, string name) => code is 95 or 96 ? TextureFormat.BC6H : TextureDictionary.FromDxgi(code, name);

    static Texture Describe(string name, int width, int height, int levels, TextureFormat format, int surfaces, bool cube, byte? dxgi)
    {
        levels = Math.Max(levels, 1);
        if (width is < 1 or > 16384 || height is < 1 or > 16384 ||
            levels > BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)Math.Max(width, height))) + 1)
            throw new InvalidDataException($"{name} has invalid texture dimensions or mip count.");

        return new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = levels,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            SurfaceCount = surfaces,
            IsCubeMap = cube,
            DxgiFormat = dxgi,
            Data = [],
        };
    }

    static int DataSize(Texture texture)
    {
        long bytes = 0;
        for (int i = 0; i < texture.Levels; i++)
            bytes += texture.GetLevelSize(i);
        return ArraySize(bytes * texture.SurfaceCount, texture.Name);
    }

    readonly record struct MipGrid(int Width, int Height, int Columns, int Rows);

    static byte[] ReadPaddedMips(Rsc8Resource resource, ulong pointer, Texture texture, uint storedBlocks, uint stride)
    {
        bool bc = texture.IsBlockCompressed;
        int unit = bc ? texture.BlockSize : texture.BytesPerPixel;
        if (stride != unit)
            throw new InvalidDataException($"{texture.Name} uses an unexpected block size of {stride} bytes.");

        int align = unit == 1 ? 16 : 8;
        int width = PaddedDimension(texture.Width, texture.Levels);
        int height = PaddedDimension(texture.Height, texture.Levels);
        int storedSurfaces = PaddedDimension(texture.SurfaceCount, texture.Levels);
        var grids = new MipGrid[texture.Levels];
        long blocksPerSurface = 0;
        for (int i = 0; i < grids.Length; i++)
        {
            int w = GridDimension(texture.Width, i, bc), h = GridDimension(texture.Height, i, bc);
            int columns = Align(GridDimension(width, i, bc), align), rows = Align(GridDimension(height, i, bc), align);
            grids[i] = new MipGrid(w, h, columns, rows);
            blocksPerSurface += (long)columns * rows;
        }

        // Some single-level masks and render targets use a different pitch, which the recorded block count gives us.
        if (blocksPerSurface * storedSurfaces != storedBlocks && grids.Length == 1)
        {
            var grid = grids[0];
            int rows = Align(grid.Height, 8);
            long count = (long)rows * storedSurfaces;
            if (storedBlocks % count == 0 && storedBlocks / count >= grid.Width)
            {
                int columns = (int)(storedBlocks / count);
                grids[0] = new MipGrid(grid.Width, grid.Height, columns, rows);
                blocksPerSurface = (long)columns * rows;
            }
        }
        if (blocksPerSurface * storedSurfaces != storedBlocks)
            throw new InvalidDataException($"{texture.Name} uses an unsupported padded mip layout.");

        var stored = resource.Resolve(pointer, ArraySize((long)storedBlocks * unit, texture.Name));
        var linear = new byte[DataSize(texture)];
        int sourceOffset = 0, destinationOffset = 0;
        for (int surface = 0; surface < texture.SurfaceCount; surface++)
        {
            foreach (var grid in grids)
            {
                int pitch = grid.Columns * unit;
                int length = grid.Width * unit;
                for (int y = 0; y < grid.Height; y++)
                {
                    stored.Slice(sourceOffset + y * pitch, length).CopyTo(linear.AsSpan(destinationOffset));
                    destinationOffset += length;
                }
                sourceOffset += pitch * grid.Rows;
            }
        }
        return linear;
    }

    static int PaddedDimension(int size, int levels) => levels > 1 ? (int)BitOperations.RoundUpToPowerOf2((uint)size) : size;

    static int GridDimension(int pixels, int level, bool compressed)
    {
        int size = Math.Max(1, pixels >> level);
        return compressed ? (size + 3) / 4 : size;
    }

    static int Align(int size, int alignment) => (size + alignment - 1) & -alignment;

    static int ArraySize(long size, string name) => size <= Array.MaxLength ? (int)size :
        throw new InvalidDataException($"{name} is too large to decode into memory.");
}
