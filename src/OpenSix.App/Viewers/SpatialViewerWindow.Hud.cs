using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

/// <summary>
/// OpenIV's collision and navmesh overlay: statistics on the left, render settings as links on the right, the help page
/// and "Show materials". Each link drives the matching Display options entry.
/// </summary>
public partial class SpatialViewerWindow
{
    const string CollisionHelp = """
        Use mouse to look around, move using these keys:

            W - Move forward
            S - Move backward
            A - Move left
            D - Move right

            NumPad 8 - Move camera up
            NumPad 2 - Move camera down
            NumPad 4 - Move camera left
            NumPad 6 - Move camera right

            Hold SHIFT - For faster movement
            Hold CTRL - For slow movement
            Use mouse wheel for zooming.

        To change render options use links in right side or these hot keys:

            F1 - Toggle this help box
            C - Toggle camera mode
            F - Toggle Edged Faces
            P - Toggle display points
        """;

    string? extraToggle;
    string extraLabel = "";

    void InitializeHud(bool navmesh)
    {
        HelpTitle.Text = navmesh ? "NavMesh viewer - help" : "Collision viewer - help";
        HelpText.Text = CollisionHelp + (navmesh ? "" : "\n    N - Toggle show normals") +
            "\n    G - Toggle geometry\n    ESC - Close this viewer window\n\n    Hold H - For temporarily hide HUD";
        (extraToggle, extraLabel) = navmesh ? ("Navigation bounds", "Display Bounds") : ("Polygon normals", "Show Normals");
        HudExtra.Tag = extraToggle;
        DisplayMenu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => UpdateHud()));
        CameraMode.SelectionChanged += (_, _) => UpdateHud();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is TextBox)
                return;
            if (e.Key == Key.H && !e.IsRepeat)
                Hud.Visibility = Visibility.Hidden;
            else if (e.Key == Key.F2)
                MoreInformation_Click(this, e);
            else
                return;
            e.Handled = true;
        };
        PreviewKeyUp += (_, e) =>
        {
            if (e.Key == Key.H)
                Hud.Visibility = Visibility.Visible;
        };
        MaterialsPanel.Visibility = navmesh ? Visibility.Collapsed : Visibility.Visible;
        UpdateHud();
    }

    void UpdateHud()
    {
        HudCamera.Content = HudLine("Camera mode", CameraMode.SelectedIndex == 1 ? "Free" : "Around");
        HudGrid.Content = HudLine("Show grid", FindDisplayItem("Grid")?.IsChecked);
        HudGeometry.Content = HudLine("Geometry", FindDisplayItem("Geometry")?.IsChecked);
        HudEdges.Content = HudLine("Edged Faces", FindDisplayItem("Face edges")?.IsChecked);
        HudPoints.Content = HudLine("Display Points", FindDisplayItem("Vertices")?.IsChecked);
        HudExtra.Content = HudLine(extraLabel, extraToggle == null ? null : FindDisplayItem(extraToggle)?.IsChecked);
    }

    static TextBlock HudLine(string name, object? value)
    {
        string text = value switch { bool flag => flag ? "True" : "False", null => "False", _ => value.ToString() ?? "" };
        var line = new TextBlock();
        line.Inlines.Add(new System.Windows.Documents.Run(name + ": "));
        line.Inlines.Add(new System.Windows.Documents.Run(text) { Foreground = System.Windows.Media.Brushes.Gainsboro });
        return line;
    }

    /// <summary>The statistics OpenIV prints at the top left.</summary>
    void ShowHudStatistics(params string[] lines) => HudStatistics.ItemsSource = lines;

    /// <summary>OpenIV's bound type captions.</summary>
    static string BoundTypeName(CollisionBoundType type) => type switch
    {
        CollisionBoundType.Bvh => "BVH",
        CollisionBoundType.CurvedGeometry => "Curved geometry",
        _ => type.ToString(),
    };

    MenuItem? FindDisplayItem(string header) =>
        DisplayMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Header as string == header);

    void HudToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string header } && FindDisplayItem(header) is { IsEnabled: true } item)
        {
            item.IsChecked = !item.IsChecked;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
    }

    void HudCamera_Click(object sender, RoutedEventArgs e) => CameraMode.SelectedIndex = CameraMode.SelectedIndex == 1 ? 0 : 1;

    void HudHelp_Click(object sender, RoutedEventArgs e)
    {
        if (FindDisplayItem("Camera controls") is { } item)
        {
            item.IsChecked = !item.IsChecked;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
    }

    void MoreInformation_Click(object sender, RoutedEventArgs e) =>
        MoreInformation.Visibility = MoreInformation.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    void ShowMaterials_Click(object sender, RoutedEventArgs e)
    {
        bool show = HudMaterials.Visibility != Visibility.Visible;
        HudMaterials.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ShowMaterials.Content = show ? "Hide materials" : "Show materials";
    }
}
