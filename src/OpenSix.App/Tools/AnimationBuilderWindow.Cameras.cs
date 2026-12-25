using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>The scene's cameras: what each sees, when the game shows the scene through it, and looking through them here.</summary>
public partial class AnimationBuilderWindow
{
    // Turns of the wheel and keys that come this soon after each other are one move of a camera (milliseconds).
    const int SameMove = 700;

    // What the view shows the scene through: a camera, at each frame the one that is on, or the user's own eyes.
    sealed record SeenBy(string Label, string? Camera = null, bool AsInGame = false);

    static readonly SeenBy OwnView = new("Your own"), GameView = new("As the game shows it", AsInGame: true);

    SeenBy seen = OwnView;
    // The user's own view while the view is a camera's, and how far ahead what it goes round is.
    (PerspectiveCamera Camera, double Ahead)? ownView;
    // The step of undo that has the last move of a camera by the view, and when that was.
    (LinkedListNode<Gta6AnimationProject>? Step, long Time) viewMoved;
    // The view is where the user has it: it isn't taken from the camera meanwhile.
    bool movingView;

    static SeenBy Through(string camera) => new($"Through {camera}", camera);

    // The turn of a camera's tripod alone.
    static Quaternion Panned(Quaternion turn) => Gta6CameraView.FromAngles(new Vector3(0, 0, Gta6CameraView.ToAngles(turn).Z));

    bool IsCameraDragged => ownView != null && Preview.MouseHost.IsMouseCaptured;

    void InitializeCameras()
    {
        SeenHost.Child = null;
        Transport.Tools = SeenPanel;
        Film.Attach(Preview);
        Preview.ViewMoved += MoveCamera;
        Preview.ViewResetting += () =>
        {
            if (ownView != null)
                LookBy(OwnView);
        };
        Preview.SizeChanged += (_, _) =>
        {
            if (ownView != null)
                ShowPose();
        };
        Timeline.CutMoved += (from, to) =>
        {
            if (project.Cuts.ContainsKey(from))
                Edit(() => project.MoveCut(from, to));
        };
        Timeline.FilmPicked += (camera, frame) =>
        {
            GoTo(frame);
            if (camera != null)
                PickPart(camera);
            ShowProject();
        };
    }

    // ------------------------------------------------------------------ the view

    // The views to choose from. The camera that was looked through may be gone: undone, or removed.
    void ShowViews()
    {
        if (seen.Camera is { } name && project.Camera(name) == null || seen.AsInGame && project.Cameras.Count == 0)
            seen = OwnView;
        SeenBy[] views = [OwnView, GameView, .. project.Cameras.Select(camera => Through(camera.Name))];
        updating = true;
        // Its place is kept: the view would change its size with the first camera.
        SeenPanel.Visibility = project.Cameras.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        if (SeenBox.ItemsSource is not SeenBy[] shown || !shown.SequenceEqual(views))
            SeenBox.ItemsSource = views;
        SeenBox.SelectedItem = seen;
        updating = false;
    }

    void Seen_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && SeenBox.SelectedItem is SeenBy view)
            LookBy(view);
    }

    void Through_Click(object sender, RoutedEventArgs e) => LookBy(ThroughBox.IsChecked == true ? Through(Part.Name) : OwnView);

    void LookBy(SeenBy view)
    {
        seen = view;
        ShowProject();
    }

    // Looks through the camera that is wanted, or shows where the cameras are.
    void ShowCameras(float frame)
    {
        var on = project.CameraAt(frame);
        var camera = seen.AsInGame ? on : seen.Camera is { } name ? project.Camera(name) : null;
        if (!movingView)
            TakeView(camera == null ? null : Scene.View(camera, frame), frame);
        if (seen == OwnView)
            Film.Show([.. project.Cameras.Select(shown => Drawn(shown, frame, shown == on))]);
        else
            Film.Show(camera == null ? "The player's own camera is on; here you see your own view" : seen.AsInGame ? camera.Name : $"{camera.Name}: move the view to move it", camera != null);
        // The film is without the handles.
        Skeleton.Visibility = seen.AsInGame ? Visibility.Hidden : Visibility.Visible;
    }

    // A camera to draw; the picked one with the way its keys take it.
    FilmOverlay.Shown Drawn(Gta6SceneCamera camera, float frame, bool isOn)
    {
        const int MostSteps = 200;
        bool picked = camera.Name == Part.Name;
        var scene = Scene;
        Vector3 At(float at) => scene.View(camera, at).Place.Position;
        if (!picked || !camera.Keys.TryGetValue(camera.MovingBone, out var keys) || keys.Count < 2)
            return new FilmOverlay.Shown(camera.Name, scene.View(camera, frame), isOn, picked, [], []);
        int from = keys.Keys[0], frames = keys.Keys[^1] - from, steps = Math.Min(frames, MostSteps);
        return new FilmOverlay.Shown(camera.Name, scene.View(camera, frame), isOn, picked, [.. Enumerable.Range(0, steps + 1).Select(step => At(from + (float)step * frames / steps))], [.. keys.Keys.Select(key => At(key))]);
    }

    // Has the view show what a camera sees; without one it is the user's own again, as they left it.
    void TakeView(Gta6CameraView? wanted, float frame)
    {
        if (wanted is { } view && Preview is { ActualWidth: > 0, ActualHeight: > 0 })
        {
            ownView ??= (Preview.ViewCamera.Clone(), Preview.ViewDistance);
            Preview.LookAs(ViewCameras.For(view, Preview.ActualWidth, Preview.ActualHeight), Ahead(view, frame));
        }
        else if (wanted == null && ownView is { } own)
        {
            ownView = null;
            Preview.LookAs(own.Camera, own.Ahead);
        }
    }

    // How far before a camera the nearest ped is: the view goes round that.
    double Ahead(Gta6CameraView view, float frame)
    {
        const float Least = 0.5f, Usual = 3, Most = 30;
        var scene = Scene;
        return Math.Min(Most, project.Peds.Select(ped => Vector3.Dot(scene.Place(ped, frame).Position - view.Place.Position, view.Forward)).Where(ahead => ahead > Least).DefaultIfEmpty(Usual).Min());
    }

    // The user moved the view. The camera looked through goes along; the film is only watched, and the view is the user's own from there.
    void MoveCamera()
    {
        if (ownView is not { } own || showingEdits)
            return;
        if (seen.Camera is not { } name || project.Camera(name) is not { } camera)
        {
            ownView = null;
            Preview.ViewCamera.FieldOfView = own.Camera.FieldOfView;
            LookBy(OwnView);
            return;
        }
        var view = Preview.ViewCamera.Seen(Preview.ActualWidth, Preview.ActualHeight);
        int frame = CurrentFrame;
        movingView = true;
        if (Transport.IsPlaying || Math.Abs(Transport.Position * project.FramesPerSecond - frame) > 1e-3)
            GoTo(frame);
        bool goesOn = viewMoved.Step != null && viewMoved.Step == undo.Last && (IsCameraDragged || Environment.TickCount64 - viewMoved.Time < SameMove);
        if (goesOn)
            NoteChange("user");
        else
            Remember();
        viewMoved = (undo.Last, Environment.TickCount64);
        camera.Put(frame, Scene.Carrier(camera, frame).Undo(view.Place));
        ShowProject();
        movingView = false;
    }

    // ------------------------------------------------------------------ adding and changing

    // One that sees what the user sees now. The first one is on from the start, another from this frame on.
    void AddCamera()
    {
        if (!IsReady)
            return;
        var view = Preview.ViewCamera.Seen(Preview.ActualWidth, Preview.ActualHeight);
        Vector3 at = view.At, turn = Gta6CameraView.ToAngles(view.Place.Turn);
        int before = project.Cameras.Count;
        Do(new Gta6AnimationEdit
        {
            Op = Gta6EditKind.Add, What = Gta6SceneThing.Camera, At = [MathF.Round(at.X, 3), MathF.Round(at.Y, 3), MathF.Round(at.Z, 3)],
            Turn = [MathF.Round(turn.X, 2), MathF.Round(turn.Y, 2), MathF.Round(turn.Z, 2)], Fov = MathF.Round(view.FieldOfView, 1),
            Frame = project.Cuts.Count == 0 || project.Cuts.ContainsKey(CurrentFrame) ? null : CurrentFrame,
        });
        if (project.Cameras.Count > before)
            Status.Text += " Tick \"Look through it\", and moving the view moves it.";
    }

    // At this frame when the picked camera has keys, and else for all of them.
    Gta6AnimationEdit ChangeCamera => Part.Keys.Count > 0 ? KeyPart : ChangePart;

    void ShowCamera(Gta6SceneCamera camera)
    {
        ThroughBox.IsChecked = seen.Camera == camera.Name;
        OnRow[] carriers = [new(null, "Nothing: it stays where it is"), .. project.Parts.Where(part => part is not Gta6TurnedPart).Select(part => new OnRow(part.Name, part.Name))];
        CameraOnBox.ItemsSource = carriers;
        CameraOnBox.SelectedItem = carriers.FirstOrDefault(row => row.On == camera.On);
        ShowSpotsOf(CameraSpotBox, camera, "All of it, with a level horizon");
        OnRow[] targets = [.. project.Peds.SelectMany(ped => new OnRow[] { new(ped.Name, ped.Name), new($"{ped.Name}/Head", $"{ped.Name}, head") }), .. project.Objects.Select(thing => new OnRow(thing.Name, thing.Name))];
        var picked = LookAtBox.SelectedItem as OnRow;
        LookAtBox.ItemsSource = targets;
        LookAtBox.SelectedItem = targets.FirstOrDefault(row => row == picked) ?? targets[0];
        string[] on = [.. project.Film.Where(part => part.Camera == camera.Name).Select(part => $"{part.From} to {part.To}")];
        FilmHint.Text = on.Length == 0 ? "Never yet: cut to it at the frame where it is to start." : $"From frame {string.Join(", and from ", on)}. Cuts can be dragged in the timeline.";
    }

    // What of the camera's panel is as it is at this frame.
    void ShowCameraFields(Gta6SceneCamera camera)
    {
        Write(FovBox, Shown(camera.View(CurrentFrame).FieldOfView, TurnFormat));
        NoCutButton.IsEnabled = project.Cuts.ContainsKey(CurrentFrame);
        PlayersCutButton.IsEnabled = project.CameraAt(CurrentFrame) != null;
    }

    void Fov_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (updating)
            return;
        using var typed = Typed(sender);
        // Only what was typed: the field shows a rounded value.
        if (typed == null || Part is not Gta6SceneCamera camera || FovBox.Text == Shown(camera.View(CurrentFrame).FieldOfView, TurnFormat))
            return;
        if (ReadNumber(FovBox, out float degrees))
        {
            Do(ChangeCamera with { Fov = degrees });
            return;
        }
        ShowFields();
        Status.Text = "The field of view is a number of degrees.";
    }

    void CameraOn_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && CameraOnBox.SelectedItem is OnRow row)
            Do(ChangePart with { On = row.On ?? "" });
    }

    void CameraSpot_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && Part is Gta6SceneCamera { On: { } on } && CameraSpotBox.SelectedItem is SpotRow row)
            Do(ChangePart with { On = on, Spot = row.Spot ?? "" });
    }

    void LookAt_Click(object sender, RoutedEventArgs e)
    {
        if (LookAtBox.SelectedItem is OnRow { On: { } target })
            Do(ChangeCamera with { LookAt = target });
    }

    void Cut_Click(object sender, RoutedEventArgs e) => Do(new Gta6AnimationEdit
    {
        Op = Gta6EditKind.Cut, Frame = CurrentFrame, Who = sender == NoCutButton ? Gta6AnimationProject.NoCut : sender == PlayersCutButton ? Gta6AnimationProject.PlayersCamera : Part.Name,
    });
}
