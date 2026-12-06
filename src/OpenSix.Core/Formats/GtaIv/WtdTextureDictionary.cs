using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>The 2D textures in a GTA IV or EFLC PC texture dictionary.</summary>
public sealed class WtdTextureDictionary
{
    public const uint ResourceType = 8;
    const uint SystemSegment = 0x50000000;
    const uint GraphicsSegment = 0x60000000;
    const int DictionarySize = 0x20;
    const int TextureSize = 0x50;

    public TextureDictionary Dictionary { get; } = new();
    public IReadOnlyList<string> Issues => issues;
    readonly List<string> issues = [];

    public static WtdTextureDictionary Load(byte[] file)
    {
        if (file.Length >= 8 && Word(file, 0) == Rsc5Resource.Magic && Word(file, 4) != ResourceType)
            throw new InvalidDataException($"GTA IV PC texture dictionaries use RSC5 resource type {ResourceType}.");
        var (virtualData, physicalData) = Rsc5Resource.ReadSegments(file);
        return ReadDictionary(virtualData.Span, physicalData.Span, SystemSegment);
    }

    /// <summary>Rebuilds a dictionary of supported PC textures.</summary>
    public byte[] Save()
    {
        if (Issues.Count != 0)
            throw new InvalidOperationException("Some textures could not be read. Saving would discard them.");
        return WtdTextureDictionaryWriter.Write(Dictionary.Textures);
    }

    internal static WtdTextureDictionary ReadDictionary(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, uint pointer)
    {
        var header = Resolve(system, pointer, SystemSegment, DictionarySize);
        var result = new WtdTextureDictionary();
        int count = HalfWord(header, 0x1C);
        if (count == 0)
            return result;
        var pointers = Resolve(system, Word(header, 0x18), SystemSegment, count * 4);
        for (int i = 0; i < count; i++)
        {
            try
            {
                var block = Resolve(system, Word(pointers, i * 4), SystemSegment, TextureSize);
                result.Dictionary.Textures.Add(ReadTexture(system, graphics, block, i));
            }
            catch (Exception e) when (e is InvalidDataException or OverflowException)
            {
                result.issues.Add($"Texture {i + 1}: {e.Message}");
            }
        }
        return result;
    }

    internal static Texture ReadTextureAt(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, uint pointer) =>
        ReadTexture(system, graphics, Resolve(system, pointer, SystemSegment, TextureSize), 0);

    static Texture ReadTexture(ReadOnlySpan<byte> system, ReadOnlySpan<byte> graphics, ReadOnlySpan<byte> block, int index)
    {
        if (block[8] is not (0 or 0xCC))
            throw new InvalidDataException($"The WTD entry has unsupported texture type 0x{block[8]:X2}.");
        string name = ReadName(system, Word(block, 0x14), index);
        int width = HalfWord(block, 0x1C);
        int height = HalfWord(block, 0x1E);
        int storedStride = HalfWord(block, 0x24);
        int levels = block[0x27];
        var format = (TextureFormat)Word(block, 0x20);
        if (width is < 1 or > 16384 || height is < 1 or > 16384 ||
            levels < 1 || levels > BitOperations.Log2((uint)Math.Max(width, height)) + 1)
            throw new InvalidDataException($"{name} has invalid dimensions or mip levels.");
        if (!IsSupportedFormat(format))
            throw new InvalidDataException($"{name} uses unsupported pixel format 0x{(uint)format:X8}.");

        bool blockCompressed = format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5
            or TextureFormat.ATI1 or TextureFormat.ATI2;
        int rowsPerBlock = blockCompressed ? 4 : 1;
        bool padded = storedStride > Texture.ComputeStride(format, width);
        Span<(int PackedPitch, int StoredPitch, int Rows)> mips = stackalloc (int, int, int)[levels];
        int packedSize = 0;
        int storedSize = 0;
        for (int level = 0; level < levels; level++)
        {
            int rows = (Math.Max(1, height >> level) + rowsPerBlock - 1) / rowsPerBlock;
            int packedPitch = Texture.ComputeStride(format, Math.Max(1, width >> level)) * rowsPerBlock;
            // The stored stride is per pixel row, including for block-compressed textures.
            int storedPitch = padded ? Math.Max(packedPitch, (storedStride >> level) * rowsPerBlock) : packedPitch;
            mips[level] = (packedPitch, storedPitch, rows);
            packedSize = checked(packedSize + packedPitch * rows);
            storedSize = checked(storedSize + storedPitch * rows);
        }
        var source = Resolve(graphics, Word(block, 0x48), GraphicsSegment, storedSize);
        byte[] pixels;
        if (packedSize == storedSize)
        {
            pixels = source.ToArray();
        }
        else
        {
            pixels = new byte[packedSize];
            var destination = pixels.AsSpan();
            foreach (var (packedPitch, storedPitch, rows) in mips)
            {
                for (int row = 0; row < rows; row++)
                {
                    source[..packedPitch].CopyTo(destination);
                    source = source[storedPitch..];
                    destination = destination[packedPitch..];
                }
            }
        }
        return new Texture
        {
            Name = name,
            Width = width,
            Height = height,
            Levels = levels,
            Stride = Texture.ComputeStride(format, width),
            Format = format,
            Data = pixels,
            RawBlock = block.ToArray(),
        };
    }

    static string ReadName(ReadOnlySpan<byte> system, uint pointer, int index)
    {
        if (pointer == 0)
            return $"Texture {index + 1}";
        var bytes = Resolve(system, pointer, SystemSegment);
        int end = bytes.IndexOf((byte)0);
        if (end < 0)
            throw new InvalidDataException("A WTD texture name has no terminator.");
        string name = Encoding.Latin1.GetString(bytes[..end]);
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name.Length == 0 ? $"Texture {index + 1}" : name;
    }

    public static bool IsSupportedFormat(TextureFormat format) =>
        Texture.IsKnownFormat((uint)format) && format != TextureFormat.BC7;

    public static bool IsValidTextureName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.All(c => c <= 0xFF && !char.IsControl(c) && c is not ('/' or '\\'));

    static ReadOnlySpan<byte> Resolve(ReadOnlySpan<byte> segment, uint pointer, uint tag, int? length = null)
    {
        int offset = (int)(pointer & 0x0FFFFFFF);
        if ((pointer & 0xF0000000) != tag || offset >= segment.Length || length > segment.Length - offset)
            throw new InvalidDataException($"Resource pointer 0x{pointer:X8} lies outside its WTD segment.");
        return length is { } count ? segment.Slice(offset, count) : segment[offset..];
    }

    static uint Word(ReadOnlySpan<byte> block, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(block[offset..]);
    static ushort HalfWord(ReadOnlySpan<byte> block, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(block[offset..]);
}
