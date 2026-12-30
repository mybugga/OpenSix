using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

/// <summary>
/// GTA VI clips on models: bone names for the clip dictionary window, the vehicle or ped a dictionary plays on, the default
/// peds assembled from base parts, and loading a clip dictionary into the model viewer.
/// </summary>
public sealed partial class MainViewModel
{
    static readonly string[] Gta6ModelExtensions = [".zft", ".zdr", ".zdd"];

    Gta6BoneNames? gta6BoneNames;
    Task<Gta6BoneNames>? gta6BoneNameTask;
    GameInstallation? gta6BoneNameGame;
    readonly Dictionary<bool, Task<Gta6Ped>> gta6DefaultPeds = [];
    GameInstallation? gta6DefaultPedGame;

    /// <summary>
    /// The bone names of the game's skeletons: the list saved before, or, the first time, gathered from the ped bodies and
    /// vehicles in the background (about half a minute) and saved beside the archive path list.
    /// </summary>
    Task<Gta6BoneNames> Gta6BoneNamesAsync()
    {
        if (Game is not { Kind: GameKind.GtaVi } game)
            return Task.FromResult(new Gta6BoneNames());
        // A scan of the name lists job that was stopped is not kept.
        if (gta6BoneNameTask is { IsCanceled: false, IsFaulted: false } && ReferenceEquals(gta6BoneNameGame, game))
            return gta6BoneNameTask;
        gta6BoneNameGame = game;
        var keys = KeyStore.Rpf9;
        // The path list keeps growing on this thread; the scan reads a copy.
        Rpf9Names? paths = null;
        if (KeyStore.Rpf9Names is { Count: > 0 } known)
        {
            paths = new Rpf9Names();
            paths.AddRange(known);
        }
        gta6BoneNameTask = Task.Run(() =>
        {
            var saved = Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile);
            if (saved.Count > 0 || keys == null || !Directory.Exists(game.Folder))
                return saved;
            var scanned = Gta6BoneNames.Scan(game.Folder, keys, paths);
            try
            {
                scanned.Save(Gta6BoneNames.DefaultFile);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"Can't save the GTA VI bone names. {error.Message}");
            }
            return scanned;
        });
        return gta6BoneNameTask;
    }

    async void AddGta6BoneNames(Gta6ClipDictionaryWindow window)
    {
        try
        {
            var names = gta6BoneNames ??= await Gta6BoneNamesAsync();
            if (window.IsLoaded)
                window.AddBoneNames(names);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't read the GTA VI skeletons for bone names. {error.Message}";
        }
    }

    /// <summary>
    /// The clip dictionary window, with bone names from the game's skeletons, playing the selected clip live on the model
    /// found for the dictionary.
    /// </summary>
    Gta6ClipDictionaryWindow ShowGta6ClipInspector(BrowserNode node, Gta6ClipDictionary dictionary)
    {
        // The model found for the clips names their bones too: the vehicle beside a va_ dictionary, the creature or ped.
        var window = new Gta6ClipDictionaryWindow(node.Name, dictionary) { Owner = Application.Current.MainWindow };
        // A cutscene take's actors each play on their own model: a man, a woman, a creature, a vehicle or a prop.
        Func<Gta6Clip, string?>? actorModel = Gta6Cutscene.IsCutscene(dictionary) ? clip => Gta6ActorModelKey(Gta6Cutscene.Actor(clip)) : null;
        if (Game is { Kind: GameKind.GtaVi })
            window.ConfigureModelPreview(settings, (choice, clip, token) => LoadGta6PreviewModel(node, dictionary, choice, clip, window, token),
                (model, clip) => ShowGta6Player(node, dictionary, model, clip, window), actorModel);
        window.Loaded += (_, _) => AddGta6BoneNames(window);
        window.ShowViewer();
        return window;
    }

    /// <summary>Opens the model viewer playing the dictionary's clips on the model the clip dictionary window shows.</summary>
    void ShowGta6Player(BrowserNode dictionaryNode, Gta6ClipDictionary dictionary, AnimationModel model, Gta6Clip? clip, Window owner)
    {
        var viewer = new ModelViewerWindow(model.Name, model.Drawables, model.Textures, settings) { Owner = Application.Current.MainWindow };
        viewer.Title = $"{dictionaryNode.Name} · {model.Name} - OpenSix Model Viewer";
        viewer.ShowAllModels();
        var fit = viewer.ConfigureGta6Clips(dictionaryNode.Name, dictionary, autoPlay: true, model.Skeleton, model.Name, clip);
        viewer.ConfigureAnimationModelChooser(chooser => PickGta6AnimationModel(chooser, dictionaryNode));
        viewer.ConfigureClipList(() => owner.Activate());
        viewer.ConfigureAnimationLoading(chooser => PickGta6Animation(chooser, dictionaryNode));
        viewer.ShowViewer();
        StatusMessage = fit is { } match ? viewer.PlayingSummary(match) : Text("Ui.Animation.NoMatch", clip?.Name ?? dictionaryNode.Name, model.Name);
    }

    /// <summary>
    /// The model the clip dictionary window plays clips on, read in the background: the default man or woman, a model the
    /// user picks (null when cancelled), or for Automatic the model the dictionary is for (<see cref="FindGta6PreviewModel"/>).
    /// </summary>
    async Task<Gta6PreviewModel?> LoadGta6PreviewModel(BrowserNode dictionaryNode, Gta6ClipDictionary dictionary,
        Gta6ClipDictionaryWindow.PreviewModelChoice choice, Gta6Clip? clip, Window owner, CancellationToken token)
    {
        switch (choice)
        {
            case Gta6ClipDictionaryWindow.PreviewModelChoice.DefaultMan:
                return await Gta6DefaultPedPreviewAsync(female: false);
            case Gta6ClipDictionaryWindow.PreviewModelChoice.DefaultWoman:
                return await Gta6DefaultPedPreviewAsync(female: true);
            case Gta6ClipDictionaryWindow.PreviewModelChoice.Choose:
                return PickGta6ModelNode(owner, dictionaryNode) is { } picked ? await LoadGta6PreviewModelAsync(picked) : null;
            default:
                return Gta6Cutscene.IsCutscene(dictionary) && clip != null
                    ? await FindGta6ActorModel(clip, token)
                    : await FindGta6PreviewModel(dictionaryNode, dictionary, token);
        }
    }

    /// <summary>The model a cutscene actor needs, by which the clip dictionary window knows when to find another; null for any.</summary>
    static string? Gta6ActorModelKey(Gta6CutsceneActor actor) => actor.Kind switch
    {
        Gta6ActorKind.Man => "ped:male",
        Gta6ActorKind.Woman => "ped:female",
        Gta6ActorKind.Creature or Gta6ActorKind.Vehicle or Gta6ActorKind.Prop => $"model:{actor.Model}",
        _ => null,
    };

    /// <summary>
    /// The model a cutscene take's clip plays on: the default man or woman for people and their faces, the creature's kit, or
    /// the vehicle or prop its animation names, found in the vehicle and prop archives. A camera cut, or an actor whose model
    /// isn't found, plays on the default man, with a note saying so.
    /// </summary>
    async Task<Gta6PreviewModel> FindGta6ActorModel(Gta6Clip clip, CancellationToken token)
    {
        var actor = Gta6Cutscene.Actor(clip);
        string? note = actor.IsFace ? $"{clip.Name} moves the face only; its facial controls are not shown." : null;
        switch (actor.Kind)
        {
            case Gta6ActorKind.Man or Gta6ActorKind.Woman:
                var ped = await Gta6DefaultPedPreviewAsync(actor.Kind == Gta6ActorKind.Woman);
                return note == null ? ped : ped with { Note = note };
            case Gta6ActorKind.Creature:
                var animationNames = clip.Animations.Select(animation => animation.Name).ToArray();
                foreach (var kit in Gta6CreatureKits.Candidates(await Gta6CreatureKitsAsync(), actor.Model!, animationNames).Take(2))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var creature = await Gta6CreaturePreviewAsync(kit);
                        return note == null ? creature : creature with { Note = note };
                    }
                    catch (Exception error) when (IsAnimationLoadError(error))
                    {
                        System.Diagnostics.Trace.WriteLine($"The creature {kit.Name} can't be assembled. {error.Message}");
                    }
                }
                note = $"The creature {actor.Model} that {clip.Name} animates was not found";
                break;
            case Gta6ActorKind.Vehicle or Gta6ActorKind.Prop:
                try
                {
                    if (await Gta6VehicleOrPropPreviewAsync(actor.Model!, token) is { } model)
                        return model;
                    note = $"The model of {actor.Description}, which {clip.Name} animates, was not found or has no skeleton";
                }
                catch (Exception error) when (IsAnimationLoadError(error))
                {
                    note = $"The model of {actor.Description} can't be read ({error.Message})";
                }
                break;
            case Gta6ActorKind.Camera:
                note = $"{clip.Name} is a camera cut: it moves the cutscene's camera, not a model";
                break;
            default:
                note = $"OpenSix can't tell what {clip.Name} animates";
                break;
        }
        var fallback = await Gta6DefaultPedPreviewAsync(female: false);
        return fallback with { Note = $"{note}, so it plays on Jason. Choose another model from the Model list." };
    }

    Task<Gta6ModelIndex>? gta6ModelIndex;
    GameInstallation? gta6ModelIndexGame;

    /// <summary>
    /// A vehicle or prop a cutscene animates, by name: found in the vehicle and prop archives the path list names (indexed
    /// once per game in the background), read and cached. Null when it isn't found or has no skeleton.
    /// </summary>
    async Task<Gta6PreviewModel?> Gta6VehicleOrPropPreviewAsync(string name, CancellationToken token)
    {
        if (Game is not { Kind: GameKind.GtaVi } game || !Directory.Exists(game.Folder))
            return null;
        var keys = KeyStore.RequireRpf9();
        if (gta6ModelIndex == null || gta6ModelIndex.IsFaulted || !ReferenceEquals(gta6ModelIndexGame, game))
        {
            gta6ModelIndexGame = game;
            // The list keeps growing on this thread; the index reads the archive paths copied from it.
            string[] archives = KeyStore.Rpf9Names is { } names ? Gta6ModelIndex.VehicleAndPropArchives(names.Paths).ToArray() : [];
            gta6ModelIndex = Task.Run(() => Gta6ModelIndex.Build(game.Folder, keys, archives));
        }
        var index = await gta6ModelIndex.WaitAsync(token);
        if (index.ArchiveOf(name) == null && index.ArchiveOf(name + "_hi") == null)
            return null;
        var database = Gta6Textures();
        var preview = CachedGta6PreviewModel("model:" + name, () =>
        {
            var (found, file) = index.Load(game.Folder, keys, name) ?? throw new InvalidDataException($"{name} was not found.");
            return Gta6AnimationModel(found, file, database) is { } model
                ? new Gta6PreviewModel(model, null, Gta6BoneNames.FromSkeletons(file.Drawables.Select(drawable => drawable.Skeleton)))
                : throw new InvalidDataException($"{found} has no skeleton to play clips on.");
        });
        try
        {
            return await preview.WaitAsync(token);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// The model a clip dictionary is for: the vehicle beside a <c>va_&lt;vehicle&gt;</c> dictionary, the creature whose kit
    /// its animations or name spell out (<c>…@crb_crane_whooping…</c>), or the default man or woman when its clips fit
    /// them. When none fits, the default man, with a note saying so.
    /// </summary>
    async Task<Gta6PreviewModel> FindGta6PreviewModel(BrowserNode dictionaryNode, Gta6ClipDictionary dictionary, CancellationToken token)
    {
        var clips = dictionary.Clips.Where(clip => clip.Duration > 0).ToArray();
        if (clips.Length == 0)
            clips = [.. dictionary.Clips];
        var database = Gta6Textures();
        foreach (var sibling in Gta6SiblingModels(dictionaryNode))
        {
            if (sibling is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } file || !Gta6DrawableFile.IsDrawableKind(entry.Flags))
                continue;
            byte[] data = file.Extract();
            string name = sibling.Name;
            var vehicle = await Task.Run(() => Gta6VehiclePreview(name, data, flags, entry.Flags, database), token);
            if (vehicle != null && Gta6ClipMatch.BestClip(clips, vehicle.Model.Skeleton) is { MatchedBones: > 0 })
                return vehicle;
        }

        // Creatures: the kits the dictionary names, best first, until one fits.
        var animationNames = dictionary.Clips.SelectMany(clip => clip.Parts).Select(part => part.Animation?.Name).OfType<string>().ToArray();
        Gta6PreviewModel? partial = null;
        int partialBones = 0;
        foreach (var kit in Gta6CreatureKits.Candidates(await Gta6CreatureKitsAsync(), dictionary.Name, animationNames).Take(4))
        {
            token.ThrowIfCancellationRequested();
            Gta6PreviewModel creature;
            try
            {
                creature = await Gta6CreaturePreviewAsync(kit);
            }
            catch (Exception error) when (IsAnimationLoadError(error))
            {
                System.Diagnostics.Trace.WriteLine($"The creature {kit.Name} can't be assembled. {error.Message}");
                continue;
            }
            var fit = Gta6ClipMatch.BestClip(clips, creature.Model.Skeleton);
            if (fit is { IsConfident: true })
                return creature;
            if (fit is { MatchedBones: > 0 } some && some.MatchedBones > partialBones)
                (partial, partialBones) = (creature with { Note = $"{kit.Name} fits these clips only in part." }, some.MatchedBones);
        }
        if (partial != null)
            return partial;

        // Peds: the default man or woman, the one the dictionary names first.
        bool female = Gta6ClipMatch.IsFemale(dictionary.Name);
        foreach (bool body in (bool[])[female, !female])
        {
            token.ThrowIfCancellationRequested();
            var ped = await Gta6DefaultPedPreviewAsync(body);
            if (Gta6ClipMatch.BestClip(clips, ped.Model.Skeleton) is { IsConfident: true })
                return ped;
        }
        var fallback = await Gta6DefaultPedPreviewAsync(female: false);
        return fallback with
        {
            Note = $"No stock model clearly fits the clips of {dictionaryNode.Name}, so they play on Jason. " +
                "Choose another model from the Model list.",
        };
    }

    static Gta6PreviewModel? Gta6VehiclePreview(string name, byte[] data, ulong flags, uint kind, Gta6TextureDatabase? database)
    {
        var file = Gta6DrawableFile.Load(data, flags, kind);
        return Gta6AnimationModel(name, file, database) is { } model
            ? new Gta6PreviewModel(model, null, Gta6BoneNames.FromSkeletons(file.Drawables.Select(drawable => drawable.Skeleton))) : null;
    }

    readonly Dictionary<string, Task<Gta6PreviewModel>> gta6PreviewModels = new(StringComparer.Ordinal);
    GameInstallation? gta6PreviewModelGame;
    Task<IReadOnlyList<Gta6CreatureKit>>? gta6CreatureKits;
    (Rpf9Names? Names, int Count) gta6CreatureKitSource;

    /// <summary>A model for the clip dictionary window, read once per game in the background and shared by its windows.</summary>
    Task<Gta6PreviewModel> CachedGta6PreviewModel(string key, Func<Gta6PreviewModel> load)
    {
        if (!ReferenceEquals(gta6PreviewModelGame, Game))
        {
            gta6PreviewModels.Clear();
            gta6PreviewModelGame = Game;
        }
        if (!gta6PreviewModels.TryGetValue(key, out var task) || task.IsFaulted || task.IsCanceled)
            gta6PreviewModels[key] = task = Task.Run(load);
        return task;
    }

    /// <summary>
    /// The default man or woman, Jason or Lucia, in their default outfit, coloured by their kits and the garment presets
    /// the outfit gives them (<see cref="Gta6PedMaterials"/>).
    /// </summary>
    Task<Gta6PreviewModel> Gta6DefaultPedPreviewAsync(bool female)
    {
        var pedTask = Gta6DefaultPedTask(female);
        var database = Gta6Textures();
        var colours = Gta6PedColoursAsync();
        string? folder = Game?.Folder;
        var keys = KeyStore.Rpf9;
        string label = female ? "Lucia" : "Jason";
        return CachedGta6PreviewModel(female ? "ped:female" : "ped:male", () =>
        {
            var ped = pedTask.GetAwaiter().GetResult();
            return new Gta6PreviewModel(Gta6PedAnimationModel(ped, label, database, colours.GetAwaiter().GetResult(),
                Gta6DefaultOutfit(folder, keys, female)), null, Gta6BoneNames.FromSkeletons([ped.Skeleton]));
        });
    }

    /// <summary>
    /// The parts of Jason's or Lucia's default outfit, each with the kit that puts it on, which picks its garment preset,
    /// and every kit the outfit wears (its groom colour kits colour the hair); null when the kits can't be read.
    /// </summary>
    static (IReadOnlyList<Gta6KitPart> Parts, IReadOnlyList<uint> Kits)? Gta6DefaultOutfit(string? gameFolder, Rpf9Keys? keys, bool female)
    {
        if (gameFolder == null || keys == null)
            return null;
        try
        {
            return Gta6PedAssembly.OutfitPartsAndKits(gameFolder, keys, female ? Gta6PedAssembly.LuciaModel : Gta6PedAssembly.JasonModel);
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            System.Diagnostics.Trace.WriteLine($"The default outfit's kits could not be read. {error.Message}");
            return null;
        }
    }

    /// <summary>A creature assembled from its kit: the body fragment's skeleton wearing the kit's base parts.</summary>
    Task<Gta6PreviewModel> Gta6CreaturePreviewAsync(Gta6CreatureKit kit)
    {
        if (Game is not { Kind: GameKind.GtaVi } game || !Directory.Exists(game.Folder))
            throw new InvalidOperationException("No GTA VI game folder is open.");
        var keys = KeyStore.RequireRpf9();
        var database = Gta6Textures();
        var names = gta6BoneNames;
        return CachedGta6PreviewModel("kit:" + kit.Name, () =>
        {
            var creature = Gta6PedAssembly.Load(game.Folder, keys, kit.Name, kit.BaseParts, names);
            foreach (string issue in creature.Issues)
                System.Diagnostics.Trace.WriteLine($"{kit.Name}: {issue}");
            if (creature.Drawables.Count == 0)
                throw new InvalidDataException($"None of the parts of {kit.Name} were found.");
            return new Gta6PreviewModel(Gta6AnimationModel(creature, kit.Name, database), null, Gta6BoneNames.FromSkeletons([creature.Skeleton]));
        });
    }

    /// <summary>
    /// The creature kits the archive path list names, found in the background and found again when the list has grown.
    /// </summary>
    Task<IReadOnlyList<Gta6CreatureKit>> Gta6CreatureKitsAsync()
    {
        var names = KeyStore.Rpf9Names;
        if (gta6CreatureKits != null && ReferenceEquals(gta6CreatureKitSource.Names, names) && gta6CreatureKitSource.Count == (names?.Count ?? 0))
            return gta6CreatureKits;
        gta6CreatureKitSource = (names, names?.Count ?? 0);
        // The list keeps growing on this thread; the search reads the creature names copied from it.
        var creatureNames = names == null ? [] : names.Paths.Where(path =>
        {
            int start = path.LastIndexOf('/') + 1;
            return path.Length > start + 3 && path[start] is 'c' or 'C' && path[start + 1] is 'r' or 'R';
        }).ToArray();
        return gta6CreatureKits = Task.Run(() => Gta6CreatureKits.Find(creatureNames));
    }

    /// <summary>A model the user picked for the clip dictionary window, read in the background.</summary>
    async Task<Gta6PreviewModel> LoadGta6PreviewModelAsync(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } fileNode || !Gta6DrawableFile.IsDrawableKind(entry.Flags))
            throw new InvalidDataException($"{node.Name} is not a GTA VI model.");
        byte[] data = fileNode.Extract();
        var file = await Task.Run(() => Gta6DrawableFile.Load(data, flags, entry.Flags));
        var database = Gta6Textures();
        var names = gta6BoneNames;
        string label = Path.GetFileNameWithoutExtension(node.Name);
        if (Gta6PedBody(node.Name, file) is { } body && Game is { Kind: GameKind.GtaVi } game)
        {
            var keys = KeyStore.RequireRpf9();
            var bodyColours = Gta6PedColoursAsync();
            return await Task.Run(async () =>
            {
                bool female = body.Contains("female", StringComparison.Ordinal);
                var ped = Gta6PedAssembly.Load(game.Folder, keys, body, female ? Gta6PedAssembly.DefaultFemaleParts : Gta6PedAssembly.DefaultMaleParts, names);
                return new Gta6PreviewModel(Gta6PedAnimationModel(ped, label, database, await bodyColours, Gta6DefaultOutfit(game.Folder, keys, female)),
                    null, Gta6BoneNames.FromSkeletons([ped.Skeleton]));
            });
        }
        if (file.Drawables.Any(drawable => drawable.SkinBoneIds.Count > 0))
        {
            // A ped part is skinned to a body: men's and women's parts are named _m…1_ and _f…1_.
            bool female = label.Split('_').Any(token => token is ['f', _, '1']);
            var wearer = await Gta6DefaultPedTask(female);
            var colours = await Gta6PedColoursAsync();
            return await Task.Run(() => new Gta6PreviewModel(
                Gta6PedAnimationModel(Gta6PedAssembly.Assemble(node.Name, wearer.Skeleton, file.Drawables, names), label, database, colours), null,
                Gta6BoneNames.FromSkeletons([wearer.Skeleton])));
        }
        return await Task.Run(() => Gta6AnimationModel(node.Name, file, database) is { } model
            ? new Gta6PreviewModel(model, null, Gta6BoneNames.FromSkeletons(file.Drawables.Select(drawable => drawable.Skeleton)))
            : throw new InvalidDataException($"{node.Name} has no skeleton to play clips on."));
    }

    /// <summary>The vehicle models a <c>va_&lt;vehicle&gt;</c> dictionary is for, in the archive beside it.</summary>
    static IEnumerable<BrowserNode> Gta6SiblingModels(BrowserNode dictionaryNode)
    {
        foreach (string name in Gta6ClipMatch.CandidateModels(dictionaryNode.Name))
            if (dictionaryNode.Parent?.Children.FirstOrDefault(child => !child.IsContainer &&
                child.Name.Equals(name + ".zft", StringComparison.OrdinalIgnoreCase)) is { } sibling)
                yield return sibling;
    }

    static Gta6DrawableFile? TryLoadGta6Drawables(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong flags } entry } file || !Gta6DrawableFile.IsDrawableKind(entry.Flags))
            return null;
        try
        {
            return Gta6DrawableFile.Load(file.Extract(), flags, entry.Flags);
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            System.Diagnostics.Trace.WriteLine($"{node.Name} can't play animations. {error.Message}");
            return null;
        }
    }

    /// <summary>
    /// A GTA VI model as the animation player shows it: its drawables that have a skeleton, posed on the first one's, with
    /// the textures the install's texture database holds for them.
    /// </summary>
    internal static AnimationModel? Gta6AnimationModel(string name, Gta6DrawableFile file, Gta6TextureDatabase? database)
    {
        var drawables = file.Drawables.Where(drawable => drawable.Skeleton is { Bones.Count: > 0 }).ToArray();
        if (drawables.Length == 0 || drawables[0].Model.Skeleton is not { } skeleton)
            return null;
        return new AnimationModel(name, drawables.Select(drawable => drawable.Model).ToArray(), Gta6ModelTextures(name, drawables, database), skeleton);
    }

    internal static AnimationModel Gta6AnimationModel(Gta6Ped ped, string label, Gta6TextureDatabase? database) =>
        new(label, ped.Drawables, Gta6ModelTextures(label, ped.Sources, database), ped.ViewSkeleton);

    /// <summary>
    /// A ped of metaped parts as the animation player shows it, each part in its base colours (those the parts of
    /// <paramref name="outfit"/> give it, when it wears an outfit of its kits).
    /// </summary>
    static AnimationModel Gta6PedAnimationModel(Gta6Ped ped, string label, Gta6TextureDatabase? database, Gta6PedMaterials? colours,
        (IReadOnlyList<Gta6KitPart> Parts, IReadOnlyList<uint> Kits)? outfit = null) =>
        new(label, ped.Drawables, Gta6PedTextures(label, ped, database, colours, outfit), ped.ViewSkeleton);

    /// <summary>
    /// The base colours of a ped's parts (<see cref="Gta6PedMaterials.Apply(Gta6Ped, Gta6TextureDatabase, int, IEnumerable{Gta6KitPart}, IEnumerable{uint})"/>),
    /// decoded here so that a ped assembled in the background shows without decoding on the interface thread. The texture
    /// database's own textures are not used: a part shader's first texture is a mask, not its colours.
    /// </summary>
    static TextureLookup Gta6PedTextures(string label, Gta6Ped ped, Gta6TextureDatabase? database, Gta6PedMaterials? colours,
        (IReadOnlyList<Gta6KitPart> Parts, IReadOnlyList<uint> Kits)? outfit = null)
    {
        var textures = new TextureLookup([]);
        if (database != null && colours != null)
        {
            try
            {
                textures.Add(colours.Apply(ped, database, ModelViewerWindow.Gta6DatabaseTextureSize, outfit?.Parts, outfit?.Kits));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"{label}: the ped's colours could not be read. {error.Message}");
            }
        }
        foreach (var drawable in ped.Drawables)
        {
            if (drawable.EmbeddedTextures != null)
                textures.Add(drawable.EmbeddedTextures);
            foreach (var shader in drawable.Shaders)
                if (shader.DiffuseTexture is { } texture)
                    textures.FindComponent(texture, drawable, drawable);
        }
        return textures;
    }

    /// <summary>
    /// The textures of a model's drawables: those they embed and the diffuse textures the texture database holds, decoded
    /// here so that a model read in the background shows without decoding on the interface thread.
    /// </summary>
    internal static TextureLookup Gta6ModelTextures(string name, IReadOnlyList<Gta6Drawable> drawables, Gta6TextureDatabase? database)
    {
        var textures = new TextureLookup([]);
        if (database != null)
        {
            try
            {
                textures.Add(ModelViewerWindow.ReadGta6DatabaseTextures(drawables, database));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"{name}: the texture database could not be read. {error.Message}");
            }
        }
        foreach (var drawable in drawables)
        {
            if (drawable.Model.EmbeddedTextures != null)
                textures.Add(drawable.Model.EmbeddedTextures);
            foreach (var shader in drawable.Model.Shaders)
                if (shader.DiffuseTexture is { } texture)
                    textures.FindComponent(texture, drawable.Model, drawable.Model);
        }
        return textures;
    }

    /// <summary>The default man or woman, assembled once per game in the background from the body fragment and the base parts.</summary>
    Task<Gta6Ped> Gta6DefaultPedTask(bool female)
    {
        if (Game is not { Kind: GameKind.GtaVi } game || !Directory.Exists(game.Folder))
            return Task.FromException<Gta6Ped>(new InvalidOperationException("No GTA VI game folder is open."));
        if (!ReferenceEquals(gta6DefaultPedGame, game))
        {
            gta6DefaultPeds.Clear();
            gta6DefaultPedGame = game;
        }
        if (!gta6DefaultPeds.TryGetValue(female, out var task) || task.IsFaulted)
        {
            var keys = KeyStore.RequireRpf9();
            var names = gta6BoneNames;
            var textures = Gta6Textures();
            gta6DefaultPeds[female] = task = Task.Run(() =>
            {
                var ped = Gta6PedAssembly.LoadDefault(game.Folder, keys, female, names, textures);
                foreach (string issue in ped.Issues)
                    System.Diagnostics.Trace.WriteLine($"{ped.Name}: {issue}");
                return ped;
            });
        }
        return task;
    }

    Gta6Ped? Gta6DefaultPed(bool female) =>
        Game is { Kind: GameKind.GtaVi } game && Directory.Exists(game.Folder) ? Gta6DefaultPedTask(female).GetAwaiter().GetResult() : null;

    /// <summary>
    /// Asks for a GTA VI model to play clips on: one from the archive beside the clips, or a loose file. A ped part is
    /// worn on the default body of its sex, and a ped body fragment wears the default parts. Null when cancelled.
    /// </summary>
    AnimationModel? PickGta6AnimationModel(Window owner, BrowserNode context) =>
        PickGta6ModelNode(owner, context) is { } node
            ? LoadGta6AnimationModel(node) ?? throw new InvalidDataException($"{node.Name} has no skeleton to play clips on.") : null;

    /// <summary>Asks for a GTA VI model file, offering those near the clips first. Null when cancelled.</summary>
    BrowserNode? PickGta6ModelNode(Window owner, BrowserNode context)
    {
        var picker = new GameFilePickerWindow(null, new GameFilePickerOptions(Text("Ui.Picker.ModelTitle"), Gta6ModelExtensions,
            $"{Text("Ui.Picker.ModelFilter")} (*.zft;*.zdr;*.zdd)|*.zft;*.zdr;*.zdd"), NearbyFiles(context, Gta6ModelExtensions, Game?.Folder))
            { Owner = owner };
        if (picker.ShowDialog() != true || picker.SelectedPath is not { } path)
            return null;
        return NodeAt(path) ?? throw new InvalidDataException($"Could not read the model at {path}.");
    }

    AnimationModel? LoadGta6AnimationModel(BrowserNode node)
    {
        Gta6DrawableFile file;
        if (node is Rpf9FileNode)
            file = TryLoadGta6Drawables(node) ?? throw new InvalidDataException($"{node.Name} is not a GTA VI model.");
        else
            throw new InvalidDataException($"{node.Name} is not in a GTA VI archive.");
        if (Gta6PedBody(node.Name, file) is { } body && Game is { Kind: GameKind.GtaVi } game)
        {
            bool female = body.Contains("female", StringComparison.Ordinal);
            var keys = KeyStore.RequireRpf9();
            return Gta6PedAnimationModel(Gta6PedAssembly.Load(game.Folder, keys, body,
                female ? Gta6PedAssembly.DefaultFemaleParts : Gta6PedAssembly.DefaultMaleParts, gta6BoneNames),
                Path.GetFileNameWithoutExtension(node.Name), Gta6Textures(), Gta6PedColoursAsync().GetAwaiter().GetResult(),
                Gta6DefaultOutfit(game.Folder, keys, female));
        }
        if (file.Drawables.Any(drawable => drawable.SkinBoneIds.Count > 0))
        {
            // A ped part is skinned to a body: men's and women's parts are named _m…1_ and _f…1_.
            bool female = Path.GetFileNameWithoutExtension(node.Name).Split('_').Any(token => token is ['f', _, '1']);
            if (Gta6DefaultPed(female) is { } ped)
                return Gta6PedAnimationModel(Gta6PedAssembly.Assemble(node.Name, ped.Skeleton, file.Drawables, gta6BoneNames), node.Name,
                    Gta6Textures(), Gta6PedColoursAsync().GetAwaiter().GetResult());
        }
        return Gta6AnimationModel(node.Name, file, Gta6Textures());
    }

    /// <summary>
    /// The body fragment's name when a file is one of the two default ped bodies, which hold the full skeleton but no mesh.
    /// </summary>
    static string? Gta6PedBody(string fileName, Gta6DrawableFile file)
    {
        string name = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        return name is Gta6ClipMatch.DefaultMaleBody or Gta6ClipMatch.DefaultFemaleBody && file.Kind == Gta6DrawableFile.FragmentKind &&
            file.Drawables.FirstOrDefault()?.Skeleton is { Bones.Count: > 100 } ? name : null;
    }

    /// <summary>Load animation for a GTA VI model: a clip dictionary from its archive or a loose file.</summary>
    LoadedAnimation? PickGta6Animation(Window owner, BrowserNode context)
    {
        var picker = new GameFilePickerWindow(null, new GameFilePickerOptions(Text("Ui.Picker.AnimationTitle"), [".zcd", ".zad"],
            $"{Text("Ui.Picker.ClipFilter")} (*.zcd;*.zad)|*.zcd;*.zad"), NearbyFiles(context, [".zcd", ".zad"], Game?.Folder)) { Owner = owner };
        if (picker.ShowDialog() != true || picker.SelectedPath is not { } path)
            return null;
        var node = NodeAt(path) ?? throw new InvalidDataException($"Could not read {path}.");
        if (node is Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6AnimationDictionary.ResourceKind, ResourceFlags: ulong sectionFlags } } section)
            return new LoadedAnimation(node.Name, Gta6Clips: Gta6ClipDictionary.FromAnimations(Gta6AnimationDictionary.Load(section.Extract(), sectionFlags)));
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6ClipDictionary.ResourceKind, ResourceFlags: ulong flags } } file)
            throw new InvalidDataException($"{node.Name} is not a GTA VI clip dictionary.");
        var dictionary = Gta6ClipDictionary.Load(file.Extract(), flags);
        return new LoadedAnimation(node.Name, Gta6Clips: Gta6Cutscene.IsTake(dictionary) ? AttachGta6Sections(node, dictionary) : dictionary);
    }

    /// <summary>
    /// The model viewer for a GTA VI model, ready to play clips: a vehicle lists the clips of the <c>va_&lt;vehicle&gt;</c>
    /// dictionary beside it, a default ped body wears the base parts, and Load animation reads any clip dictionary.
    /// </summary>
    ModelViewerWindow CreateGta6ModelViewer(BrowserNode node, Gta6DrawableFile file, TextureDictionary? databaseTextures = null)
    {
        if (Gta6PedBody(node.Name, file) is { } body && Game is { Kind: GameKind.GtaVi } game && KeyStore.Rpf9 is { } keys)
        {
            var cursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                bool female = body.Contains("female", StringComparison.Ordinal);
                // A body wears the parts of the packs.rpf it was opened from, as modded there.
                var ped = Gta6PedAssembly.Load(game.Folder, keys, body, female ? Gta6PedAssembly.DefaultFemaleParts : Gta6PedAssembly.DefaultMaleParts,
                    gta6BoneNames, Gta6PacksOf(node));
                var colours = Gta6PedColoursAsync().GetAwaiter().GetResult();
                var textures = Gta6PedTextures(node.Name, ped, Gta6Textures(), colours, Gta6DefaultOutfit(game.Folder, keys, female));
                var pedViewer = new ModelViewerWindow(node.Name, ped.Drawables, textures, settings) { Owner = Application.Current.MainWindow };
                pedViewer.Title = $"{node.Name} · {string.Join(", ", ped.Parts)} - GTA VI Model Viewer";
                pedViewer.ShowAllModels();
                pedViewer.ConfigureAnimationLoading(owner => PickGta6Animation(owner, node));
                StatusMessage = $"{node.Name}: the body's {ped.Skeleton.Bones.Count:N0}-bone skeleton wearing {ped.Parts.Count} base parts " +
                    $"({ped.BoundBones:N0} bones bound, {ped.ProxyBones:N0} garment bones following the body).";
                return pedViewer;
            }
            catch (Exception error) when (IsAnimationLoadError(error))
            {
                StatusMessage = $"Can't dress {node.Name}. {error.Message}";
            }
            finally
            {
                Mouse.OverrideCursor = cursor;
            }
        }
        var viewer = new ModelViewerWindow(node.Name, file, settings, databaseTextures) { Owner = Application.Current.MainWindow };
        if (node is Rpf9FileNode model)
            viewer.ReplaceEmbeddedInGame = Gta6TextureReplace(model, root: -1);
        if (file.Kind == Gta6DrawableFile.FragmentKind)
            ConfigureGta6VehicleAnimation(node, viewer);
        viewer.ConfigureAnimationLoading(owner => PickGta6Animation(owner, node));
        return viewer;
    }

    /// <summary>A vehicle's <c>va_&lt;vehicle&gt;.zcd</c> beside it: every clip is listed, ready to play.</summary>
    void ConfigureGta6VehicleAnimation(BrowserNode node, ModelViewerWindow viewer)
    {
        string model = Path.GetFileNameWithoutExtension(node.Name);
        foreach (string suffix in (string[])["_hi", "_mid"])
            if (model.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                model = model[..^suffix.Length];
        string dictionaryName = $"va_{model}.zcd";
        if (node.Parent?.Children.FirstOrDefault(candidate => candidate.Name.Equals(dictionaryName, StringComparison.OrdinalIgnoreCase)) is not
            Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6ClipDictionary.ResourceKind, ResourceFlags: ulong flags } } sibling)
            return;
        try
        {
            viewer.ConfigureGta6Clips(dictionaryName, Gta6ClipDictionary.Load(sibling.Extract(), flags), autoPlay: false);
        }
        catch (Exception error) when (IsAnimationLoadError(error))
        {
            StatusMessage = $"Can't load {dictionaryName}. {error.Message}";
        }
    }
}
