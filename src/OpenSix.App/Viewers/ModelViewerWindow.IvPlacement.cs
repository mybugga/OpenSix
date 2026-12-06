using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    // RenderSearchResultsWithModel uses this camera distance to switch to map markers.
    const double PlacementModelDistance = 201;
    static readonly int[] PlacementMarkerTriangles = [0, 1, 4, 4, 1, 2, 2, 1, 5, 5, 1, 0, 4, 3, 0, 2, 3, 4, 5, 3, 2, 0, 3, 5];

    sealed record PlacementResult(IvPlacementHit Hit)
    {
        public string Label => $"{Path.GetFileName(Hit.SourcePath)} · {Hit.Placement.Section} {Hit.Placement.RecordNumber}";

        public override string ToString() => Label;
    }

    MatrixTransform3D? placementTransform;
    IReadOnlyList<IvRadarMap.Tile> placementRadar = [];
    Action<string>? revealPlacementSource;
    bool framePlacementRadar;
    IReadOnlyList<PlacementResult> placementResults = [];
    int activePlacementIndex = -1;
    int renderedPlacementIndex = -1;
    ModelVisual3D? placementContext;
    Model3DGroup? renderedPlacementGeometry;
    HashSet<int> nearbyPlacementIndices = [];
    bool placementContextPending;

    internal ModelViewerWindow(Drawable model, TextureLookup textures, AppSettings settings, ViewportSettings viewport,
        IReadOnlyList<IvPlacementHit> hits, int selected, Action<string> reveal)
        : this(model.Name, [model], textures, settings, particleEffects: null, placementViewport: viewport, placementList: hits.Count > 1)
    {
        ConfigurePlacements(hits, selected, reveal);
    }

    void ConfigurePlacements(IReadOnlyList<IvPlacementHit> hits, int index, Action<string> reveal)
    {
        revealPlacementSource = reveal;
        placementResults = hits.Select(hit => new PlacementResult(hit)).ToArray();
        PlacementResults.ItemsSource = placementResults;
        PlacementResults.SelectedIndex = index;
        if (hits.Count > 1)
        {
            Drawables.Visibility = Visibility.Collapsed;
            PlacementNavigation.Visibility = Visibility.Visible;
            Loaded += (_, _) => PlacementResults.ScrollIntoView(PlacementResults.SelectedItem);
            placementContext = new ModelVisual3D();
            Viewport.Children.Add(placementContext);
            Camera.Changed += (_, _) => QueuePlacementContextRefresh();
            QueuePlacementContextRefresh();
        }
        Loaded += (_, _) =>
        {
            FrameVisible();
            QueuePlacementContextRefresh();
        };
    }

    void PlacementResult_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PlacementResults.SelectedItem is not PlacementResult result || overlays.Surface is not { } surface)
            return;
        var placement = result.Hit.Placement;
        if (placement.Rotation == null)
        {
            PlacementCoordinates.Text = "The placement has an invalid rotation.";
            return;
        }
        if (placementTransform == null)
        {
            placementTransform = new MatrixTransform3D();
            surface.Transform = placementTransform;
        }
        activePlacementIndex = PlacementResults.SelectedIndex;
        placementTransform.Matrix = ToMatrix3D(placement.WorldTransform);
        PlacementCoordinates.Text = $"{placement.Position.X:0.###}, {placement.Position.Y:0.###}, {placement.Position.Z:0.###}";
        Title = $"{result.Label} · {Current?.Name} - Model Viewer";
        overlays.SetScene(surface);
        FramePlacement();
        QueuePlacementContextRefresh();
    }

    void QueuePlacementContextRefresh()
    {
        if (placementContext == null || placementContextPending)
            return;
        placementContextPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            placementContextPending = false;
            if (IsLoaded)
                RefreshPlacementContext();
        }));
    }

    void RefreshPlacementContext()
    {
        var geometry = Scene.Content as Model3DGroup;
        var nearby = new HashSet<int>();
        var cameraPosition = Camera.Position;
        for (int i = 0; i < placementResults.Count; i++)
        {
            var placement = placementResults[i].Hit.Placement;
            if (i == activePlacementIndex || placement.Rotation == null)
                continue;
            var position = placement.Position;
            if ((new Point3D(position.X, position.Y, position.Z) - cameraPosition).LengthSquared <= PlacementModelDistance * PlacementModelDistance)
                nearby.Add(i);
        }
        if (activePlacementIndex == renderedPlacementIndex && ReferenceEquals(geometry, renderedPlacementGeometry) &&
            nearby.SetEquals(nearbyPlacementIndices))
            return;

        var context = new Model3DGroup();
        var markers = new MeshGeometry3D();
        for (int i = 0; i < placementResults.Count; i++)
        {
            var placement = placementResults[i].Hit.Placement;
            if (i == activePlacementIndex || placement.Rotation == null)
                continue;
            if (geometry != null && nearby.Contains(i))
            {
                // Keep the selected instance independent while sharing the decoded mesh and materials.
                var instance = new Model3DGroup { Transform = new MatrixTransform3D(ToMatrix3D(placement.WorldTransform)) };
                foreach (var child in geometry.Children)
                    instance.Children.Add(child);
                context.Children.Add(instance);
            }
            else
                AddPlacementMarker(markers, new Point3D(placement.Position.X, placement.Position.Y, placement.Position.Z));
        }
        if (markers.Positions.Count != 0)
        {
            var material = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(246, 188, 79)));
            var model = new GeometryModel3D(markers, material) { BackMaterial = material };
            model.Freeze();
            context.Children.Add(new Model3DGroup { Children = { model } });
        }
        placementContext!.Content = context;
        renderedPlacementIndex = activePlacementIndex;
        renderedPlacementGeometry = geometry;
        nearbyPlacementIndices = nearby;
    }

    static void AddPlacementMarker(MeshGeometry3D mesh, Point3D center)
    {
        // The marker remains visible from any camera angle.
        const double radius = 2.5;
        int first = mesh.Positions.Count;
        mesh.Positions.Add(center + new Vector3D(-radius, 0, 0));
        mesh.Positions.Add(center + new Vector3D(0, 0, radius));
        mesh.Positions.Add(center + new Vector3D(radius, 0, 0));
        mesh.Positions.Add(center + new Vector3D(0, 0, -radius));
        mesh.Positions.Add(center + new Vector3D(0, -radius, 0));
        mesh.Positions.Add(center + new Vector3D(0, radius, 0));
        foreach (int index in PlacementMarkerTriangles)
            mesh.TriangleIndices.Add(first + index);
    }

    void ShowPlacementSource_Click(object sender, RoutedEventArgs e)
    {
        if (PlacementResults.SelectedItem is PlacementResult result)
            revealPlacementSource?.Invoke(result.Hit.SourcePath);
    }

    internal void ShowPlacementRadar(IReadOnlyList<IvRadarMap.Tile> tiles)
    {
        if (placementTransform == null || tiles.Count == 0)
            return;
        placementRadar = tiles;
        var radar = new Model3DGroup();
        foreach (var tile in tiles)
        {
            var bounds = tile.WorldBounds;
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection(
                [
                    new(bounds.Left, bounds.Bottom, 0), new(bounds.Left, bounds.Top, 0),
                    new(bounds.Right, bounds.Top, 0), new(bounds.Right, bounds.Bottom, 0),
                ]),
                TextureCoordinates = new PointCollection([new(0, 0), new(0, 1), new(1, 1), new(1, 0)]),
                TriangleIndices = new Int32Collection([0, 1, 2, 0, 2, 3]),
            };
            var material = new EmissiveMaterial(new ImageBrush(tile.Image) { Stretch = Stretch.Fill });
            radar.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
        }
        radar.Freeze();
        Viewport.Children.Insert(0, new ModelVisual3D { Content = radar });
        FramePlacement();
    }

    void FramePlacement()
    {
        if (placementTransform == null)
            return;
        var origin = new Point(placementTransform.Matrix.OffsetX, placementTransform.Matrix.OffsetY);
        framePlacementRadar = placementRadar.Any(tile => tile.WorldBounds.Contains(origin));
        FrameVisible();
    }
}
