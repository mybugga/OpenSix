using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class SpatialViewerWindow
{
    Navmesh? sectorNavmesh;
    string? navmeshDetails;

    void ConfigureNavmeshSectors(Navmesh navmesh)
    {
        if (navmesh.SectorIssue is { } issue)
        {
            InspectorDetails.Text += "\n\nSector tree could not be read.";
            InspectorDetails.ToolTip = issue;
        }
        if (navmesh.Sectors.Count == 0)
            return;

        sectorNavmesh = navmesh;
        navmeshDetails = InspectorDetails.Text;
        NavmeshSectorPicker.ItemsSource = navmesh.Sectors;
        NavmeshSectorPicker.SelectedIndex = 0;
        NavmeshSectorControls.Visibility = Visibility.Visible;
    }

    void NavmeshSectorPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavmeshSectorPicker.SelectedItem is not NavmeshSector sector)
            return;

        overlays.SelectNavmeshSector(sector);
        string polygons = sector.PolygonIndices.Count == 0 ? "None" : string.Join(", ", sector.PolygonIndices);
        string boundRange = sector.QuantizedBoundCount switch
        {
            0 => "None",
            1 => $"{sector.FirstQuantizedBound:N0}",
            _ => $"{sector.FirstQuantizedBound:N0}–{sector.FirstQuantizedBound + sector.QuantizedBoundCount - 1:N0}",
        };
        InspectorDetails.Text = $"{navmeshDetails}\n\nNode  {sector.Path}\nChild sectors  {sector.ChildCount:N0}\n" +
            $"Polygon indices  {polygons}\nQuantized bound indices  {boundRange}\n\n" +
            $"Sector minimum  {FormatVector(sector.BoundsMin)}\nSector maximum  {FormatVector(sector.BoundsMax)}";
    }

    void FrameNavmeshSector_Click(object sender, RoutedEventArgs e)
    {
        if (sectorNavmesh == null || NavmeshSectorPicker.SelectedItem is not NavmeshSector sector)
            return;
        var local = sector.BoundsMin - sectorNavmesh.Origin;
        var size = sector.BoundsMax - sector.BoundsMin;
        Frame(new Rect3D(local.X, local.Y, local.Z, size.X, size.Y, size.Z));
    }
}
