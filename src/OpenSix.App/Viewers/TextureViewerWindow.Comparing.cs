using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Viewers;

/// <summary>A changed texture beside the original of it.</summary>
public partial class TextureViewerWindow
{
    // The game's own textures by name, of those that may be changed.
    readonly Dictionary<string, Texture> originals = new(StringComparer.OrdinalIgnoreCase);
    // Fitted first, as half the room shows only a part of most textures; the setting stays for textures shown alone.
    bool comparing, comparedOriginalSize;

    Texture? OriginalOf(Texture texture) => originals.TryGetValue(texture.Name, out var original) && !HasSamePicture(original, texture) ? original : null;

    static bool HasSamePicture(Texture a, Texture b) => ReferenceEquals(a, b)
        || (a.Width == b.Width && a.Height == b.Height && a.Format == b.Format && a.Data.AsSpan().SequenceEqual(b.Data));

    void ShowOriginal(Texture? original)
    {
        if (comparing != (original != null))
        {
            comparing = original != null;
            OriginalColumn.Width = new GridLength(comparing ? 1 : 0, GridUnitType.Star);
            OriginalPane.Visibility = ChangedLabel.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
            PreviewReflection.Visibility = comparing ? Visibility.Collapsed : Visibility.Visible;
            OriginalSize.IsChecked = comparing ? comparedOriginalSize : settings.TextureEditorOriginalSize;
            ApplyPreviewOptions();
        }
        if (original == null)
        {
            OriginalPreview.Source = null;
            return;
        }
        try
        {
            OriginalPreview.Source = Picture(original, Math.Min(Math.Max(0, MipLevel.SelectedIndex), original.Levels - 1), Math.Min(SelectedSurface, original.SurfaceCount - 1));
        }
        catch (Exception error) when (error is ArgumentException or IndexOutOfRangeException or InvalidDataException)
        {
            OriginalPreview.Source = null;
            Status.Content = $"Can't display the original of {original.Name}: {error.Message}";
        }
    }

    BitmapSource Picture(Texture texture, int level, int surface)
    {
        int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
        var pixels = BcDecoder.DecodeToBgra(texture, level, surface);
        if (ShowAlpha.IsChecked != true)
            for (int i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    // Both show the same part.
    void Preview_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!comparing || (e.HorizontalChange == 0 && e.VerticalChange == 0))
            return;
        var other = ReferenceEquals(sender, PreviewScroller) ? OriginalScroller : PreviewScroller;
        other.ScrollToHorizontalOffset(e.HorizontalOffset);
        other.ScrollToVerticalOffset(e.VerticalOffset);
    }
}
