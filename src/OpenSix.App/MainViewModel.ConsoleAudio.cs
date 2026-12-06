using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool TryOpenConsoleAudio(BrowserNode node)
    {
        try
        {
            if (!IsConsoleAudio(node))
                return false;
            var audio = ReadConsoleAudio(node);
            OpenAudioViewer(node.Name, audio, Application.Current.MainWindow);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            StatusMessage = $"Can't open {node.Name}. {error.Message}";
        }
        return true;
    }

    bool TryPreviewConsoleAudio(BrowserNode node, string summary)
    {
        if (node.Size is not < 64 * 1024 * 1024 || !IsConsoleAudio(node))
            return false;
        var audio = ReadConsoleAudio(node);
        int playable = audio.Tracks.Count(track => track.CanDecode);
        string kind = audio.IsStream ? "Audio stream" : "Audio bank";
        PreviewText = $"{summary}\n\n{kind} · {audio.Tracks.Count:N0} tracks · {playable:N0} playable\n" +
            string.Join("\n", audio.Tracks.Take(20).Select((track, index) =>
                $"{audio.TrackName(node.Name, index) ?? $"0x{track.Id:X8}"} · {track.SampleRate:N0} Hz · {CodecName(track.Codec)}"));
        return true;

        static string CodecName(AwcCodec codec) => codec switch
        {
            AwcCodec.Pcm16 => "PCM (little-endian)",
            AwcCodec.Pcm16BigEndian => "PCM (big-endian)",
            AwcCodec.ImaAdpcm => "IMA ADPCM",
            AwcCodec.Xma => "XMA",
            AwcCodec.MpegLayer3 => "MP3",
            AwcCodec.Vorbis => "Vorbis",
            _ => $"Codec {(byte)codec}",
        };
    }

    bool IsConsoleAudio(BrowserNode node)
    {
        if (!node.Name.EndsWith(".awc", StringComparison.OrdinalIgnoreCase))
            return false;
        if (node is ArchiveFileNode archive)
            return archive.Owner.IsConsole;
        if (node is not DiskFileNode disk)
            return false;
        if (Game?.IsConsole == true)
            return true;

        Span<byte> header = stackalloc byte[4];
        using var input = disk.Info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return input.ReadAtLeast(header, header.Length, false) == header.Length &&
            AwcContainer.HasBigEndianHeader(header);
    }

    static AwcContainer ReadConsoleAudio(BrowserNode node) => LoadConsoleAudio(
        ReadBytes(node) ?? throw new InvalidDataException("The audio data is unavailable."));

    internal static AwcContainer LoadConsoleAudio(byte[] bytes) => AwcContainer.LoadConsole(bytes,
        KeyStore.Current?.AwcKey, XmaDecoder.Find());
}
