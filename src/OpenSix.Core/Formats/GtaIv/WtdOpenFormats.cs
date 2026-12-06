using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>OpenIV Version 8 10 texture dictionaries for GTA IV and EFLC PC.</summary>
public static class WtdOpenFormats
{
    const string Version = "Version 8 10";
    const string TextureNode = "grcTexture";

    public static void Export(string descriptorPath, byte[] wtd, bool texturesBesideDescriptor = false,
        TextureImageFormat imageFormat = TextureImageFormat.Dds, Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        var file = WtdTextureDictionary.Load(wtd);
        if (file.Issues.Count != 0)
            throw new InvalidDataException($"The WTD could not be exported in full. {file.Issues[0]}");
        string imageExtension = OtdFile.ImageExtension(imageFormat);
        if (imageFormat != TextureImageFormat.Dds && writeImage == null)
            throw new NotSupportedException($"This tool cannot write {imageExtension} images in an OTD bundle.");

        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".otd", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The export path must end in .otd.", nameof(descriptorPath));
        string directory = Path.GetDirectoryName(descriptorPath)!;
        string folder = texturesBesideDescriptor ? "" : Path.GetFileNameWithoutExtension(descriptorPath);
        if (!texturesBesideDescriptor)
            OtdFile.ValidateExportName(folder);
        string imageDirectory = Path.Combine(directory, folder);
        var entries = new List<(Texture Texture, string Path)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var descriptor = new StringBuilder(Version).Append("\r\n");
        if (file.Dictionary.Textures.Count != 0)
            descriptor.Append("{\r\n");
        foreach (var texture in file.Dictionary.Textures)
        {
            OtdFile.ValidateExportName(texture.Name);
            if (!names.Add(texture.Name))
                throw new InvalidDataException($"The dictionary contains duplicate texture name '{texture.Name}'.");
            string name = texture.Name + imageExtension;
            string relative = folder.Length == 0 ? name : folder + "\\" + name;
            descriptor.Append("\tgrcTexture\r\n\t{\r\n\t\tType regular\r\n\t\tName ").Append(relative)
                .Append("\r\n\t\tMipMaps ").Append(texture.Levels.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n\t\tPixelFormat ").Append(texture.Format).Append("\r\n\t}\r\n");
            entries.Add((texture, Path.Combine(imageDirectory, name)));
        }
        if (entries.Count != 0)
            descriptor.Append("}\r\n");

        Directory.CreateDirectory(imageDirectory);
        if (folder.Length != 0)
            OtdFile.RejectLink(imageDirectory);
        if (File.Exists(descriptorPath) || entries.Any(entry => File.Exists(entry.Path)))
            throw new IOException("The OTD or one of its images already exists. Choose an unused export path.");

        var created = new List<string>();
        try
        {
            foreach (var (texture, path) in entries)
            {
                using var output = OpenNew(path);
                if (imageFormat == TextureImageFormat.Dds)
                    output.Write(DdsWriter.Write(texture));
                else
                    writeImage!(output, texture, imageFormat);
            }
            using var main = OpenNew(descriptorPath);
            main.Write(Encoding.ASCII.GetBytes(descriptor.ToString()));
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

    public static byte[] Import(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string directory = Path.GetDirectoryName(descriptorPath)!;
        var lines = OtdFile.ReadBlock(descriptorPath, Version, allowEmpty: true);
        var textures = new List<Texture>();
        int position = 0;
        while (position < lines.Count)
        {
            if (!lines[position++].Equals(TextureNode, StringComparison.OrdinalIgnoreCase) ||
                position >= lines.Count || lines[position++] != "{")
                throw new InvalidDataException("An IV OTD must contain grcTexture blocks.");
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (position < lines.Count && lines[position] != "}")
            {
                string field = lines[position++];
                int separator = field.IndexOfAny([' ', '\t']);
                if (separator < 1 || !fields.TryAdd(field[..separator], field[(separator + 1)..].Trim()))
                    throw new InvalidDataException($"Invalid or duplicate IV OTD property '{field}'.");
            }
            if (position >= lines.Count)
                throw new InvalidDataException("An IV OTD texture block has no closing brace.");
            position++;
            textures.Add(ReadTexture(directory, fields, readImage));
        }
        return WtdTextureDictionaryWriter.Write(textures);
    }

    static Texture ReadTexture(string directory, IReadOnlyDictionary<string, string> fields,
        Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        if (fields.Count != 4 || !fields.TryGetValue("Type", out string? type) ||
            !fields.TryGetValue("Name", out string? reference) ||
            !fields.TryGetValue("MipMaps", out string? mipMaps) ||
            !fields.TryGetValue("PixelFormat", out string? pixelFormat))
            throw new InvalidDataException("An IV OTD texture requires Type, Name, MipMaps and PixelFormat.");
        if (!type.Equals("regular", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"'{reference}' is not a regular 2D IV OTD texture.");
        if (!byte.TryParse(mipMaps, NumberStyles.None, CultureInfo.InvariantCulture, out byte levels) || levels == 0)
            throw new InvalidDataException($"Invalid IV OTD mip count for '{reference}'.");
        if (!Enum.TryParse<TextureFormat>(pixelFormat, ignoreCase: true, out var format) ||
            !WtdTextureDictionary.IsSupportedFormat(format))
            throw new InvalidDataException($"Unsupported IV OTD pixel format '{pixelFormat}'.");

        string extension = Path.GetExtension(reference);
        TextureImageFormat imageFormat = extension.ToLowerInvariant() switch
        {
            ".dds" => TextureImageFormat.Dds,
            ".png" => TextureImageFormat.Png,
            ".bmp" => TextureImageFormat.Bmp,
            ".jpg" or ".jpeg" => TextureImageFormat.Jpeg,
            _ => throw new InvalidDataException($"Unsupported IV OTD image file '{reference}'."),
        };
        string image = OtdFile.ResolveSibling(directory, reference, extension);
        string name = Path.GetFileNameWithoutExtension(image);
        if (imageFormat == TextureImageFormat.Dds)
            return DdsReader.ReadLegacyPc(File.ReadAllBytes(image), name);
        if (readImage == null)
            throw new NotSupportedException($"This tool cannot read {extension} images referenced by IV OTD.");
        using var input = File.OpenRead(image);
        TexturePixels pixels = readImage(input, imageFormat);
        return EncodeRaster(name, pixels, format, levels);
    }

    static Texture EncodeRaster(string name, TexturePixels pixels, TextureFormat format, int levels)
    {
        if (format is not (TextureFormat.X8R8G8B8 or TextureFormat.R5G6B5))
            return TextureEncoder.Encode(name, pixels.Width, pixels.Height, pixels.Bgra, format, levels);

        var argb = TextureEncoder.Encode(name, pixels.Width, pixels.Height, pixels.Bgra, TextureFormat.A8R8G8B8, levels);
        if (format == TextureFormat.X8R8G8B8)
            return argb with { Format = format };

        var rgb = new byte[argb.Data.Length / 2];
        for (int i = 0; i < argb.Data.Length; i += 4)
        {
            int blue = (argb.Data[i] * 31 + 127) / 255;
            int green = (argb.Data[i + 1] * 63 + 127) / 255;
            int red = (argb.Data[i + 2] * 31 + 127) / 255;
            BinaryPrimitives.WriteUInt16LittleEndian(rgb.AsSpan(i / 2), (ushort)((red << 11) | (green << 5) | blue));
        }
        return argb with { Format = format, Stride = Texture.ComputeStride(format, argb.Width), Data = rgb };
    }
}
