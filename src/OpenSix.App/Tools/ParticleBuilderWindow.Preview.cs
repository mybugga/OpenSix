using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>The rough preview (<see cref="Gta6ParticlePreview"/>), played over and over beside the settings.</summary>
public partial class ParticleBuilderWindow
{
    const int PictureWidth = 640, PictureHeight = 480;
    // The rest between two plays of an effect that ends, the longest step after a hitch, and how far into an effect that
    // goes on a change is shown (seconds).
    const float Rest = 0.6f, LongestStep = 0.1f, ShownAfterChange = 4;
    const float TurnPerPixel = 0.4f, SteepestPitch = 89, NearestView = 0.2f, FarthestView = 500;

    readonly WriteableBitmap bitmap = new(PictureWidth, PictureHeight, 96, 96, PixelFormats.Bgr32, null);
    readonly uint[] pixels = new uint[PictureWidth * PictureHeight];
    Gta6ParticlePreview? preview;
    Gta6ParticleView view;
    // The user looks from where they want to; until then the view fits the effect.
    bool viewChosen;
    string? viewedEffect;
    float time;
    bool paused;
    TaskCompletionSource nextFrame = new();
    Point dragged;

    // Works a new preview out beside the window; only the last one asked for is shown.
    async void RefreshPreview()
    {
        var shown = parts!;
        var made = await Task.Run(() => new Gta6ParticlePreview(shown));
        if (shown != parts || closed.IsCancellationRequested)
            return;
        if (viewedEffect != project.Effect)
            (viewedEffect, viewChosen, time) = (project.Effect, false, 0);
        if (!viewChosen)
            view = made.View;
        if (made.Loops)
            time = Math.Min(time, ShownAfterChange);
        preview = made;
    }

    async void RunPreview()
    {
        // Listened to all the time: with a timer, or signing up for one frame at a time, WPF draws only some 9 a second.
        CompositionTarget.Rendering += Frame_Come;
        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed;
        (Gta6ParticlePreview?, float, Gta6ParticleView) drawn = default;
        while (!closed.IsCancellationRequested)
        {
            var now = clock.Elapsed;
            if (!paused)
                time += Math.Min((float)(now - last).TotalSeconds, LongestStep);
            last = now;
            if (preview is { } shown && WindowState != WindowState.Minimized)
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
                    PreviewInfo.Text = shown.Loops ? $"goes on until stopped, {shown.Count:N0} particles" : $"{Math.Min(at, shown.Length):0.0} of {shown.Length:0.0} s, {shown.Count:N0} particles";
                    drawn = (shown, at, from);
                }
            }
            nextFrame = new TaskCompletionSource();
            await nextFrame.Task;
        }
        CompositionTarget.Rendering -= Frame_Come;
    }

    void Frame_Come(object? sender, EventArgs e) => nextFrame.TrySetResult();

    void Pause_Click(object sender, RoutedEventArgs e)
    {
        paused = !paused;
        PauseButton.Content = paused ? "Play" : "Pause";
    }

    void PlayAgain_Click(object sender, RoutedEventArgs e)
    {
        time = 0;
        if (paused)
            Pause_Click(sender, e);
    }

    void ResetView_Click(object sender, RoutedEventArgs e)
    {
        viewChosen = false;
        view = preview?.View ?? view;
    }

    void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        dragged = e.GetPosition(Stage);
        Stage.CaptureMouse();
    }

    void Stage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!Stage.IsMouseCaptured)
            return;
        var at = e.GetPosition(Stage);
        var by = at - dragged;
        dragged = at;
        viewChosen = true;
        view = view with
        {
            Yaw = view.Yaw - (float)by.X * TurnPerPixel, Pitch = Math.Clamp(view.Pitch + (float)by.Y * TurnPerPixel, -SteepestPitch, SteepestPitch),
        };
    }

    void Stage_MouseUp(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();

    void Stage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        const float Nearer = 0.9f;
        viewChosen = true;
        view = view with { Distance = Math.Clamp(view.Distance * MathF.Pow(Nearer, e.Delta / 120f), NearestView, FarthestView) };
    }
}
