using System.Globalization;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Hashing;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvAnimationDictionary(BrowserNode node)
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game ||
            !node.Name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the animation dictionary.");
            var dictionary = WadFile.Load(bytes);
            var session = LegacySessionFor(node);
            var actorArchives = session ?? LegacyArchives;
            var window = new WadAnimationWindow(node.Name, dictionary,
                session == null ? null : session.ResolveAnimationTrackValue) { Owner = Application.Current.MainWindow };
            var siblings = (node.Parent?.Children ?? []).Where(candidate => !candidate.IsContainer &&
                Path.GetExtension(candidate.Name).ToLowerInvariant() is ".wdr" or ".wdd" or ".wft");
            window.ConfigureActorPreview(siblings, IvActorChoices(game, actorArchives, dictionary),
                (animation, model) => ResolveIvAnimatedModel(game, dictionary, animation, model),
                (animation, actor) => CreateIvActorViewer(window.IsLoaded ? window : Application.Current.MainWindow, game, animation, actor),
                settings.GetWadActor(game) ?? ImportIvActorPreference(game, actorArchives),
                choice => settings.RememberWadActor(game, choice));
            // Like a model, a WAD opens playing; the inspector stays available from the player's clip list.
            if (!window.TryOpenPlayer())
                window.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }

    IEnumerable<WadActorChoice> IvActorChoices(
        GameInstallation game, LegacyArchiveSession? archives, WadFile dictionary)
    {
        if (archives == null)
            yield break;
        foreach (var player in WadActorModels.Players)
        {
            string path = IvActorArchivePath(game, player.ArchivePath);
            if (File.Exists(path))
                yield return new(player.Name, player.ArchivePath,
                    (_, animation, _) => ResolveIvPlayerActor(path, archives, dictionary, animation, player));
        }
        foreach (var components in WadActorModels.ComponentArchives)
        {
            string path = IvActorArchivePath(game, components.ArchivePath);
            if (File.Exists(path))
                yield return new(components.Name, components.ArchivePath,
                    (owner, animation, entry) => ResolveIvComponentActor(owner, path, archives, dictionary, animation, entry), Interactive: true);
        }
    }

    WadActorPreference? ImportIvActorPreference(GameInstallation game, LegacyArchiveSession? archives)
    {
        if (archives == null || settings.CoreProfile?.ReadWadActor(game) is not { } actor)
            return null;

        if (actor.Type == 0)
        {
            var player = WadActorModels.Players.FirstOrDefault(item =>
                item.Name.Equals(actor.Name + " player", StringComparison.OrdinalIgnoreCase));
            return player == null ? null : new(player.ArchivePath, null);
        }

        int separator = actor.Name.LastIndexOf('_');
        if (separator <= 0 || !int.TryParse(actor.Name.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            return null;
        string? section = actor.Name[..separator].ToUpperInvariant() switch
        {
            "IV" => "pc/", "TLAD" => "TLAD/", "TBOGT" => "TBoGT/", _ => null,
        };
        if (section == null)
            return null;
        var component = WadActorModels.ComponentArchives.First(item => item.ArchivePath.StartsWith(section, StringComparison.OrdinalIgnoreCase));
        try
        {
            using var archive = archives.Open(IvActorArchivePath(game, component.ArchivePath));
            // IMG3 indices refer to file rows. The reader also exposes inferred parent folders.
            var entry = archive.Entries.Where(item => !item.IsDirectory).ElementAtOrDefault(index);
            return entry is { IsArchive: false } && entry.Path.EndsWith(".wdd", StringComparison.OrdinalIgnoreCase)
                ? new(component.ArchivePath, entry.Path) : null;
        }
        catch (Exception error) when (IsOpenFormatsFileError(error))
        {
            return null;
        }
    }

    WadActorPreview ResolveIvAnimatedModel(GameInstallation game, WadFile dictionary, WadAnimation animation, BrowserNode node)
    {
        var (models, textures, _) = LoadIvModels(node, game);
        var matches = models.Where(HasAnimatedGeometry)
            .Select(model => (Model: model, Animation: dictionary.BindActor(animation, model.Skeleton!)))
            .OrderByDescending(item => item.Animation.MatchedTrackCount);
        var (selected, bound) = matches.FirstOrDefault();
        if (selected == null || bound == null)
            throw new InvalidDataException($"{node.Name} has no skinned meshes or bone-attached parts with a skeleton.");

        return new WadActorPreview(node.Name, selected, bound, textures);
    }

    static WadActorPreview ResolveIvPlayerActor(string path, LegacyArchiveSession archives, WadFile dictionary,
        WadAnimation animation, WadPlayerActor player)
    {
        var (assembled, textures, partCount) = LoadIvPlayerActor(path, archives, player);
        if (!HasAnimatedVertices(assembled) && !assembled.Parts.Any(part => HasAnimatedVertices(part.Drawable)))
            throw new InvalidDataException($"{player.Name} has no skinned meshes.");
        var bound = dictionary.BindActor(animation, assembled.Skeleton!);
        string? details = partCount == player.Models.Count ? null : $"{player.Models.Count - partCount:N0} component files missing";
        return new WadActorPreview(player.Name, assembled, bound, textures, Assembled: true, details);
    }

    static (Drawable Model, TextureLookup Textures, int PartCount) LoadIvPlayerActor(string path, LegacyArchiveSession archives, WadPlayerActor player)
    {
        using var archive = archives.Open(path);
        var entries = archive.Entries.Where(entry => !entry.IsDirectory && !entry.IsArchive)
            .Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var components = WadActorModels.ReadPlayerComponents(archive, player);
        var assembled = WadActorModels.Assemble(player.Name, components);
        uint sampler = GtaHash.Joaat("texturesampler");
        var textures = new TextureLookup([]);
        var dictionaries = new Dictionary<string, TextureLookup>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < components.Count; i++)
        {
            var linked = components[i].Shaders.Select(shader => shader.Textures.GetValueOrDefault(sampler)).OfType<string>()
                .Select(name => name + ".wtd").Distinct(StringComparer.OrdinalIgnoreCase).Where(entries.Contains)
                .Select(CompanionDictionary).ToArray();
            if (linked.Length > 0)
                textures.LinkComponent(i == 0 ? assembled : components[i], linked);
        }
        return (assembled, textures, components.Count);

        TextureLookup CompanionDictionary(string name)
        {
            if (!dictionaries.TryGetValue(name, out var lookup))
            {
                lookup = new TextureLookup([(name, () => LegacyPath.Extract(Path.Combine(path, name), archives.Open))],
                    data => WtdTextureDictionary.Load(data).Dictionary);
                dictionaries.Add(name, lookup);
            }
            return lookup;
        }
    }

    static WadActorPreview? ResolveIvComponentActor(Window owner, string path, LegacyArchiveSession archives, WadFile dictionary,
        WadAnimation animation, string? preferredEntry)
    {
        using var archive = archives.Open(path);
        var entries = archive.Entries.Where(entry => !entry.IsDirectory && !entry.IsArchive &&
            entry.Path.EndsWith(".wdd", StringComparison.OrdinalIgnoreCase)).OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (entries.Length == 0)
            throw new InvalidDataException("The component archive contains no WDD actors.");
        string? current = entries.FirstOrDefault(entry => entry.Path.Equals(preferredEntry, StringComparison.OrdinalIgnoreCase))?.Path;
        string? selected = WadAnimationWindow.ChooseActor(owner, "Select a component actor", entries.Select(entry => entry.Path).ToArray(), current);
        if (selected == null)
            return null;

        var entry = entries.Single(item => item.Path == selected);
        string name = Path.GetFileNameWithoutExtension(selected);
        var components = WadActorModels.ReadStreetComponents(archive.Extract(entry), archives.FindPlacementName);
        if (components.Count == 0)
            throw new InvalidDataException($"{name} has no known default component names.");
        var assembled = WadActorModels.Assemble(name, components);
        if (!components.Any(HasAnimatedVertices))
            throw new InvalidDataException($"{name} has no skinned meshes.");
        string textureName = Path.ChangeExtension(selected, ".wtd");
        var textures = new TextureLookup(archive.Entries.Any(item => !item.IsDirectory && !item.IsArchive &&
            item.Path.Equals(textureName, StringComparison.OrdinalIgnoreCase))
            ? [(textureName, () => LegacyPath.Extract(Path.Combine(path, textureName), archives.Open))] : [],
            data => WtdTextureDictionary.Load(data).Dictionary);
        var bound = dictionary.BindActor(animation, assembled.Skeleton!);
        return new WadActorPreview(name, assembled, bound, textures, Assembled: true, ArchiveEntry: entry.Path);
    }

    static string IvActorArchivePath(GameInstallation game, string path) =>
        Path.Combine(game.Folder, path.Replace('/', Path.DirectorySeparatorChar));

    ModelViewerWindow CreateIvActorViewer(Window owner, GameInstallation game, WadAnimation animation, WadActorPreview actor)
    {
        var viewer = new ModelViewerWindow(actor.Name, [actor.Model], actor.Textures, settings, settings.GetIvAnimationViewport(game))
            { Owner = owner };
        viewer.ConfigureIvActorAnimation(animation, actor.Binding, actor.Assembled,
            label: actor.MaterialAnimations is { Count: > 0 } ? actor.Name : null,
            modelMotion: actor.ModelMotion, materialAnimations: actor.MaterialAnimations);
        return viewer;
    }

    static bool HasAnimatedGeometry(Drawable model) => model.Skeleton is { Bones.Count: > 0 } &&
        (model.Parts.Any(part => part.BoneIndex >= 0 && part.BoneIndex < model.Skeleton.Bones.Count) ||
         HasAnimatedVertices(model));

    static bool HasAnimatedVertices(Drawable model) =>
        model.Lods.SelectMany(lod => lod).Any(geometry => geometry.HasPackedBoneWeights || geometry.RigidBoneIndex is >= 0);
}
