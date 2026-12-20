using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.App.Services;
using OpenSix.Core.Archives;

namespace OpenSix.App.Tools;

public partial class IvPlacementSearchWindow : Window
{
    sealed record Row(IvPlacementHit Hit)
    {
        public string FileName => Path.GetFileName(Hit.SourcePath);

        public override string ToString() => $"{FileName} · {Hit.Placement.Section} {Hit.Placement.RecordNumber}";
    }

    sealed record DrawableChoice(uint ModelHash, string Label);

    readonly MainViewModel main;
    readonly string gameFolder;
    readonly LegacyArchiveSession session;
    readonly string? modelSource;
    CancellationTokenSource? running;
    Row[] rows = [];
    IReadOnlyList<IvModelDefinition> definitions = [];
    bool closed;

    internal IvPlacementSearchWindow(MainViewModel main, string gameFolder, LegacyArchiveSession session, string? modelSource,
        IReadOnlyList<uint>? dictionary)
    {
        InitializeComponent();
        this.main = main;
        this.gameFolder = gameFolder;
        this.session = session;
        this.modelSource = modelSource;
        Query.Text = modelSource == null ? "" : Path.GetFileNameWithoutExtension(modelSource);
        if (dictionary != null)
        {
            DrawablePicker.Visibility = Visibility.Visible;
            DrawablePicker.ItemsSource = dictionary.Select(hash => new DrawableChoice(hash,
                session.FindPlacementName(hash) is { } name ? $"{name} · 0x{hash:X8}" : $"0x{hash:X8}")).ToArray();
            DrawablePicker.SelectedIndex = 0;
        }
        Plot.LocationPicked += index =>
        {
            var row = rows[index];
            Placements.SelectedItem = row;
            Placements.ScrollIntoView(row);
        };
        Loaded += async (_, _) =>
        {
            Query.Focus();
            Query.SelectAll();
            if (modelSource != null && dictionary == null)
                Search_Click(SearchButton, new RoutedEventArgs());
            await (radarTask ??= LoadRadarAsync());
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            if (running != null)
                running.Cancel();
            else
                Close();
            e.Handled = true;
        };
    }

    async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (running != null)
        {
            running.Cancel();
            return;
        }
        bool byHash = SearchMode.SelectedIndex == 1;
        if (!ArchiveSearch.TryParseIvPlacementQuery(Query.Text, byHash, out uint hash))
        {
            Status.Text = byHash ? "Enter a 32-bit model hash in hexadecimal or decimal." : "Enter a model name.";
            return;
        }

        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        Preview3D.IsEnabled = false;
        Query.IsEnabled = SearchMode.IsEnabled = DrawablePicker.IsEnabled = false;
        SearchButton.Content = "Stop search";
        Status.Text = $"Searching the game folder and its archives for 0x{hash:X8}…";
        int skipped = 0;
        string? firstProblem = null;
        try
        {
            var result = await Task.Run(() => ArchiveSearch.SearchIvPlacements(gameFolder, hash, session.Open, cancellation.Token,
                (path, error) =>
                {
                    skipped++;
                    firstProblem ??= $"{Path.GetFileName(path)}. {error.Message}";
                }), cancellation.Token);
            if (closed)
                return;
            rows = result.Locations.Select(hit => new Row(hit)).ToArray();
            definitions = result.Definitions;
            Plot.SetLocations(result.Locations);
            Placements.ItemsSource = rows;
            Definitions.ItemsSource = definitions;
            string[] models = DrawablePicker.SelectedItem is DrawableChoice { ModelHash: var sourceHash } && sourceHash == hash && modelSource != null
                ? result.Models.Prepend(modelSource).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : result.Models.ToArray();
            Models.ItemsSource = models;
            Placements.SelectedIndex = Definitions.SelectedIndex = Models.SelectedIndex = 0;
            Status.Text = $"0x{hash:X8} · {rows.Length:N0} placements · {result.Definitions.Count:N0} definitions · {models.Length:N0} model files";
            if (skipped > 0)
                Status.Text += $" · {skipped:N0} skipped. {firstProblem}";
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Search stopped.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Status.Text = error.Message;
        }
        finally
        {
            running = null;
            Query.IsEnabled = SearchMode.IsEnabled = DrawablePicker.IsEnabled = true;
            SearchButton.Content = "Search";
            Preview3D.IsEnabled = Models.SelectedItem != null && Placements.SelectedItem is Row;
        }
    }

    void PlacementSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        Plot.Select(Placements.SelectedItem is Row row ? Array.IndexOf(rows, row) : -1);
        SourcePath.Text = (Placements.SelectedItem as Row)?.Hit.SourcePath ?? "";
        Preview3D.IsEnabled = running == null && Models.SelectedItem != null && Placements.SelectedItem is Row;
    }

    async void PreviewPlacement_Click(object sender, RoutedEventArgs e)
    {
        if (Placements.SelectedItem is not Row row || Models.SelectedItem is not string path || running != null)
            return;
        try
        {
            var viewer = main.OpenIvPlacementPreview(this, rows.Select(result => result.Hit).ToArray(), Array.IndexOf(rows, row), path, definitions);
            await (radarTask ??= LoadRadarAsync());
            if (viewer.IsLoaded)
                viewer.ShowPlacementRadar(radarTiles);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            if (!closed)
                Status.Text = error.Message;
        }
    }

    void DrawableSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DrawablePicker.SelectedItem is DrawableChoice choice)
        {
            SearchMode.SelectedIndex = 1;
            Query.Text = $"0x{choice.ModelHash:X8}";
        }
    }

    void ShowPlacement_Click(object sender, RoutedEventArgs e)
    {
        if (Placements.SelectedItem is Row row)
            main.Reveal(row.Hit.SourcePath, open: false);
    }

    void ShowDefinition_Click(object sender, RoutedEventArgs e)
    {
        if (Definitions.SelectedItem is IvModelDefinition definition)
            main.Reveal(definition.SourcePath, open: false);
    }

    void OpenDefinition_Click(object sender, RoutedEventArgs e)
    {
        if (Definitions.SelectedItem is not IvModelDefinition definition || running != null)
            return;
        try
        {
            main.OpenIvPlacementDefinition(this, definition);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status.Text = error.Message;
        }
    }

    void ShowModel_Click(object sender, RoutedEventArgs e)
    {
        if (Models.SelectedItem is string path)
            main.Reveal(path, open: false);
    }

    void CopyPosition_Click(object sender, RoutedEventArgs e)
    {
        if (Placements.SelectedItem is Row row)
        {
            var position = row.Hit.Placement.Position;
            Infrastructure.SafeClipboard.SetText(string.Create(CultureInfo.InvariantCulture, $"{position.X}, {position.Y}, {position.Z}"));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        running?.Cancel();
        radarLoad?.Cancel();
        base.OnClosed(e);
    }
}
