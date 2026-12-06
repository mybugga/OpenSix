using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OpenSix.App.Browsing;

namespace OpenSix.App;

public partial class MainWindow
{
    readonly HashSet<object?> collapsedFileGroups = [];
    readonly HashSet<Expander> fileGroupHeaders = [];
    ICollectionView? fileGroupView;
    string? fileGroupColumn;

    void UpdateFileGroupScope()
    {
        var view = ViewModel.Items;
        string? column = (view?.GroupDescriptions.FirstOrDefault() as PropertyGroupDescription)?.PropertyName;
        if (view == fileGroupView && column == fileGroupColumn)
            return;
        collapsedFileGroups.Clear();
        fileGroupView = view;
        fileGroupColumn = column;
    }

    void FileGroup_Loaded(object sender, RoutedEventArgs e)
    {
        var header = (Expander)sender;
        ApplyFileGroupExpansion(header);
        fileGroupHeaders.Add(header);
    }

    void FileGroup_Unloaded(object sender, RoutedEventArgs e) => fileGroupHeaders.Remove((Expander)sender);

    void FileGroup_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var header = (Expander)sender;
        if (fileGroupHeaders.Contains(header))
            ApplyFileGroupExpansion(header);
    }

    void ApplyFileGroupExpansion(Expander header)
    {
        UpdateFileGroupScope();
        if (header.DataContext is CollectionViewGroup group)
            header.IsExpanded = !collapsedFileGroups.Contains(group.Name);
    }

    void FileGroup_ExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { DataContext: CollectionViewGroup group } header ||
            e.OriginalSource != header || !fileGroupHeaders.Contains(header))
            return;
        UpdateFileGroupScope();
        SetFileGroupExpansion(group.Name, header.IsExpanded);
    }

    void SetFileGroupExpansion(object? name, bool expanded)
    {
        if (expanded)
            collapsedFileGroups.Remove(name);
        else
            collapsedFileGroups.Add(name);
    }

    void ExpandAllFileGroups_Click(object sender, RoutedEventArgs e) => SetAllFileGroups(expanded: true);

    void CollapseAllFileGroups_Click(object sender, RoutedEventArgs e) => SetAllFileGroups(expanded: false);

    void SetAllFileGroups(bool expanded)
    {
        UpdateFileGroupScope();
        if (FileList.Items.Groups == null)
            return;
        foreach (var group in FileList.Items.Groups.OfType<CollectionViewGroup>())
            SetFileGroupExpansion(group.Name, expanded);
        foreach (var header in fileGroupHeaders.ToArray())
            header.IsExpanded = expanded;
    }

    void FileGroupMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: Expander header } menu)
            return;
        ((MenuItem)menu.Items[0]).IsEnabled = !header.IsExpanded;
        ((MenuItem)menu.Items[1]).IsEnabled = header.IsExpanded;
    }

    void ExpandFileGroup_Click(object sender, RoutedEventArgs e) => SetPickedFileGroup(sender, expanded: true);

    void CollapseFileGroup_Click(object sender, RoutedEventArgs e) => SetPickedFileGroup(sender, expanded: false);

    static void SetPickedFileGroup(object sender, bool expanded)
    {
        if (sender is MenuItem { DataContext: Expander header })
            header.IsExpanded = expanded;
    }

    void RevealFileGroup(BrowserNode item)
    {
        UpdateFileGroupScope();
        if (collapsedFileGroups.Count == 0 || fileGroupView?.GroupDescriptions.FirstOrDefault() is not { } grouping)
            return;
        var name = grouping.GroupNameFromItem(item, 0, fileGroupView.Culture);
        if (collapsedFileGroups.Remove(name))
            foreach (var header in fileGroupHeaders.ToArray())
                if (header.DataContext is CollectionViewGroup group && Equals(group.Name, name))
                    header.IsExpanded = true;
    }
}
