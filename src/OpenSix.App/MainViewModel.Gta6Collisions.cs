using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    /// <summary>A GTA VI collision bound (<c>.zbn</c>) in the collision viewer, as a GTA V or RDR2 <c>.ybn</c>.</summary>
    bool TryOpenGta6Collision(BrowserNode node)
    {
        if (!IsGta6Collision(node, out var file, out ulong flags))
            return false;
        try
        {
            new Viewers.SpatialViewerWindow(node.Name, CollisionBound.LoadGta6(file.Extract(), flags), settings)
                { Owner = Application.Current.MainWindow }.ShowViewer();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            ReportOpenFailure(node.Name, error);
        }
        return true;
    }

    bool TryPreviewGta6Collision(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsGta6Collision(node, out var file, out ulong flags))
            return false;
        var bound = CollisionBound.LoadGta6(file.Extract(), flags);
        var lines = new List<string> { summary, "", $"Bound type: {bound.Type}" };
        if (bound.Children.Count > 0)
            lines.Add($"Child count: {bound.Children.Count:N0}");
        int polygons = CountPolygons(bound);
        if (polygons > 0)
            lines.Add($"Polygons: {polygons:N0}");
        PreviewText = string.Join('\n', lines);
        return true;

        static int CountPolygons(CollisionBound bound) => bound.Polygons.Count + bound.Children.Sum(child => CountPolygons(child.Bound));
    }

    static bool IsGta6Collision(BrowserNode node, out Rpf9FileNode file, out ulong flags)
    {
        if (node is Rpf9FileNode { Entry: { IsResource: true, ResourceFlags: ulong resourceFlags } entry } rpf9 &&
            entry.Flags == CollisionBound.Gta6ResourceKind)
        {
            file = rpf9;
            flags = resourceFlags;
            return true;
        }
        file = null!;
        flags = 0;
        return false;
    }
}
