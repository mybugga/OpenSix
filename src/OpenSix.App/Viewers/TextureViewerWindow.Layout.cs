using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Imaging;

namespace OpenSix.App.Viewers;

public partial class TextureViewerWindow
{
    public static readonly DependencyProperty ThumbnailCellWidthProperty = DependencyProperty.Register(
        nameof(ThumbnailCellWidth), typeof(double), typeof(TextureViewerWindow), new PropertyMetadata(256d));
    public static readonly DependencyProperty ThumbnailCellHeightProperty = DependencyProperty.Register(
        nameof(ThumbnailCellHeight), typeof(double), typeof(TextureViewerWindow), new PropertyMetadata(256d));

    public double ThumbnailCellWidth => (double)GetValue(ThumbnailCellWidthProperty);
    public double ThumbnailCellHeight => (double)GetValue(ThumbnailCellHeightProperty);
    bool initializingLayout = true;
    bool ShowThumbnails => ThumbnailViewChoice.IsChecked == true;
    Func<string, bool> matchesTextureName = ArchiveSearch.CreateMatcher("");

    void InitializeTextureLayout()
    {
        string[] sizes = ["128 × 128", "256 × 128", "256 × 256", "512 × 256", "512 × 512", "1024 × 512", "1024 × 1024"];
        ThumbnailSizeChoice.ItemsSource = sizes;
        int index = settings.TextureEditorThumbnailSize;
        ThumbnailSizeChoice.SelectedIndex = index >= 0 && index < sizes.Length ? index : 2;
        ThumbnailViewChoice.IsChecked = settings.TextureEditorThumbnailView;
        SplitViewChoice.IsChecked = !settings.TextureEditorThumbnailView;
        initializingLayout = false;
        ApplyTextureLayout();
    }

    void TextureLayout_Click(object sender, RoutedEventArgs e) => SaveTextureLayout();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Tab || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        (ShowThumbnails ? SplitViewChoice : ThumbnailViewChoice).IsChecked = true;
        SaveTextureLayout();
        e.Handled = true;
    }

    void SaveTextureLayout()
    {
        if (settings.TextureEditorThumbnailView == ShowThumbnails)
            return;
        settings.TextureEditorThumbnailView = ShowThumbnails;
        settings.Save();
        ApplyTextureLayout();
    }

    void ApplyTextureLayout()
    {
        bool thumbnails = ShowThumbnails;
        ThumbnailOptions.Visibility = thumbnails ? Visibility.Visible : Visibility.Collapsed;
        TexturePreviewPane.Visibility = TextureSplitter.Visibility = thumbnails ? Visibility.Collapsed : Visibility.Visible;
        SaveDisplayedPng.Visibility = thumbnails ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(TextureListPane, thumbnails ? 3 : 1);
        ScrollViewer.SetHorizontalScrollBarVisibility(TextureList, thumbnails ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        if (thumbnails)
        {
            UpdateThumbnailSize(TexturePanes.RenderSize);
            TextureList.View = null;
            TextureList.ItemTemplate = (DataTemplate)FindResource("TextureTileTemplate");
            TextureList.ItemsPanel = (ItemsPanelTemplate)FindResource("TextureTilesPanel");
        }
        else
        {
            // OpenIV lists each texture as its name over "128x128, DXT5, MipMaps: 1".
            TextureList.View = null;
            TextureList.ClearValue(ItemsControl.ItemsPanelProperty);
            TextureList.ItemTemplate = (DataTemplate)FindResource("TextureRowTemplate");
        }
        if (Current is { } item)
            TextureList.ScrollIntoView(item);
        Render();
        if (!thumbnails)
            CenterPreview();
    }

    void ThumbnailSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializingLayout || ThumbnailSizeChoice.SelectedIndex < 0)
            return;
        settings.TextureEditorThumbnailSize = ThumbnailSizeChoice.SelectedIndex;
        settings.Save();
        UpdateThumbnailSize(TexturePanes.RenderSize);
    }

    void UpdateThumbnailSize(Size viewport)
    {
        int width = ThumbnailSpace(viewport.Width);
        int height = ThumbnailSpace(viewport.Height);
        (int tileWidth, int tileHeight) = ThumbnailSizeChoice.SelectedIndex switch
        {
            0 => (128, 128),
            1 => (256, 128),
            3 => (width / 2, width / 4),
            4 => (width / 2, Math.Min(width / 2, height)),
            5 => (width, height / 2),
            6 => (width, height),
            _ => (256, 256),
        };
        SetValue(ThumbnailCellWidthProperty, (double)tileWidth);
        SetValue(ThumbnailCellHeightProperty, (double)tileHeight);

        static int ThumbnailSpace(double size) => Math.Max(128, ((int)size - 49) | 1);
    }

    void Find_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        TextureFilter.Focus();
        TextureFilter.SelectAll();
    }

    bool TextureMatchesFilter(object item) =>
        item is TextureItem texture && matchesTextureName(texture.Name);

    void TextureFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        matchesTextureName = ArchiveSearch.CreateMatcher(TextureFilter.Text);
        if (TextureList?.ItemsSource is not { } source)
            return;
        CollectionViewSource.GetDefaultView(source).Refresh();
        if (Current == null && TextureList.Items.Count > 0)
            TextureList.SelectedIndex = 0;
        if (Current is { } item)
            TextureList.ScrollIntoView(item);
        else
            ClearPreview();
    }
}

/// <summary>
/// The thumbnail grid's pictures. Small textures are sampled at once; larger ones get a blank picture of the right size that
/// a background thread fills in, newest request first, so scrolling a large dictionary never waits for decoding. Recent
/// thumbnails are kept, up to a memory budget, so scrolling back shows them again without decoding.
/// </summary>
internal sealed class TextureThumbnailConverter : IMultiValueConverter
{
    // Sampled on the UI thread when the source mip has no more pixels than this (128 x 128 block-compressed, well under a
    // millisecond); otherwise in the background.
    const long ImmediatePixels = 128 * 128;
    const long CacheBytes = 128L << 20;

    readonly record struct Key(Texture Texture, int Width, int Height);

    sealed class KeyComparer : IEqualityComparer<Key>
    {
        public static readonly KeyComparer Instance = new();
        public bool Equals(Key a, Key b) => ReferenceEquals(a.Texture, b.Texture) && a.Width == b.Width && a.Height == b.Height;
        public int GetHashCode(Key key) => HashCode.Combine(RuntimeHelpers.GetHashCode(key.Texture), key.Width, key.Height);
    }

    readonly Dictionary<Key, LinkedListNode<(Key Key, BitmapSource? Bitmap, long Bytes)>> cache = new(KeyComparer.Instance);
    readonly LinkedList<(Key Key, BitmapSource? Bitmap, long Bytes)> recent = new();
    readonly Stack<(Key Key, WriteableBitmap Bitmap)> pending = new();
    readonly CancellationTokenSource closing = new();
    long cachedBytes;
    bool decoding;

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [Texture texture, double width, double height])
            return null;
        var key = new Key(texture, Math.Max(1, (int)width - 20), Math.Max(1, (int)height - 53));
        if (cache.TryGetValue(key, out var node))
        {
            recent.Remove(node);
            recent.AddFirst(node);
            return node.Value.Bitmap;
        }
        BitmapSource? bitmap;
        try
        {
            if (SourcePixels(texture, key.Width, key.Height) <= ImmediatePixels)
                bitmap = Create(BcDecoder.DecodeThumbnail(texture, key.Width, key.Height));
            else
            {
                var (thumbnailWidth, thumbnailHeight) = BcDecoder.ThumbnailSize(texture, key.Width, key.Height);
                var placeholder = new WriteableBitmap(thumbnailWidth, thumbnailHeight, 96, 96, PixelFormats.Bgra32, null);
                pending.Push((key, placeholder));
                bitmap = placeholder;
                DecodePending();
            }
        }
        catch (Exception error) when (IsDecodeError(error))
        {
            bitmap = null;
        }
        Remember(key, bitmap);
        return bitmap;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>Stops decoding when the viewer closes.</summary>
    public void Cancel() => closing.Cancel();

    static bool IsDecodeError(Exception error) =>
        error is ArgumentException or OverflowException or InvalidOperationException or InvalidDataException or IndexOutOfRangeException;

    // The pixels of the mip level a thumbnail of this size is sampled from (see BcDecoder.DecodeThumbnail).
    static long SourcePixels(Texture texture, int maxWidth, int maxHeight)
    {
        var (width, height) = BcDecoder.ThumbnailSize(texture, maxWidth, maxHeight);
        int level = 0;
        while (level + 1 < texture.Levels && Math.Max(1, texture.Width >> (level + 1)) >= width &&
            Math.Max(1, texture.Height >> (level + 1)) >= height)
            level++;
        return (long)Math.Max(1, texture.Width >> level) * Math.Max(1, texture.Height >> level);
    }

    static BitmapSource Create(TexturePixels thumbnail)
    {
        var bitmap = BitmapSource.Create(thumbnail.Width, thumbnail.Height, 96, 96, PixelFormats.Bgra32,
            null, thumbnail.Bgra, thumbnail.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    void Remember(Key key, BitmapSource? bitmap)
    {
        long bytes = bitmap == null ? 0 : (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
        cache[key] = recent.AddFirst((key, bitmap, bytes));
        cachedBytes += bytes;
        while (cachedBytes > CacheBytes && recent.Last is { } oldest && oldest != recent.First)
        {
            recent.RemoveLast();
            cache.Remove(oldest.Value.Key);
            cachedBytes -= oldest.Value.Bytes;
        }
    }

    // One background decode at a time (each spreads over the cores itself), most recently shown tile first. The picture is
    // filled in on the UI thread, which owns it.
    void DecodePending()
    {
        if (decoding || pending.Count == 0 || closing.IsCancellationRequested)
            return;
        decoding = true;
        var (key, bitmap) = pending.Pop();
        var dispatcher = bitmap.Dispatcher;
        Task.Run(() =>
        {
            TexturePixels? pixels;
            try
            {
                pixels = BcDecoder.DecodeThumbnail(key.Texture, key.Width, key.Height);
            }
            catch (Exception error) when (IsDecodeError(error))
            {
                pixels = null;
            }
            dispatcher.BeginInvoke(() =>
            {
                if (pixels is { } thumbnail && !closing.IsCancellationRequested &&
                    thumbnail.Width == bitmap.PixelWidth && thumbnail.Height == bitmap.PixelHeight)
                    bitmap.WritePixels(new Int32Rect(0, 0, thumbnail.Width, thumbnail.Height), thumbnail.Bgra, thumbnail.Width * 4, 0);
                decoding = false;
                DecodePending();
            });
        });
    }
}
