using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Tools;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public ICommand PlacementSearchCommand { get; }

    bool CanShowPlacementSearch(object? parameter) =>
        Game?.Kind is GameKind.GtaIv or GameKind.Eflc && LegacyArchives != null &&
        (parameter == null || parameter is BrowserNode { IsContainer: false } node && ArchiveSearch.IsIvPlacementModel(node.Name));

    void ShowPlacementSearch(object? parameter)
    {
        if (!CanShowPlacementSearch(parameter) || Game == null || LegacyArchives == null)
            return;
        var node = parameter as BrowserNode;
        IReadOnlyList<uint>? dictionary = null;
        if (node != null && node.Name.EndsWith(".wdd", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (ReadBytes(node) is not { } bytes)
                    return;
                dictionary = GtaIvDrawableDictionary.ReadModelHashes(bytes);
                if (dictionary.Count == 0)
                {
                    StatusMessage = $"{node.Name} has no drawable models.";
                    return;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                StatusMessage = $"Can't read {node.Name}. {error.Message}";
                return;
            }
        }
        new IvPlacementSearchWindow(this, Game.Folder, LegacyArchives, node?.DisplayPath, dictionary)
            { Owner = Application.Current.MainWindow }.Show();
    }

    internal ModelViewerWindow OpenIvPlacementPreview(Window owner, IReadOnlyList<IvPlacementHit> hits, int index, string modelPath,
        IReadOnlyList<IvModelDefinition> definitions)
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game || FindNode(modelPath) is not { IsContainer: false } model)
            throw new InvalidDataException($"Could not locate the model at {modelPath}.");
        var placement = hits[index].Placement;
        if (placement.Rotation == null)
            throw new InvalidDataException("The placement has an invalid rotation.");
        bool fragment = model.Name.EndsWith(".wft", StringComparison.OrdinalIgnoreCase);
        byte[] data = ReadBytes(model) ?? throw new InvalidDataException($"Couldn't read {model.Name}.");
        Drawable drawable = Path.GetExtension(model.Name).ToLowerInvariant() switch
        {
            ".wdd" => GtaIvDrawableDictionary.LoadModel(data, placement.ModelHash, LegacyArchives?.FindPlacementName(placement.ModelHash)),
            ".wft" => WftFragment.Load(data, model.Name),
            _ => WftFragment.LoadDrawables(data, model.Name).Single(),
        };
        var sources = IvPlacementTextureCandidates(model, definitions).Concat(IvModelTextureCandidates(model, game, fragment));
        var textures = new TextureLookup(sources, data => WtdTextureDictionary.Load(data).Dictionary);
        var viewer = new ModelViewerWindow(drawable, textures, settings, settings.GetIvPlacementViewport(game),
            hits, index, path => Reveal(path, open: false))
            { Owner = owner };
        viewer.ConfigureIvTextureLoading(game.Folder, LegacyArchives);
        viewer.Show();
        return viewer;
    }

    IEnumerable<(string Name, Func<byte[]> Load)> IvPlacementTextureCandidates(BrowserNode model, IReadOnlyList<IvModelDefinition> definitions)
    {
        var archive = model.Parent;
        while (archive != null && archive is not LegacyArchiveNode)
            archive = archive.Parent;
        if (archive == null)
            yield break;

        foreach (var definition in definitions)
        {
            if (!string.Equals(archive.DisplayPath, Path.ChangeExtension(definition.SourcePath, ".img"), StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (string name in definition.TextureDictionaries)
            {
                var dictionary = archive.Children.FirstOrDefault(child => !child.IsContainer &&
                    child.Name.Equals(name + ".wtd", StringComparison.OrdinalIgnoreCase));
                if (dictionary != null)
                    yield return (dictionary.Name, () => ReadBytes(dictionary) ?? []);
            }
        }
    }

    internal void OpenIvPlacementDefinition(Window owner, IvModelDefinition definition)
    {
        if (FindNode(definition.SourcePath) is not { IsContainer: false } node || ReadBytes(node) is not { } data)
            throw new FileNotFoundException("The IDE file is no longer available.", definition.SourcePath);
        var viewer = new TextViewerWindow(settings, node.Name, data, hex: false, SaveBackFor(node), CanEditFor(node))
            { Owner = owner };
        viewer.Show();
        viewer.SelectDocumentLine(definition.LineNumber);
    }
}
