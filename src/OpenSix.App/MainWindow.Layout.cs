using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.App.Viewers;

namespace OpenSix.App;

public partial class MainWindow
{
    readonly AppSettings settings;
    readonly Size initialWindowSize;
    const double DefaultTreeWidth = 220;
    GridLength treeWidth = new(DefaultTreeWidth);
    GridLength previewWidth = new(260);
    readonly FullScreenWindow fullScreen = new();

    void InitializeLayout()
    {
        WindowDimensions.Apply(this, settings.BrowserWidth > 0 ? settings.BrowserWidth : initialWindowSize.Width,
            settings.BrowserHeight > 0 ? settings.BrowserHeight : initialWindowSize.Height);
        var configuredTreeWidth = double.IsFinite(settings.TreeSidebarWidth) && settings.TreeSidebarWidth > 0
            ? settings.TreeSidebarWidth : DefaultTreeWidth;
        MenuBarItem.IsChecked = settings.ShowMenuBar;
        DirectoryTreeItem.IsChecked = settings.ShowDirectoryTree;
        ToolBarItem.IsChecked = settings.ShowToolBar;
        SearchAndAddressBarItem.IsChecked = settings.ShowSearchAndAddressBar;
        StatusBarItem.IsChecked = settings.ShowStatusBar;
        PreviewPaneItem.IsChecked = settings.ShowLivePreview;
        ApplyLayout();
        treeWidth = new GridLength(Math.Clamp(configuredTreeWidth, 50, Width - 280));
        TreeColumn.Width = DirectoryTreeItem.IsChecked ? treeWidth : new GridLength(0);
    }

    internal bool PrepareCoreGameSwitch()
    {
        // These tools save game-specific preferences on close. Close children before their owners so an editor can cancel.
        var tools = Application.Current.Windows.OfType<Window>().Where(window => window is TextViewerWindow or TextureViewerWindow
            or AudioViewerWindow or HashGeneratorWindow or ModelViewerWindow or SpatialViewerWindow or IvCutsceneWindow
            or WadAnimationWindow or IvMapAnimationWindow or ClipDictionaryWindow).OrderByDescending(OwnerDepth).ToArray();
        foreach (var tool in tools)
        {
            if (!Application.Current.Windows.OfType<Window>().Contains(tool))
                continue;
            tool.Close();
            if (Application.Current.Windows.OfType<Window>().Contains(tool))
                return false;
        }
        RememberWindowSize();
        return true;

        static int OwnerDepth(Window window)
        {
            int depth = 0;
            for (Window? owner = window.Owner; owner != null; owner = owner.Owner)
                depth++;
            return depth;
        }
    }

    internal void ApplyCoreGameLayout()
    {
        bool fullscreen = fullScreen.IsEnabled;
        if (fullscreen)
            SetFullScreen(false);
        InitializeLayout();
        SetViewMode(ViewModel.ViewMode);
        if (fullscreen)
            SetFullScreen(true);
    }

    void RememberWindowSize()
    {
        var bounds = fullScreen.WindowedBounds(this);
        if (!IsLoaded || bounds.IsEmpty)
            return;
        settings.BrowserWidth = bounds.Width;
        settings.BrowserHeight = bounds.Height;
        settings.TreeSidebarWidth = DirectoryTreeItem.IsChecked ? TreeColumn.ActualWidth : treeWidth.Value;
    }

    void ApplyLayout()
    {
        MainMenuBar.Visibility = PanelVisibility(MenuBarItem.IsChecked);
        MainToolBar.Visibility = PanelVisibility(ToolBarItem.IsChecked);
        SearchAndAddressBar.Visibility = PanelVisibility(SearchAndAddressBarItem.IsChecked);
        MainStatusBar.Visibility = PanelVisibility(StatusBarItem.IsChecked);

        TreeColumn.MinWidth = DirectoryTreeItem.IsChecked ? 50 : 0;
        ApplyPaneVisibility(Tree, TreeSplitter, TreeColumn, ref treeWidth, DirectoryTreeItem.IsChecked);
        bool showPreview = PreviewPaneItem.IsChecked;
        LivePreviewToggle.IsChecked = showPreview;
        ApplyPaneVisibility(PreviewPane, PreviewSplitter, PreviewColumn, ref previewWidth, showPreview);
        if (ViewModel.IsPreviewVisible != showPreview)
        {
            ViewModel.IsPreviewVisible = showPreview;
            ViewModel.UpdateSelection(FileList.SelectedItems);
        }
    }

    static Visibility PanelVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    static void ApplyPaneVisibility(FrameworkElement pane, GridSplitter splitter, ColumnDefinition column,
        ref GridLength width, bool visible)
    {
        var visibility = PanelVisibility(visible);
        if (pane.Visibility == visibility)
            return;
        if (!visible)
            width = column.Width;
        column.Width = visible ? width : new GridLength(0);
        pane.Visibility = splitter.Visibility = visibility;
    }

    void SaveLayout()
    {
        ApplyLayout();
        settings.ShowMenuBar = MenuBarItem.IsChecked;
        settings.ShowDirectoryTree = DirectoryTreeItem.IsChecked;
        settings.ShowToolBar = ToolBarItem.IsChecked;
        settings.ShowSearchAndAddressBar = SearchAndAddressBarItem.IsChecked;
        settings.ShowStatusBar = StatusBarItem.IsChecked;
        settings.ShowLivePreview = PreviewPaneItem.IsChecked;
        settings.Save();
    }

    void Layout_Click(object sender, RoutedEventArgs e) => SaveLayout();

    void LivePreview_Click(object sender, RoutedEventArgs e)
    {
        PreviewPaneItem.IsChecked = LivePreviewToggle.IsChecked == true;
        SaveLayout();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.None || key is not (Key.F10 or Key.F11))
            return;
        e.Handled = true;
        if (e.IsRepeat)
            return;
        if (key == Key.F10)
        {
            MenuBarItem.IsChecked = !MenuBarItem.IsChecked;
            SaveLayout();
            FileList.Focus();
        }
        else
            SetFullScreen(FullScreenBar.Visibility != Visibility.Visible);
    }

    void FullScreen_Click(object sender, RoutedEventArgs e) =>
        SetFullScreen(FullScreenBar.Visibility != Visibility.Visible);

    void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    void SetFullScreen(bool enabled)
    {
        fullScreen.Set(this, enabled);
        FullScreenBar.Visibility = PanelVisibility(fullScreen.IsEnabled);
        CaptionStrip.Visibility = PanelVisibility(!fullScreen.IsEnabled);
        Chrome.CaptionHeight = fullScreen.IsEnabled ? 0 : 30;
        Chrome.GlassFrameThickness = fullScreen.IsEnabled ? new Thickness(0) : new Thickness(0, 30, 0, 0);
        FullScreenItem.IsChecked = fullScreen.IsEnabled;
    }
}
