using System.IO;
using System.Windows;
using System.Windows.Media;
using OpenSix.Core.Formats.GtaIv;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ModelViewerWindow
{
    MediaPlayer? sectionAudio;
    TimeSpan sectionAudioCue;
    string? sectionAudioPath;
    bool sectionAudioPreparing, sectionAudioReady, sectionAudioClosed, sectionAudioPlaying;

    internal void ConfigureCutsceneAudio(Func<IvCutsceneSoundtrack> load, TimeSpan cue)
    {
        sectionAudioCue = cue;
        sectionAudioPreparing = true;
        var player = new MediaPlayer();
        sectionAudio = player;
        CutsceneAudio.Visibility = Visibility.Visible;
        CutsceneAudio.ToolTip = "Preparing cutscene soundtrack…";
        player.MediaOpened += (_, _) =>
        {
            if (sectionAudioClosed)
                return;
            sectionAudioPreparing = false;
            sectionAudioReady = true;
            CutsceneAudio.IsEnabled = true;
            CutsceneAudio.ToolTip = $"Soundtrack cue at {sectionAudioCue.TotalSeconds:0.000} s";
            CutsceneAudio.IsChecked = true;
            ResumePreparedCutscene();
        };
        player.MediaEnded += (_, _) => sectionAudioPlaying = false;
        player.MediaFailed += (_, e) =>
        {
            if (!sectionAudioClosed)
                AudioUnavailable(e.ErrorException.Message);
        };
        Closed += (_, _) =>
        {
            sectionAudioClosed = true;
            player.Close();
            if (sectionAudioPath != null)
                DeleteCutsceneAudio(sectionAudioPath);
        };
        PrepareAudio();

        async void PrepareAudio()
        {
            string path = Path.Combine(Path.GetTempPath(), $"OpenSix-cutscene-{Guid.NewGuid():N}.wav");
            try
            {
                var mode = Enum.IsDefined(settings.AudioPlaybackMode) ? settings.AudioPlaybackMode : AwcPlaybackMode.Stereo;
                await Task.Run(() =>
                {
                    var soundtrack = load();
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    soundtrack.Audio.WriteWave(output, soundtrack.FileName, mode);
                });
                if (!sectionAudioClosed)
                {
                    sectionAudioPath = path;
                    player.Open(new Uri(path));
                }
            }
            catch (Exception error) when (IvCutsceneWindow.IsPreviewError(error))
            {
                if (!sectionAudioClosed)
                    AudioUnavailable(error.Message);
            }
            finally
            {
                if (sectionAudioPath != path)
                    DeleteCutsceneAudio(path);
            }
        }
    }

    void AudioUnavailable(string reason)
    {
        sectionAudioPreparing = false;
        sectionAudioReady = false;
        sectionAudioPlaying = false;
        sectionAudio?.Close();
        CutsceneAudio.IsChecked = false;
        CutsceneAudio.IsEnabled = false;
        CutsceneAudio.ToolTip = reason;
        ResumePreparedCutscene();
    }

    void CutsceneAudio_Changed(object sender, RoutedEventArgs e) => SeekCutsceneAudio();

    void SetCutsceneAudioCue(TimeSpan cue)
    {
        sectionAudioCue = cue;
        if (sectionAudioReady)
            CutsceneAudio.ToolTip = $"Soundtrack cue at {cue.TotalSeconds:0.000} s";
        SeekCutsceneAudio();
    }

    void SeekCutsceneAudio()
    {
        if (!sectionAudioReady || sectionAudio == null)
            return;
        PauseCutsceneAudio();
        if (CutsceneAudio.IsChecked != true)
            return;
        TimeSpan target = sectionAudioCue + TimeSpan.FromSeconds(Transport.Position);
        if (sectionAudio.NaturalDuration.HasTimeSpan && target >= sectionAudio.NaturalDuration.TimeSpan)
            return;
        sectionAudio.Position = target;
        if (Transport.Direction > 0)
        {
            sectionAudio.SpeedRatio = Transport.Speed;
            sectionAudio.Play();
            sectionAudioPlaying = true;
        }
    }

    void PauseCutsceneAudio()
    {
        if (sectionAudioPlaying)
            sectionAudio?.Pause();
        sectionAudioPlaying = false;
    }

    double CutsceneAudioElapsed(double fallback) => sectionAudioPlaying && sectionAudio != null
        ? Math.Max(Transport.Position, (sectionAudio.Position - sectionAudioCue).TotalSeconds) : fallback;

    static void DeleteCutsceneAudio(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
