using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

internal sealed record CutsceneActor(Drawable Model, TextureLookup Textures, float Duration,
    WadActorAnimation? SkeletonMotion, WadModelMotion? ModelMotion, bool Assembled, IvCutsceneOutfit? Outfit,
    IReadOnlyList<WadUvAnimation> MaterialAnimations)
{
    public bool IsAnimated => SkeletonMotion is { MatchedTrackCount: > 0 } || ModelMotion != null ||
        Outfit != null || MaterialAnimations.Count > 0;
}
internal sealed record CutsceneScene(string Name, IReadOnlyList<CutsceneActor> Actors, float Duration,
    WadCameraMotion? Camera, TimeSpan StartTime, string Status);

public partial class ModelViewerWindow
{
    CutscenePlayback? cutscenePlayback;
    AnimatedMeshOverlay? cutsceneWireframe;
    Model3DGroup? cutsceneMeshes;
    WadCameraMotion? cutsceneCameraMotion;
    readonly PerspectiveCamera? cutsceneCamera;
    bool cutsceneCameraHasPose;
    Func<CutsceneScene?>? nextCutsceneScene;
    Action<string>? cutscenePlaybackError;
    bool waitingForCutsceneAudio;

    internal ModelViewerWindow(string title, IReadOnlyList<CutsceneActor> actors, AppSettings settings, string name, float duration,
        WadCameraMotion? cameraMotion, IvAnimationViewportPreferences? animationViewport = null)
        : this(title, actors.Select(actor => actor.Model).ToArray(), new TextureLookup([], data => WtdTextureDictionary.Load(data).Dictionary),
            settings, particleEffects: null, new CutscenePlayback(actors), ivAnimationViewport: animationViewport)
    {
        ConfigureModelAnimation(null, name, AnimationTimeline.FromFrameRate(duration));
        if (ApplyVehiclePose())
        {
            overlays.UpdateAnimatedGeometry(moving: false);
            FrameVisible();
        }
        cutsceneCamera = new PerspectiveCamera { NearPlaneDistance = 0.1, FarPlaneDistance = 10000 };
        Viewport.SizeChanged += (_, _) => UpdateCutsceneCamera((float)Transport.Position);
        CutsceneCamera.IsChecked = true;
        SetCutsceneCameraMotion(cameraMotion);
        var wireframe = new MenuItem { Header = "_Wireframe", IsCheckable = true };
        wireframe.Click += (_, _) => SetCutsceneWireframe(wireframe.IsChecked);
        DisplayMenu.Items.Add(wireframe);
    }

    void SetCutsceneWireframe(bool enabled)
    {
        cutsceneWireframe = enabled ? new AnimatedMeshOverlay((mesh, radius) => ViewportOverlays.CreateMeshEdges(mesh, radius, Colors.Black)) : null;
        if (cutsceneMeshes != null)
            ShowSceneGeometry(cutsceneMeshes);
    }

    void ShowSceneGeometry(Model3DGroup group)
    {
        if (cutscenePlayback != null)
        {
            cutsceneMeshes = group;
            cutsceneWireframe?.SetScene(group);
        }
        Scene.Content = showMapFaces ? cutsceneWireframe?.Content ?? group : null;
        QueuePlacementContextRefresh();
    }

    internal void PlayCutsceneSequence(Func<CutsceneScene?> next, Action<string> reportError)
    {
        nextCutsceneScene = next;
        cutscenePlaybackError = reportError;
        if (sectionAudioPreparing)
        {
            waitingForCutsceneAudio = true;
            Transport.IsEnabled = false;
            Transport.SetStatus("Preparing soundtrack…");
        }
        else
            Transport.Play(1);
    }

    void ResumePreparedCutscene()
    {
        if (!waitingForCutsceneAudio || sectionAudioClosed)
            return;
        waitingForCutsceneAudio = false;
        Transport.IsEnabled = true;
        Transport.SetStatus(null);
        Transport.Play(1);
    }

    bool AdvanceCutsceneScene()
    {
        if (nextCutsceneScene == null)
            return false;
        try
        {
            if (nextCutsceneScene() is { } next)
                ShowCutsceneScene(next);
            else
                Close();
            return true;
        }
        catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
        {
            cutscenePlaybackError?.Invoke($"Cutscene playback stopped · {error.Message}");
            Close();
            return true;
        }
    }

    void ShowCutsceneScene(CutsceneScene next)
    {
        // Defer rebuilding the viewport until both the new actor list and its playback bindings are ready.
        sceneReady = false;
        cutscenePlayback = new CutscenePlayback(next.Actors);
        entries = next.Actors.Select(actor => new Entry(actor.Model)).ToArray();
        Drawables.ItemsSource = entries;
        Drawables.SelectedIndex = 0;
        ApplyMultipleRendering(true);
        foreach (var entry in entries)
            entry.IsShown = true;
        Transport.SetTimeline(next.Name, AnimationTimeline.FromFrameRate(next.Duration));
        camcorderSectionStart = next.StartTime;
        SetCutsceneCameraMotion(next.Camera);
        sceneReady = true;
        BuildScene(resetCamera: false);
        SetCutsceneAudioCue(next.StartTime);
    }

    void SetCutsceneCameraMotion(WadCameraMotion? motion)
    {
        cutsceneCameraMotion = motion;
        CutsceneCamera.Visibility = motion != null ? Visibility.Visible : Visibility.Collapsed;
        ApplyCutsceneCamera();
    }

    void CutsceneCamera_Changed(object sender, RoutedEventArgs e) => ApplyCutsceneCamera();

    void ApplyCutsceneCamera()
    {
        bool authored = cutsceneCamera != null && cutsceneCameraMotion != null && CutsceneCamera.IsChecked == true;
        if (!authored && cutsceneCameraHasPose && cutsceneCamera != null && ReferenceEquals(Viewport.Camera, cutsceneCamera))
            cameraControls.AdoptView(cutsceneCamera);
        Viewport.Camera = authored ? cutsceneCamera : Camera;
        ViewportHost.IsHitTestVisible = !authored;
        CameraMode.IsEnabled = !authored;
        overlays.SetGridSuppressed(authored);
        if (authored)
            UpdateCutsceneCamera((float)Transport.Position);
        else
            UpdateCutsceneCamcorder();
    }

    void UpdateCutsceneCamera(float elapsed)
    {
        if (cutsceneCamera == null || cutsceneCameraMotion == null || CutsceneCamera.IsChecked != true)
            return;
        try
        {
            var frame = cutsceneCameraMotion.Sample(elapsed);
            double aspect = Viewport.ActualHeight > 0 && Viewport.ActualWidth > 0 ? Viewport.ActualWidth / Viewport.ActualHeight : 1;
            cutsceneCamera.FieldOfView = 2 * Math.Atan(aspect * Math.Tan(frame.VerticalFieldOfView * Math.PI / 360)) * 180 / Math.PI;
            cutsceneCamera.Position = new Point3D(frame.Position.X, frame.Position.Y, frame.Position.Z);
            cutsceneCamera.LookDirection = new Vector3D(frame.LookDirection.X, frame.LookDirection.Y, frame.LookDirection.Z);
            cutsceneCamera.UpDirection = new Vector3D(frame.UpDirection.X, frame.UpDirection.Y, frame.UpDirection.Z);
            cutsceneCameraHasPose = true;
            UpdateCutsceneCamcorder();
        }
        catch (InvalidDataException error)
        {
            CutsceneCamera.IsChecked = false;
            CutsceneCamera.ToolTip = error.Message;
        }
    }

    sealed class CutscenePlayback(IReadOnlyList<CutsceneActor> actors)
    {
        readonly Dictionary<Drawable, CutscenePose> poses = actors.ToDictionary(actor => actor.Model, actor => new CutscenePose(actor));

        public CutscenePose ForModel(Drawable drawable) => poses[drawable];

        public void ClearGeometry()
        {
            foreach (var pose in poses.Values)
            {
                pose.SkeletonPose?.ClearGeometry();
                pose.MaterialPlayback?.Clear();
            }
        }

        public void Apply(double elapsed)
        {
            foreach (var pose in poses.Values)
                pose.Apply(elapsed);
        }

        public bool UpdateOutfits(float elapsed)
        {
            bool changed = false;
            foreach (var pose in poses.Values)
                changed |= pose.UpdateOutfit(elapsed);
            return changed;
        }
    }

    sealed class CutscenePose(CutsceneActor actor)
    {
        IReadOnlySet<Drawable>? outfit = actor.Outfit?.VisibleAt(0);
        public VehiclePose? SkeletonPose { get; } = actor.Model.Skeleton is { Bones.Count: > 0 } skeleton &&
            actor.SkeletonMotion is { MatchedTrackCount: > 0 } binding ? new VehiclePose(skeleton, binding.Apply) : null;
        public WadMaterialPlayback? MaterialPlayback { get; } = actor.MaterialAnimations.Count > 0
            ? new WadMaterialPlayback(actor.MaterialAnimations) : null;
        public MatrixTransform3D? Transform { get; } = actor.ModelMotion == null ? null : new MatrixTransform3D();
        public TextureLookup Textures => actor.Textures;
        public bool Assembled => actor.Assembled;
        public bool Displays(Drawable model) => outfit?.Contains(model) != false;

        public bool UpdateOutfit(float elapsed)
        {
            var visible = actor.Outfit?.VisibleAt(elapsed);
            if (ReferenceEquals(outfit, visible))
                return false;
            outfit = visible;
            return true;
        }

        public void Apply(double elapsed)
        {
            SkeletonPose?.Apply((float)elapsed);
            if (actor.ModelMotion != null)
                Transform!.Matrix = ToMatrix3D(actor.ModelMotion.Sample((float)elapsed));
            MaterialPlayback?.Apply(elapsed);
        }
    }
}
