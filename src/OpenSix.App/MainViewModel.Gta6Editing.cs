using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App;

/// <summary>
/// Replacing files in GTA VI archives. Only archives in the "mods" folder are changed (copy one there first): the game's
/// own stay as they are, and Darner opens the copies in their place.
/// <para>
/// The in-place writer (<see cref="Rpf9Archive.EditInPlace"/>) is tried first for top-level entries: it keeps the table
/// and the trailer byte-identical, which matters on GTA VI because the game validates the table against the trailer AND
/// uses trailer-derived counts at runtime. When the replacement does not fit the entry's slot or the entry is of a kind
/// the in-place writer can't yet handle (nested, resource, payload-encrypted), the GUI falls back to the general writer
/// (<see cref="Rpf9Archive.Edit"/>), which grows the file and rewrites the table - and the user is told the resulting
/// archive may not load in the shipped game.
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

    bool CanReplaceGta6Entry(Rpf9FileNode node) =>
        IsEditMode && !IsBusy && Mods is { LoadedByRunner: true } mods && Gta6EntryLocation(node) is { } found
        && mods.IsInMods(found.Top.DiskPath!) && node.Owner.IsOpen && !node.Owner.Archive.IsSalvaged;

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

    /// <summary>Writes new contents for an entry of an archive in the "mods" folder, then shows the archive again.</summary>
    async Task WriteGta6Replacement(Rpf9FileNode node, Rpf9Replacement replacement, string? status = null)
    {
        if (Gta6EntryLocation(node) is not { } found)
            return;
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
            // Prefer in-place: for GTA VI the game validates the archive's table + trailer and refuses table edits, so
            // a slot-fitting replacement keeps the archive loadable. Fall through to the general Edit for anything the
            // in-place writer can't do, and warn the user that it rewrites the table.
            bool fellBack = false;
            string? fallbackReason = null;
            await Task.Run(() =>
            {
                try
                {
                    Rpf9Archive.EditInPlace(diskPath, keys, edits);
                }
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
                {
                    fellBack = true;
                    fallbackReason = e.Message;
                    Rpf9Archive.Edit(diskPath, keys, edits);
                }
            });
            if (fellBack)
                AppMessageBox.Show(
                    $"{node.Name} was replaced by rewriting the archive table.\n\n" +
                    $"Why: {fallbackReason}\n\n" +
                    "GTA VI validates each archive's table against its end-of-file trailer. A table rewrite may cause " +
                    "the game to refuse the archive. If the game does not boot with this mod, replace the file with " +
                    "one that matches the original entry's uncompressed size so the slot can be overwritten in place.",
                    "OpenSix - Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            written = true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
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
        var keys = KeyStore.RequireRpf9();
        byte[] replacedData = node.Extract();
        uint kind = node.Entry.Flags;
        string? diffusePath = FindGtavDiffuse(source);
        Gta6PedPartConversion converted;
        IsBusy = true;
        StatusMessage = $"Converting {Path.GetFileName(source)}...";
        try
        {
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
