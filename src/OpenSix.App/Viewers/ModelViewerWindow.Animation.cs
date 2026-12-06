using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.App.Services;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

/// <summary>A model chosen to play animations on: the drawables to show and the skeleton they share.</summary>
internal sealed record AnimationModel(string Name, IReadOnlyList<Drawable> Drawables, TextureLookup Textures, Skeleton Skeleton);

/// <summary>An animation dictionary loaded for a model: GTA V clips, GTA IV WAD animations or GTA VI clips.</summary>
internal sealed record LoadedAnimation(string Name, YcdFile? Clips = null, WadFile? Animations = null,
    OpenSix.Core.Formats.Gta6.Gta6ClipDictionary? Gta6Clips = null);

/// <summary>
/// The model viewer's animation player: the shared transport, the clip list of the loaded dictionary, and the actions that
/// change the model or load another dictionary without closing the viewer.
/// </summary>
public partial class ModelViewerWindow
{
    /// <summary>A clip the transport lists: its label, timeline and how it drives a skeleton.</summary>
    sealed record AnimationClip(string Label, AnimationTimeline Timeline, Func<Skeleton, VehiclePose.ReadLocalPose?> Bind, object Source)
    {
        public override string ToString() => Label;
    }

    VehiclePose? vehiclePose;
    // The models the scene was last built from, whose meshes are attached to the pose.
    Entry[]? posedEntries;
    bool vehiclePoseActive;
    Skeleton? animationSkeleton;
    AnimationClip? currentClip;
    string? animationModelName, animationDictionaryName;
    Func<Window, AnimationModel?>? chooseAnimationModel;
    Func<Window, LoadedAnimation?>? loadAnimation;
    Action? showClipList;

    bool HasAnimation => vehiclePose != null || ivModelMotion != null || ivMaterialPlayback != null || cutscenePlayback != null;

    /// <summary>The skeleton clips bind to: a ped's shared skeleton, or the selected model's own.</summary>
    Skeleton? PoseSkeleton => animationSkeleton ?? (Current?.Skeleton is { Bones.Count: > 0 } own ? own
        : entries.Select(entry => entry.Drawable.Skeleton).FirstOrDefault(skeleton => skeleton is { Bones.Count: > 0 }));

    void InitializeTransport()
    {
        AnimationToolsHost.Child = null;
        Transport.Tools = AnimationTools;
        Transport.FollowsDisplay = true;
        Transport.Repeat = settings.WadAnimationRepeat;
        Transport.RepeatChanged += repeat =>
        {
            settings.WadAnimationRepeat = repeat;
            settings.Save();
        };
        Transport.CanPlay = () => HasAnimation && !damagedView && !waitingForCutsceneAudio;
        Transport.PositionChanged += _ =>
        {
            if (!HasAnimation || damagedView)
                return;
            if (!ApplyVehiclePose())
                return;
            if (!Transport.IsPlaying)
                overlays.UpdateAnimatedGeometry(moving: false);
        };
        Transport.PlayingChanged += playing =>
        {
            overlays.UpdateAnimatedGeometry(moving: playing);
            if (!playing)
                PauseCutsceneAudio();
        };
        Transport.Seeked += SeekCutsceneAudio;
        Transport.SpeedChanged += _ => SeekCutsceneAudio();
        Transport.SyncPosition = CutsceneAudioElapsed;
        Transport.Ended = AdvanceCutsceneScene;
        Transport.ClipChanged += clip =>
        {
            if (clip is AnimationClip selected)
                SelectAnimationClip(selected, play: true);
            ViewportHost.Focus();
        };
        Closed += (_, _) => Transport.Pause();
        PreviewKeyDown += (_, e) =>
        {
            if (!e.Handled && HasAnimation)
                Transport.HandleKey(e);
        };
    }

    void ConfigureModelAnimation(VehiclePose? pose, string name, AnimationTimeline timeline)
    {
        vehiclePose = pose;
        Transport.SetTimeline(name, timeline);
        Transport.Visibility = Visibility.Visible;
        BuildScene(resetCamera: false);
    }

    /// <summary>The vehicle viewer's <c>va_&lt;model&gt;.ycd</c>: every clip is listed, ready to play.</summary>
    internal void ConfigureVehicleAnimation(string dictionaryName, YcdFile dictionary) =>
        ConfigureYcdClips(dictionaryName, dictionary, autoPlay: false);

    /// <summary>
    /// Lists every segment of a clip dictionary in the transport and selects the first that fits the model.
    /// Returns how well that segment fits, or null when no segment drives any of the model's bones.
    /// </summary>
    internal YcdSkeletonMatch? ConfigureYcdClips(string dictionaryName, YcdFile dictionary, bool autoPlay, Skeleton? skeleton = null,
        string? modelName = null)
    {
        if (skeleton != null)
            animationSkeleton = skeleton;
        if (modelName != null)
            animationModelName = modelName;
        animationDictionaryName = dictionaryName;
        if (PoseSkeleton is not { } poseSkeleton)
            return null;
        var segments = YcdClipSegment.List(dictionary);
        if (YcdModelMatch.BestSegment(segments, poseSkeleton) is not { } match)
            return null;
        var clips = segments.Select(segment => new AnimationClip(SegmentLabel(segment), segment.Timeline,
            bones => VehiclePose.CreateYcdSampler(bones, segment.Part), segment)).ToArray();
        currentWadAnimation = null;
        Transport.SetClips(clips, null);
        Transport.Visibility = Visibility.Visible;
        SelectAnimationClip(clips.First(clip => ReferenceEquals(clip.Source, match.Segment)), autoPlay);
        return match;
    }

    static string SegmentLabel(YcdClipSegment segment) => segment.Clip.Parts.Count == 1 ? segment.Clip.Name
        : string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.Segment"), segment.Clip.Name, segment.PartIndex + 1);

    /// <summary>Plays a clip dictionary segment chosen in the clip list window.</summary>
    internal string? PlayYcdPart(YcdClipPart part)
    {
        if (Transport.ClipItems?.OfType<AnimationClip>().FirstOrDefault(clip => clip.Source is YcdClipSegment segment &&
            ReferenceEquals(segment.Part, part)) is not { } clip)
            return null;
        SelectAnimationClip(clip, play: true);
        Activate();
        return clip.Label;
    }

    void SelectAnimationClip(AnimationClip clip, bool play)
    {
        bool wasPlaying = Transport.IsPlaying;
        VehiclePose? pose = null;
        string? issue = null;
        try
        {
            if (PoseSkeleton is { } skeleton && clip.Bind(skeleton) is { } reader)
                pose = new VehiclePose(skeleton, reader);
        }
        catch (InvalidDataException error)
        {
            issue = error.Message;
        }
        currentClip = clip;
        if (clip.Source is WadAnimation wad)
        {
            currentWadAnimation = wad;
            ConfigureIvModelMotion(null, null);
        }
        Transport.ShowClip(clip);
        Transport.SetTimeline(clip.Label, clip.Timeline);
        // Another clip of the skeleton on display only changes what poses it: the meshes stay as they are, attached to it.
        if (pose != null && vehiclePose?.Skeleton == pose.Skeleton && clip.Source is not WadAnimation && ReferenceEquals(posedEntries, entries))
        {
            vehiclePose.Reader = pose.Reader;
            pose = vehiclePose;
        }
        else
        {
            vehiclePose = pose;
            BuildScene(resetCamera: false);
        }
        if (pose == null)
        {
            Transport.Pause();
            Transport.SetStatus(issue ?? string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.NoMatch"),
                clip.Label, ModelLabel));
            return;
        }
        if (ApplyVehiclePose())
            overlays.UpdateAnimatedGeometry(moving: false);
        if (play || wasPlaying)
            Transport.Play(1);
    }

    /// <summary>Shows every listed model at once, as a ped's body parts must be.</summary>
    internal void ShowAllModels()
    {
        if (entries.Length < 2)
            return;
        ApplyMultipleRendering(true);
        foreach (var entry in entries)
            entry.IsShown = true;
        if (FindDisplayItem("Render multiple models") is { } item)
            item.IsChecked = true;
        MultipleRenderingChoice.IsChecked = true;
        BuildScene(resetCamera: true);
    }

    /// <summary>
    /// A component ped's drawable dictionary holds every body part variation; animations play on its default look, so a
    /// viewer showing one part switches to the parts the ped wears by default.
    /// </summary>
    void ShowPedOutfit()
    {
        if (multipleRendering || entries.Length < 2)
            return;
        var outfit = PedComponents.DefaultOutfit(entries.Select(entry => entry.Drawable)).ToHashSet();
        if (outfit.Count < 2)
            return;
        ApplyMultipleRendering(true);
        foreach (var entry in entries)
            entry.IsShown = outfit.Contains(entry.Drawable);
        if (FindDisplayItem("Render multiple models") is { } item)
            item.IsChecked = true;
        MultipleRenderingChoice.IsChecked = true;
        BuildScene(resetCamera: true);
    }

    /// <summary>Lets Change model pick another model for the clip dictionary that is playing.</summary>
    internal void ConfigureAnimationModelChooser(Func<Window, AnimationModel?> choose)
    {
        chooseAnimationModel = choose;
        ChangeAnimationModel.Visibility = Visibility.Visible;
    }

    /// <summary>Lets the viewer load a YCD or WAD for the model on display.</summary>
    internal void ConfigureAnimationLoading(Func<Window, LoadedAnimation?> load)
    {
        loadAnimation = load;
        LoadAnimationButton.Visibility = Visibility.Visible;
        HudLoadAnimation.Content = $"[ {InterfaceLocalization.Text("Ui.Animation.LoadAnimation").TrimEnd('…', '.')} ]";
        HudLoadAnimation.Visibility = Visibility.Visible;
    }

    /// <summary>Shows the whole dictionary in its inspector window.</summary>
    internal void ConfigureClipList(Action show)
    {
        showClipList = show;
        AnimationClipList.Visibility = Visibility.Visible;
    }

    void AnimationClipList_Click(object sender, RoutedEventArgs e) => showClipList?.Invoke();

    void ChangeAnimationModel_Click(object sender, RoutedEventArgs e)
    {
        if (chooseWadActor != null && currentWadAnimation != null)
        {
            ChangeWadActor();
            return;
        }
        if (chooseAnimationModel == null)
            return;
        int resumeDirection = Transport.Direction;
        Transport.Pause();
        try
        {
            if (chooseAnimationModel(this) is not { } model)
                return;
            ShowAnimationModel(model);
        }
        catch (Exception error) when (IsAnimationError(error))
        {
            MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (resumeDirection != 0 && IsLoaded)
                Transport.Play(resumeDirection);
        }
    }

    /// <summary>Replaces the model on display, keeping the clip and position.</summary>
    void ShowAnimationModel(AnimationModel model)
    {
        double position = Transport.Position;
        sceneReady = false;
        entries = model.Drawables.Select(drawable => new Entry(drawable)).ToArray();
        textures = model.Textures;
        foreach (var drawable in model.Drawables)
            if (drawable.EmbeddedTextures != null)
                textures.Add(drawable.EmbeddedTextures);
        animationSkeleton = model.Skeleton;
        animationModelName = model.Name;
        Drawables.ItemsSource = entries;
        Drawables.SelectedIndex = 0;
        Title = animationDictionaryName == null ? $"{model.Name} - OpenSix Model Viewer"
            : $"{animationDictionaryName} · {model.Name} - OpenSix Model Viewer";
        ApplyMultipleRendering(entries.Length > 1);
        foreach (var entry in entries)
            entry.IsShown = true;
        MultipleRenderingChoice.IsChecked = entries.Length > 1;
        sceneReady = true;
        if (currentClip == null)
        {
            BuildScene(resetCamera: true);
            return;
        }
        SelectAnimationClip(currentClip, play: false);
        Transport.Seek(position);
        FrameVisible();
    }

    void LoadAnimation_Click(object sender, RoutedEventArgs e)
    {
        if (loadAnimation == null)
            return;
        int resumeDirection = Transport.Direction;
        Transport.Pause();
        try
        {
            if (loadAnimation(this) is not { } loaded)
            {
                if (resumeDirection != 0)
                    Transport.Play(resumeDirection);
                return;
            }
            ShowPedOutfit();
            string? summary = loaded switch
            {
                { Clips: { } clips } => ConfigureYcdClips(loaded.Name, clips, autoPlay: true) is { } match ? PlayingSummary(match) : null,
                { Animations: { } wad } => ConfigureLoadedWad(wad),
                { Gta6Clips: { } gta6 } => ConfigureGta6Clips(loaded.Name, gta6, autoPlay: true) is { } fit ? PlayingSummary(fit) : null,
                _ => null,
            };
            if (summary == null)
                MessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.NoMatch"),
                    loaded.Name, ModelLabel), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            else
                Status.Content = summary;
        }
        catch (Exception error) when (IsAnimationError(error))
        {
            MessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.Failed"),
                Title, error.Message), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The status line for a clip that plays: the clip, the model and how many animated bones it has.</summary>
    internal string PlayingSummary(YcdSkeletonMatch match) =>
        string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.Playing"), currentClip?.Label ?? match.Segment.Clip.Name,
            ModelLabel, match.MatchedBones, match.AnimatedBones);

    string ModelLabel => animationModelName ?? SelectedEntry?.Title ?? Title;

    string? ConfigureLoadedWad(WadFile dictionary)
    {
        if (PoseSkeleton is not { } skeleton)
            return null;
        var playable = dictionary.Animations.Where(animation => animation is { FrameCount: > 0, Duration: > 0, Sequences.Count: > 0 })
            .Select(animation => (Animation: animation, Binding: dictionary.BindActor(animation, skeleton)))
            .FirstOrDefault(row => row.Binding.MatchedTrackCount > 0);
        if (playable.Animation == null)
            return null;
        ConfigureWadClips(dictionary, playable.Animation);
        Transport.Visibility = Visibility.Visible;
        SelectAnimationClip(currentClip!, play: true);
        return $"{playable.Animation.Name} · {playable.Binding.MatchedTrackCount:N0} matched bone tracks";
    }

    static bool IsAnimationError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or
        UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException;
}
