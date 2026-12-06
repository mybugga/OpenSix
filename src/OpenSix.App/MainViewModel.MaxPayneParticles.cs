using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.MaxPayne3;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenMaxPayneParticleEffects(BrowserNode node)
    {
        var session = LegacySessionFor(node);
        if (session?.Kind != GameKind.MaxPayne3 || !node.Name.EndsWith(".wpfl", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var bytes = ReadBytes(node) ?? throw new InvalidDataException("The particle effects resource is unavailable.");
            var file = MaxPayneParticleEffectsFile.Load(bytes, session.FindPlacementName);
            Window viewer = file.Drawables.Count == 0 && file.Textures is { Textures.Count: > 0 } textures
                ? new TextureViewerWindow(node.Name, textures, null, settings, readOnlyGame: "Max Payne 3 particle effects",
                    issues: file.Issues)
                : new ModelViewerWindow(node.Name, file, settings);
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
