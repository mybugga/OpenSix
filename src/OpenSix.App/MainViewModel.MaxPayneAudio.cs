using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenMaxPayneAudio(BrowserNode node)
    {
        if (Game?.Kind != GameKind.MaxPayne3 || UsesGtaVFormats(node) ||
            !node.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            byte[] bytes = ReadBytes(node) ?? throw new InvalidDataException("Could not read the audio container.");
            var session = LegacySessionFor(node);
            var audio = session?.ReadMaxPayneAudio(bytes) ?? AwcContainer.LoadMaxPayne3(bytes);
            if (audio.Tracks.Count == 0)
                StatusMessage = $"{node.Name} has no sampled audio tracks.";
            else
                OpenAudioViewer(node.Name, audio, Application.Current.MainWindow, exportOpenFormats: descriptor =>
                {
                    if (session != null)
                        session.ExportMaxPayneAudio(descriptor, node.Name, bytes);
                    else
                        AwcOpenFormats.ExportMaxPayne3(descriptor, bytes);
                });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
