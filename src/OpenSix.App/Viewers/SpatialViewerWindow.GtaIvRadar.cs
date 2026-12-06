using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;

namespace OpenSix.App.Viewers;

public partial class SpatialViewerWindow
{
    internal async Task LoadIvRadarAsync(string gameFolder, LegacyArchiveSession session, Vector3 sectorOrigin)
    {
        string path = IvRadarMap.ArchivePath(gameFolder);
        if (!File.Exists(path))
            return;

        using var cancellation = new CancellationTokenSource();
        Closed += Cancel;
        try
        {
            var tiles = await Task.Run(() => IvRadarMap.Read(path, session, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested)
                return;
            var background = new Model3DGroup
            {
                Transform = new TranslateTransform3D(-sectorOrigin.X, -sectorOrigin.Y, -sectorOrigin.Z),
            };
            foreach (var tile in tiles)
                background.Children.Add(CreateIvRadarTile(tile));
            background.Freeze();
            RadarLayer.Content = background;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (!cancellation.IsCancellationRequested)
                ViewportHost.ToolTip = $"Radar map unavailable. {error.Message}";
        }
        finally
        {
            Closed -= Cancel;
        }

        void Cancel(object? sender, EventArgs args) => cancellation.Cancel();
    }

    static GeometryModel3D CreateIvRadarTile(IvRadarMap.Tile tile)
    {
        // OpenIV's WNV renderer draws the radar in world space at Z = -3 with 45% opacity.
        const double height = -3;
        var bounds = tile.WorldBounds;
        var surface = new MeshGeometry3D
        {
            Positions = new Point3DCollection
            {
                new(bounds.Left, bounds.Top, height), new(bounds.Right, bounds.Top, height),
                new(bounds.Right, bounds.Bottom, height), new(bounds.Left, bounds.Bottom, height),
            },
            TextureCoordinates = new PointCollection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        var image = new ImageBrush(tile.Image) { Opacity = 0.45 };
        var material = new DiffuseMaterial(image);
        return new GeometryModel3D(surface, material) { BackMaterial = material };
    }
}
