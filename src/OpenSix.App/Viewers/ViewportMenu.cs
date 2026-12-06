using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

sealed class ViewportMenu
{
    readonly MenuItem parent;
    readonly AppSettings settings;
    readonly Dictionary<Key, MenuItem> shortcuts = [];

    public ViewportMenu(Window window, MenuItem parent, AppSettings settings, ViewportSettings viewport,
        ColumnDefinition? sidebar = null)
    {
        this.parent = parent;
        this.settings = settings;
        WindowDimensions.Apply(window, viewport.Width, viewport.Height);
        if (sidebar != null && double.IsFinite(viewport.SidebarWidth) && viewport.SidebarWidth > 0)
            sidebar.Width = new GridLength(Math.Clamp(viewport.SidebarWidth, sidebar.MinWidth, window.Width - 150));

        window.Closing += (_, _) =>
        {
            var bounds = window.RestoreBounds;
            if (!window.IsLoaded || bounds.IsEmpty)
                return;
            double sidebarWidth = sidebar?.ActualWidth > 0 ? sidebar.ActualWidth : viewport.SidebarWidth;
            if (bounds.Width == viewport.Width && bounds.Height == viewport.Height && sidebarWidth == viewport.SidebarWidth)
                return;
            viewport.Width = bounds.Width;
            viewport.Height = bounds.Height;
            viewport.SidebarWidth = sidebarWidth;
            settings.Save();
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || !shortcuts.TryGetValue(e.Key, out var item))
                return;
            e.Handled = true;
            if (!e.IsRepeat)
            {
                item.IsChecked = !item.IsChecked;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
        };
    }

    public MenuItem Add(string label, bool enabled, Key shortcut, Action<bool> apply)
    {
        var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = enabled };
        if (shortcut != Key.None)
        {
            item.InputGestureText = shortcut.ToString();
            shortcuts.Add(shortcut, item);
        }
        item.Click += (_, _) =>
        {
            apply(item.IsChecked);
            settings.Save();
        };
        parent.Items.Add(item);
        return item;
    }

    public MenuItem AddDisplayControls(ViewportSettings viewport, ViewportOverlays layers, Action<bool> showHelp,
        bool startWithOverlaysHidden = false)
    {
        layers.ShowGrid = !startWithOverlaysHidden && viewport.ShowGrid;
        layers.ShowEdges = !startWithOverlaysHidden && viewport.ShowEdges;
        layers.ShowVertices = !startWithOverlaysHidden && viewport.ShowVertices;
        showHelp(viewport.ShowControls);
        Add("Grid", layers.ShowGrid, Key.None, value => { layers.ShowGrid = viewport.ShowGrid = value; layers.Refresh(); });
        var faceEdges = Add("Face edges", layers.ShowEdges, Key.F, value => { layers.ShowEdges = viewport.ShowEdges = value; layers.Refresh(); });
        Add("Vertices", layers.ShowVertices, Key.P, value => { layers.ShowVertices = viewport.ShowVertices = value; layers.Refresh(); });
        Add("Camera controls", viewport.ShowControls, Key.F1, value => { viewport.ShowControls = value; showHelp(value); });
        return faceEdges;
    }
}
