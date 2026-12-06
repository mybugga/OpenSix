using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Services;

namespace OpenSix.App;

/// <summary>Menu bar items whose state or entries are filled in when the menu opens, as in OpenIV.</summary>
public partial class MainWindow
{
    void SortByMenu_Opened(object sender, RoutedEventArgs e) =>
        MarkChoices(SortByMenu, ViewModel.FileSortColumn, ViewModel.FileSortDescending);

    void GroupByMenu_Opened(object sender, RoutedEventArgs e) =>
        MarkChoices(GroupByMenu, ViewModel.FileGroupColumn, ViewModel.FileGroupDescending);

    /// <summary>Checks the chosen column (an untagged item stands for none) and the chosen direction.</summary>
    static void MarkChoices(MenuItem menu, string? column, bool descending)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            item.IsChecked = item.Tag switch
            {
                "Ascending" => !descending,
                "Descending" => descending,
                string tag => tag == column,
                _ => column == null,
            };
        }
    }

    void SortDirection_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SetFileSortDirection((string)((FrameworkElement)sender).Tag == "Descending");

    void GroupDirection_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SetFileGroupDirection((string)((FrameworkElement)sender).Tag == "Descending");

    /// <summary>Lists the navigation history after Back, Forward and Up One level, checking the current location.</summary>
    void GoToMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != GoToMenu)
            return;
        int fixedItems = GoToMenu.Items.IndexOf(GoToMenu.Items.OfType<Separator>().First()) + 1;
        while (GoToMenu.Items.Count > fixedItems)
            GoToMenu.Items.RemoveAt(fixedItems);
        foreach (var (path, offset) in ViewModel.NavigationHistory())
        {
            var item = new MenuItem { Header = HistoryName(path), ToolTip = path, IsChecked = offset == 0 };
            item.Click += (_, _) => ViewModel.GoToHistory(offset);
            GoToMenu.Items.Add(item);
        }
    }

    string HistoryName(string path) =>
        ViewModel.Game != null && string.Equals(path.TrimEnd('\\'), ViewModel.Game.Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? ViewModel.GameShortName
            : Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;

    /// <summary>Shows saved favorites, including nested folders, below Add and Organize as OpenIV does.</summary>
    void FavoritesMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != FavoritesMenu)
            return;
        const int fixedItems = 2;
        while (FavoritesMenu.Items.Count > fixedItems)
            FavoritesMenu.Items.RemoveAt(fixedItems);
        if (ViewModel.Favorites.Count == 0)
            return;
        FavoritesMenu.Items.Add(new Separator());
        foreach (var favorite in ViewModel.Favorites)
            FavoritesMenu.Items.Add(FavoriteItem(favorite));
    }

    MenuItem FavoriteItem(Favorite favorite)
    {
        var item = new MenuItem { Header = favorite.Name };
        if (favorite.IsFolder)
        {
            foreach (var child in favorite.Children ?? [])
                item.Items.Add(FavoriteItem(child));
            item.IsEnabled = item.Items.Count > 0;
        }
        else
        {
            item.ToolTip = favorite.Path;
            item.Command = ViewModel.OpenFavoriteCommand;
            item.CommandParameter = favorite;
        }
        return item;
    }

    /// <summary>The toolbar's Create archive drop-down offers the archive type for the current game.</summary>
    void CreateArchiveMenu_Click(object sender, RoutedEventArgs e)
    {
        var item = new MenuItem { Header = ViewModel.NewArchiveCaption, Command = ViewModel.CreateArchiveCommand };
        ShowDropDown((FrameworkElement)sender, item);
    }

    /// <summary>The toolbar's Open archive drop-down lists recent archives, or OpenIV's "no open files" placeholder.</summary>
    void RecentArchivesMenu_Click(object sender, RoutedEventArgs e)
    {
        var items = ViewModel.RecentArchives.Select(recent => new MenuItem
        {
            Header = recent.Name,
            ToolTip = recent.Path,
            Command = ViewModel.OpenRecentCommand,
            CommandParameter = recent,
        }).ToList();
        if (items.Count == 0)
            items.Add(new MenuItem { Header = "no open files", IsEnabled = false });
        ShowDropDown((FrameworkElement)sender, [.. items]);
    }

    /// <summary>The toolbar's view drop-down mirrors View > Icon, Small icon, List, Details and Tile.</summary>
    void ViewModeMenu_Click(object sender, RoutedEventArgs e)
    {
        var items = new[] { ViewLargeIcons, ViewSmallIcons, ViewList, ViewDetails, ViewTiles }.Select(view =>
        {
            var item = new MenuItem { Header = view.Header, IsChecked = view.IsChecked, Tag = view.Tag };
            item.Click += ViewMode_Click;
            return item;
        });
        ShowDropDown((FrameworkElement)sender, [.. items]);
    }

    static void ShowDropDown(FrameworkElement owner, params MenuItem[] items)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var item in items)
            menu.Items.Add(item);
        menu.IsOpen = true;
    }

    /// <summary>Starts the Windows Steps Recorder, like OpenIV's Help command of the same name.</summary>
    void RecordSteps_Click(object sender, RoutedEventArgs e)
    {
        if (StepsRecorder.Start() is { } error)
            ViewModel.StatusMessage = error;
    }

    /// <summary>Help's web items open the project's pages; ProjectLinks has the addresses.</summary>
    void ProjectLink_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string tag && Enum.TryParse(tag, out ProjectLink link) &&
            ProjectLinks.Open(link) is { } error)
            ViewModel.StatusMessage = error;
    }

    /// <summary>
    /// Hides the Help items whose page the build has no address for, and any separator that no longer separates two
    /// visible groups, so the menu never offers a link to nowhere.
    /// </summary>
    void HideMissingProjectLinks()
    {
        foreach (var item in HelpMenu.Items.OfType<MenuItem>())
            if (item.Tag is string tag && Enum.TryParse(tag, out ProjectLink link) && !ProjectLinks.IsAvailable(link))
                item.Visibility = Visibility.Collapsed;
        bool itemBefore = false;
        Separator? pending = null;
        foreach (var entry in HelpMenu.Items.OfType<Control>())
        {
            if (entry is Separator separator)
            {
                separator.Visibility = Visibility.Collapsed;
                if (itemBefore)
                    pending ??= separator;
            }
            else if (entry.Visibility == Visibility.Visible)
            {
                if (pending != null)
                    pending.Visibility = Visibility.Visible;
                pending = null;
                itemBefore = true;
            }
        }
    }
}
