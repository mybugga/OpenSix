using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.Core.Formats.Rdr2;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenRdr2Audio(BrowserNode node)
    {
        if (node is not (Rpf8FileNode or DiskFileNode { Parent: DiskFolderNode { ArchiveSession: not null } }))
            return false;
        try
        {
            if (!node.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase) &&
                !(node is Rpf8FileNode entry && node.Name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && entry.MatchesRawPrefix("ADAT"u8)))
                return false;
            if (ReadBytes(node) is { } bytes)
            {
                var audio = Rdr2Awc.Load(bytes, Rdr2?.AudioTrackNames);
                if (audio.Tracks.Count == 0 && audio.MidiTracks.Count == 0)
                    StatusMessage = $"{node.Name} has no sampled audio tracks. Extract the AWC to export the original bank.";
                else
                    OpenAudioViewer(node.Name, audio, Application.Current.MainWindow);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }
}
