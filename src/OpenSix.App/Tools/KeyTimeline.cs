using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// The keys of an animation project's ped or object by bone and frame, or when an effect plays. The ruler goes to a frame; keys are picked by a click (Ctrl adds) or a
/// box and dragged to other frames. A hand's fingers have one row together until one of them is picked. Under the ruler is what the scene is seen
/// through, whose cuts are dragged as well.
/// </summary>
sealed class KeyTimeline : FrameworkElement
{
    // After the name of a hand: the row of its fingers.
    const string Fingers = "_fingers";
    const double Gutter = 130, RulerHeight = 20, FilmHeight = 18, RowHeight = 18, Edge = 14, KeySize = 5, CutReach = 4, DragStart = 3;

    enum DragKind { None, Frame, Keys, Box, Cut }

    // What is picked with a row's name, and the bones whose keys the row shows.
    sealed record Row(string Title, string Picks, string[] Bones);

    readonly HashSet<Gta6KeyPlace> selection = [];
    Gta6ScenePart? part;
    int lastFrame = 1;
    Row[] rows = [];
    string? bone;
    (int From, int To)? plays;
    // What the scene is seen through; empty for one without cuts.
    IReadOnlyList<(int From, int To, string? Camera)> film = [];
    // The cut that is dragged, and to which frame.
    (int From, int To) movedCut;
    double frame;
    int firstRow, pickedRow, movedBy;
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

    /// <summary>What the scene is seen through at a frame was clicked: a camera, or null for the player's own.</summary>
    public event Action<string?, int>? FilmPicked;

    /// <summary>A cut was dragged from a frame to another.</summary>
    public event Action<int, int>? CutMoved;

    public IReadOnlyCollection<Gta6KeyPlace> Selection => selection;

    /// <summary>Shows a ped's or object's keys, with a row for the picked bone even while it has none.</summary>
    /// <param name="seenThrough">What the scene is seen through (<see cref="Gta6AnimationProject.Film"/>); empty for one without cuts.</param>
    /// <param name="playsFor">For an effect, which has no keys: the frames it plays from and to.</param>
    public void Show(Gta6ScenePart shown, int last, string? pickedBone, IReadOnlyList<(int From, int To, string? Camera)> seenThrough, (int From, int To)? playsFor = null)
    {
        // The keys selected were another's; an edited project has a new part of the same name.
        if (part?.Name != shown.Name)
            selection.Clear();
        part = shown;
        lastFrame = last;
        bone = pickedBone;
        plays = playsFor;
        film = seenThrough;
        rows = plays != null ? [new Row(shown.Name, shown.Name, [])] : [.. shown.Keys.Keys.Append(pickedBone).OfType<string>().Distinct().OrderBy(name => name != shown.MovingBone).ThenBy(name => name, StringComparer.Ordinal)
            .GroupBy(name => Gta6HandPose.HandOf(name) is { } hand && (pickedBone == null || Gta6HandPose.HandOf(pickedBone) != hand) ? hand + Fingers : name)
            .Select(bones => new Row(PoseOverlay.BoneLabel(bones.Key), bones.First(), [.. bones]))];
        // The picked bone's row comes into view when another bone is picked, or when others have got their first keys before it.
        int row = Array.FindIndex(rows, other => other.Picks == pickedBone);
        if (row >= 0 && row != pickedRow)
            firstRow = Math.Clamp(firstRow, row - VisibleRows + 1, row);
        pickedRow = row;
        firstRow = Math.Clamp(firstRow, 0, Math.Max(0, rows.Length - VisibleRows));
        if (selection.RemoveWhere(place => shown.KeyAt(place) == null) > 0)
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

    // Where the rows of keys start.
    double Top => film.Count == 0 ? RulerHeight : RulerHeight + FilmHeight;
    int VisibleRows => Math.Max(1, (int)((ActualHeight - Top) / RowHeight));
    double FrameWidth => Math.Max(1, ActualWidth - Gutter - 2 * Edge) / lastFrame;
    double X(double at) => Gutter + Edge + at * FrameWidth;
    int FrameAt(double x) => Math.Clamp((int)Math.Round((x - Gutter - Edge) / FrameWidth), 0, lastFrame);
    double RowMiddle(int row) => Top + (row - firstRow + 0.5) * RowHeight;

    // The keys shown, with their places on screen. A row has one at a frame for all of its bones.
    IEnumerable<(Gta6KeyPlace[] Places, Point At)> ShownKeys()
    {
        for (int row = firstRow; row < Math.Min(rows.Length, firstRow + VisibleRows + 1); row++)
            foreach (var keys in rows[row].Bones.Where(part!.Keys.ContainsKey).SelectMany(name => part.Keys[name].Keys.Select(key => new Gta6KeyPlace(name, key))).Where(place => place.Frame <= lastFrame).GroupBy(place => place.Frame))
                yield return ([.. keys], new Point(X(keys.Key), RowMiddle(row)));
    }

    // The cut at a place of the film. The player's own camera is there from the start without one.
    int? CutUnder(Point mouse) => mouse.Y < RulerHeight || mouse.Y >= Top ? null
        : film.Where(part => part is not (0, _, null) && Math.Abs(X(part.From) - mouse.X) <= CutReach).Select(part => (int?)part.From).FirstOrDefault();

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        e.Handled = true;
        // What was typed into a field was taken with that, and may be loading a model.
        if (!IsEnabled)
            return;
        dragFrom = dragTo = e.GetPosition(this);
        movedBy = 0;
        if (dragFrom.Y < RulerHeight)
        {
            drag = DragKind.Frame;
            FrameRequested?.Invoke(FrameAt(dragFrom.X));
        }
        else if (CutUnder(dragFrom) is { } cut)
        {
            drag = DragKind.Cut;
            movedCut = (cut, cut);
        }
        else if (dragFrom.Y < Top)
        {
            if (dragFrom.X >= Gutter)
                PickFilm(FrameAt(dragFrom.X));
            return;
        }
        else if (KeyUnder(dragFrom) is { } keys)
        {
            drag = DragKind.Keys;
            bool chosen = keys.All(selection.Contains);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                Select(chosen ? selection.Except(keys).ToArray() : [.. selection, .. keys]);
            else if (!chosen)
                Select(keys);
            // Those of a whole hand stay together.
            BonePicked?.Invoke(keys.Length > 1 ? Gta6HandPose.HandOf(keys[0].Bone)! : keys[0].Bone);
        }
        else
            drag = DragKind.Box;
        if (!CaptureMouse())
            drag = DragKind.None;
    }

    void PickFilm(int at) => FilmPicked?.Invoke(film.LastOrDefault(part => part.From <= at).Camera, at);

    Gta6KeyPlace[]? KeyUnder(Point mouse)
    {
        foreach (var (places, at) in ShownKeys().OrderBy(key => (key.At - mouse).LengthSquared).Take(1))
            if (Math.Abs(at.X - mouse.X) <= KeySize + 2 && Math.Abs(at.Y - mouse.Y) <= RowHeight / 2)
                return places;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag == DragKind.None)
        {
            Cursor = CutUnder(e.GetPosition(this)) == null ? null : Cursors.SizeWE;
            return;
        }
        dragTo = e.GetPosition(this);
        if (drag == DragKind.Frame)
            FrameRequested?.Invoke(FrameAt(dragTo.X));
        else if (drag == DragKind.Keys && selection.Count > 0)
            movedBy = Gta6KeyTracks.MoveLimit(selection, (int)Math.Round((dragTo.X - dragFrom.X) / FrameWidth), lastFrame);
        else if (drag == DragKind.Cut)
            movedCut.To = FrameAt(dragTo.X);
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
        else if (ended == DragKind.Cut && movedCut.From != movedCut.To)
            CutMoved?.Invoke(movedCut.From, movedCut.To);
        else if (ended == DragKind.Cut)
            PickFilm(movedCut.From);
        else if (ended == DragKind.Box && (dragTo - dragFrom).Length >= DragStart)
        {
            var box = new Rect(dragFrom, dragTo);
            var inside = ShownKeys().Where(key => box.Contains(key.At)).SelectMany(key => key.Places);
            Select(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? [.. selection, .. inside] : inside.ToArray());
        }
        else if (ended == DragKind.Box)
        {
            Select([]);
            int row = firstRow + (int)((dragFrom.Y - Top) / RowHeight);
            if (row < rows.Length)
                BonePicked?.Invoke(rows[row].Picks);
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
            if (rows[row].Picks == bone)
                drawing.DrawRectangle(picked, null, new Rect(0, middle - RowHeight / 2, ActualWidth, RowHeight));
            drawing.DrawLine(line, new Point(Gutter, middle), new Point(ActualWidth, middle));
            DrawText(drawing, rows[row].Title, text, new Point(8, middle), Gutter - 12);
        }
        if (plays is var (from, to) && firstRow == 0)
            drawing.DrawRoundedRectangle(picked, new Pen(accent, 1), new Rect(new Point(X(from), RowMiddle(0) - KeySize), new Point(X(to), RowMiddle(0) + KeySize)), 3, 3);
        DrawRuler(drawing, pane, muted, line);
        if (film.Count > 0)
            DrawFilm(drawing, text, muted, picked, new Pen(accent, 1), pane);
        foreach (var (places, at) in ShownKeys())
        {
            bool chosen = places.Any(selection.Contains);
            var shown = chosen && movedBy != 0 ? new Point(X(places[0].Frame + movedBy), at.Y) : at;
            DrawKey(drawing, shown, chosen ? Brushes.Orange : text, new Pen(accent, 1), part!.KeyAt(places[0])!.Ease);
        }
        double now = X(Math.Min(frame, lastFrame));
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
        for (int at = 0; at <= lastFrame; at += step)
        {
            drawing.DrawLine(line, new Point(X(at), RulerHeight - 5), new Point(X(at), RulerHeight));
            DrawText(drawing, at.ToString(CultureInfo.CurrentCulture), text, new Point(X(at) - 6, RulerHeight / 2 - 1), 60);
        }
    }

    // Which camera is on from where to where: the picked one is filled in.
    void DrawFilm(DrawingContext drawing, Brush text, Brush muted, Brush picked, Pen edge, Brush background)
    {
        double middle = RulerHeight + FilmHeight / 2;
        drawing.DrawRectangle(background, null, new Rect(0, RulerHeight, ActualWidth, FilmHeight));
        DrawText(drawing, "Seen through", muted, new Point(8, middle), Gutter - 12);
        foreach (var (from, to, camera) in film)
        {
            var box = new Rect(X(from), RulerHeight + 2, X(to) - X(from), FilmHeight - 4);
            if (camera != null)
                drawing.DrawRectangle(camera == part?.Name ? picked : null, edge, box);
            const double Margin = 5;
            if (box.Width > 4 * Margin)
                DrawText(drawing, camera ?? "the player's own camera", camera == null ? muted : text, new Point(box.Left + Margin, middle), box.Width - 2 * Margin);
        }
        if (drag == DragKind.Cut)
            drawing.DrawLine(new Pen(Brushes.Orange, 2), new Point(X(movedCut.To), RulerHeight), new Point(X(movedCut.To), Top));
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
