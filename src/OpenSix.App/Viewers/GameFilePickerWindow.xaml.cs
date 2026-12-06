using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

/// <summary>What a file picker looks for: its title, the file extensions and the loose file dialog filter.</summary>
internal sealed record GameFilePickerOptions(string Title, IReadOnlyList<string> Extensions, string LooseFilter);

/// <summary>A file the picker lists: its name, the folder or archive path it is in, and its full path.</summary>
internal sealed record GameFileRow(string Name, string Location, string Path)
{
    public override string ToString() => Name;
}

public partial class GameFilePickerWindow : Window
{
    readonly string? folder;
    readonly GameFilePickerOptions options;
    CancellationTokenSource? pending;
    bool closed;

    public string? SelectedPath { get; private set; }

    /// <param name="folder">The GTA V folder whose archives Search scans, or null to offer only listed and loose files.</param>
    /// <param name="nearby">Files listed before any search, such as those in the archive the open model came from.</param>
    internal GameFilePickerWindow(string? folder, GameFilePickerOptions options, IReadOnlyList<GameFileRow>? nearby = null)
    {
        InitializeComponent();
        this.folder = folder;
        this.options = options;
        Title = options.Title;
        Query.IsEnabled = SearchFiles.IsEnabled = folder != null && Directory.Exists(folder);
        if (nearby is { Count: > 0 })
        {
            Files.ItemsSource = nearby;
            Files.SelectedIndex = 0;
            Status.Text = Format("Ui.Picker.Results", nearby.Count);
        }
        Loaded += (_, _) =>
        {
            if (Query.IsEnabled)
                Query.Focus();
            else
                Files.Focus();
        };
        Closed += (_, _) =>
        {
            closed = true;
            pending?.Cancel();
        };
    }

    static string Format(string key, int count) =>
        string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text(key), count.ToString("N0", CultureInfo.CurrentCulture));

    async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await SearchAsync();
    }

    async Task SearchAsync()
    {
        if (pending != null)
        {
            pending.Cancel();
            return;
        }
        if (folder == null || string.IsNullOrWhiteSpace(Query.Text))
            return;

        using var search = new CancellationTokenSource();
        pending = search;
        Files.ItemsSource = null;
        var match = ArchiveSearch.CreateMatcher(Query.Text);
        var keys = KeyStore.Current;
        var extensions = options.Extensions;
        SearchFiles.Content = InterfaceLocalization.Text("Ui.Picker.StopSearch");
        Status.Text = InterfaceLocalization.Text("Ui.Picker.Searching");
        var rows = new List<GameFileRow>();
        try
        {
            await Task.Run(() => ArchiveSearch.Run(folder, SearchArea.Everywhere, name =>
                extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) && match(name), keys, hit =>
                {
                    if (!hit.IsFolder)
                        rows.Add(new GameFileRow(hit.Name, Path.GetRelativePath(folder, Path.GetDirectoryName(hit.FullPath)!), hit.FullPath));
                }, null, search.Token), search.Token);
            if (closed)
                return;
            Files.ItemsSource = rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            Files.SelectedIndex = rows.Count == 0 ? -1 : 0;
            Status.Text = Format("Ui.Picker.Results", rows.Count);
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested)
        {
            if (!closed)
                Status.Text = InterfaceLocalization.Text("Ui.Picker.Stopped");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            if (!closed)
                Status.Text = error.Message;
        }
        finally
        {
            pending = null;
            if (!closed)
                SearchFiles.Content = InterfaceLocalization.Text("Ui.Picker.Search");
        }
    }

    void File_Changed(object sender, SelectionChangedEventArgs e) => UseFile.IsEnabled = Files.SelectedItem is GameFileRow;

    void UseFile_Click(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs && ItemsControl.ContainerFromElement(Files, e.OriginalSource as DependencyObject) is not ListViewItem)
            return;
        if (Files.SelectedItem is GameFileRow row)
            Select(row.Path);
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = options.LooseFilter };
        if (dialog.ShowDialog(this) == true)
            Select(dialog.FileName);
    }

    void Select(string path)
    {
        SelectedPath = path;
        DialogResult = true;
    }
}
