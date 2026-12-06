using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace OpenSix.App.Viewers;

public partial class IvArchiveTexturePickerWindow : Window
{
    sealed record DictionaryPath(string FullPath, string RelativePath);

    internal IReadOnlyList<string> SelectedPaths { get; private set; } = [];

    internal IvArchiveTexturePickerWindow(string archive, IReadOnlyList<string> entries, int unreadable)
    {
        InitializeComponent();
        Title = $"Texture dictionaries in {Path.GetFileName(archive)}";
        Dictionaries.ItemsSource = entries.Select(path => new DictionaryPath(path, Path.GetRelativePath(archive, path))).ToArray();
        Feedback.Text = unreadable == 0 ? $"{entries.Count:N0} dictionaries" :
            $"{entries.Count:N0} dictionaries. {unreadable:N0} archive locations could not be read.";
        Loaded += (_, _) => Filter.Focus();
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (Dictionaries?.ItemsSource is { } items)
        {
            string query = Filter.Text.Trim();
            CollectionViewSource.GetDefaultView(items).Filter = item =>
                item is DictionaryPath path && path.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
    }

    void Selection_Changed(object sender, SelectionChangedEventArgs e) => Confirm.IsEnabled = Dictionaries.SelectedItems.Count != 0;

    void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs && ItemsControl.ContainerFromElement(Dictionaries, e.OriginalSource as DependencyObject) is not ListBoxItem)
            return;
        if (Dictionaries.SelectedItems.Count == 0)
            return;
        SelectedPaths = Dictionaries.SelectedItems.Cast<DictionaryPath>().Select(path => path.FullPath).ToArray();
        DialogResult = true;
    }
}
