using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    readonly MenuItem faceEdgesMenu;
    bool showMapFaces = true;
    IvMapAnimationObject? currentMapObject;
    Func<IvMapAnimationObject, (WadAnimation Animation, WadActorPreview Actor)>? loadMapObject;

    internal void ConfigureMapAnimationObjects(IvMapAnimationObject initial, IReadOnlyList<IvMapAnimationObject> objects,
        Func<IvMapAnimationObject, (WadAnimation Animation, WadActorPreview Actor)> load)
    {
        overlays.LiveMeshOverlays = true;
        overlays.Refresh();
        var solid = new MenuItem { Header = "Solid faces", IsCheckable = true, IsChecked = true };
        solid.Click += (_, _) =>
        {
            showMapFaces = solid.IsChecked;
            if (!showMapFaces && !overlays.ShowEdges && !overlays.ShowVertices)
            {
                faceEdgesMenu.IsChecked = true;
                overlays.ShowEdges = true;
                overlays.Refresh();
            }
            Scene.Content = showMapFaces ? overlays.Surface : null;
        };
        DisplayMenu.Items.Add(solid);
        if (objects.Count < 2)
            return;
        currentMapObject = initial;
        loadMapObject = load;
        MapAnimationObjects.ItemsSource = objects;
        MapAnimationObjects.SelectedItem = initial;
        MapAnimationObjects.Visibility = Visibility.Visible;
    }

    void MapAnimationObject_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loadMapObject == null || MapAnimationObjects.SelectedItem is not IvMapAnimationObject selected || selected == currentMapObject)
            return;

        int resumeDirection = Transport.Direction;
        Transport.Pause();
        try
        {
            var (animation, actor) = loadMapObject(selected);
            ShowMapAnimationObject(animation, actor);
            currentMapObject = selected;
            Status.Content = actor.Summary;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
        {
            MapAnimationObjects.SelectedItem = currentMapObject;
            Status.Content = $"Can't preview {selected.Name} · {error.Message}";
        }
        finally
        {
            if (resumeDirection != 0 && IsLoaded)
                Transport.Play(resumeDirection);
        }
    }

    void ShowMapAnimationObject(WadAnimation animation, WadActorPreview actor)
    {
        var pose = actor.Model.Skeleton is { Bones.Count: > 0 } skeleton && actor.Binding is { MatchedTrackCount: > 0 } binding
            ? new VehiclePose(skeleton, binding.Apply) : null;
        var previousScene = (entries, textures, vehiclePose, animateIvActorComponents, Title, Transport.Position);
        var previousMotion = (ivModelMotion, ivModelTransform, ivMaterialPlayback);
        var previousClip = (currentWadAnimation, Transport.Timeline.Duration, label: Transport.ClipLabel);
        try
        {
            ConfigureIvModelMotion(actor.ModelMotion, actor.MaterialAnimations);
            SetMapAnimationTiming(animation, animation.Duration,
                actor.MaterialAnimations is { Count: > 0 } ? actor.Name : animation.Name);
            ShowWadModel([new Entry(actor.Model)], actor.Textures, pose, actor.Assembled, $"{actor.Name} - Model Viewer", 0);
        }
        catch
        {
            (ivModelMotion, ivModelTransform, ivMaterialPlayback) = previousMotion;
            SetMapAnimationTiming(previousClip.currentWadAnimation, previousClip.Duration, previousClip.label);
            ShowWadModel(previousScene.entries, previousScene.textures, previousScene.vehiclePose,
                previousScene.animateIvActorComponents, previousScene.Title, previousScene.Position);
            throw;
        }
    }

    void SetMapAnimationTiming(WadAnimation? animation, double duration, string label)
    {
        currentWadAnimation = animation;
        Transport.SetTimeline(label, WadTimeline(animation, duration));
    }
}
