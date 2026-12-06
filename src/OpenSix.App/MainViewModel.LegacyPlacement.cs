using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    static bool IsLegacyPlacementName(string name) => Path.GetExtension(name).Equals(".wpl", StringComparison.OrdinalIgnoreCase);

    LegacyArchiveSession? LegacySessionFor(BrowserNode node) =>
        node.Ancestors().OfType<DiskFolderNode>().FirstOrDefault(root => root.LegacySession != null)?.LegacySession ?? LegacyArchives;

    bool TryOpenLegacyPlacement(BrowserNode node)
    {
        if (!IsLegacyPlacementName(node.Name) || node is not (LegacyArchiveFileNode or DiskFileNode))
            return false;
        try
        {
            if (ReadBytes(node) is { } bytes)
            {
                string placement = ReadLegacyPlacement(bytes, LegacySessionFor(node));
                new Viewers.TextViewerWindow(settings, node.Name, bytes, hex: false, contentKind: "WPL → OPL",
                    displayText: placement, textExportName: Path.ChangeExtension(node.Name, ".opl"))
                    { Owner = Application.Current.MainWindow }.Show();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}: {e.Message}";
        }
        return true;
    }

    bool TryPreviewLegacyPlacement(BrowserNode node)
    {
        if (!IsLegacyPlacementName(node.Name) || node is not (LegacyArchiveFileNode or DiskFileNode) ||
            node.Size is not <= 256 * 1024 || ReadBytes(node) is not { } bytes)
            return false;
        string placement = ReadLegacyPlacement(bytes, LegacySessionFor(node));
        PreviewText = placement[..Math.Min(8192, placement.Length)];
        return true;
    }

    static string ReadLegacyPlacement(byte[] bytes, LegacyArchiveSession? session) =>
        PlacementFile.ToText(bytes, session == null ? null : session.FindPlacementName);
}
