using System.Globalization;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static readonly string[] GtaVModelExtensions = [".ydd", ".yft", ".ydr"];

    static string Text(string key) => InterfaceLocalization.Text(key);

    static string Text(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text(key), values);

    /// <summary>
    /// Opens a clip dictionary like a model: playing its first fitting clip on a model chosen without asking when the
    /// match is clear. Otherwise the user picks the model, and cancelling shows the clip list instead.
    /// </summary>
    async void OpenYcdDictionary(BrowserNode node, byte[] bytes)
    {
        YcdFile dictionary;
        try
        {
            dictionary = YcdFile.Load(bytes);
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
            return;
        }
        var segments = YcdClipSegment.List(dictionary);
        if (segments.Count == 0)
        {
            ShowClipInspector(node, dictionary, null);
            return;
        }

        StatusMessage = Text("Ui.Animation.FindingModel", node.Name);
        (AnimationModel Model, YcdSkeletonMatch Match)? found = null;
        try
        {
            found = await FindYcdModelAsync(node, segments);
            if (found == null)
            {
                StatusMessage = Text("Ui.Animation.NoModel", node.Name);
                if (PickAnimationModel(Application.Current.MainWindow, segments) is { } picked)
                    found = picked;
            }
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            StatusMessage = Text("Ui.Animation.Failed", node.Name, error.Message);
        }
        if (found is not { } choice)
        {
            ShowClipInspector(node, dictionary, null);
            return;
        }
        ShowYcdPlayer(node, dictionary, choice.Model, null);
    }

    ModelViewerWindow ShowYcdPlayer(BrowserNode dictionaryNode, YcdFile dictionary, AnimationModel model, YcdClipPart? part)
    {
        var segments = YcdClipSegment.List(dictionary);
        var viewer = new ModelViewerWindow(model.Name, model.Drawables, model.Textures, settings)
            { Owner = Application.Current.MainWindow };
        viewer.Title = $"{dictionaryNode.Name} · {model.Name} - OpenSix Model Viewer";
        viewer.ShowAllModels();
        var match = viewer.ConfigureYcdClips(dictionaryNode.Name, dictionary, autoPlay: part == null, model.Skeleton, model.Name);
        viewer.ConfigureAnimationModelChooser(owner => PickAnimationModel(owner, segments)?.Model);
        ClipDictionaryWindow? inspector = null;
        viewer.ConfigureClipList(() =>
        {
            if (inspector is { IsLoaded: true })
            {
                inspector.Activate();
                return;
            }
            inspector = ShowClipInspector(dictionaryNode, dictionary, viewer);
        });
        viewer.ConfigureAnimationLoading(owner => PickGtaVAnimation(owner, dictionaryNode));
        viewer.Show();
        if (part != null)
            viewer.PlayYcdPart(part);
        StatusMessage = match is { } fit ? viewer.PlayingSummary(fit) : Text("Ui.Animation.NoMatch", dictionaryNode.Name, model.Name);
        return viewer;
    }

    /// <summary>The clip list: playing in its viewer, or previewing a segment on a model the user chooses.</summary>
    ClipDictionaryWindow ShowClipInspector(BrowserNode node, YcdFile dictionary, ModelViewerWindow? player)
    {
        var dialog = new ClipDictionaryWindow(node.Name, dictionary) { Owner = (Window?)player ?? Application.Current.MainWindow };
        if (player != null)
            dialog.ConfigurePlayback(part => player.PlayYcdPart(part));
        else
        {
            var segments = YcdClipSegment.List(dictionary);
            dialog.ConfigureModelPreview((part, name, _) =>
            {
                if (PickAnimationModel(dialog, segments) is not { } choice)
                    return null;
                ShowYcdPlayer(node, dictionary, choice.Model, part);
                return $"{choice.Model.Name} · {name}";
            });
        }
        dialog.Show();
        return dialog;
    }

    /// <summary>
    /// Tries the models a dictionary is most likely made for: those beside it, the stock pedestrians and animals in
    /// <c>models\cdimages</c>, and then a name search of every archive. Only a confident fit is returned.
    /// </summary>
    async Task<(AnimationModel Model, YcdSkeletonMatch Match)?> FindYcdModelAsync(BrowserNode dictionaryNode,
        IReadOnlyList<YcdClipSegment> segments)
    {
        var candidates = YcdModelMatch.CandidateModels(dictionaryNode.Name, segments.Select(segment => segment.Clip.Name));
        foreach (string name in candidates)
            foreach (var model in KnownModelNodes(dictionaryNode, name))
                if (TryAnimationModel(model, segments) is { Match.IsConfident: true } fit)
                    return fit;

        if (Game is not { IsGtaV: true } game || !Directory.Exists(game.Folder))
            return null;
        var keys = KeyStore.Current;
        var wanted = candidates.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hits = await Task.Run(() =>
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ArchiveSearch.Run(game.Folder, SearchArea.Everywhere, file =>
                GtaVModelExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) &&
                wanted.Contains(Path.GetFileNameWithoutExtension(file)), keys, hit =>
                {
                    if (!hit.IsFolder)
                        found.TryAdd(Path.GetFileNameWithoutExtension(hit.Name), hit.FullPath);
                }, null, CancellationToken.None);
            return found;
        });
        foreach (string name in candidates)
            if (hits.TryGetValue(name, out var path) && FindNode(path) is { } model &&
                TryAnimationModel(model, segments) is { Match.IsConfident: true } fit)
                return fit;
        return null;
    }

    /// <summary>A model beside the dictionary, or a stock ped in the base game's <c>models\cdimages</c> archives.</summary>
    IEnumerable<BrowserNode> KnownModelNodes(BrowserNode dictionaryNode, string name)
    {
        foreach (string extension in GtaVModelExtensions)
            if (dictionaryNode.Parent?.Children.FirstOrDefault(child => !child.IsContainer &&
                child.Name.Equals(name + extension, StringComparison.OrdinalIgnoreCase)) is { } sibling)
                yield return sibling;
        if (Game is not { IsGtaV: true } game || !Directory.Exists(game.Folder))
            yield break;
        var roots = Directory.EnumerateFiles(game.Folder, "x64*.rpf").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string archive in YcdModelMatch.PedArchiveNames(name))
            foreach (string root in roots)
                if (FindNode(Path.Combine(root, "models", "cdimages", archive, name + ".ydd")) is { } ped)
                    yield return ped;
    }

    (AnimationModel Model, YcdSkeletonMatch Match)? TryAnimationModel(BrowserNode node, IReadOnlyList<YcdClipSegment> segments)
    {
        try
        {
            return LoadAnimationModel(node, segments);
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            System.Diagnostics.Trace.WriteLine($"{node.Name} can't play animations. {error.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reads a model for the animation player. A component ped shows its default body parts on the skeleton they share;
    /// other files show the drawable whose skeleton best fits the clips.
    /// </summary>
    (AnimationModel Model, YcdSkeletonMatch Match)? LoadAnimationModel(BrowserNode node, IReadOnlyList<YcdClipSegment> segments)
    {
        byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException($"Could not read the model at {node.DisplayPath}.");
        var drawables = Drawable.LoadAll(bytes, node.Name);
        var textures = SiblingTextures(node);
        var outfit = PedComponents.DefaultOutfit(drawables);
        if (outfit.Count > 0 && drawables.Select(drawable => drawable.Skeleton).FirstOrDefault(skeleton => skeleton is { Bones.Count: > 0 })
            is { } pedSkeleton)
            return YcdModelMatch.BestSegment(segments, pedSkeleton) is { } pedMatch
                ? (new AnimationModel(node.Name, outfit, textures, pedSkeleton), pedMatch) : null;

        var best = drawables.Where(HasAnimatedGeometry)
            .Select(drawable => (Drawable: drawable, Match: YcdModelMatch.BestSegment(segments, drawable.Skeleton!)))
            .Where(row => row.Match != null)
            .OrderByDescending(row => row.Match!.Value.IsConfident).ThenByDescending(row => row.Match!.Value.MatchedBones)
            .FirstOrDefault();
        return best.Drawable == null ? null
            : (new AnimationModel(node.Name, [best.Drawable], textures, best.Drawable.Skeleton!), best.Match!.Value);
    }

    /// <summary>Textures usually live in a .ytd beside the model; the one with the model's name is tried first.</summary>
    TextureLookup SiblingTextures(BrowserNode model)
    {
        string stem = Path.GetFileNameWithoutExtension(model.Name);
        return new TextureLookup((model.Parent?.Children ?? []).Where(file => file.Name.EndsWith(".ytd", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => Path.GetFileNameWithoutExtension(file.Name).Equals(stem, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(file => (file.Name, (Func<byte[]>)(() => ReadBytes(file) ?? []))));
    }

    /// <summary>Asks for a model to play the clips on. Null when cancelled; an error when it fits none of them.</summary>
    (AnimationModel Model, YcdSkeletonMatch Match)? PickAnimationModel(Window owner, IReadOnlyList<YcdClipSegment> segments)
    {
        string? gameFolder = Game is { IsGtaV: true } game ? game.Folder : null;
        var picker = new GameFilePickerWindow(gameFolder, new GameFilePickerOptions(Text("Ui.Picker.ModelTitle"), GtaVModelExtensions,
            $"{Text("Ui.Picker.ModelFilter")} (*.ydd;*.ydr;*.yft)|*.ydd;*.ydr;*.yft")) { Owner = owner };
        if (picker.ShowDialog() != true || picker.SelectedPath is not { } path)
            return null;
        var node = NodeAt(path) ?? throw new InvalidDataException($"Could not read the model at {path}.");
        return LoadAnimationModel(node, segments) ??
            throw new InvalidDataException(Text("Ui.Animation.NoMatch", segments[0].Clip.Name, node.Name));
    }

    BrowserNode? NodeAt(string path) => FindNode(path) ??
        (File.Exists(path) ? new DiskFileNode(new FileInfo(path), new DiskFolderNode(Path.GetDirectoryName(path)!, null)) : null);

    /// <summary>Load animation for a GTA V model: a clip dictionary from its archive, a game search or a loose file.</summary>
    LoadedAnimation? PickGtaVAnimation(Window owner, BrowserNode context)
    {
        string? gameFolder = Game is { IsGtaV: true } game ? game.Folder : null;
        var picker = new GameFilePickerWindow(gameFolder, new GameFilePickerOptions(Text("Ui.Picker.AnimationTitle"), [".ycd"],
            $"{Text("Ui.Picker.ClipFilter")} (*.ycd)|*.ycd"), NearbyFiles(context, [".ycd"], gameFolder)) { Owner = owner };
        if (picker.ShowDialog() != true || picker.SelectedPath is not { } path)
            return null;
        var node = NodeAt(path) ?? throw new InvalidDataException($"Could not read {path}.");
        byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException($"Could not read {path}.");
        return new LoadedAnimation(node.Name, Clips: YcdFile.Load(bytes));
    }

    /// <summary>Load animation for a GTA IV model: a WAD from its archive or folder, or a loose file.</summary>
    LoadedAnimation? PickIvAnimation(Window owner, BrowserNode context)
    {
        var picker = new GameFilePickerWindow(null, new GameFilePickerOptions(Text("Ui.Picker.AnimationTitle"), [".wad"],
            $"{Text("Ui.Picker.WadFilter")} (*.wad)|*.wad"), NearbyFiles(context, [".wad"], Game?.Folder)) { Owner = owner };
        if (picker.ShowDialog() != true || picker.SelectedPath is not { } path)
            return null;
        var node = NodeAt(path) ?? throw new InvalidDataException($"Could not read {path}.");
        byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException($"Could not read {path}.");
        return new LoadedAnimation(node.Name, Animations: WadFile.Load(bytes));
    }

    /// <summary>
    /// Files with the given extensions in the archive that holds a file, without opening archives nested in it, or in its
    /// folder when it is loose.
    /// </summary>
    static IReadOnlyList<GameFileRow> NearbyFiles(BrowserNode context, IReadOnlyCollection<string> extensions, string? gameFolder)
    {
        const int limit = 5000;
        BrowserNode? scope = context.Parent;
        for (var node = context.Parent; node != null; node = node.Parent)
            if (node is BrowserArchiveNode)
            {
                scope = node;
                break;
            }
        var rows = new List<GameFileRow>();
        if (scope == null)
            return rows;
        var pending = new Stack<BrowserNode>([scope]);
        while (pending.Count > 0 && rows.Count < limit)
        {
            var folder = pending.Pop();
            foreach (var child in folder.Children)
            {
                if (child.IsFolder && scope is BrowserArchiveNode)
                    pending.Push(child);
                else if (!child.IsContainer && extensions.Contains(Path.GetExtension(child.Name), StringComparer.OrdinalIgnoreCase))
                {
                    string location = folder.DisplayPath;
                    if (gameFolder != null && location.StartsWith(gameFolder, StringComparison.OrdinalIgnoreCase))
                        location = Path.GetRelativePath(gameFolder, location);
                    rows.Add(new GameFileRow(child.Name, location, child.DisplayPath));
                }
            }
        }
        return rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static bool IsAnimationLoadError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or
        UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException;
}
