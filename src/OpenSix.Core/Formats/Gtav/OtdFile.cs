using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using OpenSix.Core.Hashing;
using OpenSix.Core.Imaging;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>OpenFormats GTA V Legacy texture dictionaries with regular images.</summary>
public static class OtdFile
{
    const string Version = "Version 13 30";
    static readonly string[] UsageNames =
    [
        "UNKNOWN", "DEFAULT", "TERRAIN", "CLOUDDENSITY", "CLOUDNORMAL", "CABLE", "FENCE", "ENVEFF",
        "SCRIPT", "WATERFLOW", "WATERFOAM", "WATERFOG", "WATEROCEAN", "WATER", "FOAMOPACITY", "FOAM",
        "DIFFUSEMIPSHARPEN", "DIFFUSEDETAIL", "DIFFUSEDARK", "DIFFUSEALPHAOPAQUE", "DIFFUSE", "DETAIL",
        "NORMAL", "SPECULAR", "EMISSIVE", "TINTPALETTE", "SKIPPROCESSING", "DONOTOPTIMIZE", "TEST", "COUNT",
    ];
    static readonly (string Name, uint Mask)[] UsageFlags =
        [("NOT_HALF", 0x20), ("HD_SPLIT", 0x40), ("FLAG_FULL", 0x80), ("MAPS_HALF", 0x100)];
    static readonly HashSet<string> TextureFields = new(StringComparer.OrdinalIgnoreCase)
        { "Image", "Type", "PixelFormat", "Levels", "Usage", "UsageFlags", "ExtraFlags" };

    public static TextureDictionary Load(string descriptorPath, Func<Stream, TextureImageFormat, TexturePixels>? readImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        string root = Path.GetDirectoryName(descriptorPath)!;
        var dictionary = new TextureDictionary();
        var hashes = new HashSet<uint>();
        foreach (string reference in ReadBlock(descriptorPath))
        {
            string sidecar = ResolveSibling(root, reference, ".otx");
            string name = Path.GetFileNameWithoutExtension(sidecar);
            if (!hashes.Add(GtaHash.Joaat(name)))
                throw new InvalidDataException($"The OTD lists the texture '{name}' more than once.");
            if (dictionary.Textures.Count == ushort.MaxValue)
                throw new InvalidDataException("The OTD has more textures than a YTD can hold.");
            dictionary.Textures.Add(ReadOtx(sidecar, readImage));
        }
        return dictionary;
    }

    public static void Save(string descriptorPath, TextureDictionary dictionary, bool texturesBesideDescriptor = false,
        TextureImageFormat imageFormat = TextureImageFormat.Dds, Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        if (dictionary.IsGen9)
            throw new InvalidDataException("OTD export supports GTA V Legacy texture dictionaries.");
        if (dictionary.Textures.Count > ushort.MaxValue)
            throw new InvalidDataException("The dictionary has more textures than a YTD can hold.");
        string imageExtension = ImageExtension(imageFormat);
        if (imageFormat != TextureImageFormat.Dds && writeImage == null)
            throw new NotSupportedException($"This tool cannot write {imageExtension} images in an OTD bundle.");

        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".otd", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The export path must end in .otd.", nameof(descriptorPath));
        string root = Path.GetDirectoryName(descriptorPath)!;
        string subfolder = texturesBesideDescriptor ? "" : Path.GetFileNameWithoutExtension(descriptorPath);
        if (!texturesBesideDescriptor)
            ValidateExportName(subfolder);
        string sidecarDirectory = Path.Combine(root, subfolder);
        var output = new StringBuilder(Version).Append("\r\n{\r\n");
        var entries = new List<(Texture Texture, string OtxPath, string ImagePath, string Otx)>();
        var hashes = new HashSet<uint>();
        foreach (var texture in dictionary.Textures)
        {
            if (!hashes.Add(GtaHash.Joaat(texture.Name)))
                throw new InvalidDataException($"The dictionary contains duplicate texture name '{texture.Name}'.");
            string otxName = texture.Name + ".otx";
            string imageName = texture.Name + imageExtension;
            string otx = DescribeOtx(texture, imageName);
            output.Append('\t').Append(subfolder.Length == 0 ? otxName : subfolder + "\\" + otxName).Append("\r\n");
            entries.Add((texture, Path.Combine(sidecarDirectory, otxName), Path.Combine(sidecarDirectory, imageName), otx));
        }
        output.Append("}\r\n");

        if (File.Exists(descriptorPath) || entries.Any(entry => File.Exists(entry.OtxPath) || File.Exists(entry.ImagePath)))
            throw new IOException("The OTD or one of its texture sidecars already exists. Choose an unused export path.");
        Directory.CreateDirectory(sidecarDirectory);
        if (!texturesBesideDescriptor)
            RejectLink(sidecarDirectory);

        var created = new List<string>();
        try
        {
            // The sidecars are written several at a time; the first failure (in the textures' order) undoes the export.
            var failures = new Exception?[entries.Count];
            Parallel.For(0, entries.Count, new ParallelOptions { MaxDegreeOfParallelism = SidecarThreads }, index =>
            {
                var (texture, otxPath, imagePath, otx) = entries[index];
                try
                {
                    using (var image = OpenNew(imagePath))
                    {
                        if (imageFormat == TextureImageFormat.Dds)
                            image.Write(DdsWriter.Write(texture));
                        else
                            writeImage!(image, texture, imageFormat);
                    }
                    using var description = OpenNew(otxPath);
                    description.Write(Encoding.ASCII.GetBytes(otx));
                }
                catch (Exception error)
                {
                    failures[index] = error;
                }
            });
            if (failures.FirstOrDefault(failure => failure != null) is { } failure)
                ExceptionDispatchInfo.Throw(failure);
            using var descriptor = OpenNew(descriptorPath);
            descriptor.Write(Encoding.ASCII.GetBytes(output.ToString()));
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
            lock (created)
                created.Add(path);
            return stream;
        }
    }

    static readonly int SidecarThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    internal static string ImageExtension(TextureImageFormat imageFormat) => imageFormat switch
    {
        TextureImageFormat.Dds => ".dds",
        TextureImageFormat.Png => ".png",
        TextureImageFormat.Bmp => ".bmp",
        TextureImageFormat.Jpeg => ".jpg",
        _ => throw new ArgumentOutOfRangeException(nameof(imageFormat)),
    };

    internal static Texture ReadOtx(string sidecar, Func<Stream, TextureImageFormat, TexturePixels>? readImage)
    {
        string name = Path.GetFileNameWithoutExtension(sidecar);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in ReadBlock(sidecar))
        {
            int separator = line.IndexOfAny([' ', '\t']);
            if (separator < 1)
                throw new InvalidDataException($"Invalid OTX property '{line}'.");
            string field = line[..separator];
            if (!TextureFields.Contains(field) || !fields.TryAdd(field, line[(separator + 1)..].Trim()))
                throw new InvalidDataException($"Unknown or duplicate OTX property '{field}'.");
        }
        if (fields.Count != TextureFields.Count)
            throw new InvalidDataException($"'{name}' is missing OTX properties.");
        if (!fields["Type"].Equals("Regular", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"'{name}' is not a Regular OTX texture.");
        if (!Enum.TryParse<TextureFormat>(fields["PixelFormat"], ignoreCase: true, out var format) || !IsSupportedFormat(format))
            throw new InvalidDataException($"Unsupported OTX pixel format for '{name}'.");
        if (!byte.TryParse(fields["Levels"], NumberStyles.None, CultureInfo.InvariantCulture, out byte levels) || levels == 0)
            throw new InvalidDataException($"Invalid OTX mip count for '{name}'.");

        int usageIndex = Array.FindIndex(UsageNames, value => value.Equals(fields["Usage"], StringComparison.OrdinalIgnoreCase));
        if (usageIndex < 0)
            throw new InvalidDataException($"Unknown OTX texture usage '{fields["Usage"]}'.");

        uint usage = (uint)usageIndex | 0x200;
        if (fields["UsageFlags"] != "-")
        {
            var flags = fields["UsageFlags"].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string flag in flags)
            {
                var option = Array.Find(UsageFlags, candidate => candidate.Name.Equals(flag, StringComparison.OrdinalIgnoreCase));
                if (option.Mask == 0)
                    throw new InvalidDataException($"Unknown OTX usage flag '{flag}'.");
                usage |= option.Mask;
            }
        }
        if (!uint.TryParse(fields["ExtraFlags"], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint flagsValue))
        {
            if (!int.TryParse(fields["ExtraFlags"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int signedFlags))
                throw new InvalidDataException($"Invalid OTX extra flags for '{name}'.");
            flagsValue = unchecked((uint)signedFlags);
        }

        string reference = fields["Image"];
        string extension = Path.GetExtension(reference);
        TextureImageFormat imageFormat = extension.ToLowerInvariant() switch
        {
            ".dds" => TextureImageFormat.Dds,
            ".png" => TextureImageFormat.Png,
            ".bmp" => TextureImageFormat.Bmp,
            ".jpg" or ".jpeg" => TextureImageFormat.Jpeg,
            _ => throw new InvalidDataException($"Unsupported OTX image file '{reference}'."),
        };
        string image = ResolveSibling(Path.GetDirectoryName(sidecar)!, reference, extension);
        Texture texture;
        if (imageFormat == TextureImageFormat.Dds)
        {
            // DDS stores the pixel format and mip chain in its own header.
            texture = DdsReader.Read(File.ReadAllBytes(image), name);
        }
        else
        {
            if (readImage == null)
                throw new NotSupportedException($"This tool cannot read {extension} images referenced by OTX.");
            using var input = File.OpenRead(image);
            TexturePixels pixels = readImage(input, imageFormat);
            texture = TextureEncoder.Encode(name, pixels.Width, pixels.Height, pixels.Bgra, format, levels);
        }
        if (!IsSupportedFormat(texture.Format) || texture.Stride > ushort.MaxValue)
            throw new InvalidDataException($"'{name}' has a texture layout unsupported by the Legacy OTD format.");
        uint packedUsage = (usage & 0x7F) | ((usage & 0xF80) << 20);
        return TextureDictionary.WithLegacyMetadata(texture, packedUsage, flagsValue);
    }

    internal static string DescribeOtx(Texture texture, string image)
    {
        ValidateExportName(texture.Name);
        ValidateExportName(image);
        var (regular, packedUsage, extraFlags) = TextureDictionary.ReadLegacyMetadata(texture);
        uint usage = (packedUsage & 0x7F) | ((packedUsage >> 20) & 0xF80);
        if (!regular || !IsSupportedFormat(texture.Format))
            throw new InvalidDataException($"'{texture.Name}' is not a supported regular Legacy texture.");
        if ((usage & ~0x3FF) != 0 || (usage & 0x1F) >= UsageNames.Length)
            throw new InvalidDataException($"'{texture.Name}' uses texture metadata that OTX cannot preserve.");
        string flags = string.Join(" ", UsageFlags.Where(flag => (usage & flag.Mask) != 0).Select(flag => flag.Name));
        return $"{Version}\r\n{{\r\n\tImage {image}\r\n\tType Regular\r\n\tPixelFormat {texture.Format}\r\n" +
            $"\tLevels {texture.Levels.ToString(CultureInfo.InvariantCulture)}\r\n\tUsage {UsageNames[usage & 0x1F]}\r\n" +
            $"\tUsageFlags {(flags.Length == 0 ? "-" : flags)}\r\n\tExtraFlags {unchecked((int)extraFlags).ToString(CultureInfo.InvariantCulture)}\r\n}}\r\n";
    }

    internal static IReadOnlyList<string> ReadBlock(string path, string version = Version, bool allowEmpty = false)
    {
        var lines = File.ReadLines(path).Select(line => line.Trim()).Where(line => line.Length != 0).ToList();
        if (allowEmpty && lines.Count == 1 && lines[0].Equals(version, StringComparison.OrdinalIgnoreCase))
            return [];
        if (lines.Count < 3 || !lines[0].Equals(version, StringComparison.OrdinalIgnoreCase) ||
            lines[1] != "{" || lines[^1] != "}")
            throw new InvalidDataException($"'{Path.GetFileName(path)}' must contain a {version} openFormats block.");
        return lines.GetRange(2, lines.Count - 3);
    }

    internal static string ResolveSibling(string parent, string reference, string extension)
    {
        string relative = reference.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        string[] components = relative.Split(Path.DirectorySeparatorChar);
        if (!Path.GetExtension(relative).Equals(extension, StringComparison.OrdinalIgnoreCase) || components.Any(InvalidPathPart))
            throw new InvalidDataException($"Invalid relative {extension} reference '{reference}'.");

        string path = parent;
        foreach (string component in components)
        {
            path = Path.Combine(path, component);
            RejectLink(path);
        }
        return path;
    }

    internal static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Linked path '{path}' cannot be used in an OTD bundle.");
    }

    internal static void ValidateExportName(string name)
    {
        if (InvalidPathPart(name) || name.Any(ch => ch <= ' ' || ch > '~'))
            throw new InvalidDataException($"'{name}' cannot be represented as an OpenIV texture file name.");
    }

    static bool InvalidPathPart(string part)
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.Any(ch => char.IsControl(ch) || "\\/<>:\"|?*{}".Contains(ch)))
            return true;

        int dot = part.IndexOf('.');
        string stem = (dot < 0 ? part : part[..dot]).TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³'));
    }

    static bool IsSupportedFormat(TextureFormat format) => format is
        TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5 or TextureFormat.ATI1 or TextureFormat.ATI2 or
        TextureFormat.BC7 or TextureFormat.A1R5G5B5 or TextureFormat.A8R8G8B8 or TextureFormat.A8 or TextureFormat.L8;
}
