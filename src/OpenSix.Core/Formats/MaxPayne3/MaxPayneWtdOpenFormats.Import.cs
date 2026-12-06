using System.Globalization;
using System.Numerics;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.MaxPayne3;

public static partial class MaxPayneWtdOpenFormats
{
    public static byte[] Import(string descriptorPath,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage = null) =>
        MaxPayneTextureDictionaryWriter.Write(ReadBundle(descriptorPath, readImage));

    static IReadOnlyList<Texture> ReadBundle(string descriptorPath,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var textures = new List<Texture>();
        var hashes = new HashSet<uint>();
        foreach (string reference in OtdFile.ReadBlock(descriptorPath, Version, allowEmpty: true))
        {
            string sidecar = OtdFile.ResolveSibling(directory, reference, ".otx");
            string name = Path.GetFileNameWithoutExtension(sidecar);
            if (!hashes.Add(GtaHash.JoaatUtf16(name)))
                throw new InvalidDataException($"The OTD lists the texture '{name}' more than once or its name hash collides.");
            textures.Add(ReadTexture(sidecar, name, readImage));
        }
        return textures.AsReadOnly();
    }

    internal static Texture ReadTexture(string sidecar, string name, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in OtdFile.ReadBlock(sidecar, Version))
        {
            int separator = line.IndexOfAny([' ', '\t']);
            if (separator < 1 || !fields.TryAdd(line[..separator], line[(separator + 1)..].Trim()))
                throw new InvalidDataException($"Invalid or duplicate OTX property '{line}'.");
        }

        if (fields.Count != 4 || !fields.TryGetValue("FileName", out string? reference) ||
            !fields.TryGetValue("Type", out string? type) || !fields.TryGetValue("PixelFormat", out string? pixelFormat) ||
            !fields.TryGetValue("Levels", out string? mipLevels))
            throw new InvalidDataException($"'{name}' requires FileName, Type, PixelFormat and Levels.");
        bool cube = type.Equals("Cube", StringComparison.OrdinalIgnoreCase);
        bool volume = type.Equals("Volume", StringComparison.OrdinalIgnoreCase);
        if (!cube && !volume && !type.Equals("Regular", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"'{name}' uses unsupported Max Payne 3 texture type '{type}'.");

        if (!Enum.TryParse(pixelFormat, out TextureFormat format) || format.ToString() != pixelFormat || !IsImportPixelFormat(format))
            throw new InvalidDataException($"Unsupported Max Payne 3 OTX pixel format '{pixelFormat}' for '{name}'.");
        if (!int.TryParse(mipLevels, NumberStyles.Integer, CultureInfo.InvariantCulture, out int levels))
            throw new InvalidDataException($"Invalid OTX mip count for '{name}'.");

        string extension = Path.GetExtension(reference).ToLowerInvariant();
        if (cube && extension != ".dds")
            throw new InvalidDataException($"The cubemap '{name}' requires a DDS image.");
        if (volume && extension != ".dds")
            throw new InvalidDataException($"The volume texture '{name}' requires a DDS image.");
        TextureImageFormat? imageFormat = extension switch
        {
            ".dds" => TextureImageFormat.Dds,
            ".png" => TextureImageFormat.Png,
            ".bmp" => TextureImageFormat.Bmp,
            ".jpg" or ".jpeg" => TextureImageFormat.Jpeg,
            ".tga" => null,
            _ => throw new InvalidDataException($"Unsupported OTX image file '{reference}'."),
        };
        string imagePath = OtdFile.ResolveSibling(Path.GetDirectoryName(sidecar)!, reference, extension);
        if (imageFormat == TextureImageFormat.Dds)
        {
            // OpenIV uses DDS pixel format and levels directly from the DDS header.
            byte[] bytes = File.ReadAllBytes(imagePath);
            if (volume)
                return DdsReader.ReadLegacyPcVolume(bytes, name);
            return cube ? DdsReader.ReadLegacyPcCubemap(bytes, name) : DdsReader.ReadLegacyPc(bytes, name);
        }

        using var input = File.OpenRead(imagePath);
        TexturePixels pixels;
        if (imageFormat is { } sourceFormat)
        {
            if (readImage == null)
                throw new NotSupportedException($"This tool cannot read {extension} images referenced by OTX.");
            pixels = readImage(input, sourceFormat);
        }
        else
            pixels = TgaReader.Read(input);
        if (levels is 0 or -1)
            levels = BitOperations.Log2((uint)Math.Max(pixels.Width, pixels.Height)) + 1;
        return TextureEncoder.Encode(name, pixels.Width, pixels.Height, pixels.Bgra, format, levels);
    }

    internal static bool IsImportPixelFormat(TextureFormat format) =>
        format is TextureFormat.A8R8G8B8 or TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5;
}
