using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// A scene's cameras drawn over the viewport that shows the scene: where each stands and what it sees. While the viewport looks through one
/// of them, what the game's picture won't have is darkened instead.
/// </summary>
sealed class FilmOverlay : FrameworkElement
{
    // From a camera to the corners of the picture drawn before it, in metres.
    const float Reach = 0.6f;

    static readonly Brush Outside = PoseOverlay.Frozen(0x90000000);
    static readonly Pen Edge = PoseOverlay.FrozenPen(PoseOverlay.BoneBrush, 1);

    /// <param name="IsOn">Whether the game shows the scene through it at the moment.</param>
    /// <param name="Way">Where its keys take it, from the first one to the last; empty for one that isn't to be shown.</param>
    /// <param name="Stops">Where it is at its keys.</param>
    public readonly record struct Shown(string Name, Gta6CameraView View, bool IsOn, bool IsPicked, IReadOnlyList<Vector3> Way, IReadOnlyList<Vector3> Stops);

    PerspectiveCamera? camera;
    IReadOnlyList<Shown> cameras = [];
    string? note;
    bool framed;

    public FilmOverlay()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    internal void Attach(AnimatedModelViewport viewport)
    {
        camera = viewport.ViewCamera;
        camera.Changed += (_, _) => InvalidateVisual();
    }

    /// <summary>Shows cameras in the scene.</summary>
    public void Show(IReadOnlyList<Shown> shown) => Show(shown, null, false);

    /// <summary>Says what the viewport looks through, with the frame of the game's picture when that is known.</summary>
    public void Show(string text, bool hasFrame) => Show([], text, hasFrame);

    void Show(IReadOnlyList<Shown> shown, string? text, bool hasFrame)
    {
        if (shown.Count == 0 && cameras.Count == 0 && (note, framed) == (text, hasFrame))
            return;
        (cameras, note, framed) = (shown, text, hasFrame);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (camera == null || ActualWidth < 1 || ActualHeight < 1)
            return;
        var frame = ViewCameras.Frame(ActualWidth, ActualHeight);
        if (framed)
        {
            drawing.DrawGeometry(Outside, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), new RectangleGeometry(frame)));
            drawing.DrawRectangle(null, Edge, Rect.Inflate(frame, -0.5, -0.5));
        }
        if (note != null)
            PoseOverlay.DrawLabel(this, drawing, new Point(frame.Left + 12, frame.Bottom - 10), note);
        var view = camera.On(ActualWidth, ActualHeight);
        foreach (var shown in cameras)
            Draw(drawing, view, shown);
    }

    // The way from it to the corners of what it sees, that picture, and a mark over its upper edge.
    void Draw(DrawingContext drawing, Gta6PictureCamera view, Shown shown)
    {
        var (eye, forward, up) = (shown.View.Place.Position, shown.View.Forward, shown.View.Up);
        float high = MathF.Tan(shown.View.FieldOfView / 2 * MathF.PI / 180);
        Vector3 across = Vector3.Cross(forward, up) * high * Gta6CameraView.Aspect, upwards = up * high;
        float scale = Reach / (forward + across + upwards).Length();
        Vector3 Corner(float x, float y) => eye + (forward + x * across + y * upwards) * scale;
        Vector3[] corners = [Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1)];

        var pen = new Pen(shown.IsOn ? PoseOverlay.SelectedBrush : PoseOverlay.BoneBrush, shown.IsPicked ? 2 : 1);
        void Line(Vector3 from, Vector3 to)
        {
            if (view.Project(from, out var a, out _, out _) && view.Project(to, out var b, out _, out _))
                drawing.DrawLine(pen, new Point(a.X, a.Y), new Point(b.X, b.Y));
        }
        for (int i = 0; i < corners.Length; i++)
        {
            Line(eye, corners[i]);
            Line(corners[i], corners[(i + 1) % corners.Length]);
        }
        for (int i = 1; i < shown.Way.Count; i++)
            Line(shown.Way[i - 1], shown.Way[i]);
        foreach (var stop in shown.Stops)
            if (view.Project(stop, out var key, out _, out _))
                drawing.DrawEllipse(pen.Brush, null, new Point(key.X, key.Y), 3, 3);
        Line(Corner(-0.4f, 1.15f), Corner(0, 1.7f));
        Line(Corner(0, 1.7f), Corner(0.4f, 1.15f));
        Line(Corner(0.4f, 1.15f), Corner(-0.4f, 1.15f));
        if (view.Project(eye, out var at, out _, out _))
            PoseOverlay.DrawLabel(this, drawing, new Point(at.X + 10, at.Y + 24), shown.Name);
    }
}
