using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Formats.Rdr2;
using OpenSix.Core.Resources;
using Microsoft.Win32;

namespace OpenSix.App.Tools;

public partial class SearchWindow : Window
{
    /// <summary>
    /// One OpenIV-style result: the name with the matched text highlighted, its size and type, the folder inside the
    /// archive and the archive (or disk folder) that holds it.
    /// </summary>
    public sealed record ResultItem(SearchHit Hit, string GameFolder, string Query = "")
    {
        public string Name => Hit.Name;
        public NodeIcon Icon => Hit.IsFolder ? FileTypes.FolderIcon(Hit.Name, inGameFolder: false) : FileTypes.Describe(Hit.Name).Icon;
        /// <summary>A loose file's own Windows icon, as the file list shows it.</summary>
        public ShellIcon? ShellIcon => Hit.IsFolder || Hit.InArchive ? null : ShellIcons.For(Hit.FullPath);
        public string Location
        {
            get
            {
                var parent = Hit.FullPath[..Math.Max(0, Hit.FullPath.Length - Hit.Name.Length - 1)];
                return parent.StartsWith(GameFolder, StringComparison.OrdinalIgnoreCase) ? parent[GameFolder.Length..].TrimStart('\\') : parent;
            }
        }
        public string SizeText => Hit.IsFolder ? "Folder" : FileTypes.FormatSize(Hit.Size);

        public string Details => Hit.IsFolder ? FileTypes.FolderTypeName
            : $"{FileTypes.FormatListSize(Hit.Size)}, {FileTypes.Describe(Hit.Name).Name}";

        int MatchStart => Query.Length == 0 || Query.IndexOfAny(['*', '?', '[']) >= 0
            ? -1 : Hit.Name.IndexOf(Query, StringComparison.OrdinalIgnoreCase);
        public string NameBefore => MatchStart < 0 ? Hit.Name : Hit.Name[..MatchStart];
        public string NameMatch => MatchStart < 0 ? "" : Hit.Name.Substring(MatchStart, Query.Length);
        public string NameAfter => MatchStart < 0 ? "" : Hit.Name[(MatchStart + Query.Length)..];

        /// <summary>The innermost archive in the path, or the containing disk folder outside archives.</summary>
        public string Container => Split().Container;
        /// <summary>The folder inside that archive, written as OpenIV does ("\\textures\\").</summary>
        public string InnerPath => Split().Inner;

        (string Container, string Inner) Split()
        {
            var parent = Hit.FullPath[..Math.Max(0, Hit.FullPath.Length - Hit.Name.Length - 1)];
            var parts = parent.Split('\\');
            int archive = Array.FindLastIndex(parts, part => Rpf7Archive.IsArchiveName(part) || LegacyArchive.IsArchiveName(part));
            if (archive < 0)
                return (parent, "");
            string inner = string.Join('\\', parts[(archive + 1)..]);
            return (string.Join('\\', parts[..(archive + 1)]), inner.Length == 0 ? "\\" : $"\\{inner}\\");
        }
    }

    readonly MainViewModel main;
    readonly string gameFolder;
    readonly GameInstallation? searchGame;
    readonly int initialArea;
    readonly bool standaloneSearch;
    readonly bool consoleSearch;
    readonly string? consoleRoot;
    readonly Rdr2ArchiveSession? rdr2Session;
    readonly LegacyArchiveSession? legacySession;
    readonly Func<string, Rpf8Archive>? openRpf8;
    readonly Func<string, LegacyArchive>? openLegacy;
    readonly Func<string, Rpf9Archive>? openRpf9;
    readonly bool convertAwcOpenFormats;
    readonly ObservableCollection<ResultItem> results = [];
    readonly HashSet<string> audioFiles = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource? running;
    bool exporting;
    bool audioResults;
    int files, folders, tracks;
    bool UsesGtaVSearch => !consoleSearch && openRpf8 == null && openLegacy == null && openRpf9 == null;
    bool UsesIvAudioSearch => legacySession?.Kind is GameKind.GtaIv or GameKind.Eflc;
    bool UsesMaxPayneAudioSearch => legacySession?.Kind == GameKind.MaxPayne3;

    public SearchWindow(MainViewModel main, string gameFolder, string initialQuery, bool consoleArchive = false, string? consoleRoot = null)
        : this(main, gameFolder, initialQuery, consoleArchive, consoleRoot, null) { }

    internal SearchWindow(MainViewModel main, string gameFolder, string initialQuery, bool consoleArchive, string? consoleRoot,
        BrowserArchiveNode? standaloneArchive)
    {
        InitializeComponent();
        this.main = main;
        this.gameFolder = gameFolder;
        standaloneSearch = standaloneArchive != null || consoleArchive;
        consoleSearch = consoleArchive || (!standaloneSearch && consoleRoot != null);
        searchGame = main.Game;
        this.consoleRoot = consoleRoot;
        convertAwcOpenFormats = main.Game?.Kind != GameKind.GtaVEnhanced;
        rdr2Session = consoleSearch || standaloneArchive is LegacyArchiveNode or ArchiveNode or Rpf9ArchiveNode ? null : main.Rdr2;
        openRpf8 = standaloneArchive is Rpf8ArchiveNode rpf8 ? _ => rpf8.OpenIndependent()
            : rdr2Session is { } rdr2 ? rdr2.Open : null;
        legacySession = consoleSearch || standaloneArchive is Rpf8ArchiveNode or ArchiveNode or Rpf9ArchiveNode ? null : main.LegacyArchives;
        openLegacy = standaloneArchive is LegacyArchiveNode legacy ? _ => legacy.OpenIndependent()
            : legacySession is { } session ? session.Open : null;
        // GTA VI archives are read with the keys the game folder gave, whether the game or one of its archives is searched.
        if ((standaloneArchive is Rpf9ArchiveNode || (standaloneArchive == null && !consoleSearch && main.Game?.Kind == GameKind.GtaVi)) &&
            KeyStore.Rpf9 is { } rpf9Keys)
            openRpf9 = path => Gta6ModsArchive.Open(path, rpf9Keys, KeyStore.Rpf9Names);
        if (openRpf9 != null || (openLegacy != null && !UsesIvAudioSearch && !UsesMaxPayneAudioSearch))
            SearchFor.Items.Remove(AudioTracksItem);
        foreach (var category in SearchCategory.All)
        {
            var item = new ComboBoxItem { Tag = category };
            item.SetResourceReference(ContentControl.ContentProperty, category.Key);
            SearchFor.Items.Add(item);
        }
        if (!UsesGtaVSearch)
            Area.Items.RemoveAt(2);
        int savedArea = !standaloneSearch && !consoleSearch && searchGame != null ? (int)main.Settings.GetGlobalSearchArea(searchGame) : 0;
        initialArea = savedArea >= 0 && savedArea < Area.Items.Count ? savedArea : 0;
        Area.SelectedIndex = initialArea;
        if (standaloneSearch || consoleSearch)
        {
            AreaPicker.Visibility = Visibility.Collapsed;
            Title = $"{InterfaceLocalization.Text("Ui.Search.Search")} {Path.GetFileName(gameFolder)} - OpenSix";
        }
        Results.ItemsSource = results;
        Query.Text = initialQuery;
        Loaded += (_, _) => { Query.Focus(); Query.SelectAll(); };
        UpdateCounts();
    }

    internal bool MatchesScope(GameInstallation? installation, string scope, string? consoleFolder) =>
        searchGame == installation && string.Equals(gameFolder, scope, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(consoleRoot, consoleFolder, StringComparison.OrdinalIgnoreCase);

    internal async void ShowFromBrowser(string query)
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        if (running == null && !exporting && !string.IsNullOrWhiteSpace(query))
        {
            Query.Text = query;
            await RunSearch();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape || e.Handled)
            return;
        e.Handled = true;
        if (running != null)
            running.Cancel();
        else if (!exporting)
            Close();
    }

    async void Search_Click(object sender, RoutedEventArgs e) => await RunSearch();

    async Task RunSearch()
    {
        if (exporting)
            return;
        if (running != null)
        {
            running.Cancel();
            return;
        }
        // A category can be searched with no name, listing every file of that kind.
        var category = (SearchFor.SelectedItem as ComboBoxItem)?.Tag as SearchCategory;
        if (string.IsNullOrWhiteSpace(Query.Text) && category == null)
            return;
        results.Clear();
        audioFiles.Clear();
        files = folders = tracks = 0;
        bool searchAudioTracks = SearchFor.SelectedItem == AudioTracksItem;
        audioResults = searchAudioTracks;
        string[] knownNames = [];
        if (searchAudioTracks && (UsesGtaVSearch || consoleSearch))
        {
            try
            {
                knownNames = main.MetaNames.KnownHashNames.ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // Installed name tables can still supply names if a learned name file is unavailable.
            }
        }
        UpdateCounts();
        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        SearchFor.IsEnabled = Area.IsEnabled = false;
        SearchButton.SetResourceReference(ContentControl.ContentProperty, "Ui.Search.Stop");
        Progress.Text = InterfaceLocalization.Text("Ui.Search.StopHint");

        string query = Query.Text;
        var nameMatch = string.IsNullOrWhiteSpace(query) ? _ => true : ArchiveSearch.CreateMatcher(query);
        var match = category == null ? nameMatch : name => category.Contains(name) && nameMatch(name);
        var area = (SearchArea)Area.SelectedIndex;
        var keys = KeyStore.Current;
        var token = cancellation.Token;
        var pending = new List<SearchHit>();
        int skippedLocations = 0;
        string? firstLocationError = null;
        string current = "";
        // Batch hits to the UI a few times a second so huge result sets stay responsive.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => Flush();
        timer.Start();
        try
        {
            await Task.Run(() =>
            {
                if (openRpf9 != null)
                    ArchiveSearch.RunRpf9(gameFolder, area, match, openRpf9, AddHit, path => current = path, token, LocationSkipped);
                else if (openRpf8 != null && searchAudioTracks)
                    ArchiveSearch.RunRpf8AudioTracks(gameFolder, area, match, openRpf8, rdr2Session?.AudioTrackNames,
                        AddHit, path => current = path, token, LocationSkipped);
                else if (openRpf8 != null)
                    ArchiveSearch.RunRpf8(gameFolder, area, match, openRpf8, AddHit, path => current = path, token, LocationSkipped, query);
                else if (openLegacy != null && searchAudioTracks && UsesMaxPayneAudioSearch)
                    ArchiveSearch.RunMaxPayneAudioTracks(gameFolder, area, match, openLegacy, legacySession?.MaxPayneAudioNames,
                        AddHit, path => current = path, token, LocationSkipped);
                else if (openLegacy != null && searchAudioTracks)
                    ArchiveSearch.RunIvAudioTracks(gameFolder, area, match, openLegacy, legacySession?.AudioTrackNames,
                        AddHit, path => current = path, token, LocationSkipped);
                else if (openLegacy != null)
                    ArchiveSearch.RunLegacy(gameFolder, area, match, openLegacy, AddHit, path => current = path, token, LocationSkipped);
                else if (searchAudioTracks)
                    ArchiveSearch.RunRpf7AudioTracks(gameFolder, area, match, OpenRpf7, keys?.AwcKey, AddHit,
                        path => current = path, token, knownNames, LocationSkipped);
                else
                    ArchiveSearch.RunRpf7(gameFolder, area, match, OpenRpf7,
                        AddHit, path => current = path, token, LocationSkipped);
            }, token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timer.Stop();
            Flush();
            running = null;
            SearchFor.IsEnabled = Area.IsEnabled = true;
            SearchButton.SetResourceReference(ContentControl.ContentProperty, "Ui.Search.Search");
            Progress.Text = results.Count == 0 ? InterfaceLocalization.Text("Ui.Search.NoResults") :
                FormatStatus("Ui.Search.ResultsFound", results.Count);
            if (skippedLocations > 0)
            {
                string item = searchAudioTracks ? "location" : "archive";
                string count = skippedLocations == 1 ? $"1 {item} skipped" : $"{skippedLocations:N0} {item}s skipped";
                Progress.Text += $" · {count}. {firstLocationError}";
            }
        }

        Rpf7Archive OpenRpf7(string path) => Rpf7Archive.OpenWithConsoleKeys(path, keys, KeyStore.ConsoleDirectory,
            ConsoleGameFolder.EncryptionKey(consoleRoot, path));

        void LocationSkipped(string path, Exception error)
        {
            skippedLocations++;
            firstLocationError ??= $"{Path.GetRelativePath(gameFolder, path)}. {error.Message}";
        }

        void AddHit(SearchHit hit)
        {
            lock (pending)
                pending.Add(hit);
        }

        void Flush()
        {
            List<SearchHit> batch;
            lock (pending)
            {
                batch = [.. pending];
                pending.Clear();
            }
            foreach (var hit in batch)
            {
                results.Add(new ResultItem(hit, gameFolder, query.Trim()));
                if (hit.AudioTracks.Count != 0)
                {
                    tracks += hit.AudioTracks.Count;
                    if (audioFiles.Add(hit.FullPath))
                        files++;
                }
                else if (hit.IsFolder)
                    folders++;
                else
                    files++;
            }
            if (running != null)
                Progress.Text = current.StartsWith(gameFolder, StringComparison.OrdinalIgnoreCase) ? current[gameFolder.Length..] : current;
            UpdateCounts();
        }
    }

    static string FormatStatus(string key, params object[] values) =>
        string.Format(System.Globalization.CultureInfo.CurrentUICulture, InterfaceLocalization.Text(key), values);

    void UpdateCounts() => Counts.Text = audioResults
        ? FormatStatus("Ui.Search.FileTrackCount", files, tracks)
        : FormatStatus("Ui.Search.FileFolderCount", files, folders);

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Results.SelectedItems.Count == 0)
            Selection.SetResourceReference(TextBlock.TextProperty, "Ui.Search.NoSelection");
        else
            Selection.Text = FormatStatus("Ui.Search.SelectedCount", Results.SelectedItems.Count);
    }

    ResultItem? Current => Results.SelectedItem as ResultItem;

    void Results_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || Results.ContainerFromElement(source) is not ListViewItem)
            return;
        if (Current is { Hit.AudioTracks.Count: > 0 } item &&
            (consoleSearch || item.Hit.InConsoleRpf7 || rdr2Session != null || UsesIvAudioSearch || UsesMaxPayneAudioSearch))
            Open_Click(sender, e);
        else
            GoTo_Click(sender, e);
    }

    void Results_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        var focused = e.OriginalSource is DependencyObject source &&
            Results.ContainerFromElement(source) is ListViewItem { DataContext: ResultItem item } ? item : Current;
        if (focused != null)
            RevealResult(focused, open: false);
        e.Handled = true;
    }

    void GoTo_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } current)
            RevealResult(current, open: false);
    }

    void RevealResult(ResultItem item, bool open)
    {
        if (!main.Reveal(item.Hit.FullPath, open))
            Progress.Text = $"The selected result is no longer available. {item.Name}";
    }

    async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } current)
            return;
        if (current.Hit.AudioTracks.Count == 0)
        {
            RevealResult(current, open: true);
            return;
        }

        var keys = KeyStore.Current;
        try
        {
            var matches = current.Hit.AudioTracks;
            var (audio, exportOpenFormats) = await Task.Run<(AwcContainer, Action<string>?)>(() =>
            {
                using var input = OpenResultFile(current.Hit, keys).Input;
                byte[] bytes = MainViewModel.ReadContentForConversion(input);
                if (UsesIvAudioSearch)
                    return (GtaIvAudio.Load(bytes, legacySession?.AudioTrackNames), null);
                if (legacySession?.Kind == GameKind.MaxPayne3)
                    return (legacySession.ReadMaxPayneAudio(bytes),
                        descriptor => legacySession.ExportMaxPayneAudio(descriptor, current.Name, bytes));
                if (rdr2Session != null)
                    return (Rdr2Awc.Load(bytes, rdr2Session.AudioTrackNames), null);
                if (consoleSearch || current.Hit.InConsoleRpf7 || AwcContainer.HasBigEndianHeader(bytes))
                    return (MainViewModel.LoadConsoleAudio(bytes), null);
                Action<string>? export = convertAwcOpenFormats
                    ? descriptor => AwcOpenFormats.Export(descriptor, bytes, keys?.AwcKey,
                        id => matches.FirstOrDefault(match => match.Id == id).Name)
                    : null;
                return (AwcContainer.Load(bytes, keys?.AwcKey), export);
            });
            if (IsLoaded)
                main.OpenAudioViewer(current.Name, audio, this, matches, exportOpenFormats);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or OverflowException)
        {
            Progress.Text = error.Message;
        }
    }

    void CopyName_Click(object sender, RoutedEventArgs e) =>
        Infrastructure.SafeClipboard.SetText(string.Join(Environment.NewLine, Results.SelectedItems.Cast<ResultItem>().Select(r => r.Name)));

    void CopyPath_Click(object sender, RoutedEventArgs e) =>
        Infrastructure.SafeClipboard.SetText(string.Join(Environment.NewLine, Results.SelectedItems.Cast<ResultItem>().Select(r => r.Hit.FullPath)));

    void SelectAll_Click(object sender, RoutedEventArgs e) => Results.SelectAll();

    void ExtractSelected_Click(object sender, RoutedEventArgs e) => Extract(Results.SelectedItems.Cast<ResultItem>().ToList());

    void ExtractAll_Click(object sender, RoutedEventArgs e) => Extract(results.ToList());

    bool CanExportResults => running == null && !exporting && main.IsIdle;

    public static RoutedCommand ExtractSelectedResultsCommand { get; } = new();
    public static RoutedCommand ExtractAllResultsCommand { get; } = new();

    void CanExtractSelectedResults(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = CanExportResults && Results.SelectedItems.OfType<ResultItem>().Any(IsExtractableResult);

    void CanExtractAllResults(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = CanExportResults && results.Any(IsExtractableResult);

    // Folders inside GTA VI archives are not extracted as a whole; their files can be.
    bool IsExtractableResult(ResultItem item) => !item.Hit.IsFolder || (item.Hit.InArchive && openRpf9 == null);

    async void Extract(IReadOnlyList<ResultItem> items)
    {
        if (exporting || !main.IsIdle)
            return;
        if (running != null)
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Search.StopBeforeExtracting"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var targets = items.Where(IsExtractableResult).ToArray();
        if (targets.Length == 0)
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Search.NoExtractableResults"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string title = InterfaceLocalization.Text("Ui.Search.ExtractResults").TrimEnd('…');
        if (main.ChooseArchiveExportFolder(this, title) is not { } folder)
            return;
        await ExportFiles(targets, folder, MainViewModel.ContentExportMode.Original, title);
    }

    void ResultsMenu_Opened(object sender, RoutedEventArgs e)
    {
        GoToResultItem.IsEnabled = OpenResultItem.IsEnabled = Results.SelectedItems.Count == 1;
        bool canExport = CanExportResults;
        SaveResultRawItem.Visibility = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Visibility.Visible : Visibility.Collapsed;
        SaveResultRawItem.IsEnabled = SaveResultContentItem.IsEnabled =
            canExport && Results.SelectedItems.OfType<ResultItem>().Any(item => !item.Hit.IsFolder);
    }

    void SaveContent_Click(object sender, RoutedEventArgs e) => SaveResultContent(raw: false);

    void SaveRawContent_Click(object sender, RoutedEventArgs e) => SaveResultContent(raw: true);

    async void SaveResultContent(bool raw)
    {
        if (running != null || exporting || !main.IsIdle)
            return;
        var selected = Results.SelectedItems.Cast<ResultItem>().Where(item => !item.Hit.IsFolder).ToArray();
        if (selected.Length == 0)
            return;
        string title = MainViewModel.ContentActionTitle(raw);
        if (main.ChooseArchiveExportFolder(this, title) is not { } folder)
            return;
        await ExportFiles(selected, folder,
            raw ? MainViewModel.ContentExportMode.RawContent : MainViewModel.ContentExportMode.Content, title);
    }

    async Task ExportFiles(IReadOnlyList<ResultItem> selected, string folder, MainViewModel.ContentExportMode mode, string title)
    {
        exporting = true;
        SearchButton.IsEnabled = false;
        Progress.Text = title + "…";
        string? currentItem = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            if (Volatile.Read(ref currentItem) is { } status)
                Progress.Text = status;
        };
        timer.Start();
        try
        {
            var issues = new List<string>();
            int saved = await RunResultContentExport(selected, folder, mode, issues, (position, total, path) =>
                Volatile.Write(ref currentItem, $"{title} · {position:N0}/{total:N0} · {path}"));
            Progress.Text = mode == MainViewModel.ContentExportMode.Original
                ? $"Extracted {saved:N0} file(s)." + (issues.Count > 0 ? $" Skipped {issues.Count:N0} item(s)." : "")
                : MainViewModel.ContentExportSummary(saved);
            if (issues.Count > 0 && (IsLoaded ? this : Owner) is { } owner)
                new OpenFormatsImportReportWindow(owner, Progress.Text, issues, title).Show();
        }
        finally
        {
            timer.Stop();
            exporting = false;
            SearchButton.IsEnabled = true;
        }
    }

    internal async Task<int> RunResultContentExport(IReadOnlyList<ResultItem> selected, string folder, MainViewModel.ContentExportMode mode,
        List<string> issues, Action<int, int, string>? reportProgress = null)
    {
        var keys = KeyStore.Current;
        using var rpf8Batch = openRpf8 == null ? null : new Rpf8ReadBatch(openRpf8);
        using var legacyBatch = openLegacy == null ? null : new LegacyReadBatch(openLegacy);
        using var rpf7Batch = openRpf8 == null && openLegacy == null && openRpf9 == null
            ? new Rpf7ReadBatch(path => Rpf7Archive.OpenWithConsoleKeys(path, keys, KeyStore.ConsoleDirectory,
                ConsoleGameFolder.EncryptionKey(consoleRoot, path)))
            : null;
        var sources = selected.Where(item => !item.Hit.IsFolder).DistinctBy(item => item.Hit.FullPath, StringComparer.OrdinalIgnoreCase).Select(item =>
            new MainViewModel.ContentExportSource(item.Name, item.Hit.FullPath, () => OpenResultFile(item.Hit, keys, rpf8Batch, rpf7Batch, legacyBatch))
            {
                ConvertGtaVFormats = UsesGtaVSearch && !item.Hit.InConsoleRpf7,
                ConvertAwcOpenFormats = convertAwcOpenFormats,
                AwcKey = keys?.AwcKey,
                ReadRdr2Metadata = mode != MainViewModel.ContentExportMode.Content || rdr2Session == null
                    ? null : main.Rdr2MetadataReader(item.Name, rdr2Session),
                Rdr2Session = rdr2Session,
                LegacySession = legacySession,
            }).ToArray();
        var folders = mode == MainViewModel.ContentExportMode.Original && openRpf9 == null
            ? selected.Where(item => item.Hit is { IsFolder: true, InArchive: true })
                .DistinctBy(item => item.Hit.FullPath, StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        int position = 0;
        int total = sources.Length + folders.Length;
        Action<string>? reportItem = reportProgress == null ? null : path => reportProgress(++position, total, path);
        return await main.RunContentExport(sources, folder, mode, issues, folders.Length == 0 ? null :
            () => ExtractFolders(folders, folder, sources.Select(source => source.Name), rpf8Batch, rpf7Batch, legacyBatch, issues, reportItem), reportItem);
    }

    MainViewModel.OpenedContent OpenResultFile(SearchHit hit, GtaVKeys? keys, Rpf8ReadBatch? rpf8Batch = null,
        Rpf7ReadBatch? rpf7Batch = null, LegacyReadBatch? legacyBatch = null)
    {
        if (!hit.InArchive)
            return MainViewModel.OpenLooseContent(hit.FullPath);

        if (openRpf8 != null)
        {
            bool isResource;
            var input = rpf8Batch == null
                ? Rpf8Path.OpenFile(hit.FullPath, openRpf8, out isResource)
                : rpf8Batch.OpenFile(hit.FullPath, out isResource);
            try
            {
                if (!isResource)
                {
                    Span<byte> signature = stackalloc byte[sizeof(uint)];
                    isResource = input.ReadAtLeast(signature, signature.Length, false) == signature.Length &&
                        Rsc8Resource.HasSignature(signature);
                    input.Position = 0;
                }
                return new MainViewModel.OpenedContent(input, isResource);
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }
        if (openRpf9 != null)
            return MainViewModel.OpenArchivedContent(Rpf9Path.Extract(hit.FullPath, openRpf9, out _), isResource: false);
        if (openLegacy != null)
        {
            LegacyArchiveFormat containingFormat;
            var bytes = legacyBatch == null
                ? LegacyPath.Extract(hit.FullPath, openLegacy, out containingFormat)
                : legacyBatch.Extract(hit.FullPath, out containingFormat);
            bool isResource = bytes.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Rsc5Resource.Magic;
            return MainViewModel.OpenArchivedContent(bytes, isResource, containingFormat == LegacyArchiveFormat.Rpf3);
        }

        bool rpf7Resource;
        Rpf7Platform platform;
        var rpf7Input = rpf7Batch == null
            ? Rpf7Path.OpenFileWithConsoleKeys(hit.FullPath, keys, KeyStore.ConsoleDirectory,
                out rpf7Resource, out platform, ConsoleGameFolder.EncryptionKey(consoleRoot, hit.FullPath))
            : rpf7Batch.OpenFile(hit.FullPath, out rpf7Resource, out platform);
        return new MainViewModel.OpenedContent(rpf7Input, rpf7Resource, ArchivePlatform: platform);
    }

    /// <summary>The arrow beside Extract results offers the other ways to save the result list.</summary>
    void ExtractMenu_Click(object sender, RoutedEventArgs e)
    {
        var export = new MenuItem { Header = "Export as text..." };
        export.Click += ExportText_Click;
        new ContextMenu
        {
            PlacementTarget = (UIElement)sender,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Items = { export },
            IsOpen = true,
        };
    }

    void ExportText_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Names and sizes (*.txt)|*.txt|Full paths (*.txt)|*.txt",
            FileName = "SearchExport.txt",
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            WriteTextExport(dialog.FileName, pathsOnly: dialog.FilterIndex == 2);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Progress.Text = $"Couldn't export search results. {error.Message}";
        }
    }

    void WriteTextExport(string path, bool pathsOnly)
    {
        var lines = pathsOnly
            ? results.Select(result => result.Hit.FullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            : results.Select(result => FormattableString.Invariant($"{result.Name}\t{result.Hit.Size}"));
        MainViewModel.WriteContentFile(path, output =>
        {
            using var writer = new StreamWriter(output);
            foreach (string line in lines)
                writer.WriteLine(line);
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        running?.Cancel();
        if (!standaloneSearch && !consoleSearch && searchGame != null && Area.SelectedIndex >= 0 && Area.SelectedIndex != initialArea)
            main.Settings.RememberGlobalSearchArea(searchGame, (SearchArea)Area.SelectedIndex);
        base.OnClosed(e);
    }
}
