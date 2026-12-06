using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenMaxPayneNavmesh(BrowserNode node)
    {
        if (LegacySessionFor(node)?.Kind != GameKind.MaxPayne3 ||
            !node.Name.EndsWith(".wnv", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("The navigation mesh resource is unavailable.");
            var viewer = new SpatialViewerWindow(node.Name, Navmesh.LoadMaxPayne(bytes), settings)
            {
                Owner = Application.Current.MainWindow,
                Title = $"{node.Name} - Max Payne 3 Navmesh Viewer",
            };
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }
}
