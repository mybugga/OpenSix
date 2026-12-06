using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvCollision(BrowserNode node)
    {
        if (Game?.Kind is not (GameKind.GtaIv or GameKind.Eflc) ||
            Path.GetExtension(node.Name).ToLowerInvariant() is not (".wbn" or ".wbd"))
            return false;
        try
        {
            byte[] data = ReadBytes(node) ?? throw new InvalidDataException("Could not read the collision resource.");
            var window = node.Name.EndsWith(".wbd", StringComparison.OrdinalIgnoreCase)
                ? new SpatialViewerWindow(node.Name, CollisionBound.LoadGtaIvDictionary(data), settings,
                    hash => LegacyArchives?.FindPlacementName(hash))
                : new SpatialViewerWindow(node.Name, CollisionBound.LoadGtaIv(data), settings);
            window.Owner = Application.Current.MainWindow;
            window.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
