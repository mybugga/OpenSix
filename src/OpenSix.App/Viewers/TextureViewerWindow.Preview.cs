using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenSix.App.Viewers;

public partial class TextureViewerWindow
{
    Point panStart;
    Vector panOffset;
    bool centerPending;

    void InitializePreviewOptions()
    {
        OriginalSize.IsChecked = settings.TextureEditorOriginalSize;
        AlphaBackground.IsChecked = settings.TextureEditorAlphaBackground;
        if (settings.TextureEditorSidebarWidth >= TextureSidebar.MinWidth && double.IsFinite(settings.TextureEditorSidebarWidth))
            TextureSidebar.Width = new GridLength(settings.TextureEditorSidebarWidth);
        ApplyPreviewOptions();
    }

    void PreviewOptions_Click(object sender, RoutedEventArgs e)
    {
        if (comparing)
            comparedOriginalSize = OriginalSize.IsChecked == true;
        else
            settings.TextureEditorOriginalSize = OriginalSize.IsChecked == true;
        settings.TextureEditorAlphaBackground = AlphaBackground.IsChecked == true;
        settings.Save();
        ApplyPreviewOptions();
        if (ReferenceEquals(sender, OriginalSize))
            CenterPreview();
    }

    void ApplyPreviewOptions()
    {
        bool original = OriginalSize.IsChecked == true;
        Preview.Stretch = OriginalPreview.Stretch = original ? Stretch.None : Stretch.Uniform;
        var bars = original ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PreviewScroller.HorizontalScrollBarVisibility = OriginalScroller.HorizontalScrollBarVisibility = bars;
        PreviewScroller.VerticalScrollBarVisibility = OriginalScroller.VerticalScrollBarVisibility = bars;
        if (AlphaBackground.IsChecked == true)
            PreviewSurface.Background = (Brush)FindResource("TextureCheckerboard");
        else
            PreviewSurface.Background = (Brush)FindResource("TexturePreviewBackground");
    }

    void TextureSidebar_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled)
            return;
        settings.TextureEditorSidebarWidth = TextureSidebar.ActualWidth;
        settings.Save();
    }

    void TexturePanes_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double available = e.NewSize.Width - TextureDivider.Width.Value - TextureViewport.MinWidth;
        TextureSidebar.MaxWidth = Math.Max(TextureSidebar.MinWidth, available);
        if (ShowThumbnails)
            UpdateThumbnailSize(e.NewSize);
    }

    void CenterPreview()
    {
        if (ShowThumbnails || OriginalSize.IsChecked != true || centerPending)
            return;
        centerPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            centerPending = false;
            PreviewScroller.ScrollToHorizontalOffset(PreviewScroller.ScrollableWidth / 2);
            PreviewScroller.ScrollToVerticalOffset(PreviewScroller.ScrollableHeight / 2);
        }, DispatcherPriority.Loaded);
    }

    void Preview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (PreviewScroller.ScrollableWidth <= 0 && PreviewScroller.ScrollableHeight <= 0)
            return;
        panStart = e.GetPosition(PreviewScroller);
        panOffset = new Vector(PreviewScroller.HorizontalOffset, PreviewScroller.VerticalOffset);
        e.Handled = Preview.CaptureMouse();
    }

    void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Preview.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
            return;
        Vector delta = e.GetPosition(PreviewScroller) - panStart;
        PreviewScroller.ScrollToHorizontalOffset(panOffset.X - delta.X);
        PreviewScroller.ScrollToVerticalOffset(panOffset.Y - delta.Y);
    }

    void Preview_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!Preview.IsMouseCaptured)
            return;
        Preview.ReleaseMouseCapture();
        e.Handled = true;
    }
}
