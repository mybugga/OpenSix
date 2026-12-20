using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    readonly record struct MatchCaret(int Anchor, int Offset, double? PreferredX = null, bool AtLineEnd = false)
    {
        public int Start => Math.Min(Anchor, Offset);
        public int End => Math.Max(Anchor, Offset);
        public int Length => End - Start;
    }

    MatchCaret[] matchCarets = [];
    int primaryMatchCaretIndex;
    MatchCaret? lastAddedCaret;
    bool updatingMatchCarets;

    void InitializeMatchCarets()
    {
        Body.TextArea.TextEntering += (_, e) =>
        {
            if (matchCarets.Length == 0 || Body.IsReadOnly)
                return;
            ApplyMatchEdit(e.Text);
            e.Handled = true;
        };
        Body.TextArea.PreviewMouseDown += MatchCarets_MouseDown;
        Body.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (!updatingMatchCarets)
                ClearMatchCarets();
        };
        CommandManager.AddPreviewCanExecuteHandler(Body.TextArea, MatchCarets_CanExecute);
        CommandManager.AddPreviewExecutedHandler(Body.TextArea, MatchCarets_Command);
    }

    void MatchCarets_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if ((e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut) &&
            matchCarets.Any(caret => caret.Length > 0))
        {
            e.CanExecute = e.Command == ApplicationCommands.Copy || !Body.IsReadOnly;
            e.Handled = true;
        }
    }

    void MatchCarets_Command(object sender, ExecutedRoutedEventArgs e)
    {
        if (matchCarets.Length == 0)
            return;
        try
        {
            if (e.Command == ApplicationCommands.Paste && !Body.IsReadOnly && Clipboard.ContainsText())
            {
                ApplyMatchEdit(Clipboard.GetText());
                e.Handled = true;
            }
            else if ((e.Command == ApplicationCommands.Copy || (e.Command == ApplicationCommands.Cut && !Body.IsReadOnly)) &&
                matchCarets.Any(caret => caret.Length > 0))
            {
                Infrastructure.SafeClipboard.SetText(string.Join(Environment.NewLine, matchCarets.Where(caret => caret.Length > 0)
                    .Select(caret => Body.Document.GetText(caret.Start, caret.Length))));
                if (e.Command == ApplicationCommands.Cut)
                    ApplyMatchEdit("");
                e.Handled = true;
            }
        }
        catch (ExternalException)
        {
            ClearMatchCarets();
        }
    }

    void PlaceMatchCarets(IEnumerable<int> offsets)
    {
        lastAddedCaret = null;
        PlaceCarets(offsets.Select(offset => new MatchCaret(offset, offset)));
    }

    void PlaceCarets(IEnumerable<MatchCaret> carets, MatchCaret? primary = null, bool reveal = true)
    {
        updatingMatchCarets = true;
        try
        {
            SetMatchCarets(carets, primary);
            Body.TextArea.Focus();
            if (reveal)
                ScrollToOffset(Body.CaretOffset);
        }
        finally
        {
            updatingMatchCarets = false;
        }
    }

    void SetMatchCarets(IEnumerable<MatchCaret> carets, MatchCaret? preferredPrimary)
    {
        var normalized = NormalizeCarets(carets);
        matchCarets = normalized.Count > 1 ? normalized.ToArray() : [];
        primaryMatchCaretIndex = preferredPrimary is { } preferred ? FindCaretIndex(normalized, preferred) : 0;
        if (normalized.Count > 0)
        {
            var primary = normalized[primaryMatchCaretIndex];
            var position = new ICSharpCode.AvalonEdit.TextViewPosition(Body.Document.GetLocation(primary.Offset))
            {
                IsAtEndOfLine = primary.AtLineEnd,
            };
            Body.TextArea.Caret.Position = position;
            Body.TextArea.Selection = Selection.Create(Body.TextArea, primary.Anchor, primary.Offset);
        }
        InvalidateDecorations();
    }

    static int FindCaretIndex(List<MatchCaret> carets, MatchCaret target)
    {
        int exact = carets.IndexOf(target);
        if (exact >= 0)
            return exact;
        return Math.Max(0, carets.FindIndex(caret => caret.Start <= target.Start && caret.End >= target.End));
    }

    static List<MatchCaret> NormalizeCarets(IEnumerable<MatchCaret> carets)
    {
        var normalized = new List<MatchCaret>();
        foreach (var caret in carets.OrderBy(caret => caret.Start).ThenBy(caret => caret.End))
        {
            if (normalized.Count == 0 || (caret.Start >= normalized[^1].End && caret.Start != normalized[^1].Start))
            {
                normalized.Add(caret);
                continue;
            }
            var previous = normalized[^1];
            if (caret.End <= previous.End)
                continue;
            normalized[^1] = previous.Offset < previous.Anchor
                ? new MatchCaret(caret.End, previous.Start) : new MatchCaret(previous.Start, caret.End);
        }
        return normalized;
    }

    void ClearMatchCarets()
    {
        lastAddedCaret = null;
        primaryMatchCaretIndex = 0;
        if (matchCarets.Length == 0)
            return;
        matchCarets = [];
        InvalidateDecorations();
    }

    void ApplyMatchEdit(string inserted, LogicalDirection? remove = null)
    {
        var ranges = matchCarets.Select(caret =>
        {
            int start = caret.Length == 0 && remove == LogicalDirection.Backward
                ? Neighbor(caret.Offset, LogicalDirection.Backward, word: false) : caret.Start;
            int end = caret.Length == 0 && remove == LogicalDirection.Forward
                ? Neighbor(caret.Offset, LogicalDirection.Forward, word: false) : caret.End;
            return new MatchCaret(start, end);
        }).ToArray();
        var edits = NormalizeCarets(ranges);
        if (Body.Document.TextLength + (long)edits.Count * inserted.Length - edits.Sum(edit => edit.Length) > int.MaxValue)
        {
            AppMessageBox.Show(this, "The pasted text is too large for all the carets.", ViewerText("EditorTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var positions = new MatchCaret[edits.Count];
        long delta = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            int position = checked((int)(edits[i].Start + delta + inserted.Length));
            positions[i] = new MatchCaret(position, position);
            delta += inserted.Length - edits[i].Length;
        }
        lastAddedCaret = null;
        updatingMatchCarets = true;
        try
        {
            using (Body.Document.RunUpdate())
                for (int index = edits.Count - 1; index >= 0; index--)
                    Body.Document.Replace(edits[index].Start, edits[index].Length, inserted);
            SetMatchCarets(positions, positions[FindCaretIndex(edits, ranges[primaryMatchCaretIndex])]);
            Body.TextArea.Caret.BringCaretToView();
        }
        finally
        {
            updatingMatchCarets = false;
        }
    }
}
