using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    bool animateIvActorComponents;
    WadModelMotion? ivModelMotion;
    MatrixTransform3D? ivModelTransform;
    WadMaterialPlayback? ivMaterialPlayback;
    WadAnimation? currentWadAnimation;
    Func<WadAnimation, WadActorPreview?>? chooseWadActor;

    /// <summary>Lets Change model pick another GTA IV actor for the clip that is playing.</summary>
    internal void ConfigureWadActorPicker(Func<WadAnimation, WadActorPreview?> choose)
    {
        chooseWadActor = choose;
        ChangeAnimationModel.Visibility = Visibility.Visible;
    }

    void ChangeWadActor()
    {
        if (currentWadAnimation is not { } animation)
            return;
        int resumeDirection = Transport.Direction;
        Transport.Pause();
        try
        {
            if (chooseWadActor?.Invoke(animation) is not { } actor)
                return;
            if (actor.Model.Skeleton is not { Bones.Count: > 0 } skeleton || actor.Binding is not { MatchedTrackCount: > 0 })
            {
                Status.Content = actor.Summary;
                return;
            }

            var pose = new VehiclePose(skeleton, actor.Binding.Apply);
            var previous = (entries, textures, vehiclePose, animateIvActorComponents, Title, Transport.Position);
            try
            {
                ShowWadModel([new Entry(actor.Model)], actor.Textures, pose, actor.Assembled, $"{actor.Name} - Model Viewer", 0);
                Status.Content = actor.Summary;
            }
            catch
            {
                ShowWadModel(previous.entries, previous.textures, previous.vehiclePose, previous.animateIvActorComponents,
                    previous.Title, previous.Position);
                throw;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
        {
            Status.Content = $"Can't change animation model · {error.Message}";
        }
        finally
        {
            if (resumeDirection != 0 && IsLoaded)
                Transport.Play(resumeDirection);
        }
    }

    void ShowWadModel(Entry[] models, TextureLookup lookup, VehiclePose? pose, bool assembled, string title, double elapsed)
    {
        sceneReady = false;
        entries = models;
        textures = lookup;
        vehiclePose = pose;
        animationSkeleton = null;
        animateIvActorComponents = assembled;
        Drawables.ItemsSource = entries;
        Drawables.SelectedIndex = 0;
        Transport.SetPosition(elapsed);
        Title = title;
        sceneReady = true;
        BuildScene(resetCamera: true);
    }

    /// <summary>The timeline of a WAD clip: its stored frames, or a fixed rate when a longer section sets the duration.</summary>
    static AnimationTimeline WadTimeline(WadAnimation? animation, double duration) =>
        animation is { Duration: > 0, FrameCount: > 0 } && Math.Abs(animation.Duration - duration) < 1e-4
            ? AnimationTimeline.FromFrameSpans(animation.Duration, animation.FrameCount)
            : AnimationTimeline.FromFrameRate(duration);

    /// <summary>Lists every playable clip of a WAD dictionary in the transport, so the preview can switch between them.</summary>
    internal void ConfigureWadClips(WadFile dictionary, WadAnimation current)
    {
        var clips = dictionary.Animations.Where(animation => animation is { FrameCount: > 0, Duration: > 0, Sequences.Count: > 0 })
            .Select(animation => new AnimationClip(animation.Name, WadTimeline(animation, animation.Duration),
                skeleton => dictionary.BindActor(animation, skeleton) is { MatchedTrackCount: > 0 } binding ? binding.Apply : null,
                animation))
            .ToArray();
        currentWadAnimation = current;
        currentClip = clips.FirstOrDefault(clip => ReferenceEquals(clip.Source, current));
        Transport.SetClips(clips, currentClip);
    }

    internal void ConfigureIvActorAnimation(WadAnimation animation, WadActorAnimation? actor, bool assembled = false,
        float? timelineDuration = null, string? label = null, WadModelMotion? modelMotion = null,
        IReadOnlyList<WadUvAnimation>? materialAnimations = null)
    {
        var pose = Current?.Skeleton is { Bones.Count: > 0 } skeleton && actor is { MatchedTrackCount: > 0 }
            ? new VehiclePose(skeleton, actor.Apply) : null;
        if (pose == null && modelMotion == null && materialAnimations is not { Count: > 0 })
            return;
        ConfigureIvModelMotion(modelMotion, materialAnimations);
        animateIvActorComponents = assembled;
        currentWadAnimation = animation;
        ConfigureModelAnimation(pose, label ?? animation.Name, WadTimeline(animation, timelineDuration ?? animation.Duration));
        if (ApplyVehiclePose())
        {
            overlays.UpdateAnimatedGeometry(moving: false);
            if (ivModelTransform != null)
                FrameVisible();
        }
    }

    void ConfigureIvModelMotion(WadModelMotion? modelMotion, IReadOnlyList<WadUvAnimation>? materialAnimations)
    {
        ivModelMotion = modelMotion;
        ivModelTransform = modelMotion == null ? null : new MatrixTransform3D();
        ivMaterialPlayback = materialAnimations is { Count: > 0 } ? new WadMaterialPlayback(materialAnimations) : null;
    }
}
