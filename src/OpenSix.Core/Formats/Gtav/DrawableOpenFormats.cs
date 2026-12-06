using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>Converts supported GTA V Legacy drawable bundles and resources.</summary>
public static class DrawableOpenFormats
{
    public static string? ResourceExtension(string descriptorPath) => Path.GetExtension(descriptorPath).ToLowerInvariant() switch
    {
        ".odr" => ".ydr",
        ".odd" => ".ydd",
        _ => null,
    };

    public static string? DescriptorExtension(string resourcePath) => Path.GetExtension(resourcePath).ToLowerInvariant() switch
    {
        ".ydr" => ".odr",
        ".ydd" => ".odd",
        _ => null,
    };

    public static byte[] Import(string descriptorPath, bool protectMesh = false, string? bundleRoot = null,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage = null) =>
        ResourceExtension(descriptorPath) switch
        {
            ".ydr" => LegacyDrawableWriter.Write(StaticDrawableTextReader.Read(descriptorPath, bundleRoot, readImage), protectMesh),
            ".ydd" => LegacyDrawableWriter.WriteDictionary(StaticDrawableTextReader.ReadDictionary(descriptorPath, bundleRoot, readImage), protectMesh),
            _ => throw new InvalidDataException("Choose an ODR or ODD drawable descriptor."),
        };

    public static void Export(byte[] resource, string resourceName, string descriptorPath,
        TextureImageFormat imageFormat = TextureImageFormat.Dds, Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        string? extension = DescriptorExtension(resourceName);
        if (extension == null || !Path.GetExtension(descriptorPath).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Export YDR to ODR or YDD to ODD.");

        if (extension == ".odr")
        {
            var drawable = LegacyDrawableReader.Read(resource, Path.GetFileNameWithoutExtension(resourceName));
            StaticDrawableTextWriter.Write(descriptorPath, drawable, imageFormat, writeImage);
        }
        else
            StaticDrawableTextWriter.WriteDictionary(descriptorPath, LegacyDrawableReader.ReadDictionary(resource), imageFormat, writeImage);
    }
}
