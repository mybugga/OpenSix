using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenIvAudio(BrowserNode node)
    {
        if (LegacyArchives is not { Kind: GameKind.GtaIv or GameKind.Eflc } session)
            return false;
        bool namedAudio = GtaIvAudio.IsAudioName(node.Name);
        if (!namedAudio && !(node is LegacyArchiveFileNode { IsRpf3File: true } && GtaIvAudio.IsArchiveAudioCandidate(node.Name)))
            return false;

        try
        {
            if (ReadBytes(node) is { } bytes)
            {
                var audio = GtaIvAudio.Load(bytes, session.AudioTrackNames);
                OpenAudioViewer(node.Name, audio, Application.Current.MainWindow);
            }
        }
        catch (InvalidDataException) when (!namedAudio)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    static void SaveIvAudioContent(string folder, string name, byte[] data, IReadOnlyDictionary<uint, string>? trackNames, bool allowNonAudio)
    {
        AwcContainer audio;
        try
        {
            audio = GtaIvAudio.Load(data, trackNames);
        }
        catch (Exception error) when (allowNonAudio && error is InvalidDataException or OverflowException)
        {
            WriteContentFile(Path.Combine(folder, name), output => output.Write(data));
            return;
        }

        if (audio.Tracks.Count == 0 || audio.Tracks.Any(track => !track.CanDecode))
            throw new NotSupportedException("The sound container contains no tracks or a track with an unsupported codec.");

        WriteContentFolder(folder, Path.GetFileNameWithoutExtension(name), staging =>
        {
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < audio.Tracks.Count; index++)
            {
                string trackName = audio.TrackName(name, index) ?? $"0x{audio.Tracks[index].Id:X8}";
                if (!IsValidName(trackName) || trackName.EndsWith('.') || trackName.EndsWith(' '))
                    throw new InvalidDataException($"'{trackName}' cannot be used as a WAV file name.");
                if (!written.Add(trackName))
                    throw new InvalidDataException($"More than one track has the export name '{trackName}'.");
                using var output = new FileStream(Path.Combine(staging, trackName + ".wav"), FileMode.CreateNew, FileAccess.Write);
                audio.WriteWave(output, name, AwcPlaybackMode.Mono, index);
            }
        });
    }
}
