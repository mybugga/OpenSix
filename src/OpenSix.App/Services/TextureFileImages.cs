using System.IO;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Services;

internal static class TextureFileImages
{
    public static bool CanImport(string path) => Path.GetExtension(path).ToLowerInvariant()
        is ".dds" or ".png" or ".tga" or ".bmp" or ".jpg" or ".jpeg";

    public static bool IsDds(string path) => Path.GetExtension(path).Equals(".dds", StringComparison.OrdinalIgnoreCase);

    public static Texture ReadTexture(string path, string name, TextureFormat? format, bool generateMipmaps, bool legacy, bool wtd = false,
        int? rasterLevels = null, bool allowLegacyDdsVolumesAndCubemaps = false)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        Texture texture;
        if (extension == ".dds")
        {
            var data = File.ReadAllBytes(path);
            texture = wtd ? DdsReader.ReadLegacyPc(data, name, allowCubemaps: allowLegacyDdsVolumesAndCubemaps,
                allowVolumes: allowLegacyDdsVolumesAndCubemaps) : DdsReader.Read(data, name);
        }
        else
        {
            using var input = File.OpenRead(path);
            var pixels = extension switch
            {
                ".png" => Decode(input, TextureImageFormat.Png),
                ".tga" => TgaReader.Read(input),
                ".bmp" => Decode(input, TextureImageFormat.Bmp),
                ".jpg" or ".jpeg" => Decode(input, TextureImageFormat.Jpeg),
                _ => throw new InvalidDataException("Unsupported image file type."),
            };
            TextureFormat encoding = format ?? (extension switch
            {
                ".bmp" => TextureFormat.A8R8G8B8,
                ".jpg" or ".jpeg" => TextureFormat.DXT1,
                _ => TextureFormat.DXT5,
            });
            int levels = rasterLevels ?? (generateMipmaps ? AutomaticMipCount(pixels.Width, pixels.Height) : 1);
            texture = TextureEncoder.Encode(name, pixels.Width, pixels.Height, pixels.Bgra, encoding, levels);
        }
        if (legacy && texture.Stride > ushort.MaxValue)
            throw new InvalidDataException("The row pitch does not fit a Legacy texture.");
        return texture;
    }

    // The native raster importer generates mipmaps down to four pixels on the shorter edge.
    internal static int AutomaticMipCount(int width, int height)
    {
        int shortest = Math.Min(width, height);
        return shortest >= 4 && BitOperations.IsPow2(width) && BitOperations.IsPow2(height)
            ? BitOperations.Log2((uint)shortest) - 1 : 1;
    }

    public static void Encode(Stream output, Texture texture, TextureImageFormat format) => Encode(output, texture, format, surface: 0);

    internal static void Encode(Stream output, Texture texture, TextureImageFormat format, int surface)
    {
        if (format == TextureImageFormat.Dds)
            output.Write(DdsWriter.Write(texture));
        else
            CreateEncoder(texture, format, surface).Save(output);
    }

    internal static int ExportMany(string folder, IReadOnlyList<Texture> textures, TextureImageFormat preferredFormat)
    {
        if (!Enum.IsDefined(preferredFormat))
            preferredFormat = TextureImageFormat.Dds;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputs = new List<(Texture Texture, string Path, TextureImageFormat Format)>(textures.Count);
        foreach (var texture in textures)
        {
            if (string.IsNullOrWhiteSpace(texture.Name) || texture.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                texture.Name.EndsWith('.') || texture.Name.EndsWith(' '))
                throw new InvalidDataException($"'{texture.Name}' cannot be used as a file name.");
            var format = texture.Format == TextureFormat.BC6H || texture.IsCubeMap || texture.IsVolume || texture.SurfaceCount > 1
                ? TextureImageFormat.Dds : preferredFormat;
            string extension = format switch
            {
                TextureImageFormat.Png => ".png",
                TextureImageFormat.Bmp => ".bmp",
                TextureImageFormat.Jpeg => ".jpg",
                _ => ".dds",
            };
            string name = texture.Name + extension;
            if (!names.Add(name))
                throw new InvalidDataException($"Multiple textures would be exported as '{name}'.");
            outputs.Add((texture, Path.Combine(folder, name), format));
        }

        // Encoded and written several at a time; the first failure (in the textures' order) is thrown once all have run.
        var failures = new Exception?[outputs.Count];
        Parallel.For(0, outputs.Count, new ParallelOptions { MaxDegreeOfParallelism = ExportThreads }, index =>
        {
            var (texture, path, format) = outputs[index];
            try
            {
                MainViewModel.WriteContentFile(path, output => Encode(output, texture, format));
            }
            catch (Exception error)
            {
                failures[index] = error;
            }
        });
        if (failures.FirstOrDefault(failure => failure != null) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
        return outputs.Count(entry => entry.Format != preferredFormat);
    }

    static readonly int ExportThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public static BitmapEncoder CreateEncoder(Texture texture, TextureImageFormat format, int surface = 0)
    {
        var pixels = BcDecoder.DecodeToBgra(texture, level: 0, surface: surface);
        var bitmap = BitmapSource.Create(texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null, pixels, texture.Width * 4);
        BitmapEncoder encoder = format switch
        {
            TextureImageFormat.Png => new PngBitmapEncoder(),
            TextureImageFormat.Bmp => new BmpBitmapEncoder(),
            TextureImageFormat.Jpeg => new JpegBitmapEncoder { QualityLevel = 95 },
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        return encoder;
    }

    public static TexturePixels Decode(Stream input, TextureImageFormat format)
    {
        const BitmapCreateOptions options = BitmapCreateOptions.PreservePixelFormat;
        const BitmapCacheOption cache = BitmapCacheOption.OnLoad;
        BitmapDecoder decoder = format switch
        {
            TextureImageFormat.Png => new PngBitmapDecoder(input, options, cache),
            TextureImageFormat.Bmp => new BmpBitmapDecoder(input, options, cache),
            TextureImageFormat.Jpeg => new JpegBitmapDecoder(input, options, cache),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        var frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is < 1 or > TextureEncoder.MaximumDimension || height is < 1 or > TextureEncoder.MaximumDimension)
            throw new InvalidDataException("The image dimensions do not fit a Legacy texture.");
        int stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        BitmapSource converted = frame.Format == PixelFormats.Bgra32
            ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        converted.CopyPixels(pixels, stride, 0);
        return new TexturePixels(width, height, pixels);
    }
}
