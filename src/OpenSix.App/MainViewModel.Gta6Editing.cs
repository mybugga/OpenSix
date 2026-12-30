using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Mods;
using Microsoft.Win32;

namespace OpenSix.App;

/// <summary>
/// Replacing files in GTA VI archives, and taking that back. The game's archives stay as they are: the new version is kept
/// in the "mods" folder, and OpenSix's mod loader gives it to the game in the file's place (<see cref="Gta6ModsEdits"/>).
/// Archives are shown as the game loads them (<see cref="Gta6ModsArchive.Open"/>), changed files with their new contents.
/// <para>
/// An archive with a Legacy copy in the "mods" folder is changed there, as the game loads that. The options can have a change
/// written into the game's own archive (<see cref="Rpf9Archive.EditInPlace"/>, which keeps the table and the trailer
/// byte-identical), as long as the new version fits in the old one's place.
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
    public ICommand RestoreOriginalCommand { get; private set; } = null!;
    public ICommand ChangedFilesCommand { get; private set; } = null!;

    // The lists of what mods and the user change, when the open archives were read.
    DateTime gta6ChangesSeen;

    /// <summary>The archive file on disk an RPF9 node is in, and the entry indexes leading from it to the node's entry.</summary>
    static (Rpf9ArchiveNode Top, List<int> Location)? Gta6EntryLocation(Rpf9FileNode node)
    {
        var location = new List<int> { node.Entry.Index };
        var archive = node.Owner;
        while (archive.EntryIndex is int index)
        {
            location.Insert(0, index);
            if (archive.Ancestors().OfType<Rpf9ArchiveNode>().FirstOrDefault() is not { } parent)
                return null;
            archive = parent;
        }
        return archive.DiskPath == null ? null : (archive, location);
    }

    bool CanReplaceGta6Entry(Rpf9FileNode node) =>
        IsEditMode && !IsBusy && !node.IsOriginal && Mods is { LoadedByRunner: true } mods && Gta6EntryLocation(node) is { Top.DiskPath: { } archive }
        && mods.IsInGame(archive) && node.Owner.IsOpen && !node.Owner.Archive.IsSalvaged;

    static bool IsGta6ChangeError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
        or UnauthorizedAccessException or ArgumentException or OverflowException or JsonException;

    DateTime Gta6ChangesTime() => Gta6ListsTime(Rpf9Manifest.Folder, Gta6LooseFile.ListFile, Gta6ModsPaths.TextureEdits);

    DateTime Gta6TexturesTime() => Gta6ListsTime(Gta6LooseFile.ListFile, Gta6ModsPaths.TextureEdits);

    // When the latest of these was written; of a folder, when one in it was.
    DateTime Gta6ListsTime(params string[] lists) =>
        Mods is { LoadedByRunner: true } mods ? lists.Max(list => File.GetLastWriteTimeUtc(Path.Combine(mods.Root, list))) : default;

    /// <summary>Shows what is open anew when something else (a tool window, the command line) changed what the game loads since then.</summary>
    internal void RefreshGta6Changes()
    {
        if (IsBusy || Gta6ChangesTime() == gta6ChangesSeen)
            return;
        if (Roots.SelectMany(root => root.OpenArchiveBranches()).Any(archive => archive is Rpf9ArchiveNode)
            || Current?.Children.Any(child => child is DiskFileNode && DiskFileNode.IsGta6TextureDatabase(child.Name)) == true)
        {
            RefreshAfterExternalChange();
            return;
        }
        SeeGta6Changes();
        UpdateNotifications();
    }

    void SeeGta6Changes()
    {
        gta6ChangesSeen = Gta6ChangesTime();
        gta6Update = ReadGta6UpdateState(Mods);
    }

    /// <summary>
    /// The file to change, by where it is shown; when the game loads a Legacy copy of its archive, that is shown and its file
    /// given. Null when it can't be changed now: it is no longer open, or the mod loader it takes was not to be installed.
    /// </summary>
    async Task<Rpf9FileNode?> Gta6FileToChange(string path)
    {
        RefreshGta6Changes();
        if (FindNode(path) is not Rpf9FileNode node)
        {
            AppMessageBox.Show(InterfaceLocalization.Text("Ui.Edit.NotOpen", Path.GetFileName(path)), "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        if (Mods is not { LoadedByRunner: true } mods || Gta6EntryLocation(node) is not { Top.DiskPath: { } archive })
            return null;
        if (!mods.IsInMods(archive) && mods.HasTwin(archive))
        {
            if (!await OpenModsTwin(node.Parent!, node.Name) ||
                Current?.Children.OfType<Rpf9FileNode>().FirstOrDefault(c => string.Equals(c.Name, node.Name, StringComparison.OrdinalIgnoreCase)) is not { } twin)
                return null;
            (node, archive) = (twin, mods.TwinOf(archive)!);
        }
        return ChangesGta6GameFile(node, archive) || await ReadyGta6Loader(Gta6ModsArchive.NameOf(mods.GameRoot, archive)) ? node : null;
    }

    // As the options can have it: not for a file that the game reads from the mods folder already.
    bool ChangesGta6GameFile(Rpf9FileNode node, string archive) =>
        settings.Gta6EditTarget == Gta6EditTarget.GameFile && !EditOnlyInMods && !Mods!.IsInMods(archive) && node.Entry.ChangedBy == null;

    /// <summary>The <c>packs.rpf</c> a GTA VI node lies in, if it does: a ped body opened from it wears the parts as they are there.</summary>
    static string? Gta6PacksOf(BrowserNode node) =>
        node is Rpf9FileNode file && Gta6EntryLocation(file) is { Top.DiskPath: { } path }
        && Path.GetFileName(path).Equals("packs.rpf", StringComparison.OrdinalIgnoreCase) ? path : null;

    async Task ReplaceGta6Entry(Rpf9FileNode shown)
    {
        if (!CanReplaceGta6Entry(shown) || await Gta6FileToChange(shown.DisplayPath) is not { } node)
            return;
        string ext = Path.GetExtension(node.Name);
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {node.Name}",
            Filter = ext.Length > 0 ? $"{ext.TrimStart('.').ToUpperInvariant()} files (*{ext})|*{ext}|All files (*.*)|*.*" : "All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        string source = dialog.FileName;
        // A resource's page flags give the size of its sections; a file exported from OpenSix keeps them when its size does.
        if (node.Entry.ResourceFlags is ulong flags)
        {
            long size = (long)(flags & 0xFFFFFFF0) + (long)((flags >> 32) & 0xFFFFFFF0);
            long length = new FileInfo(source).Length;
            if (length != size)
            {
                AppMessageBox.Show($"{Path.GetFileName(source)} is {length:N0} bytes, but {node.Name} is a resource of {size:N0} bytes.\n\n" +
                    "A resource can be replaced by one with the same section sizes, such as a copy exported from OpenSix and edited in place.",
                    "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        await WriteGta6Replacement(node, Rpf9Replacement.FromFile(source));
    }

    /// <summary>Saves new contents for a file of a GTA VI archive (<see cref="Gta6FileToChange"/>), then shows the archive again.</summary>
    /// <param name="part">What was changed in it, when it isn't new as a whole: a texture, a sound.</param>
    async Task<bool> WriteGta6Replacement(Rpf9FileNode node, Rpf9Replacement replacement, string? part = null)
    {
        if (Mods is not { LoadedByRunner: true } mods || Gta6EntryLocation(node) is not { Top: { DiskPath: { } archive } top, Location: var location })
            return false;
        string shown = Current?.DisplayPath ?? node.Parent!.DisplayPath, name = node.Name, what = part == null ? name : $"{part} ({name})";
        string relative = Gta6ModsArchive.NameOf(mods.GameRoot, archive);
        string? changedBy = node.Entry.ChangedBy;
        bool inGameFile = ChangesGta6GameFile(node, archive), written = false;
        var keys = KeyStore.RequireRpf9();
        top.Reset(); // release the read-only views while the file changes
        IsBusy = true;
        try
        {
            inGameFile = inGameFile && await Task.Run(() => WroteInPlace(archive, keys, new Rpf9EntryEdit(location, replacement)));
            if (!inGameFile && !await ReadyGta6Loader(relative))
                return false;
            if (!inGameFile)
                await Task.Run(() => Gta6ModsEdits.Replace(mods.Root, Gta6ModsArchive.Ready(mods.GameRoot, mods.Root, relative, keys), location,
                    replacement.ReadAll(), keys, replacement.ResourceFlags, replacement.ResourceKind));
            written = true;
        }
        catch (Exception e) when (IsGta6ChangeError(e))
        {
            AppMessageBox.Show($"Unable to replace file.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            gta6ChangesSeen = Gta6ChangesTime();
            ReloadArchive(top, shown, [name]);
        }
        if (!written)
            return false;
        StatusMessage = inGameFile ? InterfaceLocalization.Text("Ui.Edit.ReplacedInGame", what, top.Name) : InterfaceLocalization.Text("Ui.Edit.Replaced", what);
        if (changedBy != null && !Gta6ModsEdits.IsUsers(changedBy))
            AppMessageBox.Show(InterfaceLocalization.Text(part == null ? "Ui.Edit.OverMod" : "Ui.Edit.FromMod", name, Gta6OwnerText(mods, changedBy)), "OpenSix",
                MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    static bool WroteInPlace(string archive, Rpf9Keys keys, Rpf9EntryEdit edit)
    {
        try
        {
            Rpf9Archive.EditInPlace(archive, keys, [edit]);
            return true;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>What to call the mod that changed a file.</summary>
    static string Gta6OwnerText(ModsFolder mods, string owner) =>
        Gta6ModsOwners.PackageName(mods.Root, owner) ?? InterfaceLocalization.Text("Ui.Edit.InstalledMods");

    // ------------------------------------------------------------------ taking changes back

    bool CanRestoreOriginal(IReadOnlyList<BrowserNode> selected) => IsEditMode && !IsBusy && Mods is { LoadedByRunner: true } && selected.Count > 0
        && selected.All(node => node is DiskFileNode { IsChangedByUser: true } || (node is Rpf9FileNode file && Gta6ModsEdits.IsUsers(file.Entry.ChangedBy)));

    async Task RestoreOriginals(IReadOnlyList<BrowserNode> selected)
    {
        if (Mods is not { LoadedByRunner: true } mods || !ConfirmRestore(null, [.. selected.Select(node => node.Name)]))
            return;
        var edits = selected.OfType<Rpf9FileNode>().Select(Gta6EntryLocation).OfType<(Rpf9ArchiveNode Top, List<int> Location)>()
            .SelectMany(found => Gta6ModsEdits.Users(mods.Root, found.Top.DiskPath!, found.Location)).ToList();
        var databases = selected.OfType<DiskFileNode>().Select(node => Gta6ModsArchive.NameOf(mods.GameRoot, node.Info.FullName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var textures = Gta6TextureEdits.Users(mods.Root).Where(edit => databases.Contains(edit.Database)).ToList();
        string path = selected[0].DisplayPath;
        var names = selected.Select(node => node.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!await RestoreGta6Files(null, edits, textures))
            return;
        var restored = Current?.Children.Where(node => names.Contains(node.Name)).ToList() ?? [];
        if (restored.Count > 0)
            SelectionRequested?.Invoke(restored);
        StatusMessage = selected.Count > 1 ? InterfaceLocalization.Text("Ui.Edit.RestoredMany", selected.Count)
            : FindNode(path) switch
            {
                Rpf9FileNode { Entry.ChangedBy: { } owner } => InterfaceLocalization.Text("Ui.Edit.RestoredToMod", selected[0].Name, Gta6OwnerText(mods, owner)),
                DiskFileNode { IsChangedByUser: false } => InterfaceLocalization.Text("Ui.Edit.RestoredToMod", selected[0].Name, InterfaceLocalization.Text("Ui.Edit.InstalledMods")),
                _ => InterfaceLocalization.Text("Ui.Edit.Restored", selected[0].Name),
            };
    }

    /// <summary>Asks before the user's versions of files are deleted, unless deleting isn't to be asked about.</summary>
    internal bool ConfirmRestore(Window? owner, IReadOnlyList<string> names) => !settings.DisplayDeleteConfirmationDialog || AppMessageBox.Show(owner,
        names.Count == 1 ? InterfaceLocalization.Text("Ui.Edit.ConfirmRestore", names[0]) : InterfaceLocalization.Text("Ui.Edit.ConfirmRestoreMany", names.Count),
        InterfaceLocalization.Text("Ui.Browser.RestoreOriginal"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>Takes changes of files and textures back and lists the archives again; false when that failed, which was said.</summary>
    internal async Task<bool> RestoreGta6Files(Window? owner, IReadOnlyList<Gta6ModsEdit> edits, IReadOnlyList<Gta6TextureEdit> textures)
    {
        if (Mods is not { LoadedByRunner: true } mods || IsBusy)
            return false;
        IsBusy = true;
        try
        {
            ReleaseAllArchives();
            var log = await Task.Run(() =>
            {
                if (edits.Count > 0)
                    Gta6ModsEdits.Remove(mods.Root, edits);
                return Gta6TextureEdits.Remove(mods.GameRoot, mods.Root, textures);
            });
            if (log.Count > 0)
                AppMessageBox.Show(owner, string.Join("\n\n", log), "OpenSix", MessageBoxButton.OK, MessageBoxImage.Warning);
            return true;
        }
        catch (Exception e) when (IsGta6ChangeError(e))
        {
            AppMessageBox.Show(owner, e.Message, "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            IsBusy = false;
            RefreshAfterExternalChange();
        }
    }

    /// <summary>Tools > Changed GTA VI files (one window).</summary>
    void ShowChangedGta6Files()
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return;
        var window = Application.Current.Windows.OfType<Tools.ChangedFilesWindow>().FirstOrDefault(open => open.IsFor(mods));
        if (window == null)
        {
            window = new Tools.ChangedFilesWindow(this, mods) { Owner = Application.Current.MainWindow };
            window.Show();
        }
        window.Activate();
    }

    /// <summary>Shows a changed file in the file list; false when it isn't there.</summary>
    internal bool RevealGta6File(Gta6ModsEdit edit)
    {
        if (Mods is not { LoadedByRunner: true } mods)
            return false;
        string archive = Gta6ModsEdits.ArchiveOf(edit.Archive), copy = Path.Combine(mods.Root, archive);
        string path = File.Exists(copy) ? copy : Path.Combine(mods.GameRoot, archive);
        foreach (int index in edit.Location)
        {
            // (Listing an archive gives its entries the names that are shown.)
            if (FindNode(path) is not Rpf9ArchiveNode { Children.Count: > 0 } node || index >= node.Archive.Entries.Count)
                return false;
            path = Path.Combine(path, node.Archive.Entries[index].Path.Replace('/', '\\'));
        }
        return Reveal(path, open: false);
    }

    /// <summary>Shows the texture database that a changed texture is in; false when it isn't there.</summary>
    internal bool RevealGta6Textures(Gta6TextureEdit edit) => Mods is { LoadedByRunner: true } mods
        && Reveal(Path.Combine(File.Exists(Path.Combine(mods.Root, edit.Database)) ? mods.Root : mods.GameRoot, edit.Database), open: false);

    /// <summary>A GTA VI ped part (<c>.zdd</c>), which a GTA V ped part can take the place of.</summary>
    bool CanReplaceGta6PartWithGtavModel(Rpf9FileNode node) =>
        node.Entry is { IsResource: true, Flags: Gta6DrawableFile.DictionaryKind } && Game is { Kind: GameKind.GtaVi } && CanReplaceGta6Entry(node);

    /// <summary>
    /// Replaces a GTA VI ped part with a GTA V one (a <c>.ydd</c> component): the part is converted with the one it
    /// replaces as the template (see <see cref="Gta6PedPartConverter"/>), moved onto the GTA VI body of its sex, and wears
    /// the replaced part's textures.
    /// </summary>
    async Task ReplaceGta6PartWithGtavModel(Rpf9FileNode shown)
    {
        if (!CanReplaceGta6PartWithGtavModel(shown) || Game is not { Kind: GameKind.GtaVi } game || await Gta6FileToChange(shown.DisplayPath) is not { } node
            || node.Entry.ResourceFlags is not ulong flags)
            return;
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {node.Name} with a GTA V model",
            Filter = "GTA V drawable dictionaries (*.ydd)|*.ydd|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        string source = dialog.FileName;
        Drawable drawable;
        Skeleton? skeleton;
        try
        {
            drawable = Drawable.LoadAll(File.ReadAllBytes(source), Path.GetFileName(source))
                .FirstOrDefault(found => found.Lods.Any(lod => lod.Count > 0))
                ?? throw new InvalidDataException($"{Path.GetFileName(source)} has no model.");
            skeleton = drawable.Skeleton is { Bones.Count: > 0 } own ? own : FindGtavPedSkeleton(source);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            AppMessageBox.Show($"Unable to read {Path.GetFileName(source)}.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (skeleton == null)
        {
            // A ped's components carry no skeleton of their own; the ped's fragment (.yft) has it.
            var skeletonDialog = new OpenFileDialog
            {
                Title = $"Choose the ped (.yft) {Path.GetFileName(source)} belongs to",
                Filter = "GTA V fragments (*.yft)|*.yft|All files (*.*)|*.*",
                InitialDirectory = Path.GetDirectoryName(source),
            };
            if (skeletonDialog.ShowDialog() != true)
                return;
            try
            {
                skeleton = Drawable.LoadAll(File.ReadAllBytes(skeletonDialog.FileName), Path.GetFileName(skeletonDialog.FileName))
                    .Select(found => found.Skeleton).FirstOrDefault(found => found is { Bones.Count: > 0 });
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                AppMessageBox.Show($"Unable to read {Path.GetFileName(skeletonDialog.FileName)}.\n\n{e.Message}", "OpenSix - Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (skeleton == null)
            {
                AppMessageBox.Show($"{Path.GetFileName(skeletonDialog.FileName)} has no skeleton.", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }

        // Women's parts are named _f…1_, men's _m…1_.
        bool female = Path.GetFileNameWithoutExtension(node.Name).Split('_').Any(token => token is ['f', _, '1']);
        string body = female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody;
        uint kind = node.Entry.Flags;
        Gta6PedPartConversion converted;
        IsBusy = true;
        StatusMessage = $"Converting {Path.GetFileName(source)}...";
        try
        {
            var keys = KeyStore.RequireRpf9();
            byte[] replacedData = node.Extract();
            string? diffusePath = FindGtavDiffuse(source);
            var archive = node.Owner.Archive;
            var entry = node.Entry;
            converted = await Task.Run(() =>
            {
                var skin = Gta6PedAssembly.LoadBodySkin(game.Folder, keys, female);
                var skeletonOfBody = Gta6PedAssembly.LoadBodySkeleton(game.Folder, keys, body);
                var (templateData, templateFlags, templateKind) = (replacedData, flags, kind);
                var options = new Gta6PedPartOptions { BodySurfaces = skin };
                // With the part's own colour texture beside it, the part takes a legacy ped's shader (which samples a
                // diffuse texture; GTA VI's garments don't) and embeds the texture; it keeps the replaced part's name.
                if (diffusePath != null && TextureDictionary.Load(File.ReadAllBytes(diffusePath)).Textures.FirstOrDefault() is { } diffuse)
                {
                    var replaced = Gta6DrawableFile.Load(replacedData, flags, kind).Drawables[0];
                    string variant = node.Name.Contains("+hi", StringComparison.OrdinalIgnoreCase) ? "+hi"
                        : node.Name.Contains("+lo", StringComparison.OrdinalIgnoreCase) ? "+lo" : "";
                    string donor = Gta6PedAssembly.LegacyPedPart(female);
                    (templateData, templateFlags, templateKind) = Gta6PedAssembly.ExtractPart(game.Folder, keys, donor + variant)
                        ?? Gta6PedAssembly.ExtractPart(game.Folder, keys, donor)
                        ?? throw new InvalidDataException($"The legacy ped part {donor} was not found.");
                    options = new Gta6PedPartOptions
                    {
                        BodySurfaces = skin,
                        Replaced = replaced,
                        Name = replaced.Name,
                        Diffuse = diffuse with { Name = $"{replaced.Name}_{diffuse.Name}" },
                    };
                }
                // Fitted to the entry's own slot (the same page flags, small enough once compressed), the part takes the game
                // no more memory than the one it replaces, and can be written in its place. Only a part that can't be made to
                // fit is converted as it comes.
                try
                {
                    return Gta6PedPartConverter.ConvertToFit(templateData, templateFlags, templateKind, drawable, skeleton, skeletonOfBody, options,
                        flags, archive.ResourceStreams(entry));
                }
                catch (Exception e) when (e is Gta6PartDoesNotFitException or NotSupportedException)
                {
                    return Gta6PedPartConverter.Convert(templateData, templateFlags, templateKind, drawable, skeleton, skeletonOfBody, options);
                }
            });
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            StatusMessage = "";
            AppMessageBox.Show($"Unable to convert {Path.GetFileName(source)}.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            IsBusy = false;
        }
        // What had to give to fit the slot (simplified mesh, smaller texture) is part of the status.
        string reductions = string.Join(" ", converted.Notes.Where(note => note.Contains("simplified", StringComparison.Ordinal) ||
            note.StartsWith("Texture reduced", StringComparison.Ordinal) || note.StartsWith("Fits the slot", StringComparison.Ordinal)));
        if (await WriteGta6Replacement(node, Rpf9Replacement.FromResource(converted.Data, converted.ResourceFlags, converted.Kind)))
            StatusMessage += $" {Path.GetFileName(source)}: {converted.Notes[0]} {reductions}".TrimEnd();
    }

    /// <summary>
    /// The colour texture of a GTA V ped component: beside <c>uppr_000_u.ydd</c>, the dictionary <c>uppr_diff_000_a_*.ytd</c>
    /// (its first texture variant). Null when there is none.
    /// </summary>
    static string? FindGtavDiffuse(string component)
    {
        var parts = Path.GetFileNameWithoutExtension(component).Split('_');
        if (parts.Length < 2 || Path.GetDirectoryName(component) is not { } folder || !Directory.Exists(folder))
            return null;
        return Directory.GetFiles(folder, $"{parts[0]}_diff_{parts[1]}_a_*.ytd").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>
    /// The skeleton of the GTA V ped a component belongs to: a <c>.yft</c> beside the component or one folder up (add-on
    /// peds keep their components in a folder named after the ped). Null when there is none, or more than one.
    /// </summary>
    static Skeleton? FindGtavPedSkeleton(string component)
    {
        string? folder = Path.GetDirectoryName(component);
        foreach (string? directory in (string?[])[folder, Path.GetDirectoryName(folder)])
        {
            if (directory == null || !Directory.Exists(directory))
                continue;
            var candidates = Directory.GetFiles(directory, "*.yft");
            if (folder != null && candidates.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file)
                    .Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase)) is { } named)
                candidates = [named];
            if (candidates.Length != 1)
                continue;
            return Drawable.LoadAll(File.ReadAllBytes(candidates[0]), Path.GetFileName(candidates[0]))
                .Select(found => found.Skeleton).FirstOrDefault(found => found is { Bones.Count: > 0 });
        }
        return null;
    }
}
