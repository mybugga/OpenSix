using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Services;

namespace OpenSix.App.Tools;

/// <summary>
/// Organizes favorites as OpenIV does: the edits apply to a copy, which Save writes back and Cancel discards.
/// Dropping an item on a folder moves it inside, on another item places it before that item, and on the root moves
/// it to the top level.
/// </summary>
public partial class OrganizeFavoritesWindow : Window
{
    readonly ObservableCollection<Favorite> saved;
    readonly ObservableCollection<Favorite> favorites;
    Point? dragStart;

    public OrganizeFavoritesWindow(ObservableCollection<Favorite> favorites)
    {
        InitializeComponent();
        saved = favorites;
        this.favorites = new ObservableCollection<Favorite>(favorites.Select(Copy));
        RootItem.ItemsSource = this.favorites;
    }

    static Favorite Copy(Favorite item) => new()
    {
        Name = item.Name,
        Path = item.Path,
        Filter = item.Filter,
        Children = item.Children == null ? null : new ObservableCollection<Favorite>(item.Children.Select(Copy)),
    };

    Favorite? Current => FavoriteTree.SelectedItem as Favorite;

    static ObservableCollection<Favorite>? FindParent(ObservableCollection<Favorite> items, Favorite target)
    {
        if (items.Contains(target))
            return items;
        foreach (var item in items)
            if (item.Children is { } children && FindParent(children, target) is { } result)
                return result;
        return null;
    }

    static bool Contains(Favorite folder, Favorite target) =>
        folder.Children is { } children && children.Any(child => child == target || Contains(child, target));

    void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = Viewers.Prompt.Show(this, "New favorites folder", "Name", "");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var parent = Current is { } current ? current.Children ?? FindParent(favorites, current) : favorites;
        parent?.Add(new Favorite { Name = name.Trim(), Children = [] });
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } selected)
            return;
        var name = Viewers.Prompt.Show(this, "Rename favorite", "Name", selected.Name);
        if (!string.IsNullOrWhiteSpace(name))
            selected.Name = name.Trim();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } selected)
            FindParent(favorites, selected)?.Remove(selected);
    }

    void RemoveAll_Click(object sender, RoutedEventArgs e) => favorites.Clear();

    void FavoriteTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
            Delete_Click(sender, e);
        else if (e.Key == Key.F2)
            Rename_Click(sender, e);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        saved.Clear();
        foreach (var item in favorites)
            saved.Add(item);
        DialogResult = true;
    }

    void FavoriteTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        dragStart = ItemAt(e.OriginalSource) is { DataContext: Favorite } ? e.GetPosition(FavoriteTree) : null;

    void FavoriteTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = e.GetPosition(FavoriteTree) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        dragStart = null;
        if (Current is { } item)
            DragDrop.DoDragDrop(FavoriteTree, new DataObject(typeof(Favorite), item), DragDropEffects.Move);
    }

    void FavoriteTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DropTarget(e) is not null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void FavoriteTree_Drop(object sender, DragEventArgs e)
    {
        if (DropTarget(e) is not var (destination, index) || e.Data.GetData(typeof(Favorite)) is not Favorite moving ||
            FindParent(favorites, moving) is not { } source)
            return;
        int from = source.IndexOf(moving);
        source.RemoveAt(from);
        if (source == destination && from < index)
            index--;
        destination.Insert(Math.Clamp(index, 0, destination.Count), moving);
        e.Handled = true;
    }

    /// <summary>Where a dragged favorite would land: the collection and position under the pointer, if allowed.</summary>
    (ObservableCollection<Favorite> Items, int Index)? DropTarget(DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Favorite)) is not Favorite moving)
            return null;
        var target = ItemAt(e.OriginalSource);
        if (target == null || target == RootItem)
            return (favorites, favorites.Count);
        if (target.DataContext is not Favorite over || over == moving || Contains(moving, over))
            return null;
        if (over.Children is { } children)
            return (children, children.Count);
        return FindParent(favorites, over) is { } parent ? (parent, parent.IndexOf(over)) : null;
    }

    static TreeViewItem? ItemAt(object source)
    {
        for (var node = source as DependencyObject; node != null;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is TreeViewItem item)
                return item;
        return null;
    }
}
