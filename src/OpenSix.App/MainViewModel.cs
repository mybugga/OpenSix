using System.IO;
using System.Globalization;
using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Archives.Rpf8;
using OpenSix.Core.Crypto;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed class NotificationAction(string text, Action action)
{
    public string Text { get; } = text;
    public ICommand Command { get; } = new RelayCommand(action);
}

/// <summary>A banner above the file list: title, text, an optional note and up to a few buttons.</summary>
public sealed class Notification(string title, string text, Color color, params NotificationAction[] actions)
{
    public string Title { get; } = title;
    public string Text { get; } = text;
    public string? Note { get; init; }
    public IReadOnlyList<NotificationAction> Actions { get; } = actions;
    public Brush Background { get; } = new SolidColorBrush(color);
}

public sealed partial class MainViewModel : ObservableObject
{
    // Banner colours follow the explorer conventions: blue informs, orange warns, red blocks.
    static readonly Color InfoBlue = Color.FromRgb(0x00, 0x62, 0xB1);
    static readonly Color WarnOrange = Color.FromRgb(0x91, 0x43, 0x05);

    readonly AppSettings settings;
    internal AppSettings Settings => settings;
    readonly Stack<BrowserNode> back = new();
    readonly Stack<BrowserNode> forward = new();
    BrowserNode? current;
    ICollectionView? items;
    string searchText = "";
    Func<string, bool> matchesSearchName = ArchiveSearch.CreateMatcher("");
    string address = "";
    int selectedCount;
    long selectedBytes;
    bool selectedFiles;
    string statusMessage = "";
    GameInstallation? game;
    BrowserNode? previewNode;
    string previewText = "";

    public MainViewModel(AppSettings settings)
    {
        this.settings = settings;
        Roots.CollectionChanged += (_, _) => MarkOpenedSection();
        GoBackCommand = new RelayCommand(GoBack, () => back.Count > 0);
        GoForwardCommand = new RelayCommand(GoForward, () => forward.Count > 0);
        GoUpCommand = new RelayCommand(GoUp, () => Current?.Parent != null);
        RefreshCommand = new RelayCommand(Refresh, () => Current != null);
        OpenGameFolderCommand = new RelayCommand(OpenGameFolder, () => GameFolderRoot != null);
        OpenArchiveCommand = new RelayCommand(OpenArchiveFromDisk);
        OpenFolderCommand = new RelayCommand(OpenFolderFromDisk);
        OpenUserDocumentsCommand = new RelayCommand(OpenUserDocuments,
            () => Game != null && UserDocumentsPath(Game) is { } documents && Directory.Exists(documents));
        OpenLooseFileCommand = new RelayCommand(OpenLooseFile, CanOpenLooseFile);
        ImportKeysCommand = new RelayCommand(ImportKeys);
        ImportRdr2NamesCommand = new RelayCommand(ImportRdr2Names, () => Rdr2 != null && !IsBusy);
        CopyPathCommand = new RelayCommand(p => CopyText(Selected(p).Select(n => n.DisplayPath)), p => Selected(p).Count > 0);
        CopyNameCommand = new RelayCommand(p => CopyText(Selected(p).Select(n => n.Name)), p => Selected(p).Count > 0);
        CopyFileListCommand = new RelayCommand(CopyFileList, () => Current != null);
        ShowInExplorerCommand = new RelayCommand(p => ShowInExplorer(Selected(p).FirstOrDefault() ?? Current), _ => Current != null);
        ExtractCommand = new RelayCommand(p => Extract(Selected(p)), p => !IsBusy && Selected(p).Any(IsExtractable));
        ExtractAllCommand = new RelayCommand(ExtractCurrentArchive,
            () => !IsBusy && CurrentArchive()?.Children.Any(IsExtractable) == true);
        SaveContentCommand = new RelayCommand(p => SaveSelectedContent(Selected(p), raw: false), p => !IsBusy && Selected(p).Any(IsContentFile));
        SaveRawContentCommand = new RelayCommand(p => SaveSelectedContent(Selected(p), raw: true), p => !IsBusy && Selected(p).Any(IsContentFile));
        CloseArchiveCommand = new RelayCommand(CloseCurrentArchive, () => !IsBusy && CurrentArchive() != null);
        CloseAllArchivesCommand = new RelayCommand(CloseAllArchives, () => !IsBusy && Roots.SelectMany(root => root.OpenArchiveBranches()).Any());
        CloseAllFoldersCommand = new RelayCommand(CloseAllFolders, () => !IsBusy && OpenedFolders().Any());
        GlobalSearchCommand = new RelayCommand(value => ShowGlobalSearch(value as string), _ => Game != null || StandaloneSearchArchive != null);
        PlacementSearchCommand = new RelayCommand(ShowPlacementSearch, CanShowPlacementSearch);
        MapAnimationCommand = new RelayCommand(ShowMapAnimations, () => Game?.Kind is GameKind.GtaIv or GameKind.Eflc && LegacyArchives != null);
        CutsceneCatalogCommand = new RelayCommand(ShowCutsceneCatalog, () => Game?.Kind is GameKind.GtaIv or GameKind.Eflc && LegacyArchives != null);
        HashGeneratorCommand = new RelayCommand(() => new Tools.HashGeneratorWindow(settings) { Owner = Application.Current.MainWindow }.Show());
        ViewAsTextCommand = new RelayCommand(p => ViewSelectedAs(p, hex: false), p => Selected(p) is [{ IsContainer: false }]);
        ViewAsHexCommand = new RelayCommand(p => ViewSelectedAs(p, hex: true), p => Selected(p) is [{ IsContainer: false }]);
        ClearSearchCommand = new RelayCommand(() => SearchText = "", () => SearchText.Length > 0);
        FilterByNameCommand = new RelayCommand(p =>
        {
            if (Selected(p) is [var node])
                SearchText = Path.GetFileNameWithoutExtension(node.Name);
        }, p => Selected(p).Count == 1);
        FilterByTypeCommand = new RelayCommand(p =>
        {
            if (Selected(p) is [var node] && Path.HasExtension(node.Name))
                SearchText = "*" + Path.GetExtension(node.Name);
        }, p => Selected(p) is [var node] && Path.HasExtension(node.Name));
        FilterOnlyThisCommand = new RelayCommand(p =>
        {
            if (Selected(p) is [var node])
                SearchText = node.Name;
        }, p => Selected(p).Count == 1);
        OpenRecentCommand = new RelayCommand(p => { if (p is RecentArchive item) OpenPath(item.Path); },
            p => p is RecentArchive item && File.Exists(item.Path));
        ToggleRecentPinCommand = new RelayCommand(p => { if (p is RecentArchive item) ToggleRecentPin(item); });
        AddToFavoritesCommand = new RelayCommand(() => AddFavorite(null), () => Current != null);
        AddItemToFavoritesCommand = new RelayCommand(p => AddFavorite(Selected(p).FirstOrDefault()), p => Selected(p).Count == 1);
        OrganizeFavoritesCommand = new RelayCommand(OrganizeFavorites);
        OpenFavoriteCommand = new RelayCommand(p => { if (p is Favorite f) OpenFavorite(f); });
        AboutCommand = new RelayCommand(() => new Tools.AboutWindow { Owner = Application.Current.MainWindow }.ShowDialog());
        DefragmentCommand = new RelayCommand(ShowDefragmenter, () => SupportsEditMode && !EditsOnlyFolders && !IsBusy);
        PackageInstallerCommand = new RelayCommand(ChoosePackage, () => CanOpenPackage(Game) || Game is { Kind: GameKind.GtaVi });
        ImportPedCommand = new RelayCommand(ShowPedImport, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        PortModelCommand = new RelayCommand(ShowModelPorter, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        ImportAnimationsCommand = new RelayCommand(ShowAnimationImport, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        AnimationBuilderCommand = new RelayCommand(ShowAnimationBuilder, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        ParticleBuilderCommand = new RelayCommand(ShowParticleBuilder, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        PortVehicleCommand = new RelayCommand(ShowVehiclePorter, () => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        PortModCommand = new RelayCommand(ShowModPorter, _ => Game is { Kind: GameKind.GtaVi } && KeyStore.Rpf9 != null && !IsBusy);
        AddonSoundsCommand = new RelayCommand(ShowAddonSounds, () => Game is { Kind: GameKind.GtaVi } && !IsBusy);
        LearnNamesCommand = new RelayCommand(LearnNames, () => Game is { IsGtaV: true } && !IsBusy);
        BuildGta6NameListsCommand = new RelayCommand(() => StartGta6NameLists(rebuild: true), CanBuildGta6NameLists);
        ArchivePropertiesCommand = new RelayCommand(ShowArchiveProperties, () => InnermostArchive(Current) != null);
        InitializeEditing();
        InitializeMods();
        InitializeGta6Packages();
        InitializeGta6Legacy();
        InitializeGameLaunch();
        InitializeOpenFormats();
        InitializeOpenFormatsBatch();
        InitializeOpenFormatsValidation();
        InitializeUpdates();
        InitializeScripts();
    }

    public ICommand DefragmentCommand { get; }
    public ICommand PackageInstallerCommand { get; }
    public ICommand ImportPedCommand { get; }
    public ICommand PortModelCommand { get; }
    public ICommand ImportAnimationsCommand { get; }
    public ICommand AnimationBuilderCommand { get; }
    public ICommand ParticleBuilderCommand { get; }
    public ICommand PortVehicleCommand { get; }
    public ICommand PortModCommand { get; }
    public ICommand AddonSoundsCommand { get; }
    public ICommand LearnNamesCommand { get; }
    public ICommand ArchivePropertiesCommand { get; }

    public ObservableCollection<BrowserNode> Roots { get; } = [];
    public ObservableCollection<Notification> Notifications { get; } = [];

    public ICommand GoBackCommand { get; }
    public ICommand GoForwardCommand { get; }
    public ICommand GoUpCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenGameFolderCommand { get; }
    public ICommand OpenArchiveCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand OpenUserDocumentsCommand { get; }
    public ICommand ImportKeysCommand { get; }
    public ICommand ImportRdr2NamesCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand CopyNameCommand { get; }
    public ICommand CopyFileListCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand ExtractCommand { get; }
    public ICommand ExtractAllCommand { get; }
    public ICommand SaveContentCommand { get; }
    public ICommand SaveRawContentCommand { get; }
    public ICommand CloseArchiveCommand { get; }
    public ICommand CloseAllArchivesCommand { get; }
    public ICommand CloseAllFoldersCommand { get; }
    public ICommand GlobalSearchCommand { get; }
    public ICommand HashGeneratorCommand { get; }
    public ICommand ViewAsTextCommand { get; }
    public ICommand ViewAsHexCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand FilterByNameCommand { get; }
    public ICommand FilterByTypeCommand { get; }
    public ICommand FilterOnlyThisCommand { get; }
    public ICommand OpenRecentCommand { get; }
    public ICommand ToggleRecentPinCommand { get; }
    public ICommand AddToFavoritesCommand { get; }
    public ICommand AddItemToFavoritesCommand { get; }
    public ICommand OrganizeFavoritesCommand { get; }
    public ICommand OpenFavoriteCommand { get; }
    public ICommand AboutCommand { get; }

    public GameInstallation? Game
    {
        get => game;
        private set
        {
            if (Set(ref game, value))
            {
                OnPropertyChanged(nameof(GameName));
                OnPropertyChanged(nameof(GameShortName));
                OnPropertyChanged(nameof(Platform));
                OnPropertyChanged(nameof(IsEditMode));
                OnPropertyChanged(nameof(IsReadMode));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(NewArchiveCaption));
            }
        }
    }

    public string GameName => Game == null ? "No game" : GameInstallations.FullTitle(Game.Kind) is { Length: > 0 } title ? title : Game.Title;
    public string GameShortName => Game == null ? "No game" : GameInstallations.ShortTitle(Game.Kind) is { Length: > 0 } title ? title : Game.Title;

    /// <summary>OpenIV's caption: the innermost open archive, or the game outside archives, then the work mode.</summary>
    public string WindowTitle =>
        $"OpenSix - {CurrentArchive()?.Name ?? GameShortName} - [{(IsEditMode ? "Edit mode" : "Read only mode")}]";

    /// <summary>The New menu's archive entry. OpenIV names the archive type and version it creates for GTA V.</summary>
    public string NewArchiveCaption => Game is { IsGtaV: true } or { Kind: GameKind.GtaVConsole }
        ? "RPF Archive (.rpf, Version: 7)" : "Archive...";

    /// <summary>True outside archives, where items exist on disk and Show in Windows Explorer applies.</summary>
    public bool IsBrowsingDisk => CurrentArchive() == null;
    public string Platform => Game?.Platform ?? "";

    public BrowserNode? Current
    {
        get => current;
        private set
        {
            if (!Set(ref current, value))
                return;
            Address = value?.DisplayPath ?? "";
            Breadcrumbs = value == null ? [] : [new Breadcrumb("OpenSix", null), .. value.Ancestors().Reverse().Append(value)
                .Select(node => new Breadcrumb(node.Name, node))];
            OnPropertyChanged(nameof(Breadcrumbs));
            var view = value == null ? null : CollectionViewSource.GetDefaultView(new ObservableCollection<BrowserNode>(value.Children));
            if (view != null)
            {
                // Sorted and grouped before the list sees it, so the list lays out the new folder once.
                using (view.DeferRefresh())
                {
                    view.Filter = o => Matches((BrowserNode)o);
                    ApplyFileListOrdering(view);
                }
            }
            Items = view;
            OnPropertyChanged(nameof(ArchiveInfo));
            OnPropertyChanged(nameof(LocationKind));
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(IsBrowsingDisk));
            UpdateStatus();
            if (value?.LoadError != null)
                StatusMessage = value.LoadError;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>One address bar segment: the product, then each folder or archive down to the current location.</summary>
    public sealed record Breadcrumb(string Label, BrowserNode? Node);

    public IReadOnlyList<Breadcrumb> Breadcrumbs { get; private set; } = [];

    public ICollectionView? Items
    {
        get => items;
        private set => Set(ref items, value);
    }

    public string Address
    {
        get => address;
        set => Set(ref address, value);
    }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (Set(ref searchText, value))
            {
                matchesSearchName = ArchiveSearch.CreateMatcher(value);
                Items?.Refresh();
                UpdateStatus();
            }
        }
    }

    public string ItemsText { get; private set; } = "";
    public string SelectionText { get; private set; } = "";

    public string StatusMessage
    {
        get => statusMessage;
        set => Set(ref statusMessage, value);
    }

    /// <summary>OpenIV's first status field: the open archive's type, or Content outside archives.</summary>
    public string LocationKind => CurrentArchive()?.ArchiveType ?? "Content";

    public string ArchiveInfo => CurrentArchive() switch
    {
        ArchiveNode { IsOpen: true } a => $"RPF7 - {a.Archive.Encryption}",
        Rpf8ArchiveNode { IsOpen: true } a => $"RPF8 - {a.EncryptionText}",
        Rpf9ArchiveNode { IsOpen: true } a => $"RPF9 - {a.EncryptionText}",
        LegacyArchiveNode { IsOpen: true } a => $"{a.Archive.Format.ToString().ToUpperInvariant()} - {a.EncryptionText}",
        _ => "No open archive",
    };

    public string PreviewText
    {
        get => previewText;
        private set => Set(ref previewText, value);
    }

    public void Initialize(GameInstallation selected) => Initialize(selected, rememberGameFolder: false);

    void Initialize(GameInstallation selected, bool rememberGameFolder)
    {
        bool switchingCoreGame = Game != null && settings.ChangesCoreGame(selected);
        var window = Application.Current?.MainWindow as MainWindow;
        if (Game != null && (switchingCoreGame || rememberGameFolder))
        {
            if (window?.PrepareCoreGameSwitch() == false)
                return;
            if (switchingCoreGame)
                RememberBrowserSession();
        }
        try
        {
            if (switchingCoreGame)
                settings.SaveCoreGamePreferences();
            settings.UseCoreGamePreferences(selected);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't save the previous game preferences. {error.Message}";
            return;
        }

        ClearBrowserRoots();
        SearchText = "";
        Game = selected;
        InitializeRdr2(selected);
        InitializeLegacyArchives(selected);
        settings.MigrateRecentArchives(selected);
        if (rememberGameFolder)
            settings.RememberGameFolder(selected);
        settings.LastGameFolder = selected.Folder;
        settings.LastGameKind = selected.Kind;
        settings.LastGamePlatform = selected.ArchivePlatform;
        settings.RememberRecentLocation(RecentLocationKind.Game, selected.Folder, selected);
        if (selected.IsConsole)
        {
            settings.ConsoleGameFolders ??= [];
            if (!settings.ConsoleGameFolders.Contains(selected.Folder, StringComparer.OrdinalIgnoreCase))
                settings.ConsoleGameFolders.Add(selected.Folder);
        }
        settings.Save();
        ReloadRecentArchives();
        // OpenIV names the game folder by the game's short name in the tree and the address bar.
        string rootName = GameInstallations.ShortTitle(selected.Kind) is { Length: > 0 } shortTitle ? shortTitle : selected.Title;
        var root = new DiskFolderNode(selected.Folder, null, rootName, Rdr2, LegacyArchives,
            selected.IsConsole ? selected.Folder : null);
        // Unlike OpenIV, the game's Documents folder is not a second root (it read as a second copy of the game);
        // File > Open user documents opens it among the recently opened folders.
        Roots.Add(root);
        KeyStore.Current = GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var keys) ? keys : null;
        InitializeGta6Keys();
        InitializeModsForGame(selected);
        NavigateTo(root, recordHistory: false);
        root.IsExpanded = true;
        DiscoverLegacyArchiveKey();
        DiscoverGta6Keys();
        StartGta6NameLists();
        if (switchingCoreGame)
        {
            window?.ApplyCoreGameLayout();
            RestoreBrowserSessionWhenLoaded();
        }
        UpdateNotifications();
    }

    internal void RememberBrowserSession()
    {
        if (settings.RestoreLastSession && Game is { } game && Current is { LoadError: null } location)
            settings.LastSession = new BrowserSession(game.Folder, location.DisplayPath, SearchText.Trim());
    }

    internal void RestoreBrowserSession()
    {
        if (!settings.RestoreLastSession || settings.LastSession is not { } session ||
            !string.Equals(session.GameFolder, Game?.Folder, StringComparison.OrdinalIgnoreCase))
            return;
        if (FindNode(session.Location) is { IsContainer: true } node)
        {
            NavigateTo(node);
            if (Current == node && node.LoadError == null)
                SearchText = session.Filter;
            return;
        }
        OpenPath(session.Location);
        if (Current is { LoadError: null } restored &&
            (string.Equals(restored.DisplayPath, session.Location, StringComparison.OrdinalIgnoreCase) ||
             ReferenceEquals(restored, FindNode(session.Location))))
            SearchText = session.Filter;
    }

    void ClearBrowserRoots()
    {
        var oldRoots = Roots.ToArray();
        Current = null;
        Roots.Clear();
        back.Clear();
        forward.Clear();
        foreach (var oldRoot in oldRoots)
            oldRoot.CloseDetachedArchives();
    }

    bool Matches(BrowserNode node) => matchesSearchName(node.Name);

    IEnumerable<BrowserNode> VisibleItems() => Items?.Cast<BrowserNode>() ?? [];

    static IReadOnlyList<BrowserNode> Selected(object? parameter) => parameter is IList list ? list.Cast<BrowserNode>().ToList() : [];

    static bool IsExtractable(BrowserNode node) => node is ArchiveContentNode or ArchiveFolderNode or FlatArchiveFolderNode
        or BrowserArchiveNode { ReadRaw: not null };

    static bool UsesGtaVFormats(BrowserNode node) => node is ArchiveFileNode { Owner.IsConsole: false } or ArchiveNode { IsConsole: false } or
        DiskFileNode { Parent: DiskFolderNode { ArchiveSession: null, LegacySession: null, ConsoleRoot: null } };

    bool CanOfferFileEdits(BrowserNode node) => UsesGtaVFormats(node) || LegacyArchives != null &&
        node is (LegacyArchiveFileNode or DiskFileNode { Parent: DiskFolderNode { LegacySession: not null } }) ||
        IsLooseRdr2LanguageTable(node);

    public void UpdateSelection(IList selected)
    {
        selectedCount = selected.Count;
        selectedBytes = selected.OfType<BrowserNode>().Where(node => !node.IsFolder).Sum(node => node.Size ?? 0);
        selectedFiles = selected.OfType<BrowserNode>().Any(node => !node.IsFolder);
        UpdateStatus();
        UpdatePreview(selected.Count == 1 ? (BrowserNode?)selected[0] : null);
    }

    void UpdateStatus()
    {
        int shown = VisibleItems().Count();
        int total = Current?.Children.Count ?? 0;
        ItemsText = $"{shown} items shown";
        SelectionText = selectedCount == 0 ? "No selected items"
            : selectedFiles ? $"Selected: {selectedCount},  {FileTypes.FormatSize(selectedBytes)}" : $"Selected: {selectedCount}";
        OnPropertyChanged(nameof(ItemsText));
        OnPropertyChanged(nameof(SelectionText));
    }

    public System.Windows.Media.Imaging.BitmapSource? PreviewImage
    {
        get => previewImage;
        private set => Set(ref previewImage, value);
    }

    System.Windows.Media.Imaging.BitmapSource? previewImage;

    public bool IsPreviewVisible { get; set; }

    internal const string NoFileGroups = "None";

    /// <summary>The effective sort column; OpenIV sorts by name until another column is chosen.</summary>
    internal string FileSortColumn => settings.BrowserSortColumn ?? nameof(BrowserNode.Name);
    /// <summary>The effective group column, or null for (None); OpenIV groups by type until another choice is made.</summary>
    internal string? FileGroupColumn => settings.BrowserGroupColumn switch
    {
        null => nameof(BrowserNode.TypeName),
        NoFileGroups => null,
        var column => column,
    };
    internal bool FileSortDescending => settings.BrowserSortDescending;
    internal bool FileGroupDescending => settings.BrowserGroupDescending;

    /// <summary>Sorts by a column. A repeated column header click reverses the direction.</summary>
    internal void SortFileList(string column)
    {
        settings.BrowserSortDescending = FileSortColumn == column && !settings.BrowserSortDescending;
        settings.BrowserSortColumn = column;
        ApplyFileListOrdering();
        settings.Save();
    }

    internal void SetFileSortDirection(bool descending)
    {
        settings.BrowserSortColumn = FileSortColumn;
        settings.BrowserSortDescending = descending;
        ApplyFileListOrdering();
        settings.Save();
    }

    /// <summary>Groups by a column, or turns grouping off for null, keeping the current direction as OpenIV's menu does.</summary>
    internal void GroupFileList(string? column)
    {
        settings.BrowserGroupColumn = column ?? NoFileGroups;
        ApplyFileListOrdering();
        settings.Save();
    }

    internal void SetFileGroupDirection(bool descending)
    {
        settings.BrowserGroupColumn ??= FileGroupColumn;
        settings.BrowserGroupDescending = descending;
        ApplyFileListOrdering();
        settings.Save();
    }

    void ApplyFileListOrdering() => ApplyFileListOrdering(Items);

    void ApplyFileListOrdering(ICollectionView? view)
    {
        if (view == null)
            return;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            if (view is ListCollectionView list)
                list.CustomSort = IsFileListColumn(FileSortColumn) ? new FileOrder(FileSortColumn, settings.BrowserSortDescending) : null;
            view.GroupDescriptions.Clear();
            if (FileGroupColumn is { } column && IsFileListColumn(column))
            {
                view.GroupDescriptions.Add(new FileGroupDescription(column)
                {
                    CustomSort = new FileGroupOrder(settings.BrowserGroupDescending),
                });
            }
        }
    }

    /// <summary>
    /// Groups by a column as <see cref="PropertyGroupDescription"/> does, reading the node's property directly rather
    /// than through reflection, for folders of tens of thousands of files.
    /// </summary>
    sealed class FileGroupDescription(string column) : PropertyGroupDescription(column)
    {
        public override object? GroupNameFromItem(object item, int level, System.Globalization.CultureInfo culture) => item is not BrowserNode node
            ? base.GroupNameFromItem(item, level, culture)
            : column switch
            {
                nameof(BrowserNode.Name) => node.Name,
                nameof(BrowserNode.TypeName) => node.TypeName,
                nameof(BrowserNode.Size) => node.Size,
                nameof(BrowserNode.StoredSize) => node.StoredSize,
                nameof(BrowserNode.Attributes) => node.Attributes,
                nameof(BrowserNode.Tags) => node.Tags,
                _ => base.GroupNameFromItem(item, level, culture),
            };
    }

    static bool IsFileListColumn(string? column) => column is nameof(BrowserNode.Name) or nameof(BrowserNode.TypeName) or
        nameof(BrowserNode.Size) or nameof(BrowserNode.StoredSize) or nameof(BrowserNode.Attributes) or nameof(BrowserNode.Tags);

    /// <summary>
    /// Folders first, then the chosen column. Text compares like Delphi's CompareText (ordinal, ignoring case), so
    /// "GTA5.exe" precedes "GTA5_BE.exe" as in OpenIV. Ties fall back to the name.
    /// </summary>
    sealed class FileOrder(string column, bool descending) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not BrowserNode a || y is not BrowserNode b)
                return 0;
            int folders = b.IsFolder.CompareTo(a.IsFolder);
            if (folders != 0)
                return folders;
            int order = column switch
            {
                nameof(BrowserNode.Size) => Nullable.Compare(a.ItemCount ?? a.Size, b.ItemCount ?? b.Size),
                nameof(BrowserNode.StoredSize) => Nullable.Compare(a.StoredSize, b.StoredSize),
                nameof(BrowserNode.TypeName) => StringComparer.OrdinalIgnoreCase.Compare(a.TypeName, b.TypeName),
                nameof(BrowserNode.Attributes) => StringComparer.OrdinalIgnoreCase.Compare(a.Attributes, b.Attributes),
                nameof(BrowserNode.Tags) => StringComparer.OrdinalIgnoreCase.Compare(a.Tags, b.Tags),
                _ => 0,
            };
            if (order == 0)
                order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return descending ? -order : order;
        }
    }

    /// <summary>OpenIV lists the group holding folders first, then the other groups by name in the chosen direction.</summary>
    sealed class FileGroupOrder(bool descending) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not CollectionViewGroup a || y is not CollectionViewGroup b)
                return 0;
            int folders = HasFolders(b).CompareTo(HasFolders(a));
            if (folders != 0)
                return folders;
            int order = Comparer<object>.Default.Compare(a.Name, b.Name);
            return descending ? -order : order;
        }

        static bool HasFolders(CollectionViewGroup group) => group.Items.Count > 0 && group.Items[0] is BrowserNode { IsFolder: true };
    }

    static ListSortDirection Direction(bool descending) => descending ? ListSortDirection.Descending : ListSortDirection.Ascending;

    /// <summary>File list layout: Details, List, SmallIcons, LargeIcons or Tiles (remembered between sessions).</summary>
    public string ViewMode
    {
        get => settings.ViewMode;
        set
        {
            if (settings.ViewMode == value)
                return;
            settings.ViewMode = value;
            settings.Save();
        }
    }

    void UpdatePreview(BrowserNode? node)
    {
        previewNode = node;
        PreviewImage = null;
        if (!IsPreviewVisible || node == null)
        {
            PreviewText = "";
            return;
        }
        string summary = $"{node.Name}\n{node.TypeName}\n{node.SizeText}\n{node.Attributes}";
        try
        {
            if (TryPreviewCellTextureDictionary(node, summary) || TryPreviewXenonTextureDictionary(node, summary) || TryPreviewXenonDrawableBounds(node, summary) ||
                TryPreviewXenonParticleEffects(node, summary) || TryPreviewConsoleCollision(node, summary) || TryPreviewConsoleAudio(node, summary) ||
                TryPreviewOrbisTextureDictionary(node, summary) || TryPreviewOrbisParticleEffects(node, summary) ||
                TryPreviewOrbisDrawable(node, summary) || TryPreviewOrbisFragment(node, summary) ||
                TryPreviewRdr2LanguageTable(node) || TryPreviewRdr2TextureDictionary(node, summary) ||
                TryPreviewRdr2Metadata(node) || TryPreviewGta6Metadata(node) || TryPreviewGta6RayTracingBvh(node) || TryPreviewGta6FaceEngine(node) || TryPreviewGta6Navmesh(node, summary) || TryPreviewGta6AnimationData(node) || TryPreviewGta6ParticleEffects(node, summary) || TryPreviewGta6Collision(node, summary) || TryPreviewGta6Script(node) || TryPreviewIvTextTable(node) || TryPreviewLegacyPlacement(node))
                return;
            if (UsesGtaVFormats(node) && node.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase) && node.Size < 64 * 1024 * 1024 && ReadBytes(node) is { } ytd)
            {
                var dict = Core.Formats.Gtav.TextureDictionary.Load(ytd);
                if (dict.Textures.Count > 0)
                    PreviewImage = Thumbnail(dict.Textures[0], 256);
                PreviewText = summary + $"\n\n{dict.Textures.Count} textures:\n" + string.Join("\n", dict.Textures.Select(t => $"{t.Name}  {t.Width}x{t.Height} {t.Format}"));
                return;
            }
            if (node.Icon == NodeIcon.Text && node.Size <= 256 * 1024 && ReadBytes(node) is { } text)
            {
                PreviewText = Viewers.TextViewerWindow.IsNameTable(node.Name)
                    ? Viewers.TextViewerWindow.PreviewNameTable(text)
                    : Core.Formats.Gtav.Gxt2File.IsGxt2(text)
                        ? Core.Formats.Gtav.Gxt2File.Load(text).ToText()
                        : Encoding.UTF8.GetString(text, 0, Math.Min(text.Length, 8192));
                return;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            summary += "\n\n" + e.Message;
        }
        PreviewText = summary;
    }

    static System.Windows.Media.Imaging.BitmapSource Thumbnail(Core.Formats.Gtav.Texture texture, int maxSize)
    {
        int level = 0;
        while (level < texture.Levels - 1 && Math.Max(texture.Width, texture.Height) >> level > maxSize)
            level++;
        int w = Math.Max(1, texture.Width >> level), h = Math.Max(1, texture.Height >> level);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null,
            Core.Imaging.BcDecoder.DecodeToBgra(texture, level), w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public void Open(BrowserNode? node) => Open(node, edit: false);

    void Open(BrowserNode? node, bool edit)
    {
        if (node == null)
            return;
        if (node.IsContainer)
        {
            NavigateTo(node);
            return;
        }
        if (IsOivPackage(node.Name) && CanOpenPackage(Game) || IsGta6Package(node.Name))
        {
            if (node is DiskFileNode package)
                OpenPackage(package.Info.FullName);
            else
                AppMessageBox.Show("OpenSix can't open a package inside a game archive. Extract it first.", "Package Installer",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // The texture viewer has both in one window.
        if (node is Rpf9FileNode { Entry.Flags: Core.Formats.Gta6.Gta6TextureDictionary.ResourceKind })
            OpenFile(node, edit);
        else
            WithOriginal(node, shown => OpenFile(shown, edit && shown == node));
    }

    // Shows a file, beside the original when it was changed.
    static void WithOriginal(BrowserNode node, Action<BrowserNode> show)
    {
        if (node is Rpf9FileNode { Original: { } original })
            ViewerPair.Open(() => show(node), () => show(original));
        else
            show(node);
    }

    void ViewSelectedAs(object? selection, bool hex)
    {
        if (Selected(selection).FirstOrDefault() is { } node)
            WithOriginal(node, shown => ViewAs(shown, hex));
    }

    // Shows a file with the viewer for it.
    void OpenFile(BrowserNode node, bool edit)
    {
        if (TryOpenGta6Video(node) || TryOpenGta6TextureDictionary(node) || TryOpenGta6TexturePack(node) || TryOpenGta6Drawable(node) || TryOpenGta6VertexStreams(node) || TryOpenGta6FaceEngine(node) || TryOpenGta6ParticleEffects(node) || TryOpenGta6Collision(node) || TryOpenGta6ClipDictionary(node) || TryOpenGta6AnimationDictionary(node) || TryOpenGta6Audio(node) || TryOpenGta6Metadata(node) || TryOpenGta6RayTracingBvh(node) || TryOpenGta6ShaderGroupDatabase(node) || TryOpenGta6Navmesh(node) || TryOpenGta6NavmeshSpatial(node) || TryOpenGta6AnimationData(node) || TryOpenGta6Script(node) || TryOpenCellTextureDictionary(node) || TryOpenXenonTextureDictionary(node) || TryOpenXenonDrawableBounds(node) ||
            TryOpenXenonParticleEffects(node) || TryOpenConsoleCollision(node) || TryOpenConsoleAudio(node) ||
            TryOpenOrbisTextureDictionary(node) || TryOpenOrbisParticleEffects(node) || TryOpenOrbisDrawable(node) || TryOpenOrbisFragment(node) ||
            TryOpenRdr2LanguageTable(node, edit) || TryOpenRdr2TextureDictionary(node) || TryOpenRdr2Audio(node) ||
            TryOpenRdr2Collision(node) || TryOpenRdr2Metadata(node) || TryOpenIvTextTable(node) || TryOpenIvTextureDictionary(node, edit) ||
            TryOpenLegacyPlacement(node) || TryOpenIvScript(node) || TryOpenIvFragment(node) || TryOpenIvAudio(node) ||
            TryOpenIvAnimationDictionary(node) || TryOpenIvCutscene(node) || TryOpenMaxPayneNavmesh(node) || TryOpenIvNavmesh(node) ||
            TryOpenMaxPayneCollision(node) || TryOpenIvCollision(node) ||
            TryOpenMaxPayneTextureDictionary(node, edit) || TryOpenMaxPayneDrawable(node) || TryOpenMaxPayneAudio(node) ||
            TryOpenMaxPayneCutscene(node, edit))
            return;
        if (!UsesGtaVFormats(node))
        {
            if (node.Icon == NodeIcon.Text)
                ViewAs(node, hex: false, edit);
            else
                StatusMessage = $"Use View as Hex (Ctrl+H), View as Text (Ctrl+T), or Extract (Ctrl+E) for {node.Name}.";
            return;
        }
        try
        {
            if (TryOpenGtaVParticleEffects(node))
                return;
            if (node.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase) && ReadBytes(node) is { } ytd)
            {
                var dictionary = Core.Formats.Gtav.TextureDictionary.Load(ytd);
                new Viewers.TextureViewerWindow(node.Name, dictionary, edit ? SaveBackFor(node) : null, settings,
                    readOnlyGame: edit ? null : GameName)
                    { Owner = Application.Current.MainWindow }.Show();
                return;
            }
            string ext = Path.GetExtension(node.Name).ToLowerInvariant();
            if (ext == ".ysc")
            {
                DecompileScript(node);
                return;
            }
            if (ext == ".awc" && ReadBytes(node) is { } sound)
            {
                var key = KeyStore.Current?.AwcKey;
                var audio = Core.Formats.Gtav.AwcContainer.Load(sound, key);
                OpenAudioViewer(node.Name, audio, Application.Current.MainWindow,
                    exportOpenFormats: Game?.Kind != GameKind.GtaVEnhanced
                        ? descriptor => Core.Formats.Gtav.AwcOpenFormats.Export(descriptor, sound, key)
                        : null);
                return;
            }
            if (ext == ".ybn" && ReadBytes(node) is { } collision)
            {
                new Viewers.SpatialViewerWindow(node.Name, Core.Formats.Gtav.CollisionBound.Load(collision), settings, GtaVMaterialName)
                    { Owner = Application.Current.MainWindow }.Show();
                return;
            }
            if (ext == ".ybd" && ReadBytes(node) is { } bounds)
            {
                new Viewers.SpatialViewerWindow(node.Name, Core.Formats.Gtav.CollisionBound.LoadDictionary(bounds), settings,
                    MetaNames.HashValue, GtaVMaterialName) { Owner = Application.Current.MainWindow }.Show();
                return;
            }
            if (ext == ".ynv" && ReadBytes(node) is { } navmesh)
            {
                new Viewers.SpatialViewerWindow(node.Name, Core.Formats.Gtav.Navmesh.Load(navmesh), settings)
                    { Owner = Application.Current.MainWindow }.Show();
                return;
            }
            if (ext == ".ycd" && ReadBytes(node) is { } clips)
            {
                OpenYcdDictionary(node, clips);
                return;
            }
            if (ext is ".ydr" or ".ydd" or ".yft" && ReadBytes(node) is { } model)
            {
                var drawables = Core.Formats.Gtav.Drawable.LoadAll(model, node.Name);
                string baseName = Path.GetFileNameWithoutExtension(node.Name);
                // Textures usually live in a .ytd next to the model; try the one with the same name first.
                var candidates = (node.Parent?.Children ?? [])
                    .Where(c => c.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => Path.GetFileNameWithoutExtension(c.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .Select(c => (c.Name, (Func<byte[]>)(() => ReadBytes(c) ?? [])));
                var viewer = new Viewers.ModelViewerWindow(node.Name, drawables, new Viewers.TextureLookup(candidates), settings)
                    { Owner = Application.Current.MainWindow };
                string modelPath = node.DisplayPath;
                viewer.EnableEmbeddedTextureReplacement(node.Name, model, CanEditFor(node),
                    () => (node is DiskFileNode ? node : FindNode(modelPath)) is { } current ? ReadBytes(current) : null,
                    SaveBackFor(node));
                if (ext == ".yft")
                    ConfigureVehicleAnimation(node, viewer);
                viewer.ConfigureAnimationLoading(owner => PickGtaVAnimation(owner, node));
                viewer.Show();
                return;
            }
            if (ext is ".ymt" or ".ymf" or ".ymap" or ".ytyp" or ".pso" or ".cut" && ReadBytes(node) is { } metaBytes &&
                OpenMetaAsXml(node, metaBytes, edit))
                return;
            if (node.Icon == NodeIcon.Text)
            {
                ViewAs(node, hex: false, edit);
                return;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            ReportOpenFailure(node.Name, e);
            return;
        }
        StatusMessage = $"OpenSix has no viewer for {node.TypeName} files. Use Extract (Ctrl+E), View as text (Ctrl+T) or View as hex (Ctrl+H).";
    }

    internal void OpenAudioViewer(string fileName, Core.Formats.Gtav.AwcContainer audio, Window? owner,
        IReadOnlyList<AudioSearchTrack>? matches = null, Action<string>? exportOpenFormats = null,
        Func<uint, string, Task<Core.Formats.Gtav.AwcContainer?>>? replaceSound = null)
    {
        if (Game is { IsGtaV: true } or { Kind: GameKind.GtaVConsole } && FiveAudioNames() is { } names)
            audio = names.UseIn(audio);
        new Viewers.AudioViewerWindow(fileName, audio, settings, matches, exportOpenFormats, replaceSound) { Owner = owner }.ShowViewer();
    }

    Core.Formats.MaxPayne3.MaxPayneCollisionMaterials? gtaVMaterials;
    bool gtaVMaterialsRead;

    /// <summary>
    /// GTA V collision material names by ID: the row order of the game's common.rpf\data\materials\materials.dat,
    /// which has the same layout as Max Payne 3's table. Read once, when a collision file first needs it.
    /// </summary>
    string? GtaVMaterialName(byte id)
    {
        if (!gtaVMaterialsRead)
        {
            gtaVMaterialsRead = true;
            if (Game is { IsGtaV: true } game &&
                FindNode(Path.Combine(game.Folder, "common.rpf", "data", "materials", "materials.dat")) is { } node &&
                ReadBytes(node) is { } data)
            {
                try
                {
                    using var input = new MemoryStream(data, writable: false);
                    gtaVMaterials = Core.Formats.MaxPayne3.MaxPayneCollisionMaterials.Read(input);
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    System.Diagnostics.Trace.WriteLine($"GTA V collision materials could not be read. {e.Message}");
                }
            }
        }
        return gtaVMaterials?.FindName(id);
    }

    static string FiveAudioNamesFile => Path.Combine(GtaVKeys.DefaultDirectory, "five_audio_tracks.txt");
    AwcTrackNames? fiveAudioNames;
    bool fiveAudioNamesRead;

    /// <summary>GTA V track names imported from the user's OpenIV, read once when first needed.</summary>
    AwcTrackNames? FiveAudioNames()
    {
        if (!fiveAudioNamesRead)
        {
            fiveAudioNamesRead = true;
            try
            {
                if (File.Exists(FiveAudioNamesFile))
                    fiveAudioNames = AwcTrackNames.Load(FiveAudioNamesFile);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GTA V audio track names could not be read. {e.Message}");
            }
        }
        return fiveAudioNames;
    }

    static string FiveTextKeysFile => Path.Combine(GtaVKeys.DefaultDirectory, "five_text_keys.txt");
    IReadOnlyDictionary<uint, string>? fiveTextKeys;
    bool fiveTextKeysRead;

    /// <summary>
    /// A GTA V text label by hash: OpenIV's label list when imported, otherwise names known from game metadata, so the
    /// text viewer shows "LABEL = text" where OpenIV would.
    /// </summary>
    string? GtaVTextLabel(uint hash)
    {
        if (!fiveTextKeysRead)
        {
            fiveTextKeysRead = true;
            try
            {
                if (File.Exists(FiveTextKeysFile))
                    fiveTextKeys = Core.Formats.GtaIv.GxtNames.Load(FiveTextKeysFile);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"GTA V text labels could not be read. {e.Message}");
            }
        }
        return fiveTextKeys?.GetValueOrDefault(hash) ?? MetaNames.HashValue(hash);
    }

    /// <summary>Imports GTA V's audio track names and text labels from the user's own OpenIV.</summary>
    void ImportFiveAudioNames(string openIvExe)
    {
        try
        {
            fiveAudioNames = AwcTrackNames.ImportOpenIvFive(openIvExe, FiveAudioNamesFile);
            fiveAudioNamesRead = true;
            fiveTextKeys = Core.Formats.GtaIv.GxtNames.ImportFiveOpenIv(openIvExe, FiveTextKeysFile);
            fiveTextKeysRead = true;
            StatusMessage = $"Imported {fiveAudioNames.Count:N0} GTA V audio track names and {fiveTextKeys.Count:N0} text labels.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(e.Message, "Import audio track names", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Writes new content for a file shown in a viewer: loose files are overwritten, archive files are replaced inside
    /// their archive. Returns an error message or null. Paths are kept, not nodes, since archives reload after edits.
    /// </summary>
    Func<byte[], string?> SaveBackFor(BrowserNode node)
    {
        string parentPath = node.Parent!.DisplayPath, name = node.Name;
        if (node is DiskFileNode disk)
        {
            var path = disk.Info.FullName;
            return data =>
            {
                try
                {
                    WriteContentFile(path, stream => stream.Write(data));
                    return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return e.Message;
                }
            };
        }
        return data => SaveFileContent(parentPath, name, data);
    }

    /// <summary>Whether a viewer may offer editing for a file right now: Edit mode, and the mods policy allows it.</summary>
    Func<bool> CanEditFor(BrowserNode node)
    {
        string parentPath = node.Parent!.DisplayPath;
        if (node is DiskFileNode { Parent: DiskFolderNode folder } && !Roots.Contains(TreeRoot(folder)))
        {
            var installation = Game;
            return () => Game == installation && Directory.Exists(parentPath) && CanEditAt(folder);
        }
        return () => CanEditAt(FindNode(parentPath));
    }

    Core.Formats.Meta.MetaNames? metaNames;

    /// <summary>Names for meta files: the shipped list, the names learned from the game, the user's list and an optional catalogue.</summary>
    public Core.Formats.Meta.MetaNames MetaNames => metaNames ??= Core.Formats.Meta.MetaNames.LoadDefault();

    /// <summary>
    /// Shows a binary meta file (PSO or meta resource) as XML in the text editor; saving converts the XML back into
    /// the file's own container. Returns false for files that are not binary meta files (plain XML .ymt and so on).
    /// </summary>
    bool OpenMetaAsXml(BrowserNode node, byte[] bytes, bool edit)
    {
        if (Core.Formats.Meta.RbfFile.IsRbf(bytes))
        {
            // RBF files are shown as XML read-only (OpenIV can't save them for GTA V either).
            var rbf = Core.Formats.Meta.MetaXmlWriter.Utf8WithBom.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(Core.Formats.Meta.RbfFile.ToXml(bytes))).ToArray();
            new Viewers.TextViewerWindow(settings, node.Name, rbf, hex: false, isXml: true, contentKind: "RBF as XML (read only)") { Owner = Application.Current.MainWindow }.Show();
            return true;
        }
        bool isMeta = Core.Formats.Meta.MetaFile.IsPso(bytes)
                      || (bytes.Length >= 16 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) == Core.Resources.Rsc7Resource.Magic);
        if (!isMeta)
            return false;
        var file = Core.Formats.Meta.MetaFile.Load(bytes);
        var names = MetaNames;
        var xml = new Core.Formats.Meta.MetaXmlWriter(file, names).WriteBytes(new Core.Formats.Meta.MetaReader(file).ReadRoot());
        var save = SaveBackFor(node);
        Func<byte[], string?> saveMeta = edited =>
        {
            try
            {
                var document = new System.Xml.XmlDocument();
                document.Load(new MemoryStream(edited));
                var reader = new Core.Formats.Meta.MetaXmlReader(file.Schema);
                var binary = new Core.Formats.Meta.MetaWriter(file).Write(reader.Read(document), reader.Strings);
                names.AddRange(reader.Strings.Select(s => s.Text));
                return save(binary);
            }
            catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException or ArgumentException)
            {
                return e.Message;
            }
        };
        string kind = file.Container == Core.Formats.Meta.MetaContainer.Pso ? "PSO as XML" : "meta resource as XML";
        new Viewers.TextViewerWindow(settings, node.Name, xml, hex: false, edit ? saveMeta : null,
            edit ? CanEditFor(node) : null, isXml: true, contentKind: kind)
            { Owner = Application.Current.MainWindow }.Show();
        if (!File.Exists(Path.Combine(Core.Formats.Meta.MetaNames.DefaultDirectory, "names.txt")))
            StatusMessage = "Tip: Tools > Learn names from game files makes the names in meta files readable.";
        return true;
    }

    async void LearnNames()
    {
        if (Game == null)
            return;
        var folder = Game.Folder;
        var keys = KeyStore.Current;
        var progress = new Tools.ProgressWindow(Application.Current.MainWindow, "Learning names", "Reading the game's archives...");
        progress.Show();
        IsBusy = true;
        try
        {
            int done = 0;
            var reporter = new Progress<string>(line => StatusMessage = $"Learning names: {line}");
            var count = await Task.Run(() =>
            {
                var names = Core.Formats.Meta.MetaNameHarvester.Harvest(folder, keys, new Progress<string>(line =>
                {
                    ((IProgress<string>)reporter).Report(line);
                    Interlocked.Increment(ref done);
                }));
                Core.Formats.Meta.MetaNameHarvester.Save(names, Path.Combine(Core.Formats.Meta.MetaNames.DefaultDirectory, "names.txt"));
                return names.Count;
            });
            metaNames = null;
            StatusMessage = $"Learned {count:N0} names from the game files.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "Learning names failed: " + e.Message;
        }
        finally
        {
            IsBusy = false;
            progress.Close();
        }
    }

    static byte[]? ReadBytes(BrowserNode node) => node switch
    {
        ArchiveContentNode f => f.Extract(),
        DiskFileNode d => File.ReadAllBytes(d.Info.FullName),
        _ => null,
    };

    void ViewAs(BrowserNode? node, bool hex, bool edit = false)
    {
        if (node == null || node.IsContainer)
            return;
        try
        {
            if (hex)
            {
                OpenHexViewer(node);
                return;
            }
            if (ReadBytes(node) is { } data)
            {
                if (!edit && (TryViewIvScriptText(node, data) || TryViewGta6ScriptText(node, data)))
                    return;
                var owner = Application.Current.MainWindow;
                Func<uint, string?>? labels = UsesGtaVFormats(node) ? GtaVTextLabel : null;
                var window = edit && CanOfferFileEdits(node)
                    ? new Viewers.TextViewerWindow(settings, node.Name, data, hex: false, SaveBackFor(node), CanEditFor(node),
                        resolveTextLabel: labels)
                    : new Viewers.TextViewerWindow(settings, node.Name, data, hex: false, resolveTextLabel: labels);
                window.Owner = owner;
                window.ShowViewer();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            ReportOpenFailure(node.Name, e);
        }
    }

    void OpenHexViewer(BrowserNode node)
    {
        var session = node is Rpf8FileNode
            ? node.Ancestors().OfType<DiskFolderNode>().Select(folder => folder.ArchiveSession).FirstOrDefault(value => value != null) ?? Rdr2
            : null;
        Stream? input = node switch
        {
            DiskFileNode file => File.Open(file.Info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            Rpf8FileNode file when session != null => Rpf8Path.OpenFile(file.DisplayPath, session.Open, out _),
            ArchiveContentNode file => file.OpenFile(),
            _ => null,
        };
        if (input == null)
            return;

        try
        {
            new Viewers.HexViewerWindow(node.Name, input) { Owner = Application.Current.MainWindow }.ShowViewer();
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    public void NavigateTo(BrowserNode node, bool recordHistory = true)
    {
        if (ReferenceEquals(node, Current))
            return;
        if (recordHistory && Current != null)
        {
            back.Push(Current);
            forward.Clear();
        }
        bool opensArchive = InnermostArchive(node) is { IsOpen: false };
        if (settings.ClearFilterOnArchiveOpen && opensArchive)
            SearchText = "";
        StatusMessage = "";
        // Opening an archive reads its table and the start of every entry, which can take a moment for a big one.
        var cursor = Mouse.OverrideCursor;
        if (opensArchive)
            Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // Current first: selecting the node in the tree raises SelectedItemChanged, which must see it as current.
            using (PerfLog.IsEnabled ? PerfLog.Measure($"List {node.DisplayPath}") : default)
                Current = node;
        }
        finally
        {
            if (opensArchive)
                Mouse.OverrideCursor = cursor;
        }
        foreach (var ancestor in node.Ancestors())
            ancestor.IsExpanded = true;
        node.IsSelected = true;
        RememberRecentArchive(node);
        UpdateNotifications();
        if (IsArchiveLocation(node) || IsLegacyEditLocation(node))
            Application.Current.Dispatcher.BeginInvoke(ShowEditModeHelpIfNeeded, System.Windows.Threading.DispatcherPriority.Background);
    }

    void GoBack() => GoToHistory(-1);

    void GoForward() => GoToHistory(1);

    internal IEnumerable<(string Path, int Offset)> NavigationHistory()
    {
        foreach (var next in forward.Select((node, index) => (node.DisplayPath, index + 1)).Reverse())
            yield return next;
        if (Current is { } currentFolder)
            yield return (currentFolder.DisplayPath, 0);
        foreach (var previous in back.Select((node, index) => (node.DisplayPath, -1 - index)))
            yield return previous;
    }

    internal void GoToHistory(int offset)
    {
        if (Current is not { } destination || offset == 0)
            return;
        var from = offset < 0 ? back : forward;
        var to = offset < 0 ? forward : back;
        if (offset < -from.Count || offset > from.Count)
            return;
        for (int i = 0; i < Math.Abs(offset); i++)
        {
            to.Push(destination);
            destination = from.Pop();
        }
        NavigateTo(Revive(destination), recordHistory: false);
    }

    /// <summary>A history entry whose archive was reloaded since is looked up again by its path.</summary>
    BrowserNode Revive(BrowserNode node) => node.IsAttached && Roots.Contains(node.Ancestors().LastOrDefault() ?? node)
        ? node : FindNode(node.DisplayPath) ?? Roots.FirstOrDefault() ?? node;

    /// <summary>Finds a listed node by its full path (archives count as folders), or null.</summary>
    public BrowserNode? FindNode(string fullPath)
    {
        fullPath = fullPath.Replace('/', '\\').Replace('|', '\\').TrimEnd('\\');
        foreach (var root in Roots.OrderByDescending(r => r.DisplayPath.Length))
        {
            var rootPath = root.DisplayPath.TrimEnd('\\');
            if (string.Equals(fullPath, rootPath, StringComparison.OrdinalIgnoreCase))
                return root;
            if (!fullPath.StartsWith(rootPath + "\\", StringComparison.OrdinalIgnoreCase))
                continue;
            BrowserNode node = root;
            var parts = fullPath[(rootPath.Length + 1)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                var next = FindNavigationChild(node, parts[i], containersOnly: i + 1 < parts.Length);
                if (next == null)
                    return null;
                node = next;
            }
            return node;
        }
        return null;
    }

    static BrowserNode? FindNavigationChild(BrowserNode node, string part, bool containersOnly) =>
        node.Children.FirstOrDefault(child => (!containersOnly || child.IsContainer) &&
            child.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) ??
        (node as Rpf8ArchiveNode)?.FindHashAlias(part, containersOnly);

    void GoUp()
    {
        if (Current?.Parent != null)
            NavigateTo(Current.Parent);
    }

    void Refresh()
    {
        if (Current == null)
            return;
        var node = Current;
        node.Reset();
        current = null;
        Current = node;
        _ = RefreshUpdateRpfStateAsync();
    }

    /// <summary>Raised when an item should be selected and scrolled into view in the file list.</summary>
    public event Action<BrowserNode>? RevealRequested;

    /// <summary>Shows an item by its full path: navigates to its folder and selects it, optionally opening it.</summary>
    public bool Reveal(string fullPath, bool open)
    {
        var item = FindNode(fullPath);
        if (item == null && Path.GetDirectoryName(fullPath.TrimEnd('\\', '/')) is { } parent)
        {
            NavigateToAddress(parent);
            item = FindNode(fullPath);
        }
        if (item == null)
            return false;
        RevealNode(item, open);
        return true;
    }

    void RevealNode(BrowserNode item, bool open)
    {
        if (item.Parent is { } parent)
            NavigateTo(parent);
        if (!Matches(item))
            SearchText = "";
        StatusMessage = "";
        RevealRequested?.Invoke(item);
        if (open)
            Open(item);
        Application.Current.MainWindow?.Activate();
    }

    string? ConsoleSearchArchive => TopArchive(Current) is { IsConsole: true, DiskPath: { } path } ? path : null;

    BrowserArchiveNode? StandaloneSearchArchive
    {
        get
        {
            var disk = Current?.Ancestors().Prepend(Current).OfType<BrowserArchiveNode>().FirstOrDefault(item => item.DiskPath != null);
            if (disk?.DiskPath is not { } path)
                return null;
            return Game == null || !IsAtOrBelow(path, Game.Folder) || (disk switch
            {
                ArchiveNode { IsConsole: true } => !Game.IsConsole,
                Rpf8ArchiveNode => !Game.IsRdr2,
                Rpf9ArchiveNode => Game.Kind != GameKind.GtaVi,
                LegacyArchiveNode => !Game.UsesLegacyArchives,
                _ => false,
            }) ? disk : null;
        }
    }

    void ShowGlobalSearch(string? filter)
    {
        string? consoleRoot = Game is { IsConsole: true } game ? game.Folder : null;
        var archive = StandaloneSearchArchive;
        if ((archive?.DiskPath ?? Game?.Folder) is not { } scope)
            return;
        var search = Application.Current.Windows.OfType<Tools.SearchWindow>()
            .FirstOrDefault(window => window.MatchesScope(Game, scope, consoleRoot))
            ?? new Tools.SearchWindow(this, scope, "", consoleArchive: archive is ArchiveNode { IsConsole: true },
                consoleRoot: consoleRoot, standaloneArchive: archive)
                { Owner = Application.Current.MainWindow };

        // Commit a pending text edit before clearing the browser filter so it cannot be reapplied by the delayed binding.
        if (filter != null)
            SearchText = filter;
        string query = SearchText;
        SearchText = "";
        search.ShowFromBrowser(query);
    }

    /// <summary>
    /// Opens an archive or folder, navigating within the game tree or an existing folder mount when applicable.
    /// Archives and folders can also open as extra roots. Paths may continue inside archives.
    /// </summary>
    public void OpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (BrowserPath.GetFullPath(path) is not { } fullPath)
        {
            StatusMessage = $"Invalid path \"{path}\".";
            return;
        }
        path = fullPath;
        // A folder or archive already in a mounted folder opens there rather than as a second root.
        if ((GameFolderRoot is { } game && IsAtOrBelow(path, game.FullPath)) ||
            ((Directory.Exists(path) || File.Exists(path)) &&
             Roots.OfType<DiskFolderNode>().Any(mounted => IsAtOrBelow(path, mounted.FullPath))))
        {
            NavigateToAddress(path);
            return;
        }
        if (BrowserPath.Resolve(path) is not { } location)
        {
            StatusMessage = $"\"{path}\" was not found.";
            return;
        }
        var (disk, internalPath) = location;

        BrowserNode? root = Roots.FirstOrDefault(r =>
            string.Equals(r is BrowserArchiveNode a ? a.DiskPath : (r as DiskFolderNode)?.FullPath, disk, StringComparison.OrdinalIgnoreCase));
        if (root == null)
        {
            if (File.Exists(disk) && LegacyArchive.IsArchiveName(disk))
            {
                root = DiskFolderNode.OpenArchiveNode(new FileInfo(disk), null, Rdr2, LegacyArchives,
                    Game is { IsConsole: true } console ? console.Folder : null);
            }
            else if (Directory.Exists(disk))
            {
                root = new DiskFolderNode(disk, null, archiveSession: Rdr2, legacySession: LegacyArchives);
            }
            else
            {
                StatusMessage = $"\"{Path.GetFileName(disk)}\" is not an archive or a folder.";
                return;
            }
            Roots.Add(root);
        }
        NavigateTo(root);
        WalkTo(root, internalPath);
    }

    internal IEnumerable<string> OpenableTreeDropPaths(IReadOnlyList<string> paths)
    {
        if (IsBusy)
            yield break;
        if (paths is [var package] && (IsOivPackage(package) || IsGta6Package(package)) && File.Exists(package))
        {
            if (CanOpenPackage(Game) || IsGta6Package(package))
                yield return package;
            yield break;
        }
        foreach (string path in paths)
            if (Directory.Exists(path) || (LegacyArchive.IsArchiveName(path) && File.Exists(path)))
                yield return path;
    }

    internal void OpenStartupTarget(string target)
    {
        if (BrowserPath.GetFullPath(target) is not { } path)
        {
            StatusMessage = $"Invalid path \"{target}\".";
            return;
        }
        if (Directory.Exists(path) || LegacyArchive.IsArchiveName(path) ||
            BrowserPath.Resolve(path) is not { } location ||
            (location.ArchivePath.Count > 0 && !LegacyArchive.IsArchiveName(location.Disk)))
        {
            OpenPath(path);
            ShowOpenedFromDisk(path);
            return;
        }

        if (location.ArchivePath.Count == 0 && (IsOivPackage(path) || IsGta6Package(path)))
        {
            OpenPackage(path);
            return;
        }

        string parent = Path.GetDirectoryName(path)!;
        OpenPath(parent);
        var item = FindNode(path);
        if (item == null)
        {
            StatusMessage = $"\"{Path.GetFileName(path)}\" was not found in {parent}";
            return;
        }
        if (!item.IsContainer)
            RevealNode(item, open: true);
        else
            Open(item);
    }

    static bool IsAtOrBelow(string path, string folder)
    {
        string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    void WalkTo(BrowserNode node, IEnumerable<string> parts, bool stayOnMissing = false)
    {
        var segments = parts as string[] ?? parts.ToArray();
        bool openedArchive = false;
        for (int i = 0; i < segments.Length; i++)
        {
            string part = segments[i];
            // Looking up a descendant can open the archive before NavigateTo checks its state.
            openedArchive |= node is BrowserArchiveNode { IsOpen: false };
            // The last segment may name a file, which is then revealed in its folder; a folder or archive of the same
            // name still wins.
            bool last = i + 1 == segments.Length;
            var next = FindNavigationChild(node, part, containersOnly: true) ?? (node as DiskFolderNode)?.DiscoverFolder(part) ??
                (last ? FindNavigationChild(node, part, containersOnly: false) : null);
            if (next == null)
            {
                if (!stayOnMissing)
                    NavigateTo(node);
                StatusMessage = $"\"{part}\" was not found in {node.DisplayPath}";
                if (stayOnMissing)
                    Address = Current?.DisplayPath ?? "";
                return;
            }
            node = next;
        }
        if (openedArchive && settings.ClearFilterOnArchiveOpen)
            SearchText = "";
        if (node.IsContainer)
            NavigateTo(node);
        else
            RevealNode(node, open: false);
    }

    public ObservableCollection<Favorite> Favorites => settings.Favorites;

    void AddFavorite(BrowserNode? node)
    {
        node ??= Current;
        if (node == null)
            return;
        var chooser = new Tools.FavoriteDestinationWindow(Favorites, node.Name) { Owner = Application.Current.MainWindow };
        if (chooser.ShowDialog() != true)
            return;
        chooser.Destination.Add(new Favorite
        {
            Name = chooser.FavoriteName,
            Path = node.DisplayPath,
            Filter = node.IsContainer ? (node == Current ? SearchText.Trim() : "") : null,
        });
        settings.Save();
    }

    void OrganizeFavorites()
    {
        new Tools.OrganizeFavoritesWindow(settings.Favorites) { Owner = Application.Current.MainWindow }.ShowDialog();
        settings.Save();
    }

    void OpenFavorite(Favorite favorite)
    {
        if (favorite.IsFolder)
            return;
        // A favorite can point at a folder/archive or at a file; for a file, show it selected in its folder.
        if (FindNode(favorite.Path) is { } item)
        {
            if (item.IsContainer)
                NavigateTo(item);
            else
                RevealNode(item, open: false);
        }
        else
        {
            OpenPath(favorite.Path);
            if (FindNode(favorite.Path) is not { } resolved || (!resolved.IsContainer && InnermostArchive(resolved) is not Rpf8ArchiveNode))
                Reveal(favorite.Path, open: false);
        }
        if (favorite.Filter is { } filter && Current is { LoadError: null } && FindNode(favorite.Path) == Current)
            SearchText = filter;
    }

    /// <summary>Navigates to a typed path such as <c>update\update.rpf\x64</c> (relative to the game folder) or a full path.</summary>
    public void NavigateToAddress(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || (Roots.Count == 0 && !Path.IsPathFullyQualified(text)))
            return;
        if (BrowserPath.GetFullPath(text, GameFolderRoot?.FullPath) is not { } full)
        {
            StatusMessage = $"Invalid path \"{text}\".";
            return;
        }
        var root = Roots.OrderByDescending(node => node.DisplayPath.Length)
            .FirstOrDefault(node => IsAtOrBelow(full, node.DisplayPath));
        if (root == null)
        {
            OpenPath(full);
            return;
        }
        WalkTo(root, full[root.DisplayPath.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries), stayOnMissing: true);
    }

    BrowserArchiveNode? CurrentArchive() => InnermostArchive(Current);

    static BrowserArchiveNode? InnermostArchive(BrowserNode? node)
    {
        for (var n = node; n != null; n = n.Parent)
            if (n is BrowserArchiveNode a)
                return a;
        return null;
    }

    void ShowArchiveProperties()
    {
        if (InnermostArchive(Current) is not { } archive)
            return;
        new Tools.ArchivePropertiesWindow(archive, GameName, Platform) { Owner = Application.Current.MainWindow }.ShowDialog();
    }

    void ShowDefragmenter()
    {
        var window = new Tools.DefragmenterWindow(this, settings) { Owner = Application.Current.MainWindow };
        if (InnermostArchive(Current) is { } archive && archive is (ArchiveNode or LegacyArchiveNode))
            window.AddArchive(archive.DisplayPath);
        window.ShowDialog();
    }

    void ChoosePackage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Package Installer",
            Filter = Game is { Kind: GameKind.GtaVi }
                ? InterfaceLocalization.Text("Ui.Package.Filter")
                : "OpenIV packages (*.oiv)|*.oiv|ZIP files (*.zip)|*.zip|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true)
            OpenPackage(dialog.FileName);
    }

    static bool CanOpenPackage(GameInstallation? game) => game is { IsGtaV: true } or { UsesLegacyArchives: true };

    static bool IsOivPackage(string path) => path.EndsWith(".oiv", StringComparison.OrdinalIgnoreCase);

    static bool IsGta6Package(string path) => path.EndsWith(Core.Formats.Gta6.Packages.Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens the Package Installer for a package file (one window per package): .o6mod for GTA VI, else .oiv.</summary>
    public void OpenPackage(string path)
    {
        if (IsGta6Package(path) != Game is { Kind: GameKind.GtaVi })
        {
            if (IsGta6Package(path))
                AppMessageBox.Show(string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Package.NeedsGta6"), Path.GetFileName(path)),
                    "Package Installer", MessageBoxButton.OK, MessageBoxImage.Information);
            else if (Game is { Kind: GameKind.GtaVi })
                AppMessageBox.Show(string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Package.OivOnGta6"), Path.GetFileName(path)),
                    "Package Installer", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (Game is not { } game || !IsGta6Package(path) && !CanOpenPackage(game))
            return;
        var existing = Application.Current.Windows.OfType<Tools.PackageInstallerWindow>()
            .FirstOrDefault(w => string.Equals(w.PackagePath, path, StringComparison.OrdinalIgnoreCase)
                && w.IsForGame(game));
        if (existing != null)
        {
            existing.Activate();
            return;
        }
        new Tools.PackageInstallerWindow(this, settings, path, game, Mods) { Owner = Application.Current.MainWindow }.Show();
    }

    internal bool TryBeginPackageInstallation()
    {
        if (IsBusy)
            return false;
        IsBusy = true;
        return true;
    }

    internal void EndPackageInstallation()
    {
        IsBusy = false;
        RefreshAfterExternalChange();
    }

    /// <summary>Closes every open archive, so another tool (the Package Installer) can change them.</summary>
    public void ReleaseAllArchives()
    {
        foreach (var root in Roots)
            root.CloseArchives();
    }

    /// <summary>Lists everything again after files changed outside the explorer, staying at the same place.</summary>
    public void RefreshAfterExternalChange()
    {
        SeeGta6Changes();
        var path = Current?.DisplayPath;
        foreach (var root in Roots)
            root.Reset();
        var node = (path == null ? null : FindNode(path)) ?? Roots.FirstOrDefault();
        if (node == null)
            return;
        current = null;
        Current = node;
        foreach (var ancestor in node.Ancestors())
            ancestor.IsExpanded = true;
        node.IsSelected = true;
        UpdateNotifications();
    }

    /// <summary>Closes every view of an archive before another tool rewrites it.</summary>
    public void ReleaseArchive(string path)
    {
        if (FindNode(path) is { } node && TopEditableArchive(node) is { } top)
            top.CloseDetachedArchives();
    }

    /// <summary>Shows an archive's new content after another tool rewrote it.</summary>
    public void ArchiveRewritten(string path)
    {
        if (FindNode(path) is not { } node || TopEditableArchive(node) is not { } top)
            return;
        if (Current != null && TopEditableArchive(Current) == top)
            ReloadArchive(top, Current.DisplayPath, null);
        else
            top.Reset();
    }

    public void ShowNodeInExplorer(BrowserNode? node) => ShowInExplorer(node);

    internal bool IsCollapsingAroundCurrent { get; private set; }

    internal void CollapseTree(bool keepCurrentVisible = false)
    {
        var currentAncestors = keepCurrentVisible ? Current?.Ancestors().ToHashSet() : null;
        // Collapsing a branch can make WPF select an ancestor of the previous tree item.
        IsCollapsingAroundCurrent = keepCurrentVisible;
        try
        {
            foreach (var root in Roots)
                root.CollapseBranch(currentAncestors);
        }
        finally
        {
            IsCollapsingAroundCurrent = false;
        }
    }

    void OpenGameFolder()
    {
        if (GameFolderRoot is not { } root || ReferenceEquals(Current, root))
            return;
        SearchText = "";
        NavigateTo(root);
        root.IsExpanded = true;
    }

    void OpenArchiveFromDisk()
    {
        var dialog = new OpenFileDialog { Filter = "RAGE archive (*.rpf, *.img)|*.rpf;*.img", Title = "Open archive" };
        if (dialog.ShowDialog() == true)
        {
            SearchText = "";
            OpenPath(dialog.FileName);
            ShowOpenedFromDisk(dialog.FileName);
        }
    }

    /// <summary>Opens the game's folder under Documents\Rockstar Games (settings, saves and profiles).</summary>
    void OpenUserDocuments()
    {
        if (Game == null || UserDocumentsPath(Game) is not { } documents || !Directory.Exists(documents))
            return;
        SearchText = "";
        // The folder itself is named like the game ("GTA V"), so it is labelled as in OpenIV to tell the two apart.
        if (!Roots.OfType<DiskFolderNode>().Any(root => string.Equals(root.FullPath, documents, StringComparison.OrdinalIgnoreCase)))
        {
            string gameName = GameInstallations.ShortTitle(Game.Kind) is { Length: > 0 } shortTitle ? shortTitle : Game.Title;
            Roots.Add(new DiskFolderNode(documents, null, $"User documents - {gameName}"));
        }
        OpenPath(documents);
        if (IsShowing(documents))
        {
            RememberRecentLocation(documents);
            CollapseTree(keepCurrentVisible: true);
        }
    }

    void OpenFolderFromDisk()
    {
        string? lastFolder = settings.LastOpenedFolder(Game);
        var dialog = new OpenFolderDialog
        {
            Title = "Open folder",
            InitialDirectory = Directory.Exists(lastFolder) ? lastFolder! : "",
        };
        if (dialog.ShowDialog() == true)
        {
            settings.RememberOpenedFolder(Game, dialog.FolderName);
            SearchText = "";
            OpenPath(dialog.FolderName);
            if (IsShowing(dialog.FolderName))
            {
                RememberRecentLocation(dialog.FolderName);
                CollapseTree(keepCurrentVisible: true);
            }
        }
    }

    /// <summary>
    /// After a folder or archive opens from disk: lists it in the game picker's Recent list and, when it opened as a root of
    /// its own below the game's, collapses the other branches so it shows at the bottom of the tree, as Open folder does.
    /// </summary>
    void ShowOpenedFromDisk(string path)
    {
        if (!IsShowing(path))
            return;
        RememberRecentLocation(path);
        if (Current is { } current && (current.Ancestors().LastOrDefault() ?? current) is var root &&
            !ReferenceEquals(root, GameFolderRoot))
            CollapseTree(keepCurrentVisible: true);
    }

    bool IsShowing(string path) =>
        Current is { LoadError: null } current && BrowserPath.GetFullPath(path) is { } full &&
        string.Equals(Path.TrimEndingDirectorySeparator(current.DisplayPath), Path.TrimEndingDirectorySeparator(full),
            StringComparison.OrdinalIgnoreCase);

    void ImportKeys()
    {
        var console = ConsoleSearchArchive is { } archive ? ConsoleGameFolder.FromArchive(archive) : null;
        var consoleGame = console ?? (Game is { IsConsole: true } selected ? selected : null);
        if (consoleGame != null)
        {
            ImportConsoleKeys(consoleGame.ArchivePlatform);
            return;
        }
        if (LegacyArchives != null)
        {
            ImportLegacyArchiveData();
            return;
        }
        if (Game?.IsRdr2 == true)
        {
            ImportRdr2Keys();
            return;
        }
        if (Game?.Kind == GameKind.GtaVi)
        {
            ImportGta6Keys();
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "Import GTA V keys",
            Filter = "Key files (gtav_ng_key.dat, magic.dat)|gtav_ng_key.dat;magic.dat|OpenIV audio and text names|OpenIV.exe|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        if (Path.GetFileName(dialog.FileName).Equals("OpenIV.exe", StringComparison.OrdinalIgnoreCase))
        {
            ImportFiveAudioNames(dialog.FileName);
            return;
        }
        try
        {
            GtaVKeys keys;
            var folder = Path.GetDirectoryName(dialog.FileName)!;
            if (Path.GetFileName(dialog.FileName).Equals("magic.dat", StringComparison.OrdinalIgnoreCase))
            {
                var aes = FindAesKey() ?? throw new InvalidDataException("The AES key was not found in the game executable.");
                keys = GtaVKeys.ImportCodeWalkerMagic(File.ReadAllBytes(dialog.FileName), aes);
            }
            else
            {
                if (!File.Exists(Path.Combine(folder, GtaVKeys.AesKeyFile)))
                {
                    var aes = FindAesKey() ?? throw new InvalidDataException("The AES key was not found in the game executable.");
                    File.WriteAllBytes(Path.Combine(folder, GtaVKeys.AesKeyFile), aes);
                }
                keys = GtaVKeys.LoadFromDirectory(folder);
            }
            keys.SaveToDirectory(GtaVKeys.DefaultDirectory);
            KeyStore.Current = keys;
            // Reopens everything with the new keys and finds the current location again by its path.
            RefreshAfterExternalChange();
            UpdateNotifications();
            _ = RefreshUpdateRpfStateAsync();
            StatusMessage = "GTA V keys imported and verified.";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(e.Message, "Import keys", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ImportConsoleKeys(Rpf7Platform platform)
    {
        var (name, length) = Rpf7Archive.GetConsoleKeyFile(platform);
        var dialog = new OpenFileDialog
        {
            Title = "Import GTA V console keys",
            Filter = "Console key files (*.bin;*.dat)|*.bin;*.dat|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var data = new byte[length];
            using (var input = File.OpenRead(dialog.FileName))
            {
                if (input.Length != length)
                    throw new InvalidDataException($"The key file for {ConsoleGameFolder.Title(platform)} must contain {length} bytes.");
                input.ReadExactly(data);
            }
            Directory.CreateDirectory(KeyStore.ConsoleDirectory);
            WriteContentFile(Path.Combine(KeyStore.ConsoleDirectory, name), output => output.Write(data));
            RefreshAfterExternalChange();
            StatusMessage = $"Imported the key file for {ConsoleGameFolder.Title(platform)}.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(error.Message, "Import console keys", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    byte[]? FindAesKey()
    {
        if (Game == null)
            return null;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            return GtaVKeys.FindAesKey(Game.ExecutablePath);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>A file the user opened can't be shown: said in a message as well as the status bar, where it was easy to miss.</summary>
    void ReportOpenFailure(string name, Exception error)
    {
        StatusMessage = $"Can't open {name}. {error.Message}";
        AppMessageBox.Show($"OpenSix can't open {name}.\n\n{error.Message}", "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    static void CopyText(IEnumerable<string> lines) => Infrastructure.SafeClipboard.SetText(string.Join(Environment.NewLine, lines));

    void CopyFileList()
    {
        var listing = new StringBuilder();
        foreach (var node in VisibleItems())
            listing.AppendLine(node.IsContainer && node is not BrowserArchiveNode ? $"[{node.Name}]" : node.Name);
        if (listing.Length == 0)
            Infrastructure.SafeClipboard.Clear();
        else
            Infrastructure.SafeClipboard.SetText(listing.ToString());
    }

    static void ShowInExplorer(BrowserNode? node)
    {
        var target = node;
        while (target != null && target is not DiskFolderNode && target is not DiskFileNode && target is not BrowserArchiveNode { DiskPath: not null })
            target = target.Parent;
        var path = target switch
        {
            DiskFolderNode d => d.FullPath,
            DiskFileNode f => f.Info.FullName,
            BrowserArchiveNode a => a.DiskPath,
            _ => null,
        };
        if (path != null)
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    void Extract(IReadOnlyList<BrowserNode> nodes)
    {
        if (!IsBusy && Application.Current.MainWindow is { } owner &&
            ChooseArchiveExportFolder(owner, "Extract to folder") is { } folder)
            _ = RunExtraction(nodes.Where(IsExtractable).ToList(), folder);
    }

    void ExtractCurrentArchive()
    {
        if (CurrentArchive() is { } archive)
            Extract(archive.Children);
    }

    async Task RunExtraction(IReadOnlyList<BrowserNode> nodes, string folder)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        var issues = new List<string>();
        bool extracting = true;
        int reported = 0;
        var progress = new Progress<string>(name =>
        {
            if (extracting)
                StatusMessage = $"Extracting {++reported:N0}: {name}";
        });
        try
        {
            int done = await Task.Run(() => ExtractNodes(nodes, folder, progress, issues));
            extracting = false;
            StatusMessage = $"Extracted {done:N0} file(s)." + (issues.Count > 0 ? $" Skipped {issues.Count:N0} item(s)." : "");
            if (issues.Count > 0 && Application.Current.MainWindow is { IsLoaded: true } owner)
                new Tools.OpenFormatsImportReportWindow(owner, StatusMessage, issues, "Extract files").Show();
        }
        catch (Exception e) when (IsOpenFormatsFileError(e))
        {
            StatusMessage = "Extraction failed: " + e.Message;
        }
        finally
        {
            extracting = false;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Materialises the given items as real files for a drag to Windows Explorer: disk items are passed through,
    /// archive items are extracted to a fresh temporary folder.
    /// </summary>
    public List<string> PrepareDragFiles(IReadOnlyList<BrowserNode> nodes)
    {
        var paths = new List<string>();
        string? temp = null;
        foreach (var node in nodes)
        {
            switch (node)
            {
                case DiskFileNode f:
                    paths.Add(f.Info.FullName);
                    break;
                case DiskFolderNode d:
                    paths.Add(d.FullPath);
                    break;
                case BrowserArchiveNode { DiskPath: { } disk }:
                    paths.Add(disk);
                    break;
                default:
                    if (!IsExtractable(node))
                        break;
                    temp ??= Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "OpenSix", "drag", Guid.NewGuid().ToString("N"))).FullName;
                    ExtractNode(node, temp, new Progress<string>());
                    paths.Add(Path.Combine(temp, node.Name));
                    break;
            }
        }
        return paths;
    }

    // Files copied out at once by Extract: archive reads take turns, decompression and writing overlap.
    static readonly int ExtractionThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// Extracts the nodes as <see cref="ExtractNode"/> does, several files at a time: the folders are created first, in
    /// order, then the files are copied out in parallel. Problems are listed in the order the items come.
    /// </summary>
    static int ExtractNodes(IReadOnlyList<BrowserNode> nodes, string folder, IProgress<string> progress, List<string> issues)
    {
        var files = new List<(BrowserNode Node, string Folder, int Issue)>();
        var found = new List<string?>();
        void Plan(BrowserNode node, string target)
        {
            try
            {
                ValidateExtractionName(node.Name);
                switch (node)
                {
                    case ArchiveContentNode or BrowserArchiveNode { ReadRaw: not null }:
                        files.Add((node, target, found.Count));
                        found.Add(null);
                        break;
                    case ArchiveFolderNode or FlatArchiveFolderNode:
                        string child = CreateExtractionDirectory(target, node.Name);
                        foreach (var item in node.Children)
                            Plan(item, child);
                        break;
                }
            }
            catch (Exception error) when (IsOpenFormatsFileError(error))
            {
                found.Add($"{node.DisplayPath}\n{error.Message}");
            }
        }
        foreach (var node in nodes)
            Plan(node, folder);

        var problems = found.ToArray();
        var failures = new Exception?[files.Count];
        int done = 0;
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = ExtractionThreads }, (index, loop) =>
        {
            var (node, target, issue) = files[index];
            try
            {
                using (var input = OpenBrowserContent(node).Input)
                    WriteContentFile(Path.Combine(target, node.Name), input.CopyTo);
                progress.Report(node.Name);
                Interlocked.Increment(ref done);
            }
            catch (Exception error) when (IsOpenFormatsFileError(error))
            {
                problems[issue] = $"{node.DisplayPath}\n{error.Message}";
            }
            catch (Exception error)
            {
                failures[index] = error;
                loop.Stop();
            }
        });
        if (failures.FirstOrDefault(failure => failure != null) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
        issues.AddRange(problems.OfType<string>());
        return done;
    }

    static int ExtractNode(BrowserNode node, string folder, IProgress<string> progress, List<string>? issues = null)
    {
        try
        {
            ValidateExtractionName(node.Name);
            switch (node)
            {
                case ArchiveContentNode or BrowserArchiveNode { ReadRaw: not null }:
                    using (var input = OpenBrowserContent(node).Input)
                        WriteContentFile(Path.Combine(folder, node.Name), input.CopyTo);
                    progress.Report(node.Name);
                    return 1;
                case ArchiveFolderNode or FlatArchiveFolderNode:
                    string target = CreateExtractionDirectory(folder, node.Name);
                    return node.Children.Sum(child => ExtractNode(child, target, progress, issues));
                default:
                    return 0;
            }
        }
        catch (Exception error) when (issues != null && IsOpenFormatsFileError(error))
        {
            issues.Add($"{node.DisplayPath}\n{error.Message}");
            return 0;
        }
    }

    internal static void ValidateExtractionName(string name)
    {
        if (!IsValidName(name) || name.EndsWith('.') || name.EndsWith(' '))
            throw new IOException($"The name '{name}' cannot be extracted.");
    }

    internal static string CreateExtractionDirectory(string parent, string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, name));
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"A link blocks extraction to '{directory.FullName}'.");
        return directory.FullName;
    }

}
