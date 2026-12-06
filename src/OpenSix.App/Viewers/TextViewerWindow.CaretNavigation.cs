using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    void MatchCarets_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && TryAddMatchCaret(e.GetPosition(Body.TextArea.TextView), Keyboard.Modifiers))
            e.Handled = true;
        else
            ClearMatchCarets();
    }

    bool TryAddMatchCaret(Point point, ModifierKeys modifiers)
    {
        if (modifiers is not (ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift)))
            return false;
        var view = Body.TextArea.TextView;
        if (point.X < 0 || point.Y < 0 || view.GetPosition(point + view.ScrollOffset) is not { } position)
            return false;

        int offset = Body.Document.GetOffset(position.Location);
        AddCaretsAt(new MatchCaret(offset, offset, AtLineEnd: position.IsAtEndOfLine), modifiers.HasFlag(ModifierKeys.Shift));
        return true;
    }

    void AddCaretsAt(MatchCaret target, bool extendRows)
    {
        int primary = Body.CaretOffset;
        int anchor = primary == Body.SelectionStart ? Body.SelectionStart + Body.SelectionLength : Body.SelectionStart;
        var carets = matchCarets.Length == 0 ? [new MatchCaret(anchor, primary, AtLineEnd: Body.TextArea.Caret.Position.IsAtEndOfLine)]
            : matchCarets.ToList();
        var primaryCaret = carets[primaryMatchCaretIndex];
        var added = extendRows ? CaretsThroughRows(lastAddedCaret ?? primaryCaret, target) : [target];
        var positions = carets.Select(caret => caret.Offset).ToHashSet();
        foreach (var caret in added)
        {
            if (!positions.Add(caret.Offset))
                continue;
            carets.Add(caret);
            lastAddedCaret = caret;
        }
        PlaceCarets(carets, primaryCaret, reveal: false);
    }

    IEnumerable<MatchCaret> CaretsThroughRows(MatchCaret anchor, MatchCaret target)
    {
        var (start, row, column) = DisplayCaret(anchor);
        var (finish, targetRow, _) = DisplayCaret(target);
        double x = start.GetTextLineVisualXPosition(start.TextLines[row], column);
        if (start.FirstDocumentLine.Offset > finish.FirstDocumentLine.Offset ||
            (ReferenceEquals(start, finish) && row > targetRow))
        {
            (start, finish) = (finish, start);
            (row, targetRow) = (targetRow, row);
        }

        var view = Body.TextArea.TextView;
        while (true)
        {
            bool last = ReferenceEquals(start, finish);
            int limit = last ? targetRow + 1 : start.TextLines.Count;
            for (; row < limit; row++)
            {
                var (offset, atEnd) = OffsetAtX(start, row, x);
                yield return new MatchCaret(offset, offset, AtLineEnd: atEnd);
            }
            if (last || start.LastDocumentLine.NextLine is not { } next)
                yield break;
            start = view.GetOrConstructVisualLine(next);
            row = 0;
        }
    }

    bool HandleMatchCaretKey(KeyEventArgs e)
    {
        if (e.Handled || !Body.IsKeyboardFocusWithin || !ApplyMatchCaretKey(e.Key, Keyboard.Modifiers))
            return false;
        e.Handled = true;
        return true;
    }

    bool ApplyMatchCaretKey(Key key, ModifierKeys modifiers)
    {
        if (matchCarets.Length == 0 || (modifiers & ~(ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            return false;
        bool control = modifiers.HasFlag(ModifierKeys.Control);
        bool select = modifiers.HasFlag(ModifierKeys.Shift);
        if (key is Key.Left or Key.Right or Key.Home or Key.End || (!control && (key is Key.Up or Key.Down)))
        {
            lastAddedCaret = null;
            var moved = matchCarets.Select(caret => MoveMatchCaret(caret, key, control, select)).ToArray();
            PlaceCarets(moved, moved[primaryMatchCaretIndex]);
        }
        else if (modifiers == ModifierKeys.None && key == Key.Escape)
        {
            ClearMatchCarets();
        }
        else if (modifiers == ModifierKeys.None && !Body.IsReadOnly && (key is Key.Enter or Key.Tab or Key.Back or Key.Delete))
        {
            switch (key)
            {
                case Key.Enter:
                    ApplyMatchEdit(format.NewLine);
                    break;
                case Key.Tab:
                    ApplyMatchEdit("\t");
                    break;
                case Key.Back:
                    ApplyMatchEdit("", LogicalDirection.Backward);
                    break;
                case Key.Delete:
                    ApplyMatchEdit("", LogicalDirection.Forward);
                    break;
            }
        }
        else
        {
            return false;
        }
        return true;
    }

    MatchCaret MoveMatchCaret(MatchCaret caret, Key key, bool control, bool select)
    {
        int current = caret.Offset;
        int offset;
        double? x = null;
        bool atEnd = false;
        switch (key)
        {
            case Key.Left:
            case Key.Right:
                bool backwards = key == Key.Left;
                offset = !select && caret.Length > 0 ? (backwards ? caret.Start : caret.End)
                    : Neighbor(current, backwards ? LogicalDirection.Backward : LogicalDirection.Forward, control);
                break;
            case Key.Home:
                offset = control ? 0 : Body.Document.GetLineByOffset(current).Offset;
                break;
            case Key.End:
                offset = control ? Body.Document.TextLength : Body.Document.GetLineByOffset(current).EndOffset;
                break;
            default:
                (offset, x, atEnd) = MoveVertically(caret, key == Key.Down);
                break;
        }
        return new MatchCaret(select ? caret.Anchor : offset, offset, x, atEnd);
    }

    int Neighbor(int offset, LogicalDirection direction, bool word)
    {
        var mode = word ? CaretPositioningMode.WordStartOrSymbol : CaretPositioningMode.Normal;
        int next = TextUtilities.GetNextCaretPosition(Body.Document, offset, direction, mode);
        return next >= 0 ? next : offset;
    }

    (int Offset, double X, bool AtEnd) MoveVertically(MatchCaret caret, bool down)
    {
        var (visual, row, column) = DisplayCaret(caret);
        double x = caret.PreferredX ?? visual.GetTextLineVisualXPosition(visual.TextLines[row], column);
        row += down ? 1 : -1;
        if (row < 0 || row == visual.TextLines.Count)
        {
            var neighbor = down ? visual.LastDocumentLine.NextLine : visual.FirstDocumentLine.PreviousLine;
            if (neighbor == null)
                return (caret.Offset, x, caret.AtLineEnd);
            visual = Body.TextArea.TextView.GetOrConstructVisualLine(neighbor);
            row = down ? 0 : visual.TextLines.Count - 1;
        }
        var (offset, atEnd) = OffsetAtX(visual, row, x);
        return (offset, x, atEnd);
    }

    (VisualLine Visual, int Row, int Column) DisplayCaret(MatchCaret caret)
    {
        var line = Body.Document.GetLineByOffset(caret.Offset);
        var visual = Body.TextArea.TextView.GetOrConstructVisualLine(line);
        int column = visual.GetVisualColumn(caret.Offset - visual.FirstDocumentLine.Offset);
        return (visual, visual.TextLines.IndexOf(visual.GetTextLine(column, caret.AtLineEnd)), column);
    }

    static (int Offset, bool AtEnd) OffsetAtX(VisualLine visual, int row, double x)
    {
        int column = visual.GetVisualColumn(visual.TextLines[row], x, allowVirtualSpace: false);
        bool atEnd = row + 1 < visual.TextLines.Count && column == visual.GetTextLineVisualStartColumn(visual.TextLines[row + 1]);
        return (visual.FirstDocumentLine.Offset + visual.GetRelativeOffset(column), atEnd);
    }
}
