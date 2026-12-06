using System.Buffers.Binary;
using System.Collections;
using System.Numerics;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>The supported 2D textures and mip levels in a GTA V PlayStation 4 texture dictionary.</summary>
public sealed class OrbisTextureDictionary
{
    public const int ResourceVersion = 13;
    const ulong VirtualBase = 0x50000000;
    const int MipRecordSize = 8;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues => issues;
    readonly List<string> issues = [];

    public static bool HasResourceHeader(ReadOnlySpan<byte> file) =>
        file.Length >= 16 && U32(file) == Rsc7Resource.Magic && U32(file[4..]) == ResourceVersion;

    public static OrbisTextureDictionary Load(byte[] file)
    {
        if (!HasResourceHeader(file))
            throw new InvalidDataException("A PlayStation 4 texture dictionary requires a little-endian RSC7 version 13 resource.");
        return Read(Rsc7Resource.Load(file), VirtualBase);
    }

    internal static OrbisTextureDictionary Read(Rsc7Resource resource, ulong pointer)
    {
        var header = resource.Resolve(pointer, 0x40);
        int count = U16(header[0x38..]);
        if (count != U16(header[0x28..]) || count > U16(header[0x2A..]) || count > U16(header[0x3A..]))
            throw new InvalidDataException("The PlayStation 4 texture dictionary has inconsistent array counts.");

        var result = new OrbisTextureDictionary();
        if (count == 0)
            return result;
        var hashes = resource.Resolve(U64(header[0x20..]), count * 4);
        var pointers = resource.Resolve(U64(header[0x30..]), count * 8);
        for (int i = 0; i < count; i++)
        {
            string name = $"0x{U32(hashes[(i * 4)..]):X8}";
            try
            {
                var block = resource.Resolve(U64(pointers[(i * 8)..]), 0x60);
                ulong namePointer = U64(block[0x28..]);
                if (namePointer != 0 && resource.ReadString(namePointer) is { Length: > 0 } storedName)
                    name = storedName;
                result.Dictionary.Textures.Add(ReadTexture(resource, block, name));
            }
            catch (Exception error) when (error is InvalidDataException or OverflowException)
            {
                result.issues.Add($"{name}: {error.Message}");
            }
        }
        return result;
    }

    static Texture ReadTexture(Rsc7Resource resource, ReadOnlySpan<byte> block, string name)
    {
        // grcTextureGNM stores a DXGI format and RAGE mip records, with no GPU register image in the file.
        byte dxgi = block[0x10];
        int levels = block[0x11];
        int width = U16(block[0x18..]);
        int height = U16(block[0x1A..]);
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || levels == 0 ||
            levels > BitOperations.Log2((uint)Math.Max(width, height)) + 1)
            throw new InvalidDataException("Invalid texture dimensions or mip count.");
        if ((block[0x32] & 3) is not (0 or 2))
            throw new InvalidDataException("Only regular 2D PlayStation 4 textures are supported.");

        var format = dxgi switch
        {
            28 => TextureFormat.A8B8G8R8,
            61 => TextureFormat.L8,
            65 => TextureFormat.A8,
            71 => TextureFormat.DXT1,
            74 => TextureFormat.DXT3,
            77 => TextureFormat.DXT5,
            80 => TextureFormat.ATI1,
            83 => TextureFormat.ATI2,
            85 => TextureFormat.R5G6B5,
            86 => TextureFormat.A1R5G5B5,
            87 => TextureFormat.A8R8G8B8,
            98 => TextureFormat.BC7,
            _ => throw new InvalidDataException($"Unsupported PlayStation 4 texture format DXGI {dxgi}."),
        };
        int blockEdge = dxgi is 71 or 74 or 77 or 80 or 83 or 98 ? 4 : 1;
        int blockBytes = Texture.ComputeStride(format, blockEdge) * blockEdge;
        int storedSize = checked((int)U32(block[0x50..]));
        var source = resource.Resolve(U64(block[0x48..]), storedSize);
        ulong mipPointer = U64(block[0x58..]);
        // The native loader adds an in-memory fwArray length when it relocates the stored mip rows.
        int recordCount = levels;
        var mips = resource.Resolve(mipPointer, recordCount * MipRecordSize);
        if (levels > 1 && ((block[0x32] & 0xFC) == 0x80 || MipOffset(mips[((recordCount - 1) * MipRecordSize)..]) >= storedSize))
            levels = 1;
        int length = 0;
        for (int level = 0; level < levels; level++)
            length = checked(length + Texture.GetLevelSize(format, width, height, level));
        if (length > source.Length)
            throw new InvalidDataException("The texture data is shorter than its mip chain.");
        byte[] pixels = new byte[length];
        int destination = 0;
        for (int level = 0; level < levels; level++)
        {
            var record = mips[(level * MipRecordSize)..];
            int start = MipOffset(record);
            int end = level + 1 < recordCount ? MipOffset(record[MipRecordSize..]) : storedSize;
            if (end <= start || end > source.Length)
                throw new InvalidDataException($"Mip {level} extends past the texture payload.");
            int mipWidth = Math.Max(1, width >> level);
            int mipHeight = Math.Max(1, height >> level);
            int size = Texture.GetLevelSize(format, width, height, level);
            var shape = new MipShape(mipWidth, mipHeight, blockEdge, blockBytes, level != 0);
            ReadMip(source[start..end], pixels.AsSpan(destination, size), shape, U16(record));
            destination += size;
        }
        return new Texture
        {
            Name = name, Width = width, Height = height, Levels = levels, Format = format, DxgiFormat = dxgi,
            Stride = Texture.ComputeStride(format, width), Data = pixels,
        };
    }

    static void ReadMip(ReadOnlySpan<byte> source, Span<byte> destination, MipShape shape, int pitch)
    {
        if (source.Length < destination.Length)
            throw new InvalidDataException("The texture mip is truncated.");
        int groupBytes = 4 * shape.BlockBytes;
        int groups = Math.Max(1, source.Length / groupBytes);
        switch (GetTiler(shape, pitch, groups))
        {
            case 0:
                source[..destination.Length].CopyTo(destination);
                break;
            case 1:
                ReadLinearTiles(source, destination, shape);
                break;
            case 2:
                ReadSmallTiles(source, destination, shape.BlockBytes);
                break;
            case int mortonPage:
                ReadMortonTiles(source, destination, shape, pitch, groups, mortonPage);
                break;
        }
    }

    // RAGE picks a tiler from the stored mip length, dimensions and row pitch in the mip record.
    static int GetTiler(MipShape shape, int pitch, int groups)
    {
        if (groups == 1)
            return 0;
        int width = shape.WorkerWidth;
        int height = shape.WorkerHeight;
        bool widthPow2 = BitOperations.IsPow2(width);
        bool heightPow2 = BitOperations.IsPow2(height);
        if (width < height)
            return !widthPow2 ? 0 : width < 8 ? 2 : width == 16 ? 1 : width <= 32 ? 16 : 32;
        if (width == height && (!widthPow2 || !heightPow2))
            return width < 8 ? 2 : width <= 32 ? 16 : 32;
        if (!widthPow2)
            return 0;
        if (width <= 16)
            return 1;
        return groups > 64 || width > height && pitch > 16 * shape.BlockBytes ? 32 : 64;
    }

    static void ReadLinearTiles(ReadOnlySpan<byte> source, Span<byte> destination, MipShape shape)
    {
        int pitch = 2 * (shape.WorkerWidth / (2 * shape.BlockEdge)) * shape.BlockBytes;
        if (pitch == 0)
            throw new InvalidDataException("The PlayStation 4 linear tile is too narrow.");
        for (int y = 0; y < shape.Rows; y++)
            for (int x = 0; x < shape.Columns; x++)
            {
                int group = y / 2 * (pitch / (2 * shape.BlockBytes)) + x / 2;
                int block = group * 4 + group / 4 * (4 * pitch / shape.BlockBytes) + (y & 1) * 2 + (x & 1);
                CopyBlock(source, destination, block * shape.BlockBytes, (y * shape.Columns + x) * shape.BlockBytes, shape.BlockBytes);
            }
    }

    static void ReadSmallTiles(ReadOnlySpan<byte> source, Span<byte> destination, int blockBytes)
    {
        ReadOnlySpan<int> offsets = [0, 2, 8, 10];
        int blocks = destination.Length / blockBytes;
        for (int block = 0; block < blocks; block++)
            CopyBlock(source, destination, (block / 4 * 32 + offsets[block & 3]) * blockBytes, block * blockBytes, blockBytes);
    }

    static void ReadMortonTiles(ReadOnlySpan<byte> source, Span<byte> destination, MipShape shape, int pitch, int groups, int groupsPerPage)
    {
        int columns = shape.Columns;
        int rows = shape.Rows;
        int blockBytes = shape.BlockBytes;
        if (pitch < columns * blockBytes || pitch % blockBytes != 0)
            throw new InvalidDataException("The Morton mip row pitch cannot hold a whole row of blocks.");
        int pagesAcross = groupsPerPage == 64 ? 1 : shape.WorkerWidth / ((groupsPerPage == 16 ? 8 : 16) * shape.BlockEdge);
        int pages = Math.Max(1, groups / groupsPerPage);
        var written = new BitArray(columns * rows);
        int blocksRead = 0;
        for (int page = 0; page < pages; page++)
        {
            int pageX = pagesAcross == 0 ? page : page % pagesAcross;
            int pageY = pagesAcross == 0 ? 0 : page / pagesAcross;
            int destinationBase = pageX * 16 * blockBytes + pageY * pagesAcross * groupsPerPage * 4 * blockBytes;
            int pageGroups = Math.Min(groups - page * groupsPerPage, groupsPerPage);
            for (int group = 0; group < pageGroups; group++)
            {
                int x = (group & 1) | ((group >> 1) & 2) | ((group >> 2) & 4);
                int y = ((group >> 1) & 1) | ((group >> 2) & 2) | ((group >> 3) & 4);
                int paddedOffset = destinationBase + y * 2 * pitch + x * 2 * blockBytes;
                int input = (page * groupsPerPage + group) * 4 * blockBytes;
                // The worker writes to the recorded row pitch. DDS and the viewer use packed visible rows.
                int firstRow = paddedOffset / pitch;
                int column = paddedOffset % pitch / blockBytes;
                if (column >= columns)
                    continue;
                int copyBlocks = Math.Min(2, columns - column);
                for (int row = 0; row < 2; row++)
                {
                    int outputRow = firstRow + row;
                    if (outputRow >= rows)
                        continue;
                    int outputBlock = outputRow * columns + column;
                    for (int block = 0; block < copyBlocks; block++)
                    {
                        if (written[outputBlock + block])
                            throw new InvalidDataException("The Morton mip has overlapping tiles.");
                        written[outputBlock + block] = true;
                    }
                    source.Slice(input + row * 2 * blockBytes, copyBlocks * blockBytes).CopyTo(destination[(outputBlock * blockBytes)..]);
                    blocksRead += copyBlocks;
                }
            }
        }
        if (blocksRead != written.Length)
            throw new InvalidDataException("The Morton mip does not cover all visible blocks.");
    }

    static void CopyBlock(ReadOnlySpan<byte> source, Span<byte> destination, int from, int to, int size)
    {
        if ((uint)from > (uint)(source.Length - size))
            throw new InvalidDataException("A PlayStation 4 texture tile extends past the end of its mip.");
        source.Slice(from, size).CopyTo(destination[to..]);
    }

    readonly record struct MipShape(int Width, int Height, int BlockEdge, int BlockBytes, bool IsLower)
    {
        public int Columns => (Width + BlockEdge - 1) / BlockEdge;
        public int Rows => (Height + BlockEdge - 1) / BlockEdge;
        public int WorkerWidth => IsLower ? Math.Max(Width, 4) : Width;
        public int WorkerHeight => IsLower ? Math.Max(Height, 4) : Height;
    }

    static int MipOffset(ReadOnlySpan<byte> record) => (int)(U32(record[2..]) >> 4);
    static ushort U16(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value);
    static uint U32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32LittleEndian(value);
    static ulong U64(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt64LittleEndian(value);
}
