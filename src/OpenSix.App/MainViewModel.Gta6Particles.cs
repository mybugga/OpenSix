using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    // The preview pane shows the rules as text, up to this many characters (the core dictionaries run to megabytes).
    const int Gta6ParticlePreviewLength = 64 * 1024;

    /// <summary>
    /// Shows a GTA VI particle effect dictionary (<c>.zpt</c>, a type 72 resource) the way OpenIV shows GTA V's: in the model
    /// viewer, with the models its particles draw and the textures its rules sample. GTA VI keeps neither in the file: the
    /// models are read from the particle model dictionaries in the <c>drawables.rpf</c> beside <c>fxlists.rpf</c> (and the
    /// base game's and other packs', for a pack), the textures from the install's texture database (data/ttdb), in the
    /// background. With no models the textures open in the texture viewer, and with neither the rules open as text. The
    /// rules themselves are listed in the preview pane.
    /// </summary>
    bool TryOpenGta6ParticleEffects(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6ParticleEffects.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        Gta6ParticleEffects effects;
        IReadOnlyList<Gta6Drawable> models;
        var issues = new List<string>();
        var cursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            effects = Gta6ParticleEffects.Load(file.Extract(), flags);
            issues.AddRange(effects.Issues);
            models = ReadGta6ParticleModels(node, effects, issues);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            OverflowException)
        {
            ReportOpenFailure(node.Name, error);
            return true;
        }
        finally
        {
            Mouse.OverrideCursor = cursor;
        }
        ShowGta6ParticleEffects(node.Name, effects, models, issues, Gta6Textures());
        return true;
    }

    async void ShowGta6ParticleEffects(string name, Gta6ParticleEffects effects, IReadOnlyList<Gta6Drawable> models, List<string> issues,
        Gta6TextureDatabase? database)
    {
        var textures = new TextureDictionary();
        if (database != null && (effects.TextureHashes.Count > 0 || models.Count > 0))
        {
            var names = KeyStore.Rpf9Names;
            var cursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.AppStarting;
            StatusMessage = $"Reading the textures of {name}...";
            try
            {
                // The model viewer draws small mips only; the texture viewer shows the textures whole.
                int size = models.Count > 0 ? 512 : 0;
                textures = await Task.Run(() => ReadGta6ParticleTextures(effects, models, database, names, size, issues));
                StatusMessage = "";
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

        Window viewer;
        if (models.Count > 0)
            viewer = new ModelViewerWindow(name, [.. models.Select(model => model.Model)], textures, issues, settings);
        else if (textures.Textures.Count > 0)
            viewer = new TextureViewerWindow(name, textures, null, settings, readOnlyGame: "GTA VI particle effects", issues: issues);
        else
            viewer = new TextViewerWindow(settings, name, [], hex: false, contentKind: "GTA VI particle effects",
                displayText: effects.Describe(), textExportName: name + ".txt");
        viewer.Owner = Application.Current.MainWindow;
        viewer.ShowViewer();
    }

    /// <summary>
    /// The drawables a particle dictionary's rules draw: from the <c>drawables.rpf</c> beside the <c>fxlists.rpf</c> holding it,
    /// then, for those a pack's dictionary takes from elsewhere, from <c>data.rpf</c>'s and the packs'.
    /// </summary>
    IReadOnlyList<Gta6Drawable> ReadGta6ParticleModels(BrowserNode node, Gta6ParticleEffects effects, List<string> issues)
    {
        if (effects.ModelHashes.Count == 0)
            return [];
        var opened = new List<Rpf9Archive>();
        try
        {
            return effects.ReadModels(Archives(), issues);
        }
        finally
        {
            for (int i = opened.Count - 1; i >= 0; i--)
                opened[i].Dispose();
        }

        // Enumerated lazily: the game's archives are opened only while models are still missing, the base game's first,
        // then the packs' (a pack's blood effects use another pack's models).
        IEnumerable<Rpf9Archive> Archives()
        {
            if (node.Parent is Rpf9ArchiveNode fxlists && fxlists.Parent?.Children.OfType<Rpf9ArchiveNode>()
                .FirstOrDefault(sibling => sibling.Name.Equals("drawables.rpf", StringComparison.OrdinalIgnoreCase)) is { } beside)
                yield return beside.Archive;
            if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
                yield break;
            string packs = Path.Combine(game.Folder, "pack");
            var files = new List<string> { Path.Combine(game.Folder, "data.rpf") };
            if (Directory.Exists(packs))
                files.AddRange(Directory.EnumerateDirectories(packs).Order(StringComparer.OrdinalIgnoreCase)
                    .SelectMany(pack => Directory.EnumerateFiles(pack, "*.rpf").Order(StringComparer.OrdinalIgnoreCase)));
            ulong hash = Rpf9Names.Hash(Gta6ParticleEffects.ModelArchivePath);
            foreach (string path in files.Where(File.Exists))
            {
                var archive = Gta6ModsArchive.Open(path, keys);
                opened.Add(archive);
                if (archive.Entries.FirstOrDefault(entry => entry.IsArchive && entry.NameHash == hash) is not { } entry)
                    continue;
                var drawables = archive.OpenNested(entry);
                opened.Add(drawables);
                yield return drawables;
            }
        }
    }

    /// <summary>
    /// The textures the rules sample, named as the name list knows them (by hash otherwise), and the diffuse textures of the
    /// models, from the texture database. Not every texture a rule names is in it.
    /// </summary>
    static TextureDictionary ReadGta6ParticleTextures(Gta6ParticleEffects effects, IReadOnlyList<Gta6Drawable> models, Gta6TextureDatabase database,
        Rpf9Names? names, int maxSize, List<string> issues)
    {
        var dictionary = new TextureDictionary();
        int missing = 0;
        foreach (ulong hash in effects.TextureHashes)
        {
            if (database.TryRead(hash, names?.Find(hash) ?? Gta6ParticleEffects.TextureName(hash), maxSize) is { } texture)
                dictionary.Textures.Add(texture);
            else
                missing++;
        }
        if (missing > 0)
            issues.Add($"{missing:N0} of the {effects.TextureHashes.Count:N0} textures the rules sample are not in the texture database.");
        var done = dictionary.Textures.Select(texture => texture.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var texture in ModelViewerWindow.ReadGta6DatabaseTextures(models, database).Textures)
            if (done.Add(texture.Name))
                dictionary.Textures.Add(texture);
        return dictionary;
    }

    bool TryPreviewGta6ParticleEffects(BrowserNode node, string summary)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6ParticleEffects.ResourceKind, ResourceFlags: ulong flags } } file ||
            node.Size is not < 64 * 1024 * 1024)
            return false;
        string text = Gta6ParticleEffects.Load(file.Extract(), flags).Describe();
        if (text.Length > Gta6ParticlePreviewLength)
            text = text[..Gta6ParticlePreviewLength] + "\n…";
        PreviewText = summary + "\n\n" + text;
        return true;
    }
}
