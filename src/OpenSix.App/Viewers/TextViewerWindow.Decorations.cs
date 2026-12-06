using System.Windows;
using System.Windows.Media;
using OpenSix.Core.Formats;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace OpenSix.App.Viewers;

public partial class TextViewerWindow
{
    void InitializeDecorations()
    {
        Body.Options.EnableHyperlinks = false;
        Body.Options.EnableEmailHyperlinks = false;
        Body.Options.EnableRectangularSelection = false;
        Body.TextArea.TextView.BackgroundRenderers.Add(new MatchRenderer(this));
        Body.TextArea.SelectionChanged += (_, _) => InvalidateDecorations();
    }

    void InvalidateDecorations() => Body.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    void ShowWhitespace_Click(object sender, RoutedEventArgs e)
    {
        settings.TextViewerShowWhitespace = ShowWhitespace.IsChecked == true;
        settings.Save();
        ApplyWhitespace();
    }

    void ApplyWhitespace()
    {
        bool visible = showingText && ShowWhitespace.IsChecked == true;
        Body.Options.ShowSpaces = visible;
        Body.Options.ShowTabs = visible;
        Body.Options.ShowEndOfLine = visible;
    }

    sealed class MatchRenderer(TextViewerWindow owner) : IBackgroundRenderer
    {
        static readonly Brush MatchBrush = CreateMatchBrush();

        public KnownLayer Layer => KnownLayer.Background;

        static Brush CreateMatchBrush()
        {
            var brush = new SolidColorBrush(Color.FromArgb(100, 249, 168, 35));
            brush.Freeze();
            return brush;
        }

        public void Draw(TextView textView, DrawingContext drawing)
        {
            var matches = owner.HighlightedMatches;
            var carets = owner.matchCarets;
            if ((matches.Count == 0 && carets.Length == 0) || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
                return;

            int start = textView.VisualLines[0].FirstDocumentLine.Offset;
            int end = textView.VisualLines[^1].LastDocumentLine.EndOffset;
            int selectionStart = owner.Body.SelectionStart;
            int selectionLength = owner.Body.SelectionLength;
            var geometry = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 1 };
            for (int index = EditorTextSearch.FirstMatchEndingAfter(matches, start); index < matches.Count; index++)
            {
                var match = matches[index];
                if (match.Start >= end)
                    break;
                if (match.Start == selectionStart && match.Length == selectionLength)
                    continue;
                int from = Math.Max(start, match.Start);
                int to = Math.Min(end, match.End);
                geometry.AddSegment(textView, new TextSegment { StartOffset = from, Length = to - from });
            }
            if (geometry.CreateGeometry() is { } highlight)
                drawing.DrawGeometry(MatchBrush, null, highlight);

            if (carets.Length == 0)
                return;
            int first = 0;
            int last = carets.Length;
            while (first < last)
            {
                int middle = first + ((last - first) >> 1);
                if (carets[middle].End < start)
                    first = middle + 1;
                else
                    last = middle;
            }

            var selection = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 1 };
            for (int index = first; index < carets.Length && carets[index].Start < end; index++)
            {
                if (index == owner.primaryMatchCaretIndex)
                    continue;
                int from = Math.Max(start, carets[index].Start);
                int to = Math.Min(end, carets[index].End);
                if (from < to)
                    selection.AddSegment(textView, new TextSegment { StartOffset = from, Length = to - from });
            }
            if (selection.CreateGeometry() is { } selected)
                drawing.DrawGeometry(owner.Body.TextArea.SelectionBrush, null, selected);

            var pen = new Pen(owner.Body.Foreground, 1);
            for (int index = first; index < carets.Length && carets[index].Start <= end; index++)
            {
                if (index == owner.primaryMatchCaretIndex)
                    continue;
                var caret = carets[index];
                if (caret.Offset < start || caret.Offset > end)
                    continue;
                var position = new TextViewPosition(textView.Document.GetLocation(caret.Offset)) { IsAtEndOfLine = caret.AtLineEnd };
                if (textView.GetVisualLine(position.Line) == null)
                    continue;
                Point top = textView.GetVisualPosition(position, VisualYPosition.LineTop);
                Point bottom = textView.GetVisualPosition(position, VisualYPosition.LineBottom);
                drawing.DrawLine(pen, top - textView.ScrollOffset, bottom - textView.ScrollOffset);
            }
        }
    }
}
