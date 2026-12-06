using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class SpatialViewerWindow : Window
{
    readonly ViewportOverlays overlays;
    readonly ViewportCameraControls cameraControls;
    readonly Func<byte, string?>? resolveMaterialName;
    SpatialGeometry fullGeometry;
    CollisionBound? rootBound;

    /// <summary>A composite element in the side list; unchecking it hides it from the render, as in OpenIV.</summary>
    sealed class BoundItem(string label, CollisionBound bound, Matrix4x4 transform)
    {
        public string Label { get; } = label;
        public CollisionBound Bound { get; } = bound;
        public Matrix4x4 Transform { get; } = transform;
        public bool Visible { get; set; } = true;
    }
    sealed record DictionaryItem(string Label, CollisionBound Bound);

    public SpatialViewerWindow(string name, CollisionBound collision, AppSettings settings,
        Func<byte, string?>? resolveMaterialName = null)
        : this(name, "Collision viewer", SpatialGeometry.FromCollision(collision), settings)
    {
        this.resolveMaterialName = resolveMaterialName;
        fullGeometry = Build(collision);
        SetGeometry(fullGeometry);
        ShowBounds(collision);
    }

    public SpatialViewerWindow(string name, IReadOnlyList<CollisionDictionaryEntry> entries, AppSettings settings,
        Func<uint, string?> resolveName, Func<byte, string?>? resolveMaterialName = null)
        : this(name, entries.FirstOrDefault()?.Bound ?? throw new InvalidDataException("The collision dictionary is empty."), settings,
            resolveMaterialName)
    {
        DictionaryPicker.ItemsSource = entries.Select(entry => new DictionaryItem(
            resolveName(entry.Hash) ?? $"0x{entry.Hash:X8}", entry.Bound)).ToArray();
        DictionaryPicker.SelectedIndex = 0;
        DictionaryControls.Visibility = Visibility.Visible;
        CompositeHeader.Visibility = Visibility.Visible;
    }

    void ShowBounds(CollisionBound collision)
    {
        rootBound = collision;
        var choices = new List<BoundItem>();
        foreach (var child in collision.Children)
            AddBounds(child.Bound, child.Transform, $"{child.SourceIndex}");
        CollisionControls.Visibility = Visibility.Visible;
        // OpenIV titles the element list only when a dictionary list sits above it.
        CompositeHeader.Visibility = DictionaryControls.Visibility;
        BoundPicker.ItemsSource = choices;
        BoundPicker.SelectedIndex = -1;
        ShowHudStatistics($"Bound type: {BoundTypeName(collision.Type)}", $"Child count: {collision.Children.Count}");
        ShowBoundDetails(new BoundItem("", collision, Matrix4x4.Identity));

        // OpenIV labels elements "[index] TYPE"; nested composites keep their path.
        void AddBounds(CollisionBound bound, Matrix4x4 transform, string path)
        {
            choices.Add(new BoundItem($"[{path}] {BoundTypeName(bound.Type)}", bound, transform));
            foreach (var child in bound.Children)
                AddBounds(child.Bound, child.Transform * transform, $"{path}/{child.SourceIndex}");
        }
    }

    /// <summary>Collision geometry tinted by surface material, like OpenIV's render.</summary>
    SpatialGeometry Build(CollisionBound bound, Matrix4x4? transform = null, IReadOnlySet<object>? hidden = null) =>
        SpatialGeometry.FromCollision(bound, transform, hidden, CollisionMaterialPalette.For(resolveMaterialName));

    void BoundVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoundItem item } && sender is CheckBox box)
            item.Visible = box.IsChecked == true;
        RebuildVisibleBounds();
    }

    void CheckAll_Click(object sender, RoutedEventArgs e) => SetAllVisible(true);

    void UncheckAll_Click(object sender, RoutedEventArgs e) => SetAllVisible(false);

    void SetAllVisible(bool visible)
    {
        if (BoundPicker.ItemsSource is not IEnumerable<BoundItem> items)
            return;
        foreach (var item in items)
            item.Visible = visible;
        BoundPicker.Items.Refresh();
        RebuildVisibleBounds();
    }

    void RebuildVisibleBounds()
    {
        if (rootBound == null || BoundPicker.ItemsSource is not IEnumerable<BoundItem> items)
            return;
        var hidden = items.Where(item => !item.Visible).Select(item => item.Bound).ToHashSet(ReferenceEqualityComparer.Instance);
        fullGeometry = Build(rootBound, hidden: hidden);
        SetGeometry(fullGeometry);
    }

    public SpatialViewerWindow(string name, Navmesh navmesh, AppSettings settings)
        : this(name, "Navmesh viewer", SpatialGeometry.FromNavmesh(navmesh), settings, navmesh)
    {
        ShowHudStatistics($"Polygons: {navmesh.Polygons.Count}", $"Vertices: {navmesh.Vertices.Count}", $"Edges: {navmesh.Indices.Count}",
            $"Portals: {navmesh.PortalCount}", $"Bounds: {navmesh.Bounds.Count}");
        string bounds = navmesh.Sectors.Count > 0 ? $"Sector nodes  {navmesh.Sectors.Count:N0}" : $"Bounds  {navmesh.Bounds.Count:N0}";
        InspectorDetails.Text = $"Sector {navmesh.SectorId:N0}\n\nPolygons  {navmesh.Polygons.Count:N0}\n" +
            $"Vertices  {navmesh.Vertices.Count:N0}\nEdges  {navmesh.Indices.Count:N0}\nPortals  {navmesh.PortalCount:N0}\n" +
            $"{bounds}\n\nOrigin  {FormatVector(navmesh.Origin)}\nSize  {FormatVector(navmesh.Size)}";
        ConfigureNavmeshSectors(navmesh);
    }

    SpatialViewerWindow(string name, string viewerName, SpatialGeometry geometry, AppSettings settings, Navmesh? navmesh = null)
    {
        InitializeComponent();
        Title = $"{name} - OpenSix {viewerName}";
        fullGeometry = geometry;
        bool collisionViewer = navmesh == null;
        bool freeCamera = collisionViewer ? settings.CollisionViewerFreeCamera : settings.NavmeshViewerFreeCamera;
        cameraControls = new ViewportCameraControls(this, ViewportHost, Camera, CameraMode, freeCamera, adaptiveClipping: true);
        cameraControls.ModeChanged += free =>
        {
            if (!free)
                ResetCamera();
            if (collisionViewer)
                settings.CollisionViewerFreeCamera = free;
            else
                settings.NavmeshViewerFreeCamera = free;
            settings.Save();
        };
        cameraControls.HelpChanged += () =>
        {
            MouseCameraHelp.Text = cameraControls.MouseHelp;
            ViewportKeyboardHelp.Text = cameraControls.KeyboardHelp;
        };
        CameraHelp.ToolTip = ViewportCameraControls.Shortcuts;
        var viewport = navmesh == null ? settings.CollisionViewport : settings.NavmeshViewport;
        overlays = new ViewportOverlays(OverlayLayer, navmesh);
        var viewMenu = new ViewportMenu(this, DisplayMenu, settings, viewport, InspectorColumn);
        viewMenu.AddDisplayControls(viewport, overlays, value => CameraHelp.Visibility = value ? Visibility.Visible : Visibility.Collapsed);
        if (navmesh == null)
        {
            viewMenu.Add("Geometry", true, Key.G, value => Scene.Content = value ? fullGeometry.Model : null);
            overlays.ShowNormals = settings.ShowCollisionNormals;
            viewMenu.Add("Polygon normals", settings.ShowCollisionNormals, Key.N, value =>
            {
                settings.ShowCollisionNormals = overlays.ShowNormals = value;
                overlays.Refresh();
            });
        }
        else
        {
            viewMenu.Add("Geometry", settings.ShowNavmeshGeometry, Key.G, value =>
            {
                settings.ShowNavmeshGeometry = value;
                Scene.Content = value ? fullGeometry.Model : null;
            });
            overlays.ShowBounds = settings.ShowNavmeshBounds;
            viewMenu.Add("Navigation bounds", settings.ShowNavmeshBounds, Key.None, value =>
            {
                settings.ShowNavmeshBounds = overlays.ShowBounds = value;
                overlays.Refresh();
            });
            if (navmesh.Portals.Count > 0)
            {
                overlays.ShowPortals = settings.ShowNavmeshPortals;
                viewMenu.Add("Portals", settings.ShowNavmeshPortals, Key.None, value =>
                {
                    settings.ShowNavmeshPortals = overlays.ShowPortals = value;
                    overlays.Refresh();
                });
            }
        }
        SetGeometry(geometry);
        if (navmesh != null && !settings.ShowNavmeshGeometry)
            Scene.Content = null;
        ApplyViewportSettings(settings);
        InitializeHud(navmesh != null);
        ResetCamera();
        Loaded += (_, _) => ResetCamera();
    }

    internal void ApplyViewportSettings(AppSettings settings)
    {
        ViewportHost.Background = settings.UseCustomModelBackground &&
                    ModelViewerWindow.TryParseRgbColor(settings.ModelBackgroundColor, out var custom)
            ? new SolidColorBrush(custom) : (Brush)FindResource("ViewportGradient");
        RenderOptions.SetEdgeMode(Viewport, settings.ModelAntialiasing ? EdgeMode.Unspecified : EdgeMode.Aliased);
        cameraControls.SetLayout(settings.ModelCameraLayout);
    }

    void Reset_Click(object sender, RoutedEventArgs e) => ResetCamera();

    void DictionaryPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DictionaryPicker.SelectedItem is not DictionaryItem item || ReferenceEquals(item.Bound, rootBound))
            return;
        fullGeometry = Build(item.Bound);
        IsolateBound.IsChecked = false;
        SetGeometry(fullGeometry);
        ShowBounds(item.Bound);
        CompositeHeader.Text = "Composite elements";
        ResetCamera();
    }

    void BoundPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rootBound == null)
            return;
        // With nothing selected the details describe the whole file.
        var item = BoundPicker.SelectedItem as BoundItem ?? new BoundItem("", rootBound, Matrix4x4.Identity);
        ShowBoundDetails(item);
        if (IsolateBound.IsChecked == true)
            ApplyBoundVisibility(item);
    }

    void ShowBoundDetails(BoundItem item)
    {
        var bound = item.Bound;
        var materials = new SortedSet<byte>();
        int polygons = 0, vertices = 0, descendants = 0, curvedEdges = 0;
        Count(bound);
        string materialText = materials.Count == 0 ? "None" : resolveMaterialName == null ? string.Join(", ", materials)
            : string.Join('\n', materials.Select(id => resolveMaterialName(id) is { Length: > 0 } name ? $"{id} · {name}" : $"{id}"));
        string materialHeading = resolveMaterialName == null ? "Material IDs" : "Materials";
        string edges = curvedEdges > 0 || bound.Type == CollisionBoundType.CurvedGeometry ? $"\nCurved edges  {curvedEdges:N0}" : "";
        string axialDimensions = "";
        if (bound.AxialShape is { } axial)
        {
            string heightLabel = bound.Type switch
            {
                CollisionBoundType.Capsule => "Straight section",
                CollisionBoundType.Disc => "Thickness",
                _ => "Height",
            };
            axialDimensions = $"\nShape radius  {axial.Radius:N3}\n{heightLabel}  {axial.Height:N3}";
        }
        InspectorDetails.Text = $"Descendant bounds  {descendants:N0}\nPolygons  {polygons:N0}\nVertices  {vertices:N0}{edges}\n\n" +
            $"Minimum  {FormatVector(bound.BoundsMin)}\nMaximum  {FormatVector(bound.BoundsMax)}\nRadius  {bound.SphereRadius:N3}{axialDimensions}\n\n" +
            $"{materialHeading}\n{materialText}";
        HudMaterials.Text = materialText;

        void Count(CollisionBound node)
        {
            polygons += node.Polygons.Count;
            vertices += node.Vertices.Count;
            curvedEdges += node.CurvedEdges.Count;
            descendants += node.Children.Count;
            if (node.Children.Count == 0 && node.Polygons.Count == 0 &&
                node.Type is not (CollisionBoundType.Grid or CollisionBoundType.Ribbon or CollisionBoundType.Surface))
                materials.Add(node.MaterialId);
            foreach (var polygon in node.Polygons)
                if (polygon.MaterialId is { } material)
                    materials.Add(material);
            foreach (var child in node.Children)
                Count(child.Bound);
        }
    }

    void IsolateBound_Changed(object sender, RoutedEventArgs e)
    {
        if (rootBound != null)
            ApplyBoundVisibility(BoundPicker.SelectedItem as BoundItem ?? new BoundItem("", rootBound, Matrix4x4.Identity));
    }

    void ApplyBoundVisibility(BoundItem item)
    {
        SetGeometry(IsolateBound.IsChecked == true && BoundPicker.SelectedItem != null
            ? Build(item.Bound, item.Transform) : fullGeometry);
        ResetCamera();
    }

    void FrameBound_Click(object sender, RoutedEventArgs e)
    {
        if (BoundPicker.SelectedItem is not BoundItem item)
        {
            ResetCamera();
            return;
        }
        var bounds = Rect3D.Empty;
        var min = item.Bound.BoundsMin;
        var max = item.Bound.BoundsMax;
        for (int corner = 0; corner < 8; corner++)
        {
            var local = new Vector3((corner & 1) == 0 ? min.X : max.X,
                (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
            var point = Vector3.Transform(local, item.Transform);
            bounds.Union(new Point3D(point.X, point.Y, point.Z));
        }
        Frame(bounds);
    }

    void SetGeometry(SpatialGeometry geometry)
    {
        Scene.Content = geometry.Model;
        Status.Content = geometry.Summary;
        overlays.SetScene(geometry.Model, geometry.PolygonFaces);
    }

    static string FormatVector(Vector3 value) => $"{value.X:N2}, {value.Y:N2}, {value.Z:N2}";

    void ResetCamera()
    {
        var bounds = Scene.Content?.Bounds ?? fullGeometry.Model.Bounds;
        if (bounds.IsEmpty)
            throw new InvalidDataException("This resource contains no geometry to display.");
        Frame(bounds);
    }

    void Frame(Rect3D bounds)
    {
        var center = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
        double radius = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ).Length / 2;
        double aspectScale = Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0
            ? Math.Min(Viewport.ActualHeight / Viewport.ActualWidth, 1) : 1;
        double halfAngle = Math.Atan(Math.Tan(Camera.FieldOfView * Math.PI / 360) * aspectScale);
        cameraControls.Frame(center, Math.Max(radius, 0.1) / Math.Sin(halfAngle) * 1.1);
    }
}
