using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Services;
using OpenSix.Core.Archives;

namespace OpenSix.App.Tools;

public sealed class IvPlacementPlot : FrameworkElement
{
    const double Padding = 16;
    IReadOnlyList<IvRadarMap.Tile> radarTiles = [];
    IReadOnlyList<IvPlacementHit> locations = [];
    Point[] points = [];
    int selected = -1;
    double centerX, centerY, width = 1, height = 1;

    internal event Action<int>? LocationPicked;

    internal void SetLocations(IReadOnlyList<IvPlacementHit> items)
    {
        locations = items;
        points = new Point[items.Count];
        selected = -1;
        FitContent();
        InvalidateVisual();
    }

    internal void SetRadarTiles(IReadOnlyList<IvRadarMap.Tile> tiles)
    {
        radarTiles = tiles;
        FitContent();
        InvalidateVisual();
    }

    void FitContent()
    {
        double extent = radarTiles.Count != 0 ? IvRadarMap.Extent : 0;
        double left = -extent, right = extent, bottom = -extent, top = extent;
        if (locations.Count != 0)
        {
            left = locations.Min(item => item.Placement.Position.X);
            right = locations.Max(item => item.Placement.Position.X);
            bottom = locations.Min(item => item.Placement.Position.Y);
            top = locations.Max(item => item.Placement.Position.Y);
            if (radarTiles.Count != 0)
            {
                left = Math.Min(left, -extent);
                right = Math.Max(right, extent);
                bottom = Math.Min(bottom, -extent);
                top = Math.Max(top, extent);
            }
        }
        centerX = (left + right) / 2;
        centerY = (bottom + top) / 2;
        width = Math.Max(right - left, 1);
        height = Math.Max(top - bottom, 1);
    }

    internal void Select(int index)
    {
        selected = index;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var surface = TryFindResource("AppSurfaceBrush") as Brush ?? Brushes.White;
        drawing.DrawRectangle(surface, null, new Rect(RenderSize));
        if (locations.Count == 0 && radarTiles.Count == 0)
            return;

        double screenX = ActualWidth / 2, screenY = ActualHeight / 2;
        double scale = Math.Max(0, Math.Min((ActualWidth - 2 * Padding) / width, (ActualHeight - 2 * Padding) / height));
        foreach (var tile in radarTiles)
        {
            var bounds = tile.WorldBounds;
            var upperLeft = new Point(screenX + (bounds.Left - centerX) * scale, screenY - (bounds.Bottom - centerY) * scale);
            drawing.DrawImage(tile.Image, new Rect(upperLeft, new Size(bounds.Width * scale, bounds.Height * scale)));
        }
        var pointBrush = TryFindResource("ModelIconBrush") as Brush ?? Brushes.DodgerBlue;
        for (int i = 0; i < locations.Count; i++)
        {
            var position = locations[i].Placement.Position;
            points[i] = new Point(screenX + (position.X - centerX) * scale, screenY - (position.Y - centerY) * scale);
            drawing.DrawEllipse(pointBrush, null, points[i], 3, 3);
        }
        if (selected >= 0 && selected < points.Length)
        {
            var selectedBrush = TryFindResource("MapIconBrush") as Brush ?? Brushes.OrangeRed;
            drawing.DrawEllipse(selectedBrush, new Pen(surface, 1), points[selected], 6, 6);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point pointer = e.GetPosition(this);
        double nearest = 100;
        int candidate = -1;
        for (int i = 0; i < points.Length; i++)
        {
            double distance = (pointer - points[i]).LengthSquared;
            if (distance < nearest)
            {
                nearest = distance;
                candidate = i;
            }
        }
        if (candidate >= 0)
        {
            LocationPicked?.Invoke(candidate);
            e.Handled = true;
        }
    }
}
