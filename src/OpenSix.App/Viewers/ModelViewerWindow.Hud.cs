using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenSix.App.Viewers;

/// <summary>
/// OpenIV's text overlay: statistics, render settings and texture loading as links over the render. Each link drives the
/// same setting as the corresponding Display options entry, so format-specific code keeps a single source of truth.
/// </summary>
public partial class ModelViewerWindow
{
    static readonly string[] LodNames = ["High", "Medium", "Low", "Very low"];
    readonly ObservableCollection<string> hudTextureNames = [];

    /// <param name="embeddedSource">The file whose embedded textures are in use; OpenIV lists it by name.</param>
    void InitializeHud(string? embeddedSource)
    {
        if (embeddedSource != null)
            hudTextureNames.Add(embeddedSource);
        if (particleViewer)
        {
            // OpenIV's particle view lists only the effect file and its embedded texture links.
            UsingTexturesLabel.Visibility = Visibility.Collapsed;
            LoadTextures.Visibility = Visibility.Collapsed;
            MultipleRenderingChoice.Visibility = Visibility.Collapsed;
        }
        HudTextureList.ItemsSource = hudTextureNames;
        DisplayMenu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => UpdateHud()));
        Lod.SelectionChanged += (_, _) => UpdateHud();
        CameraMode.SelectionChanged += (_, _) => UpdateHud();
        // OpenIV's overlay keys: F2 more information, G geometry, L level of detail, hold H to hide the overlay.
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is TextBox || e.IsRepeat && e.Key != Key.H)
                return;
            switch (e.Key)
            {
                case Key.F2:
                    MoreInformation_Click(this, e);
                    break;
                case Key.G:
                    HudTextures_Click(this, e);
                    break;
                case Key.L when Lod.IsEnabled:
                    HudLod_Click(this, e);
                    break;
                case Key.H:
                    Hud.Visibility = Visibility.Hidden;
                    break;
                default:
                    return;
            }
            e.Handled = true;
        };
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key == Key.H)
                Hud.Visibility = Visibility.Visible;
        };
        // OpenIV always shows the choice; it only matters when the file holds several models.
        var multiple = FindDisplayItem("Render multiple models");
        MultipleRenderingChoice.IsEnabled = multiple != null;
        MultipleRenderingChoice.IsChecked = multiple?.IsChecked == true;
        HudBounds.IsEnabled = CollisionDisplayItem() != null;
        UpdateHud();
    }

    void UpdateHud()
    {
        HudCamera.Content = HudLine("Camera mode", CameraMode.SelectedIndex == 1 ? "Free" : "Around");
        HudGrid.Content = HudLine("Show grid", FindDisplayItem("Grid")?.IsChecked);
        HudTextures.Content = HudLine("Geometry", ShowTextures.IsChecked == true);
        HudEdges.Content = HudLine("Edged Faces", FindDisplayItem("Face edges")?.IsChecked);
        HudPoints.Content = HudLine("Display Points", FindDisplayItem("Vertices")?.IsChecked);
        HudLod.Content = HudLine("Level of Detail", Lod.SelectedIndex is >= 0 and < 4 ? LodNames[Lod.SelectedIndex] : "-");
        HudLod.IsEnabled = Lod.IsEnabled;
        HudCamera.IsEnabled = CameraMode.IsEnabled;
    }

    /// <summary>A "Name: Value" overlay line with the name in yellow and the value in light grey, as OpenIV draws them.</summary>
    static TextBlock HudLine(string name, object? value)
    {
        string text = value switch { bool flag => flag ? "True" : "False", null => "False", _ => value.ToString() ?? "" };
        var line = new TextBlock();
        line.Inlines.Add(new System.Windows.Documents.Run(name + ": "));
        line.Inlines.Add(new System.Windows.Documents.Run(text) { Foreground = System.Windows.Media.Brushes.Gainsboro });
        return line;
    }

    void ShowHudStatistics(int polygons, int vertices)
    {
        HudPolygons.Text = $"Polygons: {polygons}";
        HudVertices.Text = $"Vertices: {vertices}";
    }

    MenuItem? FindDisplayItem(string header) =>
        DisplayMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == header);

    MenuItem? CollisionDisplayItem() =>
        DisplayMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsCheckable && item.Header is string header &&
            header.Contains("ollision", StringComparison.Ordinal));

    /// <summary>Changes a checkable Display options entry exactly as clicking it would.</summary>
    static void Toggle(MenuItem? item)
    {
        if (item == null || !item.IsEnabled)
            return;
        item.IsChecked = !item.IsChecked;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    void HudCamera_Click(object sender, RoutedEventArgs e) => CameraMode.SelectedIndex = CameraMode.SelectedIndex == 1 ? 0 : 1;
    void HudGrid_Click(object sender, RoutedEventArgs e) => Toggle(FindDisplayItem("Grid"));
    void HudEdges_Click(object sender, RoutedEventArgs e) => Toggle(FindDisplayItem("Face edges"));
    void HudPoints_Click(object sender, RoutedEventArgs e) => Toggle(FindDisplayItem("Vertices"));
    void HudBounds_Click(object sender, RoutedEventArgs e) => Toggle(CollisionDisplayItem());
    void HudHelp_Click(object sender, RoutedEventArgs e) => Toggle(FindDisplayItem("Camera controls"));

    void HudTextures_Click(object sender, RoutedEventArgs e)
    {
        ShowTextures.IsChecked = ShowTextures.IsChecked != true;
        Option_Changed(ShowTextures, e);
        UpdateHud();
    }

    void HudLod_Click(object sender, RoutedEventArgs e)
    {
        if (Lod.Items.Count > 0)
            Lod.SelectedIndex = (Lod.SelectedIndex + 1) % Lod.Items.Count;
    }

    void MoreInformation_Click(object sender, RoutedEventArgs e) =>
        Status.Visibility = Status.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    void MultipleRenderingChoice_Click(object sender, RoutedEventArgs e)
    {
        if (FindDisplayItem("Render multiple models") is { } item && item.IsChecked != (MultipleRenderingChoice.IsChecked == true))
            Toggle(item);
    }
}
