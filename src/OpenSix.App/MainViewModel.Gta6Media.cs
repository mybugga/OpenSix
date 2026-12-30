using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Media;

namespace OpenSix.App;

public partial class MainViewModel
{
    /// <summary>
    /// Plays a GTA VI Bink 2 video with the game's own Bink library (Bink2Scarlett.dll in the selected game folder). An
    /// entry of an archive is copied to a temporary file first, as the library reads files by path.
    /// </summary>
    bool TryOpenGta6Video(BrowserNode node)
    {
        if (Game is not { Kind: GameKind.GtaVi } game || !node.Name.EndsWith(".bk2", StringComparison.OrdinalIgnoreCase) ||
            node is not (ArchiveContentNode or DiskFileNode))
            return false;
        if (Bink2Video.FindLibrary(game.Folder) is not { } library)
        {
            StatusMessage = $"Can't play {node.Name}: {Bink2Video.LibraryName} is not in the game folder.";
            return true;
        }
        string? temporary = null;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            string file;
            if (node is DiskFileNode disk)
                file = disk.Info.FullName;
            else
            {
                temporary = file = Path.Combine(Path.GetTempPath(), $"opensix-video-{Guid.NewGuid():N}.bk2");
                using var source = ((ArchiveContentNode)node).OpenFile();
                using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
                source.CopyTo(target);
            }
            var video = Bink2Video.Open(library, file);
            new VideoPlayerWindow(node.Name, video, temporary) { Owner = Application.Current.MainWindow }.ShowViewer();
            temporary = null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            StatusMessage = $"Can't play {node.Name}. {error.Message}";
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
            if (temporary != null)
                File.Delete(temporary);
        }
        return true;
    }

    /// <summary>Shows a GTA VI texture dictionary (a type 5 resource) in the texture viewer, read-only.</summary>
    bool TryOpenGta6TextureDictionary(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6TextureDictionary.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        try
        {
            var textures = Gta6TextureDictionary.Load(file.Extract(), flags);
            new TextureViewerWindow(node.Name, textures.Dictionary, null, settings, readOnlyGame: "Grand Theft Auto VI", issues: textures.Issues, replaceInGame: Gta6TextureReplace(file, root: 0),
                original: file.Original is { Entry.ResourceFlags: ulong own } original ? Gta6TextureDictionary.Load(original.Extract(), own).Dictionary : null)
                { Owner = Application.Current.MainWindow }.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    Gta6TextureDatabase? gta6TextureDatabase;
    DateTime gta6TexturesSeen;

    /// <summary>
    /// The selected GTA VI install's texture database (data/ttdb) as the game loads it, indexed on first use and again after a
    /// change; null for other games.
    /// </summary>
    Gta6TextureDatabase? Gta6Textures()
    {
        if (Game is not { Kind: GameKind.GtaVi } game)
            return null;
        if (gta6TextureDatabase?.GameFolder != game.Folder || gta6TexturesSeen != Gta6TexturesTime())
            (gta6TextureDatabase, gta6TexturesSeen) = (new Gta6TextureDatabase(game.Folder, withMods: true), Gta6TexturesTime());
        return gta6TextureDatabase;
    }

    Task<Gta6PedMaterials?>? gta6PedColours;
    string? gta6PedColoursFolder;

    /// <summary>
    /// The selected GTA VI install's ped colours (character kits, garment presets and texture sets), read in the background
    /// once per game; null for other games or when they can't be read.
    /// </summary>
    Task<Gta6PedMaterials?> Gta6PedColoursAsync()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys || !Directory.Exists(game.Folder))
            return Task.FromResult<Gta6PedMaterials?>(null);
        if (gta6PedColours == null || gta6PedColoursFolder != game.Folder)
        {
            gta6PedColoursFolder = game.Folder;
            gta6PedColours = Task.Run<Gta6PedMaterials?>(() =>
            {
                try
                {
                    return Gta6PedMaterials.Load(game.Folder, keys);
                }
                catch (Exception error) when (IsAnimationLoadError(error))
                {
                    System.Diagnostics.Trace.WriteLine($"The ped colours could not be read. {error.Message}");
                    return null;
                }
            });
        }
        return gta6PedColours;
    }

    /// <summary>
    /// The base colours of ped parts shown on their own (parts are skinned to a body by bone id): their shaders sample no
    /// diffuse texture, so the database's first texture would be a mask. Parts without a colour stay untextured.
    /// </summary>
    static TextureDictionary ReadGta6PedPartColours(Gta6DrawableFile file, Gta6TextureDatabase database, Gta6PedMaterials? colours) =>
        colours?.Apply(file.Drawables, file.Models, database, ModelViewerWindow.Gta6DatabaseTextureSize) ?? new TextureDictionary();

    /// <summary>
    /// Shows a GTA VI drawable, fragment or drawable dictionary (a type 2, 3 or 4 resource) in the model viewer, read-only,
    /// with the textures the drawables embed and the diffuse textures the install's texture database (data/ttdb) holds,
    /// which are read in the background first. Ped parts are shown in the base colours their kits give them instead.
    /// </summary>
    bool TryOpenGta6Drawable(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } file ||
            !Gta6DrawableFile.IsDrawableKind(entry.Flags))
            return false;
        Gta6DrawableFile drawables;
        try
        {
            drawables = Gta6DrawableFile.Load(file.Extract(), flags, entry.Flags);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            OverflowException)
        {
            ReportOpenFailure(node.Name, error);
            return true;
        }
        if (drawables.Drawables.Count == 0)
            StatusMessage = $"{node.Name} has no drawables OpenSix can show. {string.Join(" ", drawables.Issues.Take(1))}";
        else
            ShowGta6Drawable(node, drawables, Gta6Textures(), AttachGta6VertexStreams(node, drawables));
        return true;
    }

    /// <param name="status">The status bar message once the model is shown.</param>
    async void ShowGta6Drawable(BrowserNode node, Gta6DrawableFile drawables, Gta6TextureDatabase? database, string status = "")
    {
        string name = node.Name;
        TextureDictionary? textures = null;
        // Ped parts are skinned to a body by bone id; heads name no textures at all, their kits do.
        bool pedParts = drawables.Drawables.Any(drawable => drawable.SkinBoneIds.Count > 0);
        if (database != null && (pedParts || drawables.Drawables.Any(drawable => drawable.DatabaseTextures.Count > 0)))
        {
            var cursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.AppStarting;
            StatusMessage = $"Reading the textures of {name}...";
            var colours = pedParts ? Gta6PedColoursAsync() : null;
            try
            {
                textures = await Task.Run(async () => pedParts
                    ? ReadGta6PedPartColours(drawables, database, await colours!)
                    : ModelViewerWindow.ReadGta6DatabaseTextures(drawables, database));
                StatusMessage = status;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                StatusMessage = $"Can't read the textures of {name}. {error.Message}";
            }
            finally
            {
                Mouse.OverrideCursor = cursor;
            }
        }
        else if (status.Length > 0)
            StatusMessage = status;
        CreateGta6ModelViewer(node, drawables, textures).ShowViewer();
    }

    /// <summary>
    /// Shows a GTA VI texture database file (<c>data/ttdb/**/*.ttpf</c>) in the texture viewer, as the game loads it. The files hold
    /// thousands of textures, so only the first <see cref="Gta6TexturePackShown"/> are shown, each up to
    /// <see cref="Gta6TexturePackSize"/> pixels; textures are named when the name list knows their hash.
    /// </summary>
    bool TryOpenGta6TexturePack(BrowserNode node)
    {
        if (node is not DiskFileNode disk || !DiskFileNode.IsGta6TextureDatabase(disk.Name))
            return false;
        ShowGta6TexturePack(disk.Name, disk.Info.FullName);
        return true;
    }

    const int Gta6TexturePackShown = 800, Gta6TexturePackSize = 512;

    async void ShowGta6TexturePack(string name, string path)
    {
        var names = KeyStore.Rpf9Names;
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        StatusMessage = $"Reading {name}...";
        try
        {
            string loaded = Gta6ModsArchive.LoadedPath(path);
            var original = loaded == path ? null : Task.Run(() => ReadGta6TexturePack(path, names).Dictionary);
            var (dictionary, issues, count) = await Task.Run(() => ReadGta6TexturePack(loaded, names));
            StatusMessage = count > Gta6TexturePackShown ? $"{name} holds {count:N0} textures; the texture viewer shows the first {Gta6TexturePackShown:N0}." : "";
            new TextureViewerWindow(name, dictionary, null, settings, readOnlyGame: "Grand Theft Auto VI", issues: issues, replaceInGame: Gta6TexturePackReplace(path),
                original: original == null ? null : await original)
                { Owner = Application.Current.MainWindow }.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ReportOpenFailure(name, error);
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
    }

    /// <summary>
    /// Decodes the first textures of a texture database file, with the problems of those that can't be read, and the file's
    /// texture count. Textures whose largest mips are in BCPack blocks are shown from their largest other mip.
    /// </summary>
    internal static (TextureDictionary Dictionary, IReadOnlyList<string> Issues, int Count) ReadGta6TexturePack(string path,
        Core.Archives.Rpf9.Rpf9Names? names)
    {
        var pack = Gta6TexturePack.Open(path);
        var dictionary = new TextureDictionary();
        var issues = new List<string>();
        foreach (var entry in pack.Textures.Take(Gta6TexturePackShown))
        {
            string textureName = names?.Find(entry.Hash) ?? $"0x{entry.Hash:X16}";
            try
            {
                dictionary.Textures.Add(pack.ReadTexture(entry, textureName, out _, Gta6TexturePackSize));
            }
            catch (InvalidDataException error)
            {
                issues.Add($"{textureName}: {error.Message}");
            }
        }
        return (dictionary, issues, pack.Textures.Count);
    }

    /// <summary>
    /// Shows a GTA VI clip dictionary (a type 67 resource): its clips, their tracks and graphs of their values. A cutscene
    /// take's sections (<c>-N.zad</c>) beside it are attached, so that its actors play their animations.
    /// </summary>
    bool TryOpenGta6ClipDictionary(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6ClipDictionary.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        try
        {
            var dictionary = Gta6ClipDictionary.Load(file.Extract(), flags);
            if (Gta6Cutscene.IsTake(dictionary))
                dictionary = AttachGta6Sections(node, dictionary);
            ShowGta6ClipInspector(node, dictionary);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    /// <summary>A cutscene take with its sections, the <c>-N.zad</c> animation dictionaries in its archive, attached.</summary>
    Gta6ClipDictionary AttachGta6Sections(BrowserNode node, Gta6ClipDictionary take)
    {
        var siblings = node.Parent?.Children.OfType<Rpf9FileNode>().ToArray() ?? [];
        var found = Gta6Cutscene.FindSections(take, siblings.Select(sibling => sibling.Entry));
        var sections = new List<Gta6AnimationDictionary>();
        foreach (var sibling in siblings)
        {
            if (!found.Values.Contains(sibling.Entry))
                continue;
            try
            {
                sections.Add(Gta6AnimationDictionary.Load(sibling.Extract(), sibling.Entry.ResourceFlags!.Value));
            }
            catch (InvalidDataException error)
            {
                System.Diagnostics.Trace.WriteLine($"{sibling.Name} can't be read. {error.Message}");
            }
        }
        take = take.AttachSections(sections);
        int missing = take.MissingSections.Count();
        int count = take.Sections.Count - 1;
        StatusMessage = missing == 0
            ? $"{node.Name}: a cutscene take of {take.Clips.Count:N0} actors and camera cuts, its {count:N0} sections attached."
            : $"{node.Name}: {missing:N0} of the take's {count:N0} sections were not found beside it, so some of its clips can't play.";
        return take;
    }

    /// <summary>
    /// Shows a GTA VI animation dictionary (a type 78 resource, a cutscene take's section) in the clip dictionary window,
    /// each of its animations a clip that plays it whole.
    /// </summary>
    bool TryOpenGta6AnimationDictionary(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6AnimationDictionary.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        try
        {
            var dictionary = Gta6AnimationDictionary.Load(file.Extract(), flags);
            ShowGta6ClipInspector(node, Gta6ClipDictionary.FromAnimations(dictionary));
            StatusMessage = $"{node.Name}: {dictionary.Animations.Count:N0} animations. Each plays several actors' shots one after another; " +
                "open the take's clip dictionary to play its actors.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    /// <summary>Plays a GTA VI AWC bank or stream (Opus, with XMA2 through FFmpeg when it is installed) in the audio viewer.</summary>
    bool TryOpenGta6Audio(BrowserNode node)
    {
        if (Game is not { Kind: GameKind.GtaVi } || !node.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase) ||
            node is not (Rpf9FileNode or DiskFileNode))
            return false;
        try
        {
            if (ReadBytes(node) is not { } bytes || !Gta6Awc.IsGta6(bytes))
                return false;
            var audio = Gta6Awc.Load(bytes, XmaDecoder.Find());
            if (audio.Tracks.Count == 0)
                StatusMessage = $"{node.Name} has no sampled audio tracks.";
            else
                OpenAudioViewer(node.Name, audio, Application.Current.MainWindow, replaceSound: Gta6SoundReplace(node));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }
}
