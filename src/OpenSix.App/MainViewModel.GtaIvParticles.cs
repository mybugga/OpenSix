using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvParticleEffects(BrowserNode node)
    {
        if (!node.Name.EndsWith(".wpfl", StringComparison.OrdinalIgnoreCase) ||
            LegacySessionFor(node) is not { Kind: GameKind.GtaIv or GameKind.Eflc } session)
            return false;
        try
        {
            byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("The particle effects resource is unavailable.");
            var file = GtaIvParticleEffectsFile.Load(bytes, session.FindPlacementName);
            Window viewer;
            if (file.Models.Count == 0 && file.Textures is { Textures.Count: > 0 } textures)
                viewer = new TextureViewerWindow(node.Name, textures, null, settings, readOnlyGame: "GTA IV particle effects", issues: file.Issues);
            else
            {
                var models = new ModelViewerWindow(node.Name, file, bytes, settings);
                models.ConfigureIvTextureLoading(session.GameFolder, session);
                viewer = models;
            }
            viewer.Owner = Application.Current.MainWindow;
            viewer.Show();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}: {error.Message}";
        }
        return true;
    }
}
