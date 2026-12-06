using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf7;
using Microsoft.Win32;

namespace OpenSix.App.Tools;

/// <summary>
/// Archive Defragmenter: rebuilds each listed archive in a worker thread.
/// There is no cancel: an interrupted rebuild would leave the archive half filled, so the window can't close while working.
/// </summary>
public partial class DefragmenterWindow : Window
{
    readonly MainViewModel main;
    readonly AppSettings settings;
    readonly ObservableCollection<Entry> entries = [];
    bool working;

    public DefragmenterWindow(MainViewModel main, AppSettings settings)
    {
        InitializeComponent();
        this.main = main;
        this.settings = settings;
        List.ItemsSource = entries;
    }

    public enum EntryState { Waiting, Working, Done, Failed }

    public sealed class Entry(string path, string type) : ObservableObject
    {
        EntryState state;

        public string Path { get; } = path;
        public string Name => System.IO.Path.GetFileName(Path);
        public string Location => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Type { get; } = type;

        public EntryState State
        {
            get => state;
            set
            {
                if (Set(ref state, value))
                    OnPropertyChanged(nameof(StateGlyph));
            }
        }

        public string StateGlyph => State switch
        {
            EntryState.Working => "\uE895",
            EntryState.Done => "\uE73E",
            EntryState.Failed => "\uE711",
            _ => "",
        };

    }

    /// <summary>Adds an archive (a file on disk, or a path into nested archives) unless it is listed already.</summary>
    public void AddArchive(string path)
    {
        if (!entries.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            string type = main.FindNode(path) switch
            {
                ArchiveNode => "RPF7",
                LegacyArchiveNode { LoadedFormat: { } format } => format.ToString().ToUpperInvariant(),
                _ when System.IO.Path.GetExtension(path).Equals(".img", StringComparison.OrdinalIgnoreCase) => "IMG3",
                _ => main.LegacyArchives != null ? "RPF" : "RPF7",
            };
            entries.Add(new Entry(path, type));
        }
    }

    void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Add archives", Filter = "RAGE archive (*.rpf, *.img)|*.rpf;*.img|All files (*.*)|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            foreach (var file in dialog.FileNames)
                AddArchive(file);
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Add folder" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dialog.FolderName, "*", SearchOption.AllDirectories))
                AddArchive(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in List.SelectedItems.Cast<Entry>().ToList())
            entries.Remove(entry);
    }

    void Clear_Click(object sender, RoutedEventArgs e) => entries.Clear();

    async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (working || entries.Count == 0)
            return;
        working = true;
        RunButton.IsEnabled = CloseButton.IsEnabled = ListButtons.IsEnabled = false;
        var keys = KeyStore.Current;
        var legacy = main.LegacyArchives;
        var mode = main.TocMode;
        var temp = Path.Combine(Path.GetTempPath(), "OpenSix", "rebuild");
        int processed = 0;
        bool allOk = true;
        foreach (var entry in entries)
            entry.State = EntryState.Waiting;
        foreach (var entry in entries.ToList())
        {
            entry.State = EntryState.Working;
            Progress.Value = 0;
            bool rebuildLegacy = legacy != null && entry.Type != "RPF7";
            main.ReleaseArchive(entry.Path);
            try
            {
                if (rebuildLegacy)
                    await Task.Run(() => legacy!.Rebuild(entry.Path));
                else
                    await Task.Run(() => Rebuild(entry.Path, keys, mode, temp));
                entry.State = EntryState.Done;
                Progress.Value = Progress.Maximum;
                processed++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                entry.State = EntryState.Failed;
                allOk = false;
            }
            main.ArchiveRewritten(entry.Path);
        }
        working = false;
        RunButton.IsEnabled = CloseButton.IsEnabled = ListButtons.IsEnabled = true;
        AppMessageBox.Show(this, allOk ? "All complete." : "Some files are not processed.", Title, MessageBoxButton.OK,
            allOk ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (processed == 1 && entries.Count == 1 && entries[0].State == EntryState.Done
            && (settings.AlwaysOpenArchiveAfterRebuild
                || AppMessageBox.Show(this, "Open rebuilt archive?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
        {
            main.OpenPath(entries[0].Path);
            Close();
        }
    }

    void Rebuild(string path, Core.Crypto.GtaVKeys? keys, Rpf7TocMode mode, string temp)
    {
        // A plain file must be writable; a path into nested archives is checked when it is opened.
        if (File.Exists(path))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) { }
        }
        using var edit = Rpf7EditPath.Open(path, keys, mode);
        if (edit.Item != edit.Editor.Root)
            throw new InvalidOperationException($"{path} is not an archive.");
        int total = Math.Max(1, edit.Editor.ItemCount * 2);
        int done = 0;
        Dispatcher.Invoke(() => { Progress.Maximum = total; Progress.Value = 0; });
        edit.Editor.Defragment(temp, _ =>
        {
            int value = ++done;
            Dispatcher.BeginInvoke(() => Progress.Value = Math.Min(value, total));
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (working)
            e.Cancel = true;
        base.OnClosing(e);
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
