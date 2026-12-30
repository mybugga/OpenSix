using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;

namespace OpenSix.App;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    public MainWindow(MainViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        ViewModel = viewModel;
        this.settings = settings;
        initialWindowSize = new Size(Width, Height);
        DataContext = viewModel;
        InitializeLayout();
        HideMissingProjectLinks();
        Loaded += (_, _) => SetViewMode(viewModel.ViewMode);
        Activated += (_, _) => viewModel.RefreshGta6Changes();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Items))
                Dispatcher.BeginInvoke(FitColumnsToContent, System.Windows.Threading.DispatcherPriority.Background);
            else if (e.PropertyName == nameof(MainViewModel.LoadingStep))
                ShowLoadingOverlay(viewModel.LoadingStep != null);
        };
        ShowLoadingOverlay(viewModel.LoadingStep != null);
        viewModel.RevealRequested += node =>
        {
            RevealFileGroup(node);
            FileList.SelectedItems.Clear();
            FileList.SelectedItem = node;
            FileList.ScrollIntoView(node);
            FileList.Focus();
        };
        viewModel.SelectionRequested += nodes =>
        {
            FileList.SelectedItems.Clear();
            foreach (var node in nodes)
            {
                RevealFileGroup(node);
                FileList.SelectedItems.Add(node);
            }
            FileList.ScrollIntoView(nodes[0]);
            FileList.Focus();
        };
    }

    /// <summary>Shows the loading panel over the browser at once, or fades it out when loading has finished.</summary>
    void ShowLoadingOverlay(bool show)
    {
        if (show)
        {
            LoadingOverlay.BeginAnimation(OpacityProperty, null);
            LoadingOverlay.Opacity = 1;
            LoadingOverlay.Visibility = Visibility.Visible;
            return;
        }
        if (LoadingOverlay.Visibility != Visibility.Visible)
            return;
        // The fade starts once what was loaded is laid out and drawn behind the panel, so it does not stall half way.
        Dispatcher.BeginInvoke(() =>
        {
            if (ViewModel.LoadingStep != null)
                return;
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn },
            };
            fade.Completed += (_, _) =>
            {
                // A step that started while fading keeps the panel.
                if (ViewModel.LoadingStep == null)
                    LoadingOverlay.Visibility = Visibility.Collapsed;
            };
            LoadingOverlay.BeginAnimation(OpacityProperty, fade);
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>OpenIV sizes each report column to the widest visible entry whenever the listing changes.</summary>
    void FitColumnsToContent()
    {
        if (FileList.View != DetailsView)
            return;
        foreach (var column in DetailsView.Columns)
        {
            column.Width = column.ActualWidth;
            column.Width = double.NaN;
        }
    }

    void ViewMode_Click(object sender, RoutedEventArgs e) => SetViewMode((string)((FrameworkElement)sender).Tag);

    /// <summary>Switches the file list between Details (grid) and the icon/list/tile layouts.</summary>
    public void SetViewMode(string mode)
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(FileList, mode == "List" ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        if (mode == "Details")
        {
            FileList.ClearValue(ItemsControl.ItemTemplateProperty);
            FileList.ClearValue(ItemsControl.ItemsPanelProperty);
            FileList.View = DetailsView;
            ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Auto);
        }
        else
        {
            FileList.View = null;
            FileList.ItemTemplate = (DataTemplate)FindResource(mode switch
            {
                "LargeIcons" => "LargeIconTemplate",
                "Tiles" => "TileTemplate",
                _ => "SmallIconTemplate",
            });
            FileList.ItemsPanel = (ItemsPanelTemplate)FindResource(mode == "List" ? "VerticalWrap" : "HorizontalWrap");
        }
        foreach (var item in new[] { ViewLargeIcons, ViewSmallIcons, ViewList, ViewDetails, ViewTiles })
            item.IsChecked = (string)item.Tag == mode;
        ViewModel.ViewMode = mode;
    }

    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is BrowserNode node && !ReferenceEquals(node, ViewModel.Current) &&
            !BrowserNode.IsResetting && !ViewModel.IsCollapsingAroundCurrent)
            ViewModel.NavigateTo(node);
    }

    void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: BrowserNode node })
            ViewModel.Open(node);
    }

    void OpenSelected_Click(object sender, RoutedEventArgs e) => ViewModel.Open(FileList.SelectedItem as BrowserNode);

    void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            ViewModel.Open(FileList.SelectedItem as BrowserNode);
            e.Handled = true;
        }
        else if (e.Key == Key.Back)
        {
            ViewModel.GoUpCommand.Execute(null);
            e.Handled = true;
        }
    }

    void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ViewModel.UpdateSelection(FileList.SelectedItems);

    void SelectAllFiles_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = FileList.HasItems;
        e.Handled = true;
    }

    void SelectAllFiles_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        FileList.SelectAll();
        e.Handled = true;
    }

    Point? dragStart;

    void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        dragStart = e.OriginalSource is FrameworkElement { DataContext: BrowserNode } ? e.GetPosition(FileList) : null;

    void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = e.GetPosition(FileList) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        dragStart = null;
        var nodes = FileList.SelectedItems.Cast<BrowserNode>().ToList();
        if (nodes.Count == 0)
            return;
        List<string> files;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            files = ViewModel.PrepareDragFiles(nodes);
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            ViewModel.StatusMessage = "Drag failed: " + ex.Message;
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (files.Count == 0)
            return;
        draggingOut = true;
        try
        {
            DragDrop.DoDragDrop(FileList, new DataObject(DataFormats.FileDrop, files.ToArray()), DragDropEffects.Copy);
        }
        finally
        {
            draggingOut = false;
        }
    }

    // Files dropped from Explorer are added to the current archive or folder (Edit mode only).
    bool draggingOut;

    void FileList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) && ViewModel.CanEditHere ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void FileList_Drop(object sender, DragEventArgs e)
    {
        if (draggingOut || !ViewModel.CanEditHere || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        e.Handled = true;
        ViewModel.AddDroppedFiles(paths);
    }

    void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var selected = FileList.SelectedItems.Cast<BrowserNode>().ToList();
        bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        bool onItem = e.OriginalSource is DependencyObject source && FileList.ContainerFromElement(source) is ListViewItem;
        bool extended = (onItem || keyboard) && selected.Count > 0 &&
            (settings.AlwaysOpenExtendedItemMenu || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        SaveRawContentItem.Visibility = CopyItemPathItem.Visibility = extended ? Visibility.Visible : Visibility.Collapsed;
        DecompileScriptItem.Visibility = ViewModel.DecompileScriptCommand.CanExecute(FileList.SelectedItems) ? Visibility.Visible : Visibility.Collapsed;
        ReplaceWithGtavModelItem.Visibility = ViewModel.ReplaceWithGtavModelCommand.CanExecute(FileList.SelectedItems) ? Visibility.Visible : Visibility.Collapsed;
        RestoreOriginalItem.Visibility = ViewModel.RestoreOriginalCommand.CanExecute(FileList.SelectedItems) ? Visibility.Visible : Visibility.Collapsed;
        var (copy, show) = ViewModel.ModsMenuState(selected);
        CopyToModsItem.Visibility = copy ? Visibility.Visible : Visibility.Collapsed;
        ShowInModsItem.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- tree drop

    void Tree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !draggingOut && e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            ViewModel.OpenableTreeDropPaths(paths).Any() ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Tree_Drop(object sender, DragEventArgs e)
    {
        if (draggingOut || (e.AllowedEffects & DragDropEffects.Copy) == 0 ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        var targets = ViewModel.OpenableTreeDropPaths(paths).ToArray();
        if (targets.Length == 0)
            return;

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        foreach (string target in targets)
            ViewModel.OpenStartupTarget(target);
    }

    // ---------------------------------------------------------------- tree menu

    BrowserNode? treeMenuNode;

    void Tree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null && element is not TreeViewItem)
            element = System.Windows.Media.VisualTreeHelper.GetParent(element);
        treeMenuNode = (element as TreeViewItem)?.DataContext as BrowserNode;
        if (treeMenuNode == null)
        {
            e.Handled = true;
            return;
        }
        var (copy, show) = ViewModel.ModsTreeMenuState(treeMenuNode);
        TreeCopyToModsItem.Visibility = copy ? Visibility.Visible : Visibility.Collapsed;
        TreeShowInModsItem.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TreeCloseArchiveItem.Visibility = treeMenuNode is BrowserArchiveNode ? Visibility.Visible : Visibility.Collapsed;
    }

    void TreeCopyName_Click(object sender, RoutedEventArgs e)
    {
        if (treeMenuNode != null)
            Infrastructure.SafeClipboard.SetText(treeMenuNode.Name);
    }

    void TreeCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (treeMenuNode != null)
            Infrastructure.SafeClipboard.SetText(treeMenuNode.DisplayPath);
    }

    void TreeToMods_Click(object sender, RoutedEventArgs e)
    {
        if (treeMenuNode is ArchiveNode { DiskPath: { } disk })
            ViewModel.ArchiveToModsFolder(disk);
    }

    void TreeShowInExplorer_Click(object sender, RoutedEventArgs e) => ViewModel.ShowNodeInExplorer(treeMenuNode);

    void TreeCloseArchive_Click(object sender, RoutedEventArgs e)
    {
        if (treeMenuNode is BrowserArchiveNode archive)
            ViewModel.CloseArchive(archive);
    }

    void TreeCollapseThis_Click(object sender, RoutedEventArgs e)
    {
        if (treeMenuNode != null)
            treeMenuNode.IsExpanded = false;
    }

    void TreeCollapseAll_Click(object sender, RoutedEventArgs e) => ViewModel.CollapseTree();

    void FileList_HeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: not null } header)
            return;
        ViewModel.SortFileList(header.Column switch
        {
            var column when column == NameColumn => nameof(BrowserNode.Name),
            var column when column == TypeColumn => nameof(BrowserNode.TypeName),
            var column when column == SizeColumn => nameof(BrowserNode.Size),
            var column when column == TagsColumn => nameof(BrowserNode.Tags),
            _ => nameof(BrowserNode.Attributes),
        });
    }

    void SortBy_Click(object sender, RoutedEventArgs e) => ViewModel.SortFileList((string)((FrameworkElement)sender).Tag);

    void GroupBy_Click(object sender, RoutedEventArgs e) => ViewModel.GroupFileList(((FrameworkElement)sender).Tag as string);

    void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel.NavigateToAddress(AddressBox.Text);
            AddressBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            FileList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            AddressBox.Text = ViewModel.Address;
            FileList.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Clicking the address bar outside its segments edits the full path, as in OpenIV and Windows Explorer.</summary>
    void AddressFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (AddressBox.IsVisible)
            return;
        AddressBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        Breadcrumbs.Visibility = Visibility.Hidden;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus();
        AddressBox.SelectAll();
        e.Handled = true;
    }

    void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBox.Visibility = Visibility.Collapsed;
        Breadcrumbs.Visibility = Visibility.Visible;
    }

    void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is MainViewModel.Breadcrumb { Node: { } node })
            ViewModel.NavigateTo(node);
        else
            ViewModel.OpenGameFolderCommand.Execute(null);
    }

    /// <summary>A segment's arrow lists the folders and archives inside it; the product segment lists the open roots.</summary>
    void CrumbArrow_Click(object sender, RoutedEventArgs e)
    {
        var crumb = (MainViewModel.Breadcrumb)((FrameworkElement)sender).Tag;
        var targets = crumb.Node == null ? ViewModel.Roots.ToList() : crumb.Node.Children.Where(child => child.IsContainer).ToList();
        if (targets.Count == 0)
            return;
        var menu = new ContextMenu
        {
            PlacementTarget = (FrameworkElement)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MaxHeight = 480,
        };
        foreach (var target in targets)
        {
            var item = new MenuItem { Header = target.Name, IsChecked = ViewModel.Current?.Ancestors().Prepend(ViewModel.Current).Contains(target) == true };
            item.Click += (_, _) => ViewModel.NavigateTo(target);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// A maximized custom-chrome window extends past the screen by its resize border; padding keeps the content visible.
    /// Full screen has no caption strip.
    /// </summary>
    void Window_StateChanged(object? sender, EventArgs e)
    {
        var border = SystemParameters.WindowResizeBorderThickness;
        RootPanel.Margin = WindowState == WindowState.Maximized
            ? new Thickness(border.Left + 2, border.Top + 2, border.Right + 2, border.Bottom + 2)
            : new Thickness(0);
    }

    Func<bool>? startInstallerOnClose;

    internal bool CloseForUpdate(Func<bool> startInstaller)
    {
        bool started = false;
        startInstallerOnClose = () => started = startInstaller();
        try
        {
            Close();
            return started;
        }
        finally
        {
            startInstallerOnClose = null;
        }
    }

    bool closingAfterError;

    /// <summary>
    /// Closes OpenSix after the application error window, as OpenIV's error window closes its main window: the session
    /// and settings are saved as usual, without the exit confirmation.
    /// </summary>
    internal void CloseAfterError()
    {
        closingAfterError = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;
        if (!closingAfterError && settings.ConfirmExit && AppMessageBox.Show(this, "Close OpenSix?", "OpenSix", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        ViewModel.RememberBrowserSession();
        RememberWindowSize();
        settings.Save();
        if (startInstallerOnClose?.Invoke() == false)
            e.Cancel = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!SearchAndAddressBarItem.IsChecked)
            {
                SearchAndAddressBarItem.IsChecked = true;
                SaveLayout();
            }
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}
