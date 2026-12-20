using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App;

/// <summary>
/// Replacing files in GTA VI archives. A file of the game's own archives is offered to be edited in a copy in the "mods"
/// folder (recommended: the game's own stay as they are, and larp, with OpenSix's plugin, opens the copies in their place)
/// or in the game's own archive.
/// <para>
/// The in-place writer (<see cref="Rpf9Archive.EditInPlace"/>) is tried first: it keeps the table and the trailer
/// byte-identical. When the new contents don't fit the entry's place, they are appended to the archive and the entry is
/// redirected to them at run time by the plugin (<see cref="Gta6ModsEdits"/>): any size, the table untouched. An entry
/// redirected once stays redirected (a later in-place write would be hidden by the redirect).
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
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

    // Offered for the game's own archives too: replacing there offers to copy the archive to the "mods" folder first (and
    // installs mods support when needed) and change the copy, or to change the game's own archive.
    bool CanReplaceGta6Entry(Rpf9FileNode node) =>
        IsEditMode && !IsBusy && Mods is { LoadedByRunner: true } mods && Gta6EntryLocation(node) is { } found
        && (mods.IsInMods(found.Top.DiskPath!) || mods.IsInGame(found.Top.DiskPath!)) && node.Owner.IsOpen && !node.Owner.Archive.IsSalvaged;

    /// <summary>An entry's contents as last replaced (<see cref="Gta6ModsEdits"/>) when the replacement was redirected; else null.</summary>
    byte[]? Gta6EditedContents(Rpf9FileNode node)
    {
        if (Mods is not { LoadedByRunner: true } mods || !File.Exists(Path.Combine(mods.Root, Gta6ModsEdits.ListName))
            || Gta6EntryLocation(node) is not { Top.DiskPath: { } path } found)
            return null;
        string? data = Gta6ModsEdits.Find(mods.Root, path, found.Location)?.Data;
        return data != null && File.Exists(Path.Combine(mods.Root, data)) ? File.ReadAllBytes(Path.Combine(mods.Root, data)) : null;
    }

    bool IsInGta6Mods(Rpf9FileNode node) =>
        Mods is { LoadedByRunner: true } mods && Gta6EntryLocation(node) is { Top.DiskPath: { } path } && mods.IsInMods(path);

    // The game's own archives the user chose to change directly (asked once per archive while OpenSix runs).
    readonly HashSet<string> gta6DirectArchives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Asks where a change to the game's own files goes (Yes: the "mods" copy, No: the game's file when
    /// <paramref name="direct"/> offers it). With "Don't ask again" ticked the answer is kept (Options, "mods" folder page).
    /// </summary>
    MessageBoxResult AskGta6EditTarget(string text, bool direct)
    {
        var answer = AppMessageBox.Show(text, "OpenSix - Edit in the \"mods\" folder", direct ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel,
            MessageBoxImage.Question, InterfaceLocalization.Text("Ui.Common.DontAskAgain"), out bool keep, new Dictionary<MessageBoxResult, string>
            {
                [MessageBoxResult.Yes] = "Edit a copy in \"mods\"",
                [MessageBoxResult.OK] = "Edit a copy in \"mods\"",
                [MessageBoxResult.No] = "Change the game's file",
            });
        if (keep && direct && answer is MessageBoxResult.Yes or MessageBoxResult.No)
        {
            settings.Gta6EditTarget = answer == MessageBoxResult.Yes ? Gta6EditTarget.ModsCopy : Gta6EditTarget.GameFile;
            settings.Save();
        }
        return answer;
    }

    /// <summary>
    /// For a file of one of the game's own archives: offers to edit its copy in the "mods" folder (recommended: the game's
    /// files stay as they are; the copy is made and mods support installed when needed) or the game's own archive. Gives the
    /// node to change (the copy's, or <paramref name="node"/> itself); null when declined. The game's own archive isn't offered
    /// when the user chose to edit only in the "mods" folder, or when it has a copy there (the game loads that one instead).
    /// An answer kept with "Don't ask again" (<see cref="AppSettings.Gta6EditTarget"/>) is used without asking.
    /// </summary>
    async Task<Rpf9FileNode?> Gta6ModsTwin(Rpf9FileNode node, string action)
    {
        if (Mods is not { LoadedByRunner: true } mods || node.Parent is not { } folder)
            return null;
        bool install = !mods.IsPluginInstalled;
        var top = Gta6EntryLocation(node)?.Top;
        string archive = top?.Name ?? "its archive";
        bool hasCopy = top?.DiskPath is { } disk && mods.HasTwin(disk);
        bool direct = !EditOnlyInMods && !hasCopy;
        if (direct && (settings.Gta6EditTarget == Gta6EditTarget.GameFile || top?.DiskPath is { } chosen && gta6DirectArchives.Contains(chosen)))
            return node;
        // Big archives (audio.rpf is about 27 GB) are copied whole: say how much.
        long size = !hasCopy && top?.DiskPath is { } source && File.Exists(source) ? new FileInfo(source).Length : 0;
        string sizeNote = size >= 1L << 30 ? $" ({size / (double)(1L << 30):N1} GB, which takes a while)" : "";
        string copy = (hasCopy ? $"Edit a copy: change {archive}'s copy in the \"mods\" folder" : $"Edit a copy: copy {archive}{sizeNote} to the \"mods\" folder and change the copy") +
            " (recommended: the game's own files stay as they are, and the game loads the copy" +
            (install ? " once OpenSix's mods support, a plugin beside larp.exe, is installed" : "") + ").";
        if (!direct || settings.Gta6EditTarget != Gta6EditTarget.ModsCopy)
        {
            var answer = AskGta6EditTarget(
                $"{node.Name} is in {archive}, one of GTA VI's own archives. Where should OpenSix make the change ({action})?\n\n{copy}" +
                (direct ? $"\n\nChange the game's file: change {archive} itself." : ""), direct);
            if (direct && answer == MessageBoxResult.No)
            {
                if (top?.DiskPath is { } own)
                    gta6DirectArchives.Add(own);
                return node;
            }
            if (answer is not (MessageBoxResult.Yes or MessageBoxResult.OK))
                return null;
        }
        if (size > 0 && Path.GetPathRoot(mods.Root) is { } drive && new DriveInfo(drive).AvailableFreeSpace < size + (256L << 20))
        {
            AppMessageBox.Show($"{archive} is {size / (double)(1L << 30):N1} GB and the drive of the \"mods\" folder ({drive}) doesn't have room " +
                "for a copy of it.", "OpenSix - Edit in the \"mods\" folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (install && !await InstallGta6ModsSupport())
            return null;
        if (!await OpenModsTwin(folder, node.Name))
            return null;
        return Current?.Children.OfType<Rpf9FileNode>().FirstOrDefault(c => string.Equals(c.Name, node.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The <c>packs.rpf</c> copy in the "mods" folder a GTA VI node lies in, if it does: a ped body opened from it wears the
    /// parts as modded there.
    /// </summary>
    string? Gta6ModsPacks(BrowserNode node) =>
        node is Rpf9FileNode file && Mods is { LoadedByRunner: true } mods && Gta6EntryLocation(file) is { Top.DiskPath: { } path }
        && mods.IsInMods(path) && Path.GetFileName(path).Equals("packs.rpf", StringComparison.OrdinalIgnoreCase) ? path : null;

    async Task ReplaceGta6Entry(Rpf9FileNode node)
    {
        if (!CanReplaceGta6Entry(node) || Gta6EntryLocation(node) is null)
            return;
        if (!IsInGta6Mods(node))
        {
            if (await Gta6ModsTwin(node, "replaces the file") is not { } twin)
                return;
            node = twin;
        }
        string ext = Path.GetExtension(node.Name);
        var dialog = new OpenFileDialog
        {
            Title = $"Replace {node.Name}",
            Filter = ext.Length > 0 ? $"{ext.TrimStart('.').ToUpperInvariant()} files (*{ext})|*{ext}|All files (*.*)|*.*" : "All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        string source = dialog.FileName;
        var entry = node.Entry;
        // A resource's page flags give the size of its sections; a file exported from OpenSix keeps them when its size does.
        if (entry.ResourceFlags is ulong flags)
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

    /// <summary>
    /// Writes new contents for an entry of a GTA VI archive (a copy in the "mods" folder, or the game's own when the user
    /// chose it), then shows the archive again.
    /// </summary>
    async Task<bool> WriteGta6Replacement(Rpf9FileNode node, Rpf9Replacement replacement, string? status = null)
    {
        if (Gta6EntryLocation(node) is not { } found)
            return false;
        var (top, location) = found;
        string path = Current?.DisplayPath ?? node.Parent!.DisplayPath;
        string diskPath = top.DiskPath!;
        var keys = KeyStore.RequireRpf9();
        var edits = new[] { new Rpf9EntryEdit(location, replacement) };
        top.Reset(); // release the read-only views while the file changes
        IsBusy = true;
        bool written = false;
        try
        {
            // In place when the new contents fit the entry's place (the table stays as the game signed it); otherwise
            // appended and redirected at run time, of any size, which needs OpenSix's plugin.
            var mods = Mods!;
            string modsRoot = mods.Root;
            string? note = null;
            bool inPlace = await Task.Run(() =>
            {
                if (Gta6ModsEdits.Find(modsRoot, diskPath, location) != null)
                    return false;
                try
                {
                    Rpf9Archive.EditInPlace(diskPath, keys, edits);
                    return true;
                }
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
                {
                    return false;
                }
            });
            if (!inPlace)
            {
                if (!mods.IsPluginInstalled && AppMessageBox.Show(
                        $"The new {node.Name} doesn't fit the old one's place in {top.Name}. OpenSix adds it to the end of the archive, and the " +
                        "game is pointed at it when it runs by OpenSix's mods support (a plugin beside larp.exe).\n\nInstall mods support and continue?",
                        "OpenSix - Replace", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return false;
                if (!await InstallGta6ModsSupport())
                    return false;
                await Task.Run(() =>
                    (_, note) = Gta6ModsEdits.Replace(modsRoot, diskPath, location, replacement.ReadAll(), keys, replacement.ResourceFlags, replacement.ResourceKind));
                StatusMessage = $"{node.Name} replaced: the game reads the new contents from the end of {top.Name} (OpenSix's plugin points it there).";
            }
            if (note != null)
                AppMessageBox.Show(note, "OpenSix - Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            written = true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            AppMessageBox.Show($"Unable to replace file.\n\n{e.Message}", "OpenSix - Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ReloadArchive(top, path, [node.Name]);
        }
        if (written && status != null)
            StatusMessage = status;
        return written;
    }

    /// <summary>A GTA VI ped part (<c>.zdd</c>) in an archive in the "mods" folder, which a GTA V ped part can take the place of.</summary>
    bool CanReplaceGta6PartWithGtavModel(Rpf9FileNode node) =>
        node.Entry is { IsResource: true, Flags: Gta6DrawableFile.DictionaryKind } && Game is { Kind: GameKind.GtaVi } && CanReplaceGta6Entry(node);

    /// <summary>
    /// Replaces a GTA VI ped part with a GTA V one (a <c>.ydd</c> component): the part is converted with the one it
    /// replaces as the template (see <see cref="Gta6PedPartConverter"/>), moved onto the GTA VI body of its sex, and wears
    /// the replaced part's textures.
    /// </summary>
    async Task ReplaceGta6PartWithGtavModel(Rpf9FileNode node)
    {
        if (!CanReplaceGta6PartWithGtavModel(node) || Game is not { Kind: GameKind.GtaVi } game || node.Entry.ResourceFlags is not ulong flags)
            return;
        if (!IsInGta6Mods(node))
        {
            if (await Gta6ModsTwin(node, "replaces the part") is not { } twin)
                return;
            node = twin;
        }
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
                // Fitted to the entry's own slot (the same page flags, small enough once compressed), the part is written
                // in place and the archive's tables stay as they are, which the game needs. Only a part that can't be made
                // to fit is converted as it comes, and written by rewriting the table (with a warning).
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
        await WriteGta6Replacement(node, Rpf9Replacement.FromResource(converted.Data, converted.ResourceFlags, converted.Kind),
            $"{node.Name} replaced with {Path.GetFileName(source)}: {converted.Notes[0]} {reductions}".TrimEnd());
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
