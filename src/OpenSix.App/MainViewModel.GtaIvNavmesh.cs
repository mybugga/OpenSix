using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvNavmesh(BrowserNode node)
    {
        if (Game is not { Kind: GameKind.GtaIv or GameKind.Eflc } game ||
            !node.Name.EndsWith(".wnv", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the navigation mesh.");
            var navmesh = Navmesh.LoadGtaIv(bytes);
            var viewer = new SpatialViewerWindow(node.Name, navmesh, settings)
                { Owner = Application.Current.MainWindow };
            viewer.Show();
            if (LegacyArchives is { } archives)
                _ = viewer.LoadIvRadarAsync(game.Folder, archives, navmesh.Origin);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }
}
