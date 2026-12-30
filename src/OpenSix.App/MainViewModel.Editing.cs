using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Archives.Rpf7;
using Microsoft.Win32;

namespace OpenSix.App;

/// <summary>
/// Edit mode and the edit actions. Archives are edited in place and every
/// change is written immediately; after each change the affected archive is reloaded and the location shown again.
/// Plain folders on disk (the game folder) can be edited too.
/// </summary>
public sealed partial class MainViewModel
{
    bool isEditMode;
    bool isBusy;

    void InitializeEditing()
    {
        isEditMode = settings.StartInEditMode;
        ToggleEditModeCommand = new RelayCommand(() => SetEditMode(!IsEditMode), () => SupportsEditMode);
        SetEditModeCommand = new RelayCommand(() => SetEditMode(true), () => SupportsEditMode);
        SetReadModeCommand = new RelayCommand(() => SetEditMode(false));
        EditFileCommand = new RelayCommand(p =>
        {
            if (Selected(p) is [var node] && CanEditSelectedFile(node))
                Open(node, edit: true);
        }, p => Selected(p) is [var node] && CanEditSelectedFile(node));
        AddCommand = new RelayCommand(AddFiles, () => CanEditHere);
        ReplaceCommand = new RelayCommand(p => ReplaceFile(Selected(p)),
            p => Selected(p) is [Rpf9FileNode gta6] ? CanReplaceGta6Entry(gta6)
                : CanEditHere && Selected(p) is [{ IsContainer: false } or BrowserArchiveNode { ReadRaw: not null }]);
        ReplaceWithGtavModelCommand = new RelayCommand(async p =>
        {
            if (Selected(p) is [Rpf9FileNode gta6])
                await ReplaceGta6PartWithGtavModel(gta6);
        }, p => Selected(p) is [Rpf9FileNode gta6] && CanReplaceGta6PartWithGtavModel(gta6));
        RestoreOriginalCommand = new RelayCommand(async p => await RestoreOriginals(Selected(p)), p => CanRestoreOriginal(Selected(p)));
        ChangedFilesCommand = new RelayCommand(ShowChangedGta6Files, () => Mods is { LoadedByRunner: true });
        DeleteCommand = new RelayCommand(p => DeleteItems(Selected(p)), p => CanEditHere && Selected(p).Count > 0);
        RenameCommand = new RelayCommand(p => RenameItem(Selected(p)), p => Selected(p) is [var node] && CanRenameItem(node));
        NewFolderCommand = new RelayCommand(CreateFolder, () => CanEditHere && LegacyArchiveAt(Current)?.LoadedFormat != LegacyArchiveFormat.Img3);
        NewArchiveCommand = new RelayCommand(CreateArchiveHere, () => CanEditHere && !EditsOnlyFolders);
        CreateArchiveCommand = new RelayCommand(CreateArchiveOnDisk, () => SupportsEditMode && !EditsOnlyFolders && !IsBusy);
    }

    public ICommand ToggleEditModeCommand { get; private set; } = null!;
    public ICommand SetEditModeCommand { get; private set; } = null!;
    public ICommand SetReadModeCommand { get; private set; } = null!;
    public ICommand EditFileCommand { get; private set; } = null!;
    public ICommand AddCommand { get; private set; } = null!;
    public ICommand ReplaceCommand { get; private set; } = null!;
    public ICommand ReplaceWithGtavModelCommand { get; private set; } = null!;
    public ICommand DeleteCommand { get; private set; } = null!;
    public ICommand RenameCommand { get; private set; } = null!;
    public ICommand NewFolderCommand { get; private set; } = null!;
    public ICommand NewArchiveCommand { get; private set; } = null!;
    public ICommand CreateArchiveCommand { get; private set; } = null!;

    /// <summary>Global Edit/Read-only mode. In Read-only mode nothing can be changed.</summary>
    public bool IsEditMode
    {
        get => SupportsEditMode && isEditMode;
        set => SetEditMode(value);
    }

    public bool IsReadMode => !IsEditMode;

    bool SupportsEditMode => Game is null or { IsGtaV: true } or { UsesLegacyArchives: true } or { IsRdr2: true } or { Kind: GameKind.GtaVi };

    /// <summary>RDR2's archives stay read-only as in OpenIV; its Edit mode only changes files in folders.</summary>
    bool EditsOnlyFolders => Game is { IsRdr2: true };

    /// <summary>True while a write operation runs; the window ignores input meanwhile.</summary>
    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (Set(ref isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                Mouse.OverrideCursor = value ? Cursors.Wait : null;
                if (!value)
                    ApplyPendingGta6Names();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>Switches modes; entering Edit mode asks first when Read-only is the default mode.</summary>
    public void SetEditMode(bool edit, bool ask = true)
    {
        if (!SupportsEditMode)
            return;
        if (edit == isEditMode)
        {
            OnPropertyChanged(nameof(IsEditMode));
            return;
        }
        if (edit && ask && !settings.StartInEditMode && AppMessageBox.Show(
                "Edit mode is on: every change you make is saved to the archive straight away.\n\nDo you want to continue?",
                "Edit mode", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            OnPropertyChanged(nameof(IsEditMode));
            return;
        }
        isEditMode = edit;
        OnPropertyChanged(nameof(IsEditMode));
        OnPropertyChanged(nameof(IsReadMode));
        OnPropertyChanged(nameof(WindowTitle));
        CommandManager.InvalidateRequerySuggested();
        UpdateNotifications();
    }

    static bool IsArchiveLocation(BrowserNode? node) => node is ArchiveNode or ArchiveFolderNode;

    static bool IsConsoleArchiveLocation(BrowserNode node) => node.Ancestors().Prepend(node)
        .OfType<ArchiveNode>().Any(archive => archive.IsConsole);

    /// <summary>How edited archives' tables are written: NG (game-ready) when enabled and keys are loaded, else OPEN.</summary>
    public Rpf7TocMode TocMode => settings.KeepGameEncryption && KeyStore.Current != null ? Rpf7TocMode.Ng : Rpf7TocMode.Open;

    /// <summary>The current location can be changed: Edit mode, an archive or a disk folder, and the mods policy allows it.</summary>
    public bool CanEditHere => CanEditAt(Current);

    bool CanEditAt(BrowserNode? location) => IsEditMode && !IsBusy && location != null &&
        (location is DiskFolderNode || !EditsOnlyFolders && (IsArchiveLocation(location) || IsLegacyEditLocation(location))) &&
        !IsConsoleArchiveLocation(location) && IsEditAllowed(location);

    bool CanEditSelectedFile(BrowserNode node)
    {
        if (node.IsContainer || !CanEditAt(node.Parent) || !CanOfferFileEdits(node))
            return false;

        return Path.GetExtension(node.Name).ToLowerInvariant() switch
        {
            ".ytd" or ".gxt2" or ".ymt" or ".ymf" or ".ymap" or ".ytyp" or ".pso" => UsesGtaVFormats(node),
            ".wtd" => LegacySessionFor(node)?.Kind is GameKind.GtaIv or GameKind.Eflc or GameKind.MaxPayne3,
            ".cut" => UsesGtaVFormats(node) || LegacySessionFor(node)?.Kind == GameKind.MaxPayne3,
            ".yldb" => IsLooseRdr2LanguageTable(node),
            ".gxt" or ".nametable" => false,
            _ => node.Icon == NodeIcon.Text,
        };
    }

    BrowserNode? ResolveEditLocation(BrowserNode? destination)
    {
        if (destination == null)
            return null;
        if (FindNode(destination.DisplayPath) is { } found && CanEditAt(found))
            return found;
        StatusMessage = "The selected destination is no longer available for editing.";
        return null;
    }

    bool CanImportGtaVFormats => CanEditHere && (Game?.IsGtaV != false || IsArchiveLocation(Current));

    bool CanRenameItem(BrowserNode node) => CanEditHere &&
        (node is not FlatArchiveFolderNode || LegacyArchiveAt(Current)?.LoadedFormat != LegacyArchiveFormat.Img3);

    bool IsEditAllowed(BrowserNode location) =>
        !(IsArchiveLocation(location) || Mods is { LoadedByRunner: true }) || Mods == null
        || Mods.IsEditAllowed(location.DisplayPath, settings.EditingOutOfModsFolderNotification, settings.AllowEditModeOnlyInModsFolder);

    /// <summary>The user chose to edit only in the "mods" folder (Options): the game's own archives stay read-only.</summary>
    bool EditOnlyInMods => settings.EditingOutOfModsFolderNotification && settings.AllowEditModeOnlyInModsFolder;

    /// <summary>The archive file on disk that contains a node (the outermost archive), or null.</summary>
    static ArchiveNode? TopArchive(BrowserNode? node) =>
        node == null ? null : node.Ancestors().Prepend(node).OfType<ArchiveNode>().LastOrDefault();

    static BrowserArchiveNode? TopEditableArchive(BrowserNode? node) => node?.Ancestors().Prepend(node)
        .OfType<BrowserArchiveNode>().LastOrDefault(archive => archive is ArchiveNode or LegacyArchiveNode);

    // ------------------------------------------------------------------ running edits

    /// <summary>
    /// Runs a change to the archive at <paramref name="location"/> on a worker thread, then reloads the archive and
    /// shows the location again with <paramref name="select"/> (names) selected.
    /// </summary>
    async Task<bool> EditArchive(BrowserNode location, string failure, Func<Rpf7EditPath, IReadOnlyList<string>?> change,
        Action<Exception>? onError = null)
    {
        var top = TopArchive(location);
        if (top == null)
            return false;
        string path = location.DisplayPath;
        var keys = KeyStore.Current;
        var mode = TocMode;
        IReadOnlyList<string>? select = null;
        bool ok = false;
        top.Reset(); // release the read-only view while the file changes
        IsBusy = true;
        try
        {
            select = await Task.Run(() =>
            {
                using var edit = Rpf7EditPath.Open(path, keys, mode);
                return change(edit);
            });
            ok = true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            if (onError != null)
                onError(e);
            else
                AppMessageBox.Show($"{failure}\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ReloadArchive(top, path, select);
        }
        return ok;
    }

    /// <summary>Reloads an archive after it changed and shows <paramref name="path"/> again.</summary>
    void ReloadArchive(BrowserArchiveNode top, string path, IReadOnlyList<string>? select)
    {
        top.Reset();
        var node = FindNode(path) ?? top;
        current = null;
        Current = node;
        foreach (var ancestor in node.Ancestors())
            ancestor.IsExpanded = true;
        node.IsSelected = true;
        if (select is { Count: > 0 })
        {
            var items = node.Children.Where(c => select.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (items.Count > 0)
                SelectionRequested?.Invoke(items);
        }
        UpdateNotifications();
    }

    /// <summary>Raised to select several items in the file list.</summary>
    public event Action<IReadOnlyList<BrowserNode>>? SelectionRequested;

    /// <summary>Runs a change to a disk folder, then lists it again.</summary>
    void EditDisk(DiskFolderNode folder, string failure, Func<IReadOnlyList<string>?> change)
    {
        IReadOnlyList<string>? select = null;
        IsBusy = true;
        try
        {
            select = change();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
        {
            AppMessageBox.Show($"{failure}\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            folder.Reset();
            current = null;
            Current = folder;
            if (select is { Count: > 0 })
            {
                var items = folder.Children.Where(c => select.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                if (items.Count > 0)
                    SelectionRequested?.Invoke(items);
            }
        }
    }

    static Rpf7FolderItem FolderOf(Rpf7EditPath edit) =>
        edit.Item as Rpf7FolderItem ?? throw new InvalidOperationException("The location is not a folder.");

    static bool IsValidName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    // ------------------------------------------------------------------ actions

    void AddFiles()
    {
        var destination = Current;
        var dialog = new OpenFileDialog { Title = "Add files", Multiselect = true, Filter = "All files (*.*)|*.*" };
        if (dialog.ShowDialog() == true)
            AddFromDisk(dialog.FileNames, destination);
    }

    public void AddDroppedFiles(IReadOnlyList<string> paths) => AddFromDisk(paths, Current, includeDroppedFolders: !settings.UseAlternateFolderDrop);

    async void AddFromDisk(IReadOnlyList<string> paths, BrowserNode? destination, bool includeDroppedFolders = true)
    {
        if (paths.Count == 0 || ResolveEditLocation(destination) is not { } location)
            return;
        var names = paths.Select(p => Path.GetFileName(p.TrimEnd('\\'))).ToList();
        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, "Unable to add files.", () =>
            {
                if (!includeDroppedFolders)
                    return CopyDroppedContents(paths, disk.FullPath);
                foreach (var source in paths)
                    CopyIntoFolder(source, disk.FullPath);
                return names;
            });
            return;
        }
        if (IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(LegacyAdditionTarget(location), "Unable to add files.", edit => ImportLegacyDiskPaths(edit, paths, includeDroppedFolders));
            return;
        }
        // Like OpenIV, files from different drives are added in separate passes.
        await EditArchive(location, "Unable to add files.", edit =>
        {
            foreach (var group in GroupByVolume(paths))
                edit.Editor.AddFromDisk(FolderOf(edit), group, includeDroppedFolders: includeDroppedFolders);
            return includeDroppedFolders ? names : null;
        });
    }

    static IEnumerable<IGrouping<string, string>> GroupByVolume(IEnumerable<string> paths) =>
        paths.GroupBy(p => Path.GetPathRoot(p) ?? "", StringComparer.OrdinalIgnoreCase);

    static IReadOnlyList<string> CopyDroppedContents(IReadOnlyList<string> paths, string folder)
    {
        foreach (string source in paths.Where(Directory.Exists))
            RejectFolderCopyIntoItself(source, folder);

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in GroupByVolume(paths))
            foreach (var (source, relative) in DiskImportPaths.Expand(group, includeDroppedFolders: false))
            {
                var target = Path.Combine(folder, relative);
                if (Directory.Exists(source))
                    Directory.CreateDirectory(target);
                else if (File.Exists(source))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    CopyFile(source, target);
                }
                else
                    continue;
                added.Add(relative.Split(Path.DirectorySeparatorChar, 2)[0]);
            }
        return added.ToList();
    }

    static void CopyIntoFolder(string source, string folder)
    {
        var target = Path.Combine(folder, Path.GetFileName(source.TrimEnd('\\')));
        if (File.Exists(source))
        {
            CopyFile(source, target);
            return;
        }
        if (!Directory.Exists(source))
            return;
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            return;
        RejectFolderCopyIntoItself(source, target);
        Directory.CreateDirectory(target);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            CopyIntoFolder(entry, target);
    }

    static void CopyFile(string source, string target)
    {
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, overwrite: true);
    }

    static void RejectFolderCopyIntoItself(string source, string target)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        string prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        if (destination.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A folder can't be copied into itself.");
    }

    async void ReplaceFile(IReadOnlyList<BrowserNode> nodes)
    {
        if (nodes is [Rpf9FileNode gta6])
        {
            await ReplaceGta6Entry(gta6);
            return;
        }
        if (nodes is not [var node] || Current is not { } destination || !CanEditHere)
            return;
        string ext = Path.GetExtension(node.Name);
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {node.Name}",
            Filter = ext.Length > 0 ? $"{ext.TrimStart('.').ToUpperInvariant()} files (*{ext})|*{ext}" : "All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true || ResolveEditLocation(destination) is not { } location)
            return;
        var source = dialog.FileName;
        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, "Unable to replace file.", () =>
            {
                File.Copy(source, Path.Combine(disk.FullPath, node.Name), overwrite: true);
                return [node.Name];
            });
            return;
        }
        if (IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(location, "Unable to replace file.", edit => [edit.Replace(node.Name, source)]);
            return;
        }
        await EditArchive(location, "Unable to replace file.", edit =>
        {
            if (FolderOf(edit).FindChild(node.Name) is not Rpf7FileItem item)
                throw new InvalidOperationException($"{node.Name} was not found.");
            edit.Editor.ReplaceFile(item, File.ReadAllBytes(source), decisionName: source);
            return [item.Name];
        });
    }

    async void DeleteItems(IReadOnlyList<BrowserNode> nodes)
    {
        if (nodes.Count == 0 || Current is not { } destination || !CanEditHere)
            return;
        if (settings.DisplayDeleteConfirmationDialog)
        {
            var (title, text) = nodes switch
            {
                [{ IsContainer: true } and not BrowserArchiveNode] => ("Delete Folder", "Are you sure you want to permanently delete this folder?"),
                [_] => ("Delete File", "Are you sure you want to permanently delete this file?"),
                _ => ("Delete Multiple Items", $"Are you sure you want to permanently delete these {nodes.Count} items?"),
            };
            if (AppMessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }
        if (ResolveEditLocation(destination) is not { } location)
            return;
        var names = nodes.Select(n => n.Name).ToList();
        if (location is DiskFolderNode disk)
        {
            bool recycle = settings.UseRecycleBinForRealFiles;
            EditDisk(disk, "Unable to delete files.", () =>
            {
                foreach (var name in names)
                    DeleteFromDisk(Path.Combine(disk.FullPath, name), recycle);
                return null;
            });
            return;
        }
        if (IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(location, "Unable to delete files.", edit =>
            {
                foreach (string name in names)
                    edit.Delete(name);
                return null;
            });
            return;
        }
        await EditArchive(location, "Unable to delete files.", edit =>
        {
            var folder = FolderOf(edit);
            edit.Editor.Delete(names.Select(folder.FindChild).OfType<Rpf7Item>().ToList());
            return null;
        });
    }

    static void DeleteFromDisk(string path, bool recycle)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return;
        if (recycle)
            Services.RecycleBin.Send(path);
        else if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
    }

    async void RenameItem(IReadOnlyList<BrowserNode> nodes)
    {
        if (nodes is not [var node] || Current is not { } destination || !CanRenameItem(node))
            return;
        var input = Viewers.Prompt.Show(Application.Current.MainWindow, "Rename file", "New name:", node.Name);
        if (input == null)
            return;
        var name = input.Trim();
        // Empty names, case-only changes and names Windows can't store are ignored, as in OpenIV.
        if (!IsValidName(name) || string.Equals(name, node.Name, StringComparison.OrdinalIgnoreCase) ||
            ResolveEditLocation(destination) is not { } location)
            return;
        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, "Unable to rename the file.", () =>
            {
                var from = Path.Combine(disk.FullPath, node.Name);
                var to = Path.Combine(disk.FullPath, name);
                if (File.Exists(to) || Directory.Exists(to))
                    throw new IOException("A file with this name already exists, please, choose another name.");
                if (Directory.Exists(from))
                    Directory.Move(from, to);
                else
                    File.Move(from, to);
                return [name];
            });
            return;
        }
        if (IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(location, "Unable to rename the file.", edit => [edit.Rename(node.Name, name)]);
            return;
        }
        await EditArchive(location, "Unable to rename the file.", edit =>
        {
            var folder = FolderOf(edit);
            var item = folder.FindChild(node.Name) ?? throw new InvalidOperationException($"{node.Name} was not found.");
            if (!edit.Editor.Rename(item, name))
                throw new InvalidOperationException("A file with this name already exists, please, choose another name.");
            return [name];
        });
    }

    async void CreateFolder()
    {
        if (Current is not { } destination || !CanEditHere || LegacyArchiveAt(destination)?.LoadedFormat == LegacyArchiveFormat.Img3)
            return;
        var input = Viewers.Prompt.Show(Application.Current.MainWindow, "Creating new folder", "New folder:", "New folder");
        if (input == null)
            return;
        var parts = input.Trim().Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        if (parts.Count == 0)
            return;
        if (!parts.All(IsValidName))
        {
            AppMessageBox.Show("Invalid characters in name.", "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (ResolveEditLocation(destination) is not { } location)
            return;
        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, "Unable to create folder.", () =>
            {
                var path = Path.Combine([disk.FullPath, .. parts]);
                if (Directory.Exists(path) || File.Exists(path))
                    throw new IOException("There is already an item with the same name as the folder name you specified.");
                Directory.CreateDirectory(path);
                return [parts[0]];
            });
            return;
        }
        if (IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(location, "Unable to create folder.", edit => [CreateLegacyDirectories(edit, string.Join('\\', parts))]);
            return;
        }
        await EditArchive(location, "Unable to create folder.", edit =>
        {
            var basePath = edit.Item.Path;
            var full = basePath.Length == 0 ? string.Join('\\', parts) : basePath + "\\" + string.Join('\\', parts);
            if (edit.Editor.CreateFolder(full) == null)
                throw new InvalidOperationException("There is already an item with the same name as the folder name you specified.");
            return [parts[0]];
        });
    }

    /// <summary>"New archive" (Ctrl+N): an empty archive in the current folder, nested when inside an archive.</summary>
    async void CreateArchiveHere()
    {
        if (Current is not { } destination || !CanEditHere)
            return;
        var owner = Application.Current.MainWindow;
        var legacy = LegacyArchives;
        LegacyArchiveFormat? legacyFormat = null;
        string? input;
        if (legacy != null && (destination is DiskFolderNode || IsLegacyEditLocation(destination)))
        {
            if (PromptForLegacyArchive(owner) is not { } choice)
                return;
            input = choice.Name;
            legacyFormat = choice.Format;
        }
        else
            input = Viewers.Prompt.Show(owner, "Creating new archive", "Enter name:", "new.rpf");
        if (input == null)
            return;
        var name = NormalizeArchiveName(input, legacyFormat is { } format ? ArchiveExtension(format) : ".rpf", legacyFormat.HasValue);
        if (name == null || ResolveEditLocation(destination) is not { } location)
            return;
        if (location is DiskFolderNode disk)
        {
            EditDisk(disk, "Unable to create new archive.", () =>
            {
                var path = Path.Combine(disk.FullPath, name);
                if (File.Exists(path) || Directory.Exists(path))
                    throw new IOException("A file with this name already exists, please, choose another name.");
                if (legacyFormat is { } chosen && legacy != null)
                    CreateLegacyDiskArchive(legacy, path, chosen);
                else
                    Rpf7Editor.Create(path, KeyStore.Current, TocMode).Dispose();
                return [name];
            });
            return;
        }
        if (legacyFormat is { } innerFormat && IsLegacyEditLocation(location))
        {
            await EditLegacyArchive(LegacyAdditionTarget(location), "Unable to create new archive.", edit => [edit.CreateArchive(name, innerFormat)]);
            return;
        }
        await EditArchive(location, "Unable to create new archive.", edit =>
        {
            var basePath = edit.Item.Path;
            if (FolderOf(edit).FindChild(name) != null)
                throw new InvalidOperationException("A file with this name already exists, please, choose another name.");
            edit.Editor.CreateNestedArchive(basePath.Length == 0 ? name : basePath + "\\" + name);
            return [name];
        });
    }

    /// <summary>Trims the name, refuses empty or invalid names and adds ".rpf" unless the name already ends with it.</summary>
    static string? NormalizeArchiveName(string input, string extension = ".rpf", bool replaceArchiveExtension = false)
    {
        var name = input.Trim();
        if (Path.GetFileNameWithoutExtension(name).Length == 0)
        {
            AppMessageBox.Show("Archive name can't be empty.", "Create archive", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (!IsValidName(name))
        {
            AppMessageBox.Show("Invalid characters in name.", "Create archive", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        string prior = Path.GetExtension(name);
        if (prior.Equals(extension, StringComparison.OrdinalIgnoreCase))
            return name;
        if (replaceArchiveExtension && (prior.Equals(".img", StringComparison.OrdinalIgnoreCase) || prior.Equals(".rpf", StringComparison.OrdinalIgnoreCase)))
            return Path.ChangeExtension(name, extension);
        return name + extension;
    }

    /// <summary>File > Create archive (Ctrl+Shift+N): a new empty archive on disk, opened in Edit mode.</summary>
    void CreateArchiveOnDisk()
    {
        if (LegacyArchives is { } legacy)
        {
            CreateLegacyArchiveOnDisk(legacy);
            return;
        }
        var dialog = new SaveFileDialog { Title = "Create archive", Filter = "RAGE package (*.rpf)|*.rpf", FileName = "new.rpf", AddExtension = true };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var path = dialog.FileName;
            if (!Path.GetExtension(path).Equals(".rpf", StringComparison.OrdinalIgnoreCase))
                path += ".rpf";
            if (File.Exists(path))
                File.Delete(path);
            Rpf7Editor.Create(path, KeyStore.Current, TocMode).Dispose();
            SetEditMode(true, ask: false);
            var folder = Path.GetDirectoryName(path)!;
            // A new archive in a folder that is already listed shows up there after a refresh.
            if (FindNode(folder) is DiskFolderNode listed)
                listed.Reset();
            OpenPath(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show("Unable to create new archive.\n\n" + e.Message, "Create archive", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Saves an edited file back where it came from (used by the texture editor): loose files are overwritten,
    /// archive files are replaced in place. Returns an error message, or null on success.
    /// </summary>
    public string? SaveFileContent(string parentPath, string name, byte[] data)
    {
        if (!IsEditMode || IsBusy)
            return "Switch to Edit mode to save changes into archives.";
        var parent = FindNode(parentPath);
        if (parent is DiskFolderNode disk)
        {
            File.WriteAllBytes(Path.Combine(disk.FullPath, name), data);
            return null;
        }
        if (parent == null || (!IsArchiveLocation(parent) && !IsLegacyEditLocation(parent)))
            return $"{parentPath} is no longer open.";
        if (IsConsoleArchiveLocation(parent))
            return "Console RPF7 archives are read-only.";
        if (!IsEditAllowed(parent))
            return "Editing this archive is turned off: it is not in the \"mods\" folder (see Options).";
        var top = TopEditableArchive(parent)!;
        string? currentPath = TopEditableArchive(Current) == top ? Current?.DisplayPath : null;
        if (top is LegacyArchiveNode)
            top.CloseDetachedArchives();
        else
            top.Reset();
        string? nameCacheWarning = null;
        try
        {
            if (top is LegacyArchiveNode && LegacyArchives is { } legacy)
            {
                (_, nameCacheWarning) = legacy.Update(parentPath, edit => edit.Replace(name, data));
                return null;
            }
            using var edit = Rpf7EditPath.Open(parentPath, KeyStore.Current, TocMode);
            if (FolderOf(edit).FindChild(name) is not Rpf7FileItem item)
                return $"{name} was not found in the archive.";
            edit.Editor.ReplaceFile(item, data);
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Unable to replace file. " + e.Message;
        }
        finally
        {
            if (currentPath != null)
                ReloadArchive(top, currentPath, null);
            else
                top.Reset();
            if (nameCacheWarning != null)
                StatusMessage = "Archive saved. The learned archive names could not be saved locally. " + nameCacheWarning;
        }
    }

    // ------------------------------------------------------------------ the edit-mode hint

    /// <summary>
    /// With Read-only as the default mode, opening an editable archive in Read-only mode explains how to edit,
    /// at most three times.
    /// </summary>
    void ShowEditModeHelpIfNeeded()
    {
        if (settings.StartInEditMode || IsEditMode || (!IsArchiveLocation(Current) && !IsLegacyEditLocation(Current)) || settings.EditModeHelpCount >= 3)
            return;
        bool doNotShow = Tools.EditModeHelpWindow.Show(Application.Current.MainWindow);
        settings.EditModeHelpCount = doNotShow ? 5 : settings.EditModeHelpCount + 1;
        settings.Save();
    }
}
