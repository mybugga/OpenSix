using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// A scene's effects, played roughly (<see cref="Gta6SceneParticles"/>) over the viewport that shows the scene. They are worked out beside the
/// window: whatever comes while a picture of them is made, the next is of how the scene is by then.
/// </summary>
sealed class EffectsOverlay : FrameworkElement
{
    const int MostWidth = 640;

    PerspectiveCamera? camera;
    Gta6SceneAssets? assets;
    Gta6Scene? scene;
    // The effects of the scene drawn last.
    (Gta6Scene Scene, Gta6SceneParticles Particles)? played;
    float frame;
    bool working, changed;
    WriteableBitmap? bitmap;

    public EffectsOverlay() => IsHitTestVisible = false;

    public event Action<string>? Failed;

    /// <summary>Draws over a viewport as its camera sees.</summary>
    internal void Attach(AnimatedModelViewport viewport, Gta6SceneAssets sceneAssets)
    {
        (camera, assets) = (viewport.ViewCamera, sceneAssets);
        camera.Changed += (_, _) => Draw();
        SizeChanged += (_, _) => Draw();
    }

    /// <summary>Shows a scene's effects at a frame. Nothing may change the scene afterwards; null for one without effects.</summary>
    public void Show(Gta6Scene? shown, float at)
    {
        (scene, frame) = (shown, at);
        Draw();
    }

    async void Draw()
    {
        changed = true;
        if (working)
            return;
        working = true;
        while (changed)
        {
            changed = false;
            int width = (int)Math.Min(ActualWidth, MostWidth), height = (int)(ActualHeight * width / Math.Max(ActualWidth, 1));
            if (scene is not { } wanted || width < 1 || height < 1)
            {
                Take(null);
                continue;
            }
            var (at, seenBy) = (frame, camera!.On(width, height));
            uint[]? pixels = null;
            try
            {
                pixels = await Task.Run(() => Picture(wanted, at, seenBy, width, height));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                Failed?.Invoke(error.Message);
            }
            if (pixels == null)
                Take(null);
            else
            {
                var picture = bitmap is { } same && same.PixelWidth == width && same.PixelHeight == height ? same : new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
                picture.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * sizeof(uint), 0);
                Take(picture);
            }
        }
        working = false;
    }

    void Take(WriteableBitmap? picture)
    {
        if (picture == bitmap)
            return;
        bitmap = picture;
        InvalidateVisual();
    }

    uint[] Picture(Gta6Scene wanted, float at, Gta6PictureCamera seenBy, int width, int height)
    {
        if (played is not { } now || now.Scene != wanted)
            played = now = (wanted, new Gta6SceneParticles(wanted, assets!));
        var pixels = new uint[width * height];
        now.Particles.Draw(pixels, width, height, seenBy, at);
        return pixels;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (bitmap != null)
            drawing.DrawImage(bitmap, new Rect(RenderSize));
    }
}
