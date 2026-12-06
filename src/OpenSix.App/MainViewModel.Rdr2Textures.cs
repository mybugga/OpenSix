using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Imaging;
using OpenSix.Core.Resources;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenRdr2TextureDictionary(BrowserNode node)
    {
        try
        {
            if (!IsRdr2TextureDictionary(node))
                return false;
            var textures = ReadRdr2Textures(node);
            new Viewers.TextureViewerWindow(node.Name, textures.Dictionary, null, settings,
                readOnlyGame: "Red Dead Redemption 2", issues: textures.Issues)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewRdr2TextureDictionary(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsRdr2TextureDictionary(node))
            return false;
        var textures = ReadRdr2Textures(node);
        if (textures.Dictionary.Textures.FirstOrDefault() is { } first)
        {
            var thumb = BcDecoder.DecodeThumbnail(first, 256, 256);
            var bitmap = BitmapSource.Create(thumb.Width, thumb.Height, 96, 96, PixelFormats.Bgra32,
                null, thumb.Bgra, thumb.Width * 4);
            bitmap.Freeze();
            PreviewImage = bitmap;
        }
        PreviewText = summary + $"\n\n{textures.Dictionary.Textures.Count:N0} textures\n" +
            string.Join('\n', textures.Dictionary.Textures.Select(texture => $"{texture.Name}  {texture.Width}×{texture.Height}  {texture.Format}"));
        if (textures.Issues.Count > 0)
            PreviewText += $"\n\n{textures.Issues.Count:N0} textures could not be read";
        return true;
    }

    Rdr2TextureDictionary ReadRdr2Textures(BrowserNode node)
    {
        byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("The texture dictionary data is unavailable.");
        var session = node.Ancestors().OfType<DiskFolderNode>().FirstOrDefault(folder => folder.ArchiveSession != null)?.ArchiveSession ?? Rdr2;
        return Rdr2TextureDictionary.Load(session?.ReadResource(bytes) ?? Rsc8Resource.Load(bytes));
    }

    static bool IsRdr2TextureDictionary(BrowserNode node)
    {
        if (!node.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
            return false;
        if (node is Rpf8FileNode)
            return true;
        if (node is not DiskFileNode disk)
            return false;
        using var input = disk.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> magic = stackalloc byte[4];
        return input.ReadAtLeast(magic, 4, throwOnEndOfStream: false) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == Rsc8Resource.Magic;
    }
}
