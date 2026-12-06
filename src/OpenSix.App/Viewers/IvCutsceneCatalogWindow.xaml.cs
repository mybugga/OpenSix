using System.IO;
using System.IO.Enumeration;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class IvCutsceneCatalogWindow : Window
{
    sealed record EpisodeRow(string Name, string Path);

    readonly Func<string, LegacyArchive> openArchive;
    readonly Func<Window, string, string> openCutscene;
    string[]? files;
    CancellationTokenSource? loading;

    internal IvCutsceneCatalogWindow(string gameFolder, Func<string, LegacyArchive> openArchive,
        Func<Window, string, string> openCutscene)
    {
        this.openArchive = openArchive;
        this.openCutscene = openCutscene;
        InitializeComponent();
        var episodes = IvCutscene.Episodes.Select(episode => new EpisodeRow(episode.Name, Path.Combine(gameFolder, episode.CutsArchive)))
            .Where(episode => File.Exists(episode.Path)).ToArray();
        Episodes.ItemsSource = episodes;
        Closed += (_, _) => loading?.Cancel();
        if (episodes.Length == 0)
            Status.Text = "No registered cutscene archives were found.";
        else
            Episodes.SelectedIndex = 0;
    }

    async void Episode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Episodes.SelectedItem is not EpisodeRow episode)
            return;
        loading?.Cancel();
        using var load = new CancellationTokenSource();
        loading = load;
        files = null;
        Cutscenes.ItemsSource = null;
        Status.Text = "Loading cutscenes…";
        try
        {
            var catalog = await Task.Run(() => LoadCutscenes(episode.Path, load.Token), load.Token);
            if (!load.IsCancellationRequested)
            {
                files = catalog;
                FilterCutscenes(catalog);
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
        {
            if (!load.IsCancellationRequested)
                Status.Text = error.Message;
        }
        finally
        {
            if (ReferenceEquals(loading, load))
                loading = null;
        }
    }

    string[] LoadCutscenes(string path, CancellationToken cancellationToken)
    {
        using var archive = openArchive(path);
        var cutscenes = new List<string>();
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.IsDirectory && entry.Path.EndsWith(".cut", StringComparison.OrdinalIgnoreCase))
                cutscenes.Add(entry.Path);
        }
        cutscenes.Sort(StringComparer.OrdinalIgnoreCase);
        return cutscenes.ToArray();
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (files is { } catalog)
            FilterCutscenes(catalog);
    }

    void FilterCutscenes(string[] catalog)
    {
        string filter = Filter.Text.Trim();
        bool mask = filter.Contains('*') || filter.Contains('?');
        string[] matches = filter.Length == 0 ? catalog : catalog.Where(path => mask
            ? FileSystemName.MatchesSimpleExpression(filter, Path.GetFileName(path), ignoreCase: true)
            : Path.GetFileName(path).Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        int previous = Cutscenes.SelectedItem is string selected ? Array.IndexOf(matches, selected) : -1;
        Cutscenes.ItemsSource = matches;
        if (matches.Length > 0)
            Cutscenes.SelectedIndex = Math.Max(previous, 0);
        Status.Text = catalog.Length == 0 ? "This archive contains no cutscenes." : $"{matches.Length:N0} cutscenes";
    }

    void Cutscene_Changed(object sender, SelectionChangedEventArgs e) => OpenCutscene.IsEnabled = Cutscenes.SelectedItem is string;

    void Cutscene_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Cutscenes, e.OriginalSource as DependencyObject) is ListBoxItem)
            OpenSelected();
    }

    void Open_Click(object sender, RoutedEventArgs e) => OpenSelected();

    void OpenSelected()
    {
        if (Episodes.SelectedItem is EpisodeRow episode && Cutscenes.SelectedItem is string path)
        {
            try { Status.Text = openCutscene(this, Path.Combine(episode.Path, path)); }
            catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error)) { Status.Text = error.Message; }
        }
    }
}
