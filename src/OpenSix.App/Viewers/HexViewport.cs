using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.Core.Formats;

namespace OpenSix.App.Viewers;

public sealed class HexViewport : FrameworkElement
{
    const int Columns = 16;
    const double RowHeight = 20;
    const double MarginWidth = 10;
    const double FontSize = 13;
    const string Digits = "0123456789ABCDEF";
    static readonly Typeface Typeface = new("Consolas");

    BinaryViewSource? source;
    long anchor, cursor, firstRow;
    long cachedOffset = -1;
    byte[] page = [];
    double characterWidth = 8;

    internal event Action? Changed;

    public HexViewport()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    internal void SetSource(BinaryViewSource reader)
    {
        source = reader;
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal long Length => source?.Length ?? 0;
    internal long CaretOffset => cursor;
    internal long FirstRow => firstRow;
    internal int VisibleRows => Math.Max(1, (int)(ActualHeight / RowHeight));
    internal long MaximumRow => Math.Max(0, Length / Columns + (Length % Columns == 0 ? 0 : 1) - VisibleRows);
    internal long SelectionStart => Math.Min(anchor, cursor);
    internal long SelectionLength => Length == 0 ? 0 : Math.Abs(cursor - anchor) + 1;

    internal void ScrollTo(long row)
    {
        row = Math.Clamp(row, 0, MaximumRow);
        if (row == firstRow)
            return;
        firstRow = row;
        Changed?.Invoke();
        InvalidateVisual();
    }

    internal void SelectBytes(long start, long count = 1)
    {
        if (Length == 0)
            return;
        anchor = Math.Clamp(start, 0, Length - 1);
        cursor = anchor + Math.Clamp(count, 1, Length - anchor) - 1;
        Reveal(anchor);
        SelectionChanged();
    }

    void MoveCursor(long offset, bool extend)
    {
        if (Length == 0)
            return;
        cursor = Math.Clamp(offset, 0, Length - 1);
        if (!extend)
            anchor = cursor;
        Reveal(cursor);
        SelectionChanged();
    }

    void Reveal(long offset)
    {
        long row = offset / Columns;
        if (row < firstRow)
            ScrollTo(row);
        else if (row - firstRow >= VisibleRows)
            ScrollTo(row - VisibleRows + 1);
    }

    void SelectionChanged()
    {
        Changed?.Invoke();
        InvalidateVisual();
    }

    double HexStart => MarginWidth + (Length > uint.MaxValue ? 18 : 10) * characterWidth;
    double TextStart => HexStart + 51 * characterWidth;
    static int HexColumn(int column) => 3 * column + (column >= 8 ? 1 : 0);
    double HexPosition(int column) => HexStart + HexColumn(column) * characterWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        characterWidth = Format("0", Brushes.Black).WidthIncludingTrailingWhitespace;
        return new Size(TextStart + Columns * characterWidth + MarginWidth, 0);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        long caretRow = cursor / Columns;
        int previousRows = Math.Max(1, (int)(sizeInfo.PreviousSize.Height / RowHeight));
        bool caretWasVisible = caretRow >= firstRow && caretRow - firstRow < previousRows;
        firstRow = Math.Min(firstRow, MaximumRow);
        if (caretWasVisible)
            Reveal(cursor);
        SelectionChanged();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (source == null || Length == 0)
            return;

        var foreground = (Brush)FindResource("AppTitleTextBrush");
        var muted = (Brush)FindResource("AppMutedTextBrush");
        var highlight = SystemColors.HighlightBrush;
        var selectedText = SystemColors.HighlightTextBrush;
        long offset = firstRow * Columns;
        int count = (int)Math.Min((VisibleRows + 1) * Columns, Length - offset);
        try
        {
            if (page.Length != count || cachedOffset != offset)
            {
                var nextPage = new byte[count];
                source.Read(offset, nextPage);
                page = nextPage;
                cachedOffset = offset;
            }
        }
        catch (IOException error)
        {
            drawing.DrawText(Format(error.Message, (Brush)FindResource("AppErrorTextBrush")), new Point(MarginWidth, 4));
            return;
        }

        Span<char> hexRow = stackalloc char[Columns * 3 + 1];
        Span<char> textRow = stackalloc char[Columns];
        for (int index = 0; index < count; index += Columns)
        {
            double top = index / Columns * RowHeight;
            long rowOffset = offset + index;
            drawing.DrawText(Format(rowOffset.ToString(Length > uint.MaxValue ? "X16" : "X8"), muted),
                new Point(MarginWidth, top + 2));
            int rowSize = Math.Min(Columns, count - index);
            hexRow.Fill(' ');
            for (int col = 0; col < rowSize; col++)
            {
                byte value = page[index + col];
                int digit = HexColumn(col);
                hexRow[digit] = Digits[value >> 4];
                hexRow[digit + 1] = Digits[value & 15];
                textRow[col] = HexDump.Printable(value);
            }
            var hex = Format(new string(hexRow[..(HexColumn(rowSize - 1) + 2)]), foreground);
            var ascii = Format(new string(textRow[..rowSize]), foreground);
            int firstSelected = (int)Math.Clamp(SelectionStart - rowOffset, 0, rowSize);
            int lastSelected = (int)Math.Clamp(SelectionStart + SelectionLength - rowOffset, 0, rowSize);
            if (firstSelected < lastSelected)
            {
                int hexStart = HexColumn(firstSelected);
                int hexSize = HexColumn(lastSelected - 1) + 2 - hexStart;
                int selectionSize = lastSelected - firstSelected;
                drawing.DrawRectangle(highlight, null, new Rect(HexStart + hexStart * characterWidth, top,
                    hexSize * characterWidth, RowHeight));
                drawing.DrawRectangle(highlight, null, new Rect(TextStart + firstSelected * characterWidth, top,
                    selectionSize * characterWidth, RowHeight));
                hex.SetForegroundBrush(selectedText, hexStart, hexSize);
                ascii.SetForegroundBrush(selectedText, firstSelected, selectionSize);
            }
            drawing.DrawText(hex, new Point(HexStart, top + 2));
            drawing.DrawText(ascii, new Point(TextStart, top + 2));
        }
    }

    FormattedText Format(string text, Brush color) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, FontSize, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    long OffsetAt(Point point)
    {
        int row = Math.Clamp((int)(point.Y / RowHeight), 0, VisibleRows);
        int column = point.X >= TextStart ? (int)((point.X - TextStart) / characterWidth) :
            (int)((point.X - HexStart - (point.X >= HexPosition(8) ? characterWidth : 0)) / (3 * characterWidth));
        return (firstRow + row) * Columns + Math.Clamp(column, 0, Columns - 1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        MoveCursor(OffsetAt(e.GetPosition(this)), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
            return;
        Point location = e.GetPosition(this);
        if (location.Y < 0 || location.Y >= ActualHeight)
            ScrollTo(firstRow + (location.Y < 0 ? -1 : 1));
        MoveCursor(OffsetAt(location), extend: true);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ScrollTo(firstRow - Math.Sign(e.Delta) * Math.Max(1, SystemParameters.WheelScrollLines));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        long? offset = e.Key switch
        {
            Key.Left => cursor - 1,
            Key.Right => cursor + 1,
            Key.Up => cursor - Columns,
            Key.Down => cursor + Columns,
            Key.PageUp => cursor - VisibleRows * Columns,
            Key.PageDown => cursor + VisibleRows * Columns,
            Key.Home => control ? 0 : cursor / Columns * Columns,
            Key.End => control ? Length - 1 : cursor / Columns * Columns + Columns - 1,
            _ => null,
        };
        if (offset is { } position)
        {
            MoveCursor(position, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
        }
        else if (control && e.Key == Key.A)
        {
            SelectBytes(0, Length);
            e.Handled = true;
        }
        else
            base.OnKeyDown(e);
    }
}
