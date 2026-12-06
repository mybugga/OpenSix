using System.Globalization;
using System.Text;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.Core.Formats.GtaIv;

/// <summary>Converts supported PC WFT resources and GTA IV openFormats bundles.</summary>
public static partial class WftOpenFormats
{
    public static void Export(string descriptorPath, byte[] wft, TextureImageFormat imageFormat = TextureImageFormat.Dds,
        Action<Stream, Texture, TextureImageFormat>? writeImage = null)
    {
        descriptorPath = Path.GetFullPath(descriptorPath);
        if (!Path.GetExtension(descriptorPath).Equals(".oft", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The fragment descriptor path must end in .oft.", nameof(descriptorPath));

        string name = Path.GetFileNameWithoutExtension(descriptorPath);
        OtdFile.ValidateExportName(name);
        var files = WftFragment.DescribeOpenFormats(wft, name, imageFormat);
        WriteBundle(descriptorPath, files, imageFormat, writeImage);
    }

    internal static void WriteBundle(string descriptorPath, IReadOnlyList<BundleMember> files, TextureImageFormat imageFormat,
        Action<Stream, Texture, TextureImageFormat>? writeImage)
    {
        if (writeImage == null && files.Any(file => file.Texture != null && (file.ImageFormat ?? imageFormat) != TextureImageFormat.Dds))
            throw new NotSupportedException("This tool cannot encode embedded textures in the selected image format.");

        string directory = Path.GetDirectoryName(descriptorPath)!;
        var paths = files.Select(file => Path.Combine(directory, file.Filename.Replace('\\', Path.DirectorySeparatorChar))).ToArray();
        if (paths.Any(File.Exists))
            throw new IOException("The openFormats descriptor or one of its sidecars already exists. Choose an unused export path.");

        var created = new List<string>();
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i];
                string path = paths[i];
                string parent = directory;
                Directory.CreateDirectory(parent);
                foreach (string folder in file.Filename.Split('\\').SkipLast(1))
                {
                    parent = Path.Combine(parent, folder);
                    Directory.CreateDirectory(parent);
                    OtdFile.RejectLink(parent);
                }
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(path);
                if (file.Texture is not { } texture)
                    stream.Write(Encoding.ASCII.GetBytes(file.Text!));
                else if ((file.ImageFormat ?? imageFormat) == TextureImageFormat.Dds)
                    stream.Write(DdsWriter.Write(texture));
                else
                    writeImage!(stream, texture, file.ImageFormat ?? imageFormat);
            }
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
    }

    internal sealed record BundleMember(string Filename, string? Text, Texture? Texture = null, TextureImageFormat? ImageFormat = null);

    internal sealed class Document(string version)
    {
        readonly StringBuilder text = new StringBuilder(version).Append("\r\n{\r\n");
        int nesting = 1;

        public void Line(string line) => text.Append('\t', nesting).Append(line).Append("\r\n");
        public void Number(string name, float value) => Line(name + " " + Format(value));
        public void Open(string title)
        {
            Line(title);
            Line("{");
            nesting++;
        }
        public void Close()
        {
            nesting--;
            Line("}");
        }
        public string Finish() => text.Append("}\r\n").ToString();
    }

    internal static string Format(float value) => float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) :
        throw new InvalidDataException("An OFT property contains a non-finite value.");
}

public static partial class WftFragment
{
    internal static IReadOnlyList<WftOpenFormats.BundleMember> DescribeOpenFormats(byte[] file, string name, TextureImageFormat imageFormat)
    {
        if (file.Length < 12 || Word(file, 0) != Rsc5Resource.Magic || Word(file, 4) != ResourceType)
            throw new InvalidDataException("Expected a PC WFT resource of type 112.");
        var (system, graphics) = Rsc5Resource.ReadSegments(file);
        return new Reader(system, graphics).DescribeOpenFormats(name, OtdFile.ImageExtension(imageFormat));
    }
}
