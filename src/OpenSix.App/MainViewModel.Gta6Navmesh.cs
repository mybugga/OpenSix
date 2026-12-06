using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>Opens a GTA VI navmesh tile (<c>.znv</c>) in the navmesh viewer, as a GTA V <c>.ynv</c> opens.</summary>
    bool TryOpenGta6Navmesh(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6Navmesh.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        try
        {
            var navmesh = Gta6Navmesh.Load(file.Extract(), flags);
            new SpatialViewerWindow(node.Name, navmesh.Mesh, settings) { Owner = Application.Current.MainWindow }.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    /// <summary>
    /// Shows a GTA VI navmesh spatial octree (<c>.zsp</c>) read-only as XML in the text viewer: its nodes nested by
    /// location code, with their bounds and decoded cell words.
    /// </summary>
    bool TryOpenGta6NavmeshSpatial(BrowserNode node)
    {
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6NavmeshSpatial.ResourceKind, ResourceFlags: ulong flags } } file)
            return false;
        try
        {
            var data = file.Extract();
            var xml = Gta6NavmeshSpatial.Load(data, flags).ToXml();
            var viewer = TextViewerWindow.CreateGta6NavmeshSpatialViewer(settings, node.Name, data, xml);
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewGta6Navmesh(BrowserNode node, string summary)
    {
        if (node is Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6NavmeshSpatial.ResourceKind, ResourceFlags: ulong spatialFlags } } spatialFile &&
            node.Size is <= 16 * 1024 * 1024)
        {
            var spatial = Gta6NavmeshSpatial.Load(spatialFile.Extract(), spatialFlags);
            PreviewText = $"{summary}\n\nArea {spatial.AreaId:N0} (cell {spatial.GridX}, {spatial.GridY})\n" +
                $"Nodes  {spatial.Nodes.Count:N0}\nLeaves  {spatial.Nodes.Count(item => item.IsLeaf):N0}\n" +
                $"Surface leaves  {spatial.Nodes.Count(item => item.IsLeaf && item.TouchesSurface):N0}\n\n" +
                $"Origin  {spatial.Origin.X:0.###}, {spatial.Origin.Y:0.###}, {spatial.Origin.Z:0.###}\nExtent  {spatial.Extent.X:0.###}";
            return true;
        }
        if (node is not Rpf9FileNode { Entry: { IsResource: true, Flags: Gta6Navmesh.ResourceKind, ResourceFlags: ulong flags } } file ||
            node.Size is not <= 16 * 1024 * 1024)
            return false;
        var navmesh = Gta6Navmesh.Load(file.Extract(), flags);
        var mesh = navmesh.Mesh;
        PreviewText = $"{summary}\n\nArea {navmesh.AreaId:N0} (cell {navmesh.GridX}, {navmesh.GridY})\n" +
            $"Polygons  {mesh.Polygons.Count:N0}\nVertices  {mesh.Vertices.Count:N0}\nEdges  {mesh.Indices.Count:N0}\n" +
            $"Links  {navmesh.Links.Count:N0}\nSector nodes  {mesh.Sectors.Count:N0}\n\n" +
            $"Origin  {mesh.Origin.X:0.###}, {mesh.Origin.Y:0.###}, {mesh.Origin.Z:0.###}\n" +
            $"Size  {mesh.Size.X:0.###}, {mesh.Size.Y:0.###}, {mesh.Size.Z:0.###}";
        return true;
    }
}
