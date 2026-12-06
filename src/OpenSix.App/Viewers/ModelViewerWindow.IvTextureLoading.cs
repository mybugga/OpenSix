using System.IO;
using System.Windows;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    string? ivTextureFolder;
    LegacyArchiveSession? ivTextureArchives;
    CancellationToken ivTextureCancellation;

    internal void ConfigureIvTextureLoading(string folder, LegacyArchiveSession? archives)
    {
        ivTextureFolder = folder;
        ivTextureArchives = archives;
        LoadTextures.ToolTip = "Load textures from a GTA IV .wtd file";
        LoadArchiveTextures.Visibility = archives != null ? Visibility.Visible : Visibility.Collapsed;
        var lifetime = new CancellationTokenSource();
        ivTextureCancellation = lifetime.Token;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
    }

    async Task BrowseIvLooseTextures()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "GTA IV texture dictionary (*.wtd)|*.wtd",
            InitialDirectory = ivTextureFolder,
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) == true)
            await LoadIvTextureDictionaries(dialog.FileNames, File.ReadAllBytes);
    }

    async void LoadIvArchiveTextures_Click(object sender, RoutedEventArgs e)
    {
        if (ivTextureArchives is not { } archives)
            return;
        var dialog = new OpenFileDialog
        {
            Filter = "GTA IV archives (*.img;*.rpf)|*.img;*.rpf",
            InitialDirectory = ivTextureFolder,
        };
        if (dialog.ShowDialog(this) == true)
            await ChooseIvArchiveTextures(dialog.FileName, archives);
    }

    async Task ChooseIvArchiveTextures(string archivePath, LegacyArchiveSession archives)
    {
        var cancel = ivTextureCancellation;
        var previousStatus = Status.Content;
        LoadTextures.IsEnabled = LoadArchiveTextures.IsEnabled = false;
        try
        {
            Status.Content = $"Looking for texture dictionaries in {Path.GetFileName(archivePath)}…";
            var (entries, unreadable) = await Task.Run(() => FindIvArchiveTextures(archivePath, archives, cancel), cancel);
            if (cancel.IsCancellationRequested)
                return;
            if (entries.Count == 0)
            {
                Status.Content = unreadable == 0 ? "This archive contains no named .wtd files." :
                    $"No named .wtd files found. {unreadable:N0} archive locations could not be read.";
                return;
            }

            var picker = new IvArchiveTexturePickerWindow(archivePath, entries, unreadable) { Owner = this };
            if (picker.ShowDialog() == true)
                await LoadIvTextureDictionaries(picker.SelectedPaths, path => LegacyPath.Extract(path, archives.Open));
            else
                Status.Content = previousStatus;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
                LoadTextures.IsEnabled = LoadArchiveTextures.IsEnabled = true;
        }
    }

    static (IReadOnlyList<string> Entries, int Unreadable) FindIvArchiveTextures(string path, LegacyArchiveSession archives,
        CancellationToken cancel)
    {
        var entries = new List<string>();
        int unreadable = 0;
        ArchiveSearch.RunLegacy(path, SearchArea.Everywhere, name => name.EndsWith(".wtd", StringComparison.OrdinalIgnoreCase),
            archives.Open, hit =>
            {
                if (hit.InArchive && !hit.IsFolder)
                    entries.Add(hit.FullPath);
            }, null, cancel, (_, _) => unreadable++);
        entries.Sort(StringComparer.OrdinalIgnoreCase);
        return (entries, unreadable);
    }

    async Task LoadIvTextureDictionaries(IReadOnlyList<string> paths, Func<string, byte[]> read)
    {
        var cancel = ivTextureCancellation;
        LoadTextures.IsEnabled = LoadArchiveTextures.IsEnabled = false;
        try
        {
            int loaded = 0;
            var issues = new List<string>();
            foreach (string path in paths)
            {
                try
                {
                    var result = await Task.Run(() => WtdTextureDictionary.Load(read(path)), cancel);
                    if (cancel.IsCancellationRequested)
                        return;
                    textures.AddExternal(result.Dictionary);
                    if (result.Dictionary.Textures.Count != 0)
                        loaded++;
                    issues.AddRange(result.Issues.Select(issue => $"{Path.GetFileName(path)}: {issue}"));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException)
                {
                    issues.Add($"{Path.GetFileName(path)}: {error.Message}");
                }
            }
            if (loaded != 0)
                BuildScene(resetCamera: false);
            if (issues.Count == 0)
                Status.Content = loaded == 0 ? "No usable textures were found." : $"Loaded {loaded:N0} texture dictionaries.";
            else
                Status.Content = $"Loaded {loaded:N0} texture dictionaries. {issues[0]}";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
                LoadTextures.IsEnabled = LoadArchiveTextures.IsEnabled = true;
        }
    }
}
