using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// An animation project's keys by bone and frame. The ruler goes to a frame; keys are picked by a click (Ctrl adds) or a
/// box and dragged to other frames.
/// </summary>
sealed class KeyTimeline : FrameworkElement
{
    const double Gutter = 130, RulerHeight = 20, RowHeight = 18, Edge = 14, KeySize = 5, DragStart = 3;

    enum DragKind { None, Frame, Keys, Box }

    readonly HashSet<Gta6KeyPlace> selection = [];
    Gta6AnimationProject project = new();
    string[] rows = [];
    string? bone;
    double frame;
    int firstRow, movedBy;
    DragKind drag;
    Point dragFrom, dragTo;

    public KeyTimeline()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public bool IsDragging => drag != DragKind.None;

    public event Action<int>? FrameRequested;
    public event Action<string>? BonePicked;
    public event Action? SelectionChanged;

    /// <summary>The selected keys were dragged by a number of frames.</summary>
    public event Action<int>? KeysMoved;

    public IReadOnlyCollection<Gta6KeyPlace> Selection => selection;

    /// <summary>Shows a project's keys, with a row for the picked bone even while it has none.</summary>
    public void Show(Gta6AnimationProject shown, string? pickedBone)
    {
        project = shown;
        bone = pickedBone;
        rows = [.. project.Keys.Keys.Append(pickedBone).OfType<string>().Distinct().OrderBy(name => name != Gta6AnimationProject.RootBone).ThenBy(name => name, StringComparer.Ordinal)];
        firstRow = Math.Clamp(firstRow, 0, Math.Max(0, rows.Length - VisibleRows));
        if (selection.RemoveWhere(place => project.KeyAt(place) == null) > 0)
            SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void ShowFrame(double shown)
    {
        frame = shown;
        InvalidateVisual();
    }

    public void Select(IEnumerable<Gta6KeyPlace> places)
    {
        selection.Clear();
        selection.UnionWith(places);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    int VisibleRows => Math.Max(1, (int)((ActualHeight - RulerHeight) / RowHeight));
    double FrameWidth => Math.Max(1, ActualWidth - Gutter - 2 * Edge) / project.LastFrame;
    double X(double at) => Gutter + Edge + at * FrameWidth;
    int FrameAt(double x) => Math.Clamp((int)Math.Round((x - Gutter - Edge) / FrameWidth), 0, project.LastFrame);
    double RowMiddle(int row) => RulerHeight + (row - firstRow + 0.5) * RowHeight;

    // The keys shown, with their places on screen.
    IEnumerable<(Gta6KeyPlace Place, Point At)> ShownKeys()
    {
        for (int row = firstRow; row < Math.Min(rows.Length, firstRow + VisibleRows + 1); row++)
            if (project.Keys.TryGetValue(rows[row], out var track))
                foreach (int key in track.Keys)
                    if (key <= project.LastFrame)
                        yield return (new Gta6KeyPlace(rows[row], key), new Point(X(key), RowMiddle(row)));
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
        dragFrom = dragTo = e.GetPosition(this);
        movedBy = 0;
        if (dragFrom.Y < RulerHeight)
        {
            drag = DragKind.Frame;
            FrameRequested?.Invoke(FrameAt(dragFrom.X));
        }
        else if (KeyUnder(dragFrom) is { } key)
        {
            drag = DragKind.Keys;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                Select(selection.Contains(key) ? selection.Where(place => place != key).ToArray() : [.. selection, key]);
            else if (!selection.Contains(key))
                Select([key]);
            BonePicked?.Invoke(key.Bone);
        }
        else
            drag = DragKind.Box;
        CaptureMouse();
    }

    Gta6KeyPlace? KeyUnder(Point mouse)
    {
        foreach (var (place, at) in ShownKeys().OrderBy(key => (key.At - mouse).LengthSquared).Take(1))
            if (Math.Abs(at.X - mouse.X) <= KeySize + 2 && Math.Abs(at.Y - mouse.Y) <= RowHeight / 2)
                return place;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag == DragKind.None)
            return;
        dragTo = e.GetPosition(this);
        if (drag == DragKind.Frame)
            FrameRequested?.Invoke(FrameAt(dragTo.X));
        else if (drag == DragKind.Keys && selection.Count > 0)
            movedBy = Math.Max((int)Math.Round((dragTo.X - dragFrom.X) / FrameWidth), -selection.Min(place => place.Frame));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        e.Handled = true;
        var ended = drag;
        int by = movedBy;
        ReleaseMouseCapture();
        if (ended == DragKind.Keys && by != 0)
            KeysMoved?.Invoke(by);
        else if (ended == DragKind.Box && (dragTo - dragFrom).Length >= DragStart)
        {
            var box = new Rect(dragFrom, dragTo);
            var inside = ShownKeys().Where(key => box.Contains(key.At)).Select(key => key.Place);
            Select(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? [.. selection, .. inside] : inside.ToArray());
        }
        else if (ended == DragKind.Box)
        {
            Select([]);
            int row = firstRow + (int)((dragFrom.Y - RulerHeight) / RowHeight);
            if (row < rows.Length)
                BonePicked?.Invoke(rows[row]);
            if (dragFrom.X >= Gutter)
                FrameRequested?.Invoke(FrameAt(dragFrom.X));
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        drag = DragKind.None;
        movedBy = 0;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        firstRow = Math.Clamp(firstRow - Math.Sign(e.Delta) * 2, 0, Math.Max(0, rows.Length - VisibleRows));
        e.Handled = true;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext drawing)
    {
        Brush text = Theme("AppTextBrush"), muted = Theme("AppMutedTextBrush"), rail = Theme("TrackRailBrush"), pane = Theme("PaneBrush"),
            picked = Theme("TrackSelectedBrush"), accent = Theme("TrackSelectedBorderBrush");
        var line = new Pen(rail, 1);
        drawing.DrawRectangle(Theme("AppSurfaceBrush"), null, new Rect(RenderSize));
        for (int row = firstRow; row < Math.Min(rows.Length, firstRow + VisibleRows + 1); row++)
        {
            double middle = RowMiddle(row);
            if (rows[row] == bone)
                drawing.DrawRectangle(picked, null, new Rect(0, middle - RowHeight / 2, ActualWidth, RowHeight));
            drawing.DrawLine(line, new Point(Gutter, middle), new Point(ActualWidth, middle));
            DrawText(drawing, PoseOverlay.BoneLabel(rows[row]), text, new Point(8, middle), Gutter - 12);
        }
        DrawRuler(drawing, pane, muted, line);
        foreach (var (place, at) in ShownKeys())
        {
            bool chosen = selection.Contains(place);
            var shown = chosen && movedBy != 0 ? new Point(X(place.Frame + movedBy), at.Y) : at;
            DrawKey(drawing, shown, chosen ? Brushes.Orange : text, new Pen(accent, 1), project.KeyAt(place)!.Ease);
        }
        double now = X(Math.Min(frame, project.LastFrame));
        drawing.DrawLine(new Pen(Brushes.OrangeRed, 1.5), new Point(now, 0), new Point(now, ActualHeight));
        if (drag == DragKind.Box && (dragTo - dragFrom).Length >= DragStart)
        {
            drawing.PushOpacity(0.3);
            drawing.DrawRectangle(accent, null, new Rect(dragFrom, dragTo));
            drawing.Pop();
        }
    }

    void DrawRuler(DrawingContext drawing, Brush background, Brush text, Pen line)
    {
        drawing.DrawRectangle(background, null, new Rect(0, 0, ActualWidth, RulerHeight));
        DrawText(drawing, "Bone", text, new Point(8, RulerHeight / 2), Gutter - 12);
        // Numbers at least 45 pixels apart.
        int step = new[] { 1, 2, 5, 10, 20, 30, 50, 100, 200, 500, 1000, 2000, 5000 }.FirstOrDefault(frames => frames * FrameWidth >= 45, 10000);
        for (int at = 0; at <= project.LastFrame; at += step)
        {
            drawing.DrawLine(line, new Point(X(at), RulerHeight - 5), new Point(X(at), RulerHeight));
            DrawText(drawing, at.ToString(CultureInfo.CurrentCulture), text, new Point(X(at) - 6, RulerHeight / 2 - 1), 60);
        }
    }

    // A diamond for a key that eases, a square for one that holds, as the way to the next key is.
    static void DrawKey(DrawingContext drawing, Point at, Brush brush, Pen pen, Gta6KeyEase ease)
    {
        if (ease == Gta6KeyEase.Hold)
        {
            drawing.DrawRectangle(brush, pen, new Rect(at.X - KeySize + 1, at.Y - KeySize + 1, 2 * KeySize - 2, 2 * KeySize - 2));
            return;
        }
        drawing.PushTransform(new RotateTransform(45, at.X, at.Y));
        drawing.DrawRectangle(brush, pen, new Rect(at.X - KeySize + 1, at.Y - KeySize + 1, 2 * KeySize - 2, 2 * KeySize - 2));
        drawing.Pop();
    }

    void DrawText(DrawingContext drawing, string content, Brush brush, Point leftMiddle, double width)
    {
        var text = new FormattedText(content, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Tahoma"), 11, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        drawing.DrawText(text, new Point(leftMiddle.X, leftMiddle.Y - text.Height / 2));
    }

    Brush Theme(string key) => (Brush)FindResource(key);
}
