using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Legacy;
using OpenSix.Core.Formats.MaxPayne3;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenMaxPayneCollision(BrowserNode node)
    {
        var session = LegacySessionFor(node);
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        if (session?.Kind != GameKind.MaxPayne3 || extension is not (".wbn" or ".wbd"))
            return false;

        try
        {
            bool dictionary = extension == ".wbd";
            byte[] data = ReadBytes(node) ?? throw new InvalidDataException("The collision resource is unavailable.");
            var file = MaxPayneCollisionFile.Load(data, dictionary);
            if (file.Entries.Count == 0)
                throw new InvalidDataException(file.Issues.FirstOrDefault() ?? "The collision dictionary is empty.");
            var materials = ReadMaxPayneCollisionMaterials(session);
            Func<byte, string?>? materialName = materials == null ? null : materials.FindName;
            var viewer = dictionary
                ? new SpatialViewerWindow(node.Name, file.Entries, settings, session.FindPlacementName, materialName)
                : new SpatialViewerWindow(node.Name, file.Entries[0].Bound, settings, materialName);
            viewer.Title = $"{node.Name} - Max Payne 3 Collision Viewer";
            viewer.Owner = Application.Current.MainWindow;
            if (file.Issues.Count > 0)
                viewer.Status.ToolTip = string.Join(Environment.NewLine, file.Issues);
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    static MaxPayneCollisionMaterials? ReadMaxPayneCollisionMaterials(LegacyArchiveSession session)
    {
        string archive = Path.Combine(session.GameFolder, "common.rpf");
        if (!File.Exists(archive))
            return null;
        try
        {
            byte[] data = LegacyPath.Extract(Path.Combine(archive, "data", "materials", "materials.dat"), session.Open);
            using var input = new MemoryStream(data, writable: false);
            return MaxPayneCollisionMaterials.Read(input);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or NotSupportedException or OverflowException)
        {
            return null;
        }
    }
}
