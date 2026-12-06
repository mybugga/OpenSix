using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenCellTextureDictionary(BrowserNode node)
    {
        if (!IsCellTextureDictionary(node))
            return false;
        try
        {
            var textures = ReadCellTextures(node);
            new Viewers.TextureViewerWindow(node.Name, textures.Dictionary, null, settings,
                readOnlyGame: "GTA V PlayStation 3", issues: textures.Issues)
                { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewCellTextureDictionary(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsCellTextureDictionary(node))
            return false;
        var textures = ReadCellTextures(node);
        if (textures.Dictionary.Textures.FirstOrDefault() is { } first)
        {
            var thumb = BcDecoder.DecodeThumbnail(first, 256, 256);
            var bitmap = BitmapSource.Create(thumb.Width, thumb.Height, 96, 96, PixelFormats.Bgra32,
                null, thumb.Bgra, thumb.Width * 4);
            bitmap.Freeze();
            PreviewImage = bitmap;
        }
        PreviewText = summary + $"\n\n{textures.Dictionary.Textures.Count:N0} textures\n" +
            string.Join('\n', textures.Dictionary.Textures.Select(texture => $"{texture.Name}  {texture.Width}×{texture.Height}  {texture.Format}  {texture.Levels} mip levels"));
        if (textures.Issues.Count > 0)
            PreviewText += $"\n\n{textures.Issues.Count:N0} textures could not be read";
        return true;
    }

    CellTextureDictionary ReadCellTextures(BrowserNode node) => CellTextureDictionary.Load(ReadBytes(node)
        ?? throw new InvalidDataException("The PlayStation 3 texture dictionary data is unavailable."));

    static bool IsCellTextureDictionary(BrowserNode node) => node switch
    {
        DiskFileNode => node.Name.EndsWith(".ctd", StringComparison.OrdinalIgnoreCase),
        ArchiveFileNode file when node.Name.EndsWith(".ctd", StringComparison.OrdinalIgnoreCase) ||
            node.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase) => file.Owner.Archive.Platform == Rpf7Platform.PlayStation3,
        _ => false,
    };
}
