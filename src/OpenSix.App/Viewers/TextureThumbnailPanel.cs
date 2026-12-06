using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OpenSix.App.Viewers;

/// <summary>Wraps uniformly sized tiles in a vertically scrolling ItemsControl.</summary>
internal sealed class TextureThumbnailPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(
        nameof(TileWidth), typeof(double), typeof(TextureThumbnailPanel),
        new FrameworkPropertyMetadata(128d, FrameworkPropertyMetadataOptions.AffectsMeasure), IsValidTileSize);

    public static readonly DependencyProperty TileHeightProperty = DependencyProperty.Register(
        nameof(TileHeight), typeof(double), typeof(TextureThumbnailPanel),
        new FrameworkPropertyMetadata(128d, FrameworkPropertyMetadataOptions.AffectsMeasure), IsValidTileSize);

    private Size tileSize = new(128, 128);
    private int columns = 1;
    private int indexToShow = -1;
    private double arrangedOffset;

    public TextureThumbnailPanel() => ClipToBounds = true;

    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        set => SetValue(TileWidthProperty, value);
    }

    public double TileHeight
    {
        get => (double)GetValue(TileHeightProperty);
        set => SetValue(TileHeightProperty, value);
    }

    private static bool IsValidTileSize(object value) => value is double size && size >= 1 && double.IsFinite(size);

    protected override Size MeasureOverride(Size availableSize)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner is null)
            return new Size();

        int count = owner.Items.Count;
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : TileWidth;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : TileHeight;
        int nextColumns = Math.Max(1, (int)Math.Min(count, Math.Floor(width / TileWidth)));
        int rows = (int)Math.Ceiling((double)count / nextColumns);
        double nextExtent = rows * TileHeight;
        double offset = VerticalOffset;
        if (columns != nextColumns || tileSize.Height != TileHeight)
        {
            // Keep the first visible item in view when changing the column count or thumbnail size.
            int firstIndex = (int)(offset / tileSize.Height) * columns;
            offset = firstIndex / nextColumns * TileHeight;
        }

        columns = nextColumns;
        tileSize = new Size(Math.Min(TileWidth, width), TileHeight);
        offset = Math.Clamp(offset, 0, Math.Max(0, nextExtent - height));
        bool scrollInfoChanged = ViewportWidth != width || ViewportHeight != height || ExtentHeight != nextExtent;
        ViewportWidth = width;
        ViewportHeight = height;
        ExtentHeight = nextExtent;
        if (height > 0 && indexToShow >= 0)
        {
            if (indexToShow < count)
            {
                double top = indexToShow / columns * tileSize.Height;
                offset = OffsetToShow(top, tileSize.Height, offset);
            }
            indexToShow = -1;
        }
        offset = ClampOffset(offset);
        scrollInfoChanged |= VerticalOffset != offset;
        VerticalOffset = offset;
        if (scrollInfoChanged)
            ScrollOwner?.InvalidateScrollInfo();

        // Keep a row on either side for keyboard navigation and smooth scrolling across row boundaries.
        int firstRow = Math.Max(0, (int)(offset / tileSize.Height) - 1);
        int lastRow = (int)Math.Min(rows, Math.Ceiling((offset + height) / tileSize.Height) + 1);
        int first = firstRow * columns;
        int end = (int)Math.Min(count, (long)lastRow * columns);
        RealizeTiles(first, end);
        return new Size(width, Math.Min(height, nextExtent));
    }

    private void RealizeTiles(int first, int end)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (int childIndex = children.Count - 1; childIndex >= 0; childIndex--)
        {
            var position = new GeneratorPosition(childIndex, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(position);
            if ((itemIndex >= first && itemIndex < end) || children[childIndex].IsKeyboardFocusWithin)
                continue;

            generator.Remove(position, 1);
            RemoveInternalChildRange(childIndex, 1);
        }

        if (first >= end)
            return;

        var start = generator.GeneratorPositionFromIndex(first);
        int insertAt = start.Offset == 0 ? start.Index : start.Index + 1;
        using var generation = generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true);
        for (int index = first; index < end; index++, insertAt++)
        {
            var child = (UIElement)generator.GenerateNext(out bool created);
            if (created)
            {
                InsertInternalChild(insertAt, child);
                generator.PrepareItemContainer(child);
            }
            child.Measure(tileSize);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        arrangedOffset = VerticalOffset;
        if (InternalChildren.Count == 0)
            return finalSize;

        var generator = ItemContainerGenerator;
        for (int childIndex = 0; childIndex < InternalChildren.Count; childIndex++)
        {
            int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0));
            double left = index % columns * tileSize.Width;
            double top = index / columns * tileSize.Height - arrangedOffset;
            InternalChildren[childIndex].Arrange(new Rect(new Point(left, top), tileSize));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            indexToShow = -1;
            return;
        }

        if (args.ItemUICount == 0)
            return;

        if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Move)
        {
            var position = args.Action == NotifyCollectionChangedAction.Move ? args.OldPosition : args.Position;
            int start = position.Offset == 0 ? position.Index : position.Index + 1;
            RemoveInternalChildRange(start, args.ItemUICount);
            return;
        }

        if (args.Action == NotifyCollectionChangedAction.Replace)
        {
            var generator = ItemContainerGenerator;
            int start = args.Position.Index;
            RemoveInternalChildRange(start, args.ItemUICount);
            using var generation = generator.StartAt(args.Position, GeneratorDirection.Forward, allowStartAtRealizedItem: true);
            for (int i = 0; i < args.ItemUICount; i++)
            {
                var child = (UIElement)generator.GenerateNext();
                InsertInternalChild(start + i, child);
                generator.PrepareItemContainer(child);
            }
        }
    }

    protected override void BringIndexIntoView(int index)
    {
        indexToShow = index;
        InvalidateMeasure();
        UpdateLayout();
    }

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public ScrollViewer? ScrollOwner { get; set; }
    public double ExtentWidth => ViewportWidth;
    public double ExtentHeight { get; private set; }
    public double ViewportWidth { get; private set; }
    public double ViewportHeight { get; private set; }
    public double HorizontalOffset => 0;
    public double VerticalOffset { get; private set; }

    public void LineLeft() { }
    public void LineRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void SetHorizontalOffset(double offset) { }

    public void LineUp() => SetVerticalOffset(VerticalOffset - 16);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 16);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - WheelDistance());
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + WheelDistance());

    private double WheelDistance() => SystemParameters.WheelScrollLines < 0
        ? ViewportHeight
        : Math.Min(ViewportHeight, 24d * SystemParameters.WheelScrollLines);

    private double ClampOffset(double offset) => Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));

    public void SetVerticalOffset(double offset)
    {
        if (double.IsNaN(offset))
            throw new ArgumentOutOfRangeException(nameof(offset));

        offset = ClampOffset(offset);
        if (VerticalOffset == offset)
            return;

        VerticalOffset = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || visual == this || !IsAncestorOf(visual))
            return Rect.Empty;

        var bounds = visual.TransformToAncestor(this).TransformBounds(rectangle);
        double top = bounds.Top + arrangedOffset;
        SetVerticalOffset(OffsetToShow(top, bounds.Height, VerticalOffset));
        bounds.Offset(0, arrangedOffset - VerticalOffset);
        bounds.Intersect(new Rect(0, 0, ViewportWidth, ViewportHeight));
        return bounds;
    }

    private double OffsetToShow(double top, double height, double offset)
    {
        if (top < offset || height > ViewportHeight)
            return top;

        return Math.Max(offset, top + height - ViewportHeight);
    }
}
