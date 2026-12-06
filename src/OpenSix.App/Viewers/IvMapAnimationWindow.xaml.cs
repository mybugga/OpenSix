using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class IvMapAnimationWindow : Window
{
    sealed record ObjectRow(IvMapAnimationObject Model, string Definition);

    readonly string gameFolder;
    readonly Func<Window, IvMapAnimationObject, IReadOnlyList<IvMapAnimationObject>, string> open;
    IReadOnlyList<ObjectRow> rows = [];
    CancellationTokenSource? pending;

    internal IvMapAnimationWindow(string gameFolder, Func<Window, IvMapAnimationObject, IReadOnlyList<IvMapAnimationObject>, string> open)
    {
        this.gameFolder = gameFolder;
        this.open = open;
        InitializeComponent();
        Episodes.ItemsSource = IvMapAnimation.Episodes.Where(episode => episode.ContentPath == null ||
            File.Exists(Path.Combine(gameFolder, episode.ContentPath))).ToArray();
        Closed += (_, _) => pending?.Cancel();
        Episodes.SelectedIndex = 0;
    }

    async void Episode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Episodes.SelectedItem is not IvMapAnimationEpisode episode)
            return;
        pending?.Cancel();
        using var load = new CancellationTokenSource();
        pending = load;
        rows = [];
        Objects.ItemsSource = rows;
        Status.Text = "Loading registered IDE files…";
        try
        {
            var catalog = await Task.Run(() => IvMapAnimation.LoadCatalog(gameFolder, episode, load.Token), load.Token);
            if (!load.IsCancellationRequested)
            {
                rows = catalog.Select(item => new ObjectRow(item, Path.GetRelativePath(gameFolder, item.DefinitionPath))).ToArray();
                FilterObjects();
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!load.IsCancellationRequested)
                Status.Text = error.Message;
        }
        finally
        {
            if (ReferenceEquals(pending, load))
                pending = null;
        }
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (pending == null)
            FilterObjects();
    }

    void FilterObjects()
    {
        string query = Filter.Text.Trim();
        var matches = rows.Where(row => row.Model.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Definition.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Objects.ItemsSource = matches;
        Objects.SelectedIndex = matches.Length == 0 ? -1 : 0;
        Status.Text = rows.Count == 0 ? "No animated objects in the registered IDE files." : $"{matches.Length:N0} animated objects";
    }

    void Object_Changed(object sender, SelectionChangedEventArgs e) => Preview.IsEnabled = Objects.SelectedItem is ObjectRow;

    void Object_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Objects, e.OriginalSource as DependencyObject) is ListViewItem)
            OpenPreview();
    }

    void Preview_Click(object sender, RoutedEventArgs e) => OpenPreview();

    void OpenPreview()
    {
        if (Objects.SelectedItem is not ObjectRow row)
            return;
        try
        {
            var objects = rows.Where(candidate => candidate.Model.DefinitionPath.Equals(row.Model.DefinitionPath,
                StringComparison.OrdinalIgnoreCase)).Select(candidate => candidate.Model).ToArray();
            Status.Text = open(this, row.Model, objects);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
        {
            Status.Text = error.Message;
        }
    }
}
