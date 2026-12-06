using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    public ICommand CutsceneCatalogCommand { get; }

    void ShowCutsceneCatalog()
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game || LegacyArchives is not { } archives)
            return;
        new IvCutsceneCatalogWindow(game.Folder, archives.Open, OpenCatalogCutscene)
            { Owner = Application.Current.MainWindow }.Show();

        string OpenCatalogCutscene(Window owner, string path)
        {
            if (FindNode(path) is not { IsContainer: false } node)
                return $"Could not find {Path.GetFileName(path)} in its cutscene archive.";
            string result = $"Opened {node.Name}.";
            return TryOpenIvCutscene(node, owner, error => result = error) ? result : "The cutscene is unavailable.";
        }
    }

    bool TryOpenIvCutscene(BrowserNode node, Window? owner = null, Action<string>? reportError = null)
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game ||
            !node.Name.EndsWith(".cut", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            byte[] source = ReadBytes(node) ?? throw new InvalidDataException("Could not read the cutscene definition.");
            var document = IvCutscene.LoadDocument(source);
            var scenes = document.Sections;
            var camcorder = new Lazy<IvCutsceneCamcorderTextures?>(() => document.CamcorderCues.Count == 0 ? null :
                IvCutsceneCamcorderTextures.Load(game.Folder));
            var archives = LegacySessionFor(node) ?? LegacyArchives;
            string parent = Path.GetRelativePath(game.Folder, node.Parent?.DisplayPath ?? game.Folder).Replace('\\', '/');
            var episode = IvCutscene.Episodes.FirstOrDefault(candidate => candidate.CutsArchive.Equals(parent, StringComparison.OrdinalIgnoreCase))
                ?? IvCutscene.Episodes[0];
            var sharedVehicleTextures = new Lazy<string?>(() => archives == null ? null :
                IvCutscene.FindSharedVehicleTextureArchive(game.Folder, episode, archives.Open));
            new IvCutsceneWindow(node.Name, scenes, LoadSection, PreviewParticipant, PreviewSection, PlayCutscene)
                { Owner = owner ?? Application.Current.MainWindow }.Show();

            WadFile LoadSection(string name)
            {
                var member = node.Parent?.Children.FirstOrDefault(item => !item.IsContainer && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                byte[] bytes = member == null ? throw new InvalidDataException($"{name} is missing beside {node.Name}.") :
                    ReadBytes(member) ?? throw new InvalidDataException($"Could not read {name}.");
                return WadFile.Load(bytes);
            }

            CutsceneActor ResolveParticipant(IvCutsceneSection section, IvCutsceneParticipant participant, WadFile dictionary)
            {
                if (archives == null)
                    throw new InvalidDataException("No GTA IV archive session is available for the cutscene models.");

                Drawable drawable;
                TextureLookup textures;
                bool assembled = participant.IsPlayer;
                IvCutsceneOutfit? outfit = null;
                if (participant.IsPlayer)
                    (drawable, textures, _) = LoadIvPlayerActor(IvActorArchivePath(game, episode.Player.ArchivePath), archives, episode.Player);
                else
                {
                    var prop = IvCutscene.LoadProp(game.Folder, episode, participant, archives.Open, archives.FindPlacementName);
                    drawable = prop.Model;
                    assembled = prop.AssembledComponents;
                    outfit = prop.Outfit;
                    IEnumerable<(string Name, Func<byte[]> Load)> candidates = prop.TexturePath is { } path
                        ? [(path, () => LegacyPath.Extract(Path.Combine(prop.ArchivePath, path), archives.Open))] : [];
                    if (prop.UsesSharedVehicleTextures && sharedVehicleTextures.Value is { } shared)
                        candidates = candidates.Concat(IvSharedVehicleTextureCandidates(shared, archives));
                    textures = new TextureLookup(candidates, data => WtdTextureDictionary.Load(data).Dictionary);
                }
                var motion = section.BindMotion(dictionary, participant, drawable.Skeleton, drawable.Shaders.Count);
                return new CutsceneActor(drawable, textures, motion.Duration, motion.Skeleton, motion.Model, assembled, outfit,
                    motion.MaterialAnimations);
            }

            string PreviewParticipant(Window owner, IvCutsceneSection section, IvCutsceneParticipant participant, WadFile dictionary)
            {
                var actor = ResolveParticipant(section, participant, dictionary);
                var animation = section.FindClip(dictionary, participant.Clip) ?? section.FindClip(dictionary, participant.SecondaryClip) ??
                    actor.MaterialAnimations.MaxBy(material => material.Animation.Duration)?.Animation ??
                    throw new InvalidDataException($"{section.WadName} has no clip named {participant.Clip}.");
                if (!actor.IsAnimated)
                    return $"{participant.Clip} has no supported motion for {participant.Model}.";

                float duration = section.FindClip(dictionary, section.CameraClip) is { Duration: > 0 } camera ? camera.Duration : actor.Duration;
                string title = $"{node.Name} · {participant.Model}";
                var viewport = settings.GetIvAnimationViewport(game);
                var model = actor.Outfit == null
                    ? new ModelViewerWindow(title, [actor.Model], actor.Textures, settings, viewport)
                    : new ModelViewerWindow(title, [actor], settings, participant.Clip, duration, cameraMotion: null, animationViewport: viewport);
                model.Owner = owner;
                if (actor.Outfit == null)
                    model.ConfigureIvActorAnimation(animation, actor.SkeletonMotion, assembled: actor.Assembled,
                        timelineDuration: duration, label: participant.Clip, modelMotion: actor.ModelMotion,
                        materialAnimations: actor.MaterialAnimations);
                model.Show();
                string summary = $"{participant.Clip} · {(actor.SkeletonMotion?.MatchedTrackCount ?? 0):N0} matched bone tracks";
                if (participant.IsPlayer)
                    summary += " · Default player outfit";
                else if (actor.Outfit != null)
                    summary += $" · {participant.Variations.Count:N0} outfit cues";
                else if (actor.Assembled)
                    summary += $" · {actor.Model.Parts.Count + 1:N0} components";
                if (actor.MaterialAnimations.Count > 0)
                    summary += $" · {actor.MaterialAnimations.Count:N0} animated {(actor.MaterialAnimations.Count == 1 ? "material" : "materials")}";
                return actor.ModelMotion == null ? summary : summary + " · Model motion";
            }

            string PreviewSection(Window owner, IvCutsceneSection section, WadFile dictionary)
            {
                var before = scenes.TakeWhile(item => !ReferenceEquals(item, section));
                TimeSpan cue = scenes[0].AudioName is { Length: > 0 } || document.CamcorderCues.Count > 0
                    ? IvCutsceneAudio.GetCueTime(before, TryLoadSection) : TimeSpan.Zero;
                var scene = ResolveScene(section, dictionary, cue);
                OpenSection(owner, $"{node.Name} · {section.AnimationDictionary}", scene);
                return scene.Status;
            }

            async Task<string> PlayCutscene(Window owner, Action<string> report, CancellationToken cancellationToken)
            {
                string directory = node.Parent?.DisplayPath ?? game.Folder;
                var (ready, unavailable) = await Task.Run(Prepare, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (ready.Count == 0)
                    return unavailable ?? "This cutscene has no timed sections.";

                var first = ready[0];
                var viewer = OpenSection(owner, node.Name, first);
                int next = 1;
                viewer.PlayCutsceneSequence(() =>
                {
                    if (next == ready.Count)
                    {
                        report(unavailable == null ? "Cutscene playback finished." : $"Cutscene playback finished · {unavailable}");
                        return null;
                    }
                    var scene = ready[next++];
                    report(PlaybackStatus(scene));
                    return scene;
                }, report);
                return PlaybackStatus(first);

                string PlaybackStatus(CutsceneScene scene) => unavailable == null ? $"{scene.Name} · {scene.Status}" :
                    $"{scene.Name} · {scene.Status} · {unavailable}";

                (IReadOnlyList<CutsceneScene> Ready, string? Unavailable) Prepare()
                {
                    var prepared = new List<CutsceneScene>();
                    int skipped = 0;
                    string? lastError = null;
                    TimeSpan cue = TimeSpan.Zero;
                    for (int i = 0; i < scenes.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var section = scenes[i];
                        try
                        {
                            string path = Path.Combine(directory, section.WadName);
                            byte[] bytes = Directory.Exists(directory) ? File.ReadAllBytes(path) :
                                LegacyPath.Extract(path, archives != null ? archives.Open : file => LegacyArchive.Open(file));
                            var dictionary = WadFile.Load(bytes);
                            TimeSpan start = cue;
                            if (section.FindClip(dictionary, section.CameraClip) is { } camera)
                                cue += TimeSpan.FromMilliseconds(Math.Truncate(camera.Duration * 1000d));
                            var scene = ResolveScene(section, dictionary, start, cancellationToken);
                            foreach (var actor in scene.Actors)
                                actor.Textures.PreloadDictionaries(cancellationToken);
                            prepared.Add(scene with
                            {
                                Name = $"Section {i + 1:N0} of {scenes.Count:N0} · {section.AnimationDictionary}",
                            });
                        }
                        catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
                        {
                            skipped++;
                            lastError = $"{section.WadName} · {error.Message}";
                        }
                    }

                    string count = skipped == 1 ? "1 section unavailable" : $"{skipped:N0} sections unavailable";
                    cancellationToken.ThrowIfCancellationRequested();
                    if (prepared.Count > 0)
                        _ = camcorder.Value;
                    return (prepared, skipped == 0 ? null : $"{count} · {lastError}");
                }
            }

            ModelViewerWindow OpenSection(Window owner, string title, CutsceneScene scene)
            {
                var model = new ModelViewerWindow(title, scene.Actors, settings, scene.Name, scene.Duration, scene.Camera,
                    settings.GetIvAnimationViewport(game)) { Owner = owner };
                if (camcorder.Value is { } textures)
                    model.ConfigureCutsceneCamcorder(document.CamcorderCues, textures, scene.StartTime);
                if (archives != null && scenes[0].AudioName is { Length: > 0 } soundtrack)
                {
                    model.ConfigureCutsceneAudio(() => IvCutsceneAudio.Load(game.Folder, episode, soundtrack, archives.Open,
                        archives.AudioTrackNames), scene.StartTime);
                }
                model.Show();
                return model;
            }

            CutsceneScene ResolveScene(IvCutsceneSection section, WadFile dictionary, TimeSpan cue, CancellationToken cancellationToken = default)
            {
                var actors = new List<CutsceneActor>();
                string? firstError = null;
                foreach (var participant in section.Participants)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        actors.Add(ResolveParticipant(section, participant, dictionary));
                    }
                    catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
                    {
                        firstError ??= error.Message;
                    }
                }
                var camera = section.FindClip(dictionary, section.CameraClip);
                float duration = camera is { Duration: > 0 } ? camera.Duration : actors.Select(actor => actor.Duration).DefaultIfEmpty().Max();
                if (duration <= 0)
                    throw new InvalidDataException(firstError ?? "This section has no timed animation clips.");

                WadCameraMotion? cameraMotion = null;
                string? cameraError = null;
                if (camera != null)
                {
                    try { cameraMotion = WadCameraMotion.Bind(dictionary, camera); }
                    catch (InvalidDataException error) { cameraError = error.Message; }
                }
                if (actors.Count == 0 && cameraMotion == null)
                    throw new InvalidDataException(firstError ?? cameraError ?? "No participants found for this section.");
                int moving = actors.Count(actor => actor.IsAnimated);
                string summary = $"{actors.Count:N0} of {section.Participants.Count:N0} participants · {moving:N0} animated";
                if (firstError != null)
                    summary += $" · {firstError}";
                if (cameraError != null)
                    summary += $" · {cameraError}";
                return new CutsceneScene(section.AnimationDictionary, actors, duration, cameraMotion, cue, summary);
            }

            WadFile? TryLoadSection(string name)
            {
                try { return LoadSection(name); }
                catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error)) { return null; }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            string message = $"Can't open {node.Name}. {error.Message}";
            if (reportError == null)
                StatusMessage = message;
            else
                reportError(message);
        }
        return true;
    }
}
