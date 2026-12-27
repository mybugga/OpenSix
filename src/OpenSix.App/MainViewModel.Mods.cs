using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf7;
using OpenSix.Core.Mods;

namespace OpenSix.App;

/// <summary>
/// GTA V "mods" folder support and the banners above the file list.
/// </summary>
public sealed partial class MainViewModel
{
    bool? adminMode;
    bool updateRpfOutdated;

    /// <summary>The game's mods folder, for games that support one (GTA V on PC).</summary>
    public ModsFolder? Mods { get; private set; }

    public ICommand CopyToModsCommand { get; private set; } = null!;
    public ICommand OptionsCommand { get; private set; } = null!;
    public ICommand AsiManagerCommand { get; private set; } = null!;

    void InitializeMods()
    {
        CopyToModsCommand = new RelayCommand(p => CopyOrShowInMods(Selected(p)), p => ModsMenuState(Selected(p)) != default);
        OptionsCommand = new RelayCommand(() => ShowOptions(modsPage: false), () => !IsBusy);
        AsiManagerCommand = new RelayCommand(ShowAsiManager, () => Mods != null);
        EncryptOpenArchivesCommand = new RelayCommand(EncryptOpenArchives, () => Game?.IsGtaV != false && KeyStore.Current != null && !IsBusy);
    }

    public ICommand EncryptOpenArchivesCommand { get; private set; } = null!;

    /// <summary>
    /// Gives archives saved by OpenIV (unencrypted "OPEN" tables, nested ones included) the game's NG encryption, so
    /// they work without OpenIV.asi. Scans read-only first and opens for writing only the files that need it.
    /// </summary>
    async void EncryptOpenArchives()
    {
        if (KeyStore.Current is not { } keys)
            return;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Encrypt OpenIV archives for the game: choose a folder",
            InitialDirectory = Mods is { Exists: true } ? Mods.Root : Game?.Folder ?? "",
        };
        if (dialog.ShowDialog() != true)
            return;
        var folder = dialog.FolderName;
        using var cancel = new CancellationTokenSource();
        var progress = new Tools.ProgressWindow(Application.Current.MainWindow, "Encrypting archives", "Looking for unencrypted archives in " + folder, cancel.Cancel);
        progress.Show();
        IsBusy = true;
        int files = 0, tables = 0;
        var failed = new List<string>();
        try
        {
            var reporter = new Progress<double>(fraction => progress.Report("Encrypting archives in " + folder, fraction));
            (files, tables) = await Task.Run(() =>
            {
                var paths = Directory.EnumerateFiles(folder, "*.rpf", SearchOption.AllDirectories).ToList();
                int changedFiles = 0, encrypted = 0;
                for (int i = 0; i < paths.Count && !cancel.IsCancellationRequested; i++)
                {
                    ((IProgress<double>)reporter).Report((double)i / Math.Max(1, paths.Count));
                    try
                    {
                        if (!HasOpenTables(paths[i], keys))
                            continue;
                        var path = paths[i];
                        // Close the app's own view of the archive before rewriting it.
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            if (FindNode(path) is ArchiveNode open)
                                open.Reset();
                        });
                        using var editor = Rpf7Editor.Open(path, keys, Rpf7TocMode.Ng);
                        encrypted += editor.EncryptOpenTables();
                        changedFiles++;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        lock (failed)
                            failed.Add($"{Path.GetFileName(paths[i])}: {e.Message}");
                    }
                }
                return (changedFiles, encrypted);
            });
        }
        finally
        {
            IsBusy = false;
            progress.Close();
        }
        if (Current != null && TopArchive(Current) is { } top)
            ReloadArchive(top, Current.DisplayPath, null);
        var message = files == 0 && failed.Count == 0
            ? "No unencrypted archives were found."
            : $"Encrypted {tables} archive table(s) in {files} file(s).";
        if (failed.Count > 0)
            message += "\n\nThese could not be changed:\n" + string.Join("\n", failed.Take(10)) + (failed.Count > 10 ? $"\n... and {failed.Count - 10} more" : "");
        AppMessageBox.Show(message, "Encrypt archives for the game", MessageBoxButton.OK,
            failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    /// <summary>True if the archive or any archive inside it has an unencrypted table.</summary>
    static bool HasOpenTables(string path, Core.Crypto.GtaVKeys keys)
    {
        using var archive = Rpf7Archive.Open(path, keys);
        return HasOpenTables(archive);
    }

    static bool HasOpenTables(Rpf7Archive archive)
    {
        if (archive.Encryption is Rpf7Encryption.Open or Rpf7Encryption.None)
            return true;
        foreach (var file in archive.Entries.OfType<Rpf7BinaryFile>())
        {
            if (!Rpf7Archive.IsArchiveName(file.Name) || file.IsCompressed || file.IsEncrypted)
                continue;
            using var nested = archive.OpenNested(file);
            if (HasOpenTables(nested))
                return true;
        }
        return false;
    }

    void InitializeModsForGame(GameInstallation game)
    {
        updateRpfOutdated = false;
        Mods = game.IsGtaV && game.Platform.Length > 0 ? new ModsFolder(game.Folder)
            : game.Kind == GameKind.GtaVi ? new ModsFolder(game.Folder)
            {
                LoadedByRunner = true,
                RunnerFolder = settings.Gta6RunnerFolder is { Length: > 0 } saved && Directory.Exists(saved) ? saved
                    : ModsFolder.FindRunningRunner() ?? ModsFolder.RecordedRunner(Path.Combine(game.Folder, ModsFolder.FolderName)),
            }
            : null;
        gta6Runner = null;
        _ = RefreshGta6RunnerStateAsync();
        _ = RefreshUpdateRpfStateAsync();
    }

    /// <summary>Rebuilds every banner. Called after navigation, mode and settings changes and copy operations.</summary>
    void UpdateNotifications()
    {
        Notifications.Clear();
        if (Gta6KeysNotification() is { } gta6Keys)
            Notifications.Add(gta6Keys);
        if (Gta6NameListsNotification() is { } gta6Names)
            Notifications.Add(gta6Names);
        if (Rdr2 is { HasKeys: false })
            Notifications.Add(new Notification(
                "Red Dead Redemption 2 archive keys",
                "Import a local RDR2 key file or select OpenIV 4.1 build 1502 to read encrypted archives from the supported Steam installation.",
                WarnOrange, new NotificationAction("Import keys…", ImportRdr2Keys)));
        else if (LegacyArchives is { HasKey: false })
            Notifications.Add(new Notification(
                "Archive key required for encrypted files",
                legacyKeyScan == null
                    ? "OpenSix could not find the archive key in this game's executable. You can import the key from a local file."
                    : "OpenSix is looking for the archive key in this game's executable.",
                WarnOrange, new NotificationAction("Import archive data…", ImportLegacyArchiveData)));
        else if (Game?.IsGtaV != false && KeyStore.Current == null)
            Notifications.Add(new Notification(
                "GTA V keys are not installed",
                "Encrypted archives can't be opened yet. OpenSix doesn't ship Rockstar's keys: it reads the AES key from your own game " +
                "executable and imports the rest from a key file you provide (gtav_ng_key.dat and gtav_ng_decrypt_tables.dat, or CodeWalker's magic.dat).",
                WarnOrange, new NotificationAction("Import keys...", ImportKeys)));

        adminMode ??= AdminMode.IsActive();
        if (adminMode == true)
            Notifications.Add(new Notification(
                "Administrator mode",
                "OpenSix is running with administrator rights. Some things, such as dragging files in from Windows Explorer, don't work " +
                "in this mode, and OpenSix doesn't need it.",
                InfoBlue, new NotificationAction("What can I do?", ShowAdminHelp)));

        if (Mods == null)
            return;
        var location = Current?.DisplayPath;
        bool inGame = location != null && (Mods.IsInGame(location) || string.Equals(location, Mods.GameRoot, StringComparison.OrdinalIgnoreCase));

        // GTA VI: edits are best made to copies in the "mods" folder, which larp loads through OpenSix's plugin (also needed
        // for replacements bigger than what they replace): offered here as soon as Edit mode is on in the game folder.
        if (Mods.LoadedByRunner)
        {
            AddGta6RunnerNotifications();
            if (IsEditMode && inGame && !Mods.IsPluginInstalled)
                Notifications.Add(new Notification(
                    "Install mods support for GTA VI",
                    "With OpenSix's mods support (xinput1_4.dll beside larp.exe) your edits can go to copies in the \"mods\" folder, which " +
                    "larp loads instead, so the game's own files stay as they are. It is also needed for a replacement bigger than the file it replaces.",
                    WarnOrange, new NotificationAction("Install mods support", () => _ = InstallGta6ModsSupport())));
            else if (IsEditMode && IsGta6ArchiveLocation(Current) && !Mods.IsInMods(location!))
            {
                var target = Current!;
                Notifications.Add(new Notification(
                    "The \"mods\" folder",
                    Mods.HasTwin(location!)
                        ? "This archive has a copy in the \"mods\" folder, which the game loads instead: edit the copy."
                        : "This is one of GTA VI's own archives. Edit a copy of it in the \"mods\" folder to keep the game's files as they are.",
                    InfoBlue,
                    new NotificationAction("Change \"mods\" folder settings", () => ShowOptions(modsPage: true)),
                    new NotificationAction(Mods.HasTwin(location!) ? "Show in \"mods\" folder" : "Copy to \"mods\" folder",
                        () => NavigateToModsFolder(target, null))));
            }
            return;
        }

        if (IsEditMode && inGame && (!Mods.IsAsiLoaderInstalled || !Mods.IsPluginInstalled))
            Notifications.Add(new Notification(
                "Install plugin for GTA V",
                (settings.KeepGameEncryption
                    ? "The game only loads archives from the \"mods\" folder with an ASI loader and a \"mods\" folder plugin installed.\n"
                    : "The game only loads edited archives with an ASI loader and a \"mods\" folder plugin installed.\n") +
                "Using modifications in GTA Online is not supported and may get you banned from online play.",
                WarnOrange, new NotificationAction("ASI Manager", ShowAsiManager)));

        if (IsEditMode && IsArchiveLocation(Current) && settings.EditingOutOfModsFolderNotification && Mods.IsPluginInstalled
            && Mods.IsInGame(location!) && !Mods.IsInMods(location!))
        {
            var target = Current!;
            Notifications.Add(new Notification(
                "The \"mods\" folder",
                "The archive you are editing is not in the \"mods\" folder.",
                InfoBlue,
                new NotificationAction("Change \"mods\" folder settings", () => ShowOptions(modsPage: true)),
                new NotificationAction(Mods.HasTwin(location!) ? "Show in \"mods\" folder" : "Copy to \"mods\" folder",
                    () => NavigateToModsFolder(target, null)))
            {
                Note = settings.AllowEditModeOnlyInModsFolder
                    ? "Editing is turned off for this archive. Open its copy in the \"mods\" folder, or allow editing in the options."
                    : null,
            });
        }

        if (updateRpfOutdated)
            Notifications.Add(new Notification(
                "Grand Theft Auto V Title Update",
                "The update.rpf in your \"mods\" folder is older than the game's. Copy the new version into the \"mods\" folder, " +
                "otherwise the game may crash.",
                WarnOrange, new NotificationAction("Copy new version to \"mods\" folder", UpdateToModsFolder)));
    }

    /// <summary>Compares the two update.rpf versions, reusing the cached answer while neither file changed.</summary>
    async Task RefreshUpdateRpfStateAsync()
    {
        if (Mods is not { LoadedByRunner: false } mods)
            return;
        var key = mods.UpdateRpfTimeKey();
        if (key == settings.UpdateRpfTimeKey)
        {
            updateRpfOutdated = settings.UpdateRpfOutdated;
        }
        else
        {
            var keys = KeyStore.Current;
            bool? outdated = await Task.Run(() => mods.CompareUpdateRpfVersions(keys));
            if (!ReferenceEquals(Mods, mods) || key != mods.UpdateRpfTimeKey())
                return;
            updateRpfOutdated = outdated == true;
            if (outdated.HasValue)
            {
                settings.UpdateRpfTimeKey = key;
                settings.UpdateRpfOutdated = outdated.Value;
                settings.Save();
            }
        }
        UpdateNotifications();
    }

    /// <summary>Which of "Copy to" / "Show in mods folder" the file list offers for a selection (V1 rules).</summary>
    public (bool Copy, bool Show) ModsMenuState(IReadOnlyList<BrowserNode> selected)
    {
        if (Mods == null || !Mods.IsPluginInstalled || !IsEditMode || selected.Count != 1 || Current == null)
            return default;
        var location = Current.DisplayPath;
        if (IsArchiveLocation(Current))
        {
            if (!Mods.IsInGame(location) || Mods.IsInMods(location))
                return default;
            bool exists = Mods.HasTwin(location);
            return (!exists, exists);
        }
        if (Current is DiskFolderNode && (Mods.IsInGame(location) || string.Equals(location, Mods.GameRoot, StringComparison.OrdinalIgnoreCase))
            && selected[0] is ArchiveNode or Rpf9ArchiveNode && selected[0] is BrowserArchiveNode { DiskPath: { } disk } && !Mods.IsInMods(disk))
            return (true, File.Exists(Mods.TwinOf(disk)));
        return default;
    }

    /// <summary>Tree menu: offered for archive files in the game folder (outside mods); one of the two entries.</summary>
    public (bool Copy, bool Show) ModsTreeMenuState(BrowserNode? node)
    {
        if (Mods == null || !Mods.IsPluginInstalled || !IsEditMode || node is not (ArchiveNode or Rpf9ArchiveNode) || node is not BrowserArchiveNode { DiskPath: { } disk } || node.Parent is not DiskFolderNode
            || !Mods.IsInGame(disk) || Mods.IsInMods(disk))
            return default;
        bool exists = File.Exists(Mods.TwinOf(disk));
        return (!exists, exists);
    }

    void CopyOrShowInMods(IReadOnlyList<BrowserNode> selected)
    {
        if (selected is not [var item] || Current == null)
            return;
        if (IsArchiveLocation(Current))
            NavigateToModsFolder(Current, item.Name);
        else if (item is ArchiveNode or Rpf9ArchiveNode && item is BrowserArchiveNode { DiskPath: { } disk })
            ArchiveToModsFolder(disk);
    }

    /// <summary>Copies a top-level game archive to mods unless a copy exists, then opens the copy.</summary>
    public async void ArchiveToModsFolder(string diskArchive)
    {
        if (Mods?.SplitArchiveLocation(diskArchive) is not { } split)
            return;
        var twin = Path.Combine(Mods.Root, split.TopLevelRelative);
        if (!File.Exists(twin) && !await CopyToModsWithProgress(split.TopLevelRelative))
            return;
        ShowTwin(twin, twin, null);
    }

    /// <summary>Opens the mods-folder twin of a location, copying its top-level archive first when needed.</summary>
    async void NavigateToModsFolder(BrowserNode location, string? select) => await OpenModsTwin(location, select);

    /// <summary>As <see cref="NavigateToModsFolder"/>; true once the twin is shown.</summary>
    async Task<bool> OpenModsTwin(BrowserNode location, string? select)
    {
        if (Mods?.SplitArchiveLocation(location.DisplayPath) is not { } split)
            return false;
        var twinTop = Path.Combine(Mods.Root, split.TopLevelRelative);
        if (!File.Exists(twinTop) && !await CopyToModsWithProgress(split.TopLevelRelative))
            return false;
        ShowTwin(Mods.TwinOf(location.DisplayPath)!, twinTop, select);
        return true;
    }

    void ShowTwin(string twin, string twinTop, string? select)
    {
        RefreshDiskListing(Path.GetDirectoryName(twinTop)!);
        OpenPath(twin);
        if (!string.Equals(Current?.DisplayPath, twin, StringComparison.OrdinalIgnoreCase))
            OpenPath(twinTop);
        if (select != null && Current?.Children.FirstOrDefault(c => string.Equals(c.Name, select, StringComparison.OrdinalIgnoreCase)) is { } item)
            SelectionRequested?.Invoke([item]);
        UpdateNotifications();
    }

    /// <summary>Re-reads the deepest listed folder on the way to <paramref name="folder"/>, so new files and folders show up.</summary>
    void RefreshDiskListing(string folder)
    {
        for (var path = folder; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (FindNode(path) is DiskFolderNode listed)
            {
                listed.Reset();
                return;
            }
        }
    }

    async Task<bool> CopyToModsWithProgress(string topLevelRelative, bool replacingUpdate = false)
    {
        var mods = Mods!;
        using var cancel = new CancellationTokenSource();
        string caption = "Current file: " + Path.GetFileName(topLevelRelative);
        var progress = new Tools.ProgressWindow(Application.Current.MainWindow, "Copying...", caption, cancel.Cancel);
        progress.Show();
        IsBusy = true;
        try
        {
            var reporter = new Progress<double>(fraction => progress.Report(caption, fraction));
            await Task.Run(() => replacingUpdate ? mods.ReplaceUpdateRpf(reporter, cancel.Token) : mods.CopyToMods(topLevelRelative, reporter, cancel.Token));
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Copying {topLevelRelative} to the \"mods\" folder was cancelled.";
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show($"Unable to copy {topLevelRelative} to the \"mods\" folder.\n\n{e.Message}", "OpenSix - Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            IsBusy = false;
            progress.Close();
        }
    }

    /// <summary>Replaces the mods copy of update.rpf with the game's current one.</summary>
    async void UpdateToModsFolder()
    {
        if (Mods is not { } mods || IsBusy)
            return;
        if (AppMessageBox.Show("All changes you made in the \"mods\\update\\update.rpf\" archive will be lost.\n\nDo you want to continue?",
                "OpenSix - Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var relative = ModsFolder.UpdateRpfRelativePath;
        var target = Path.Combine(mods.Root, relative);
        var active = TopArchive(Current);
        bool reopen = string.Equals(active?.DiskPath, target, StringComparison.OrdinalIgnoreCase);
        string? currentPath = reopen ? Current?.DisplayPath : null;
        if (reopen)
            ShowAfterClosing(active!.Parent ?? GameFolderRoot);
        foreach (var archive in Roots.SelectMany(root => root.OpenArchiveBranches())
                     .Where(archive => string.Equals(archive.DiskPath, target, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            archive.CollapseBranch(null);
            archive.Reset();
        }

        bool copied = await CopyToModsWithProgress(relative, replacingUpdate: true);
        if (!ReferenceEquals(Mods, mods))
            return;
        if (currentPath != null)
            ReloadArchive(active!, currentPath, null);
        else if (copied)
            RefreshDiskListing(Path.GetDirectoryName(target)!);
        await RefreshUpdateRpfStateAsync();
    }

    void ShowOptions(bool modsPage)
    {
        var options = new Tools.OptionsWindow(settings, Mods, modsPage, Game) { Owner = Application.Current.MainWindow };
        options.ShowDialog();
        if (options.SelectedGame is { } selected && selected != Game)
            Initialize(selected, rememberGameFolder: true);
        CommandManager.InvalidateRequerySuggested();
        UpdateNotifications();
    }

    static bool IsGta6ArchiveLocation(BrowserNode? node) => node != null && node.Ancestors().Prepend(node).OfType<Rpf9ArchiveNode>().Any();

    /// <summary>
    /// Installs OpenSix's plugin beside larp.exe (asked for once when larp isn't running) and makes the "mods" folder, so
    /// the game loads the copies OpenSix edits. True when it is installed afterwards.
    /// </summary>
    internal async Task<bool> InstallGta6ModsSupport()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        bool update = mods.IsPluginInstalled;
        if (update && !mods.IsRunnerPluginOutdated(Gta6PluginPayload))
            return true;
        if (!IsRunnerFolder(mods.RunnerFolder) && !ChooseGta6RunnerFolder())
            return false;
        if (!File.Exists(Gta6PluginPayload))
        {
            AppMessageBox.Show($"This copy of OpenSix is missing its GTA VI plugin ({Gta6PluginPayload}). Download OpenSix again.", "OpenSix - Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        try
        {
            await Task.Run(() => mods.InstallRunnerPlugin(Gta6PluginPayload));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppMessageBox.Show("The plugin could not be installed" + (ModsFolder.FindRunningRunner() != null ? " while the game runs: close it and try again." : ".") +
                $"\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        RefreshGta6RunnerState();
        if (!Gta6Console.IsSet(mods.Root))
            ChooseGta6ConsoleKey();
        AppMessageBox.Show((update ? $"Mods support is updated in {mods.RunnerFolder}." : $"Mods support is installed in {mods.RunnerFolder}.") +
            $"\n\nThe game loads the copies in {mods.Root} instead of its own files from the next time it starts, and the *.asi plugins in " +
            $"{mods.RunnerAsiFolder}." +
            (Gta6Console.ReadKey(mods.Root) is { } key ? $"\n\nIn the game, {Gta6Console.Display(key)} opens OpenSix's console; help lists its commands." : "") +
            (mods.RunnerUsesOtherGame()
                ? $"\n\nlarp is set to the game in {mods.RunnerGameFolder()}, though, not this one: change that in the ASI Manager."
                : ""), "OpenSix", MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    /// <summary>
    /// Asks which key opens the plugin's in-game console (or to leave it out) and saves it in the mods folder. False when
    /// the user cancels: the console stays as it was.
    /// </summary>
    bool ChooseGta6ConsoleKey()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        var window = new Tools.ConsoleKeyWindow(Gta6Console.ReadKey(mods.Root), Gta6Console.IsSet(mods.Root) && Gta6Console.ReadKey(mods.Root) == null,
            mods.RunnerFolder) { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true)
            return false;
        try
        {
            Gta6Console.WriteKey(mods.Root, window.SelectedKey);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show($"The console's key could not be saved.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    static string Gta6PluginPayload => Path.Combine(AppContext.BaseDirectory, "plugins", "gta6-larp", ModsFolder.RunnerPluginFile);

    static bool IsRunnerFolder(string? folder) =>
        folder != null && (File.Exists(Path.Combine(folder, "larp.exe")) || File.Exists(Path.Combine(folder, "vodka.exe")));

    /// <summary>Asks where larp.exe is and remembers its folder. False when the user cancels.</summary>
    bool ChooseGta6RunnerFolder()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Where is larp.exe? (the program that runs GTA VI)",
            Filter = "larp (larp.exe, vodka.exe)|larp.exe;vodka.exe",
            InitialDirectory = IsRunnerFolder(mods.RunnerFolder) ? mods.RunnerFolder : "",
        };
        if (dialog.ShowDialog() != true)
            return false;
        mods.RunnerFolder = Path.GetDirectoryName(dialog.FileName);
        settings.Gta6RunnerFolder = mods.RunnerFolder;
        settings.Save();
        RefreshGta6RunnerState();
        return true;
    }

    /// <summary>What the banners say about GTA VI's mods support, read once per change (the plugin file and larp's files).</summary>
    sealed record Gta6RunnerState(bool Outdated, string? OtherGame, IReadOnlyList<string> Problems);

    Gta6RunnerState? gta6Runner;

    void RefreshGta6RunnerState()
    {
        gta6Runner = ReadGta6RunnerState(Mods);
        UpdateNotifications();
        CommandManager.InvalidateRequerySuggested();
    }

    async Task RefreshGta6RunnerStateAsync()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return;
        var state = await Task.Run(() => ReadGta6RunnerState(mods));
        if (!ReferenceEquals(Mods, mods))
            return;
        gta6Runner = state;
        UpdateNotifications();
    }

    static Gta6RunnerState? ReadGta6RunnerState(ModsFolder? mods)
    {
        if (mods is not { LoadedByRunner: true })
            return null;
        // A mods folder an older OpenSix wrote moves to the current layout before anything reads it.
        if (mods.Exists)
            try
            {
                Core.Formats.Gta6.Port.Gta6ModsLayout.Prepare(mods.Root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                System.Diagnostics.Trace.WriteLine($"The GTA VI mods folder could not be brought up to date: {error.Message}");
            }
        return mods.IsPluginInstalled
            ? new Gta6RunnerState(mods.IsRunnerPluginOutdated(Gta6PluginPayload), mods.RunnerUsesOtherGame() ? mods.RunnerGameFolder() : null,
                mods.RunnerStatus().Problems)
            : null;
    }

    void AddGta6RunnerNotifications()
    {
        if (gta6Runner is not { } state)
            return;
        if (state.Outdated)
            Notifications.Add(new Notification("Update mods support for GTA VI",
                "The plugin beside larp.exe is older than the one this OpenSix comes with.",
                WarnOrange, new NotificationAction("Update", () => _ = InstallGta6ModsSupport())));
        if (state.OtherGame != null)
            Notifications.Add(new Notification("larp loads another game folder",
                $"larp is set to the game in {state.OtherGame}, so what OpenSix puts in this game's \"mods\" folder won't load.",
                WarnOrange, new NotificationAction("ASI Manager", ShowAsiManager)));
        if (state.Problems.Count > 0)
            Notifications.Add(new Notification("GTA VI mods had problems the last time the game ran", state.Problems[0] +
                (state.Problems.Count > 1 ? $" (and {state.Problems.Count - 1} more)" : ""),
                WarnOrange, new NotificationAction("ASI Manager", ShowAsiManager)));
    }

    void ShowAdminHelp()
    {
        if (Game != null)
            new Tools.AdminModeWindow(Game.Folder) { Owner = Application.Current.MainWindow }.ShowDialog();
    }

    void ShowAsiManager()
    {
        if (Mods == null)
            return;
        var window = Mods.LoadedByRunner
            ? new Tools.AsiManagerWindow(Mods, GameShortName, InstallGta6ModsSupport, ChooseGta6RunnerFolder, ChooseGta6ConsoleKey)
            : new Tools.AsiManagerWindow(Mods, settings, GameShortName);
        window.Owner = Application.Current.MainWindow;
        window.ShowDialog();
        if (Mods.LoadedByRunner)
            RefreshGta6RunnerState();
        else
            UpdateNotifications();
    }
}
