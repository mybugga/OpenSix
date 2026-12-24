using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>
/// A posed skeleton drawn over a viewport: a dot for each bone to pick it by, and around the picked one a ring to drag for
/// each axis it turns about (for the root also an arrow for each way it moves). Elsewhere the mouse goes to the viewport.
/// </summary>
sealed class PoseOverlay : FrameworkElement
{
    const int RingPoints = 48;
    const double RingRadius = 62, ArrowLength = 92, HandleReach = 7, BoneReach = 9;

    static readonly Vector3[] Axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    static readonly Brush[] AxisBrushes = [Frozen(0xFFF05050), Frozen(0xFF62C860), Frozen(0xFF5A96FF)];
    static readonly Brush BoneBrush = Frozen(0xFFE8EDF2), SelectedBrush = Frozen(0xFFFFC83C), HoverBrush = Frozen(0xFFFFFFFF), Outline = Frozen(0xC0202428);
    static readonly Pen LinkPen = FrozenPen(Frozen(0x90E8EDF2), 1.2), OutlinePen = FrozenPen(Outline, 1);

    // A drag handle: a ring about one of the bone's axes, or an arrow along one of the model's.
    readonly record struct Handle(bool Moves, int Axis);

    PerspectiveCamera? camera;
    UIElement? mouseHost;
    Gta6TargetSkeleton? skeleton;
    Quaternion[] rotation = [];
    Vector3[] position = [];
    int selected = -1, hoveredBone = -1;
    Handle? hovered, dragged;
    Point dragStart;
    // How the grabbed point moves on screen for each radian or metre.
    System.Windows.Vector dragDirection;

    public PoseOverlay()
    {
        ClipToBounds = true;
        MouseLeave += (_, _) => Hover(null, -1);
    }

    public bool IsDragging => dragged != null;

    public event Action<string>? BonePicked;
    public event Action? DragStarted;

    /// <summary>The picked bone was turned about one of its axes, or moved along one of the model's: radians or metres since the drag started.</summary>
    public event Action<Vector3, float>? Turned, Moved;

    /// <summary>Draws over a viewport as its camera sees; the wheel zooms it over the handles too.</summary>
    internal void Attach(AnimatedModelViewport viewport)
    {
        camera = viewport.ViewCamera;
        mouseHost = viewport.MouseHost;
        camera.Changed += (_, _) => InvalidateVisual();
    }

    public void SetPose(Gta6TargetSkeleton shown, Quaternion[] worldRotation, Vector3[] worldPosition)
    {
        skeleton = shown;
        rotation = worldRotation;
        position = worldPosition;
        InvalidateVisual();
    }

    public void Select(string? bone)
    {
        selected = skeleton == null || bone == null ? -1 : Array.IndexOf(skeleton.Bones, bone);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ projection

    // Where a point is on screen and how many pixels a metre is there; null behind the camera.
    (Point Screen, double Scale)? Project(Vector3 point)
    {
        if (camera == null || ActualWidth <= 0)
            return null;
        var forward = camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, camera.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, forward);
        var offset = new Point3D(point.X, point.Y, point.Z) - camera.Position;
        double depth = Vector3D.DotProduct(offset, forward);
        if (depth < camera.NearPlaneDistance)
            return null;
        // The field of view is the horizontal one.
        double scale = ActualWidth / 2 / Math.Tan(camera.FieldOfView * Math.PI / 360) / depth;
        return (new Point(ActualWidth / 2 + Vector3D.DotProduct(offset, right) * scale, ActualHeight / 2 - Vector3D.DotProduct(offset, up) * scale), scale);
    }

    bool HasHandles => selected >= 0 && selected < position.Length;

    IEnumerable<Handle> Handles()
    {
        for (int axis = 0; axis < 3; axis++)
            yield return new Handle(false, axis);
        if (selected == skeleton!.Root)
            for (int axis = 0; axis < 3; axis++)
                yield return new Handle(true, axis);
    }

    // The points a handle is drawn through, in model space, and the way each moves for a radian or metre of it.
    (Vector3 Point, Vector3 Way)[] Shape(Handle handle)
    {
        var center = position[selected];
        if (Project(center) is not { } at)
            return [];
        if (handle.Moves)
        {
            var end = Axes[handle.Axis] * (float)(ArrowLength / at.Scale);
            return [(center, Axes[handle.Axis]), (center + end, Axes[handle.Axis])];
        }
        float radius = (float)(RingRadius / at.Scale);
        var u = Vector3.Transform(Axes[(handle.Axis + 1) % 3], rotation[selected]) * radius;
        var v = Vector3.Transform(Axes[(handle.Axis + 2) % 3], rotation[selected]) * radius;
        var shape = new (Vector3, Vector3)[RingPoints + 1];
        for (int i = 0; i <= RingPoints; i++)
        {
            var (sin, cos) = MathF.SinCos(i * 2 * MathF.PI / RingPoints);
            shape[i] = (center + u * cos + v * sin, v * cos - u * sin);
        }
        return shape;
    }

    // ------------------------------------------------------------------ mouse

    (Handle? Handle, int Bone) Find(Point mouse)
    {
        if (skeleton == null)
            return (null, -1);
        int bone = -1;
        double nearest = BoneReach;
        for (int i = 0; i < position.Length; i++)
        {
            if (!Gta6AnimationProject.IsPosable(skeleton.Bones[i]) || Project(position[i]) is not { } at)
                continue;
            double distance = (at.Screen - mouse).Length;
            if (distance < nearest)
                (nearest, bone) = (distance, i);
        }
        // A dot right under the mouse wins over the handles of the bone picked before.
        if (bone >= 0 && bone != selected && nearest < BoneReach / 2)
            return (null, bone);
        Handle? handle = null;
        double reach = HandleReach;
        if (HasHandles)
            foreach (var candidate in Handles())
            {
                double distance = Distance(candidate, mouse, out _);
                if (distance < reach)
                    (reach, handle) = (distance, candidate);
            }
        return handle != null ? (handle, -1) : (null, bone);
    }

    double Distance(Handle handle, Point mouse, out (Vector3 Point, Vector3 Way) nearest)
    {
        nearest = default;
        double best = double.MaxValue;
        var shape = Shape(handle);
        for (int i = 1; i < shape.Length; i++)
        {
            if (Project(shape[i - 1].Point) is not { } from || Project(shape[i].Point) is not { } to)
                continue;
            var line = to.Screen - from.Screen;
            double along = line.LengthSquared < 1e-9 ? 0 : Math.Clamp((mouse - from.Screen) * line / line.LengthSquared, 0, 1);
            double distance = (from.Screen + line * along - mouse).Length;
            if (distance < best)
                (best, nearest) = (distance, shape[along < 0.5 ? i - 1 : i]);
        }
        return best;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var (handle, bone) = Find(hitTestParameters.HitPoint);
        return dragged != null || handle != null || bone >= 0 ? new PointHitTestResult(this, hitTestParameters.HitPoint) : null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var mouse = e.GetPosition(this);
        var (handle, bone) = Find(mouse);
        e.Handled = true;
        if (handle is not { } grabbed)
        {
            if (bone >= 0)
                BonePicked?.Invoke(skeleton!.Bones[bone]);
            return;
        }
        Distance(grabbed, mouse, out var point);
        const float Step = 0.01f;
        if (Project(point.Point) is not { } from || Project(point.Point + point.Way * Step) is not { } to || !CaptureMouse())
            return;
        dragDirection = (to.Screen - from.Screen) / Step;
        dragStart = mouse;
        dragged = grabbed;
        DragStarted?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var mouse = e.GetPosition(this);
        if (dragged is not { } handle)
        {
            var (over, bone) = Find(mouse);
            Hover(over, bone);
            return;
        }
        // A point that moves towards the eye hardly moves on screen: it takes at least this many pixels.
        const double LeastPixels = 25;
        double length = Math.Max(dragDirection.Length, LeastPixels);
        double amount = (mouse - dragStart) * dragDirection / (length * length);
        (handle.Moves ? Moved : Turned)?.Invoke(Axes[handle.Axis], (float)amount);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragged != null)
            ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragged = null;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        mouseHost?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        e.Handled = true;
    }

    void Hover(Handle? handle, int bone)
    {
        if (handle == hovered && bone == hoveredBone)
            return;
        (hovered, hoveredBone) = (handle, bone);
        Cursor = handle != null ? Cursors.SizeAll : Cursors.Hand;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext drawing)
    {
        if (skeleton == null)
            return;
        var screen = position.Select((point, i) => Gta6AnimationProject.IsPosable(skeleton.Bones[i]) ? Project(point)?.Screen : null).ToArray();
        for (int i = 0; i < screen.Length; i++)
            if (screen[i] is { } at && skeleton.Parents[i] is >= 0 and var parent && screen[parent] is { } from)
                drawing.DrawLine(LinkPen, from, at);
        for (int i = 0; i < screen.Length; i++)
            if (screen[i] is { } at)
            {
                double size = i == selected || i == hoveredBone ? 5 : IsFinger(skeleton.Bones[i]) ? 2 : 3.5;
                drawing.DrawEllipse(i == selected ? SelectedBrush : i == hoveredBone ? HoverBrush : BoneBrush, OutlinePen, at, size, size);
            }
        if (HasHandles)
            foreach (var handle in Handles())
                DrawHandle(drawing, handle);
        if (hoveredBone >= 0 && hoveredBone < screen.Length && screen[hoveredBone] is { } label)
            DrawLabel(drawing, label, BoneLabel(skeleton.Bones[hoveredBone]));
    }

    void DrawHandle(DrawingContext drawing, Handle handle)
    {
        var points = Shape(handle).Select(item => Project(item.Point)?.Screen).OfType<Point>().ToArray();
        if (points.Length < 2)
            return;
        bool active = (dragged ?? hovered) == handle;
        var brush = active ? SelectedBrush : AxisBrushes[handle.Axis];
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points[1..], true, true);
        }
        drawing.DrawGeometry(null, new Pen(brush, active ? 3 : 2), geometry);
        if (handle.Moves)
            drawing.DrawEllipse(brush, OutlinePen, points[^1], 5, 5);
    }

    void DrawLabel(DrawingContext drawing, Point at, string name)
    {
        var text = new FormattedText(name, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, HoverBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var place = new Point(at.X + 10, at.Y - text.Height - 4);
        drawing.DrawRectangle(Outline, null, new Rect(place.X - 4, place.Y - 2, text.Width + 8, text.Height + 4));
        drawing.DrawText(text, place);
    }

    static bool IsFinger(string bone) => bone.Contains("Finger", StringComparison.Ordinal);

    /// <summary>A bone's name as shown: without the prefix every one of them has.</summary>
    internal static string BoneLabel(string bone) => bone.StartsWith("SKEL_", StringComparison.Ordinal) ? bone[5..].Replace('_', ' ') : bone;

    static SolidColorBrush Frozen(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }
}
