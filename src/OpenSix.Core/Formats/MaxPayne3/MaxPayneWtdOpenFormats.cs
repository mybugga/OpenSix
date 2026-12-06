using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.MaxPayne3;

/// <summary>PC Max Payne 3 WTD openFormats conversion for supported textures.</summary>
public static partial class MaxPayneWtdOpenFormats
{
    const string Version = "Version 11 20";
    const string Header = Version + "\r\n";

    public static void Export(string descriptorPath, byte[] wtd, bool texturesBesideDescriptor = false,
        TextureImageFormat imageFormat = TextureImageFormat.Dds, Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        var dictionary = MaxPayneDrawable.LoadTextures(wtd, out var issues);
        if (issues.Count != 0)
            throw new InvalidDataException($"The WTD could not be exported in full. {issues[0]}");
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".otd", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The export path must end in .otd.", nameof(descriptorPath));
        string directory = Path.GetDirectoryName(descriptorPath)!;
        string folder = texturesBesideDescriptor ? "" : Path.GetFileNameWithoutExtension(descriptorPath);
        if (!texturesBesideDescriptor)
            OtdFile.ValidateExportName(folder);
        string sidecarDirectory = Path.Combine(directory, folder);
        var descriptor = new StringBuilder(Header);
        var entries = new List<(Texture Texture, TextureImageFormat Format, string ImagePath, string OtxPath, string Otx)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (dictionary.Textures.Count != 0)
            descriptor.Append("{\r\n");
        foreach (var texture in dictionary.Textures)
        {
            OtdFile.ValidateExportName(texture.Name);
            if (!names.Add(texture.Name))
                throw new InvalidDataException($"The dictionary contains duplicate texture name '{texture.Name}'.");
            var format = texture.IsCubeMap || texture.IsVolume ? TextureImageFormat.Dds : imageFormat;
            string imageExtension = OtdFile.ImageExtension(format);
            if (format != TextureImageFormat.Dds && writeImage == null)
                throw new NotSupportedException($"This tool cannot write {imageExtension} images in an OTD bundle.");
            string otxName = texture.Name + ".otx";
            string imageName = texture.Name + imageExtension;
            string otx = DescribeTexture(texture, imageName);
            descriptor.Append('\t').Append(folder.Length == 0 ? otxName : folder + "\\" + otxName).Append("\r\n");
            entries.Add((texture, format, Path.Combine(sidecarDirectory, imageName), Path.Combine(sidecarDirectory, otxName), otx));
        }
        if (entries.Count != 0)
            descriptor.Append("}\r\n");

        if (File.Exists(descriptorPath) || entries.Any(entry => File.Exists(entry.ImagePath) || File.Exists(entry.OtxPath)))
            throw new IOException("The OTD or one of its texture sidecars already exists. Choose an unused export path.");
        Directory.CreateDirectory(entries.Count == 0 ? directory : sidecarDirectory);
        if (entries.Count != 0 && folder.Length != 0)
            OtdFile.RejectLink(sidecarDirectory);

        var created = new List<string>();
        try
        {
            foreach (var (texture, format, imagePath, otxPath, otx) in entries)
            {
                using (var image = OpenNew(imagePath))
                {
                    if (format == TextureImageFormat.Dds)
                        image.Write(DdsWriter.Write(texture));
                    else
                        writeImage!(image, texture, format);
                }
                using var sidecar = OpenNew(otxPath);
                sidecar.Write(Encoding.ASCII.GetBytes(otx));
            }
            using var output = OpenNew(descriptorPath);
            output.Write(Encoding.ASCII.GetBytes(descriptor.ToString()));
        }
        catch
        {
            foreach (string path in created)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }

        FileStream OpenNew(string path)
        {
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Add(path);
            return stream;
        }
    }

    internal static string DescribeTexture(Texture texture, string imageName)
    {
        if (texture.Format is not (TextureFormat.A8R8G8B8 or TextureFormat.X8R8G8B8 or TextureFormat.R5G6B5 or
            TextureFormat.A1R5G5B5 or TextureFormat.A8 or TextureFormat.A8B8G8R8 or TextureFormat.L8 or TextureFormat.L16 or
            TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI1 or TextureFormat.ATI2))
            throw new NotSupportedException($"{texture.Name} uses unsupported Max Payne 3 OTX pixel format {texture.Format}.");
        string type = texture.IsVolume ? "Volume" : texture.IsCubeMap ? "Cube" : "Regular";
        return string.Create(CultureInfo.InvariantCulture,
            $"{Header}{{\r\n\tFileName {imageName}\r\n\tType {type}\r\n\tPixelFormat {texture.Format}\r\n\tLevels {texture.Levels}\r\n}}\r\n");
    }
}
