using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// An effect played roughly (<see cref="Gta6ParticlePreview"/>), over and over: its user looks at it from all sides, pauses it and
/// plays it again.
/// </summary>
public partial class ParticleStage : UserControl
{
    const int PictureWidth = 640, PictureHeight = 480;
    // The rest between two plays of an effect that ends, the longest step after a hitch, and how far into an effect that
    // goes on a change is shown (seconds).
    const float Rest = 0.6f, LongestStep = 0.1f, ShownAfterChange = 4;
    const float TurnPerPixel = 0.4f, SteepestPitch = 89, NearestView = 0.2f, FarthestView = 500;

    readonly WriteableBitmap bitmap = new(PictureWidth, PictureHeight, 96, 96, PixelFormats.Bgr32, null);
    readonly uint[] pixels = new uint[PictureWidth * PictureHeight];
    Gta6ParticleEffectParts? parts;
    Gta6ParticlePreview? preview;
    Gta6ParticleView view;
    // The user looks from where they want to; until then the view fits the effect.
    bool viewChosen;
    string? viewed;
    float time;
    bool playing, paused;
    TaskCompletionSource nextFrame = new();
    Point dragged;

    public ParticleStage()
    {
        InitializeComponent();
        Picture.Source = bitmap;
        // Nor is what is still worked out by then shown.
        Unloaded += (_, _) => (playing, parts) = (false, null);
    }

    /// <summary>Plays an effect from now on, as soon as it is worked out beside the window; of several asked for by then, the last.</summary>
    /// <param name="name">Which effect it is: one that is only changed keeps its time and the view.</param>
    public async void Show(Gta6ParticleEffectParts shown, string name)
    {
        parts = shown;
        ShowNotes(shown);
        var made = await Task.Run(() =>
        {
            var worked = new Gta6ParticlePreview(shown);
            // Measured here: it plays the whole effect for that.
            _ = worked.View;
            return worked;
        });
        if (!ReferenceEquals(shown, parts))
            return;
        if (viewed != name)
            (viewed, viewChosen, time) = (name, false, 0);
        if (!viewChosen)
            view = made.View;
        if (made.Loops)
            time = Math.Min(time, ShownAfterChange);
        preview = made;
        if (!playing)
            Play();
    }

    void ShowNotes(Gta6ParticleEffectParts shown)
    {
        var notes = new List<string>();
        if (Gta6ParticlePreview.NotShown(shown) is { Count: > 0 } missing)
            notes.Add($"Not in the preview: {string.Join(", ", missing)}.");
        if (shown.Effect.SetByTheGame is { Count: > 0 } values)
            notes.Add($"The game itself sets {string.Join(", ", values)} while it plays, so from the console it may look different.");
        Notes.Text = string.Join(" ", notes);
        Notes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async void Play()
    {
        playing = true;
        // Listened to all the time: with a timer, or signing up for one frame at a time, WPF draws only some 9 a second.
        CompositionTarget.Rendering += Frame_Come;
        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed;
        (Gta6ParticlePreview?, float, Gta6ParticleView) drawn = default;
        while (playing)
        {
            var now = clock.Elapsed;
            if (!paused)
                time += Math.Min((float)(now - last).TotalSeconds, LongestStep);
            last = now;
            if (preview is { } shown && Window.GetWindow(this) is { WindowState: not WindowState.Minimized })
            {
                if (!shown.Loops && time > shown.Length + Rest)
                    time = 0;
                var (at, from) = (time, view);
                if (drawn != (shown, at, from))
                {
                    await Task.Run(() =>
                    {
                        shown.PlayTo(at);
                        shown.Draw(pixels, PictureWidth, PictureHeight, from);
                    });
                    bitmap.WritePixels(new Int32Rect(0, 0, PictureWidth, PictureHeight), pixels, PictureWidth * sizeof(uint), 0);
                    Info.Text = shown.Loops ? $"goes on until stopped, {shown.Count:N0} particles" : $"{Math.Min(at, shown.Length):0.0} of {shown.Length:0.0} s, {shown.Count:N0} particles";
                    drawn = (shown, at, from);
                }
            }
            nextFrame = new TaskCompletionSource();
            await nextFrame.Task;
        }
        CompositionTarget.Rendering -= Frame_Come;
    }

    void Frame_Come(object? sender, EventArgs e) => nextFrame.TrySetResult();

    public void TogglePause()
    {
        paused = !paused;
        PauseButton.Content = paused ? "Play" : "Pause";
    }

    public void PlayAgain()
    {
        time = 0;
        if (paused)
            TogglePause();
    }

    /// <summary>Takes the keyboard from a field being typed in.</summary>
    public void TakeFocus() => PauseButton.Focus();

    void Pause_Click(object sender, RoutedEventArgs e) => TogglePause();

    void PlayAgain_Click(object sender, RoutedEventArgs e) => PlayAgain();

    void ResetView_Click(object sender, RoutedEventArgs e)
    {
        viewChosen = false;
        view = preview?.View ?? view;
    }

    void Screen_MouseDown(object sender, MouseButtonEventArgs e)
    {
        dragged = e.GetPosition(Screen);
        Screen.CaptureMouse();
    }

    void Screen_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Screen.IsMouseCaptured)
            return;
        var at = e.GetPosition(Screen);
        var by = at - dragged;
        dragged = at;
        viewChosen = true;
        view = view with
        {
            Yaw = view.Yaw - (float)by.X * TurnPerPixel, Pitch = Math.Clamp(view.Pitch + (float)by.Y * TurnPerPixel, -SteepestPitch, SteepestPitch),
        };
    }

    void Screen_MouseUp(object sender, MouseButtonEventArgs e) => Screen.ReleaseMouseCapture();

    void Screen_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        const float Nearer = 0.9f;
        viewChosen = true;
        view = view with { Distance = Math.Clamp(view.Distance * MathF.Pow(Nearer, e.Delta / 120f), NearestView, FarthestView) };
    }
}
