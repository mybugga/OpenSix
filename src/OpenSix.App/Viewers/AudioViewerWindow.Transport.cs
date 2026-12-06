using System.Windows;
using System.Windows.Threading;

namespace OpenSix.App.Viewers;

public partial class AudioViewerWindow
{
    readonly DispatcherTimer volumeSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool applyingVolume;
    bool playbackFinished;

    AudioChoice? FindAdjacentTrack(int direction)
    {
        int index = Tracks.SelectedIndex;
        if (!playbackFinished && playbackChoice is { } playing)
        {
            for (int row = 0; row < Tracks.Items.Count; row++)
                if (Tracks.Items[row] is AudioChoice choice && choice.Midi == null && choice.TrackIndex == playing.TrackIndex)
                {
                    index = row;
                    break;
                }
        }

        int next = index < 0 ? 0 : index + direction;
        for (; next >= 0 && next < Tracks.Items.Count; next += direction)
            if (Tracks.Items[next] is AudioChoice { Playable: true } choice)
                return choice;
        return null;
    }

    async void AdjacentTrack_Click(object sender, RoutedEventArgs e)
    {
        if (closed || preparing || exporting)
            return;
        int direction = sender == PreviousTrackButton ? -1 : 1;
        if (FindAdjacentTrack(direction) is { } choice)
            await SelectAndPlayTrackAsync(choice);
    }

    Task SelectAndPlayTrackAsync(AudioChoice choice)
    {
        Tracks.SelectedItem = choice;
        Tracks.ScrollIntoView(choice);
        return PlayTrackAsync(choice);
    }

    void PlaybackVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ready && !applyingVolume)
        {
            settings.AudioVolume = (int)e.NewValue;
            NotifyVolumeChanged();
        }
    }

    void PlaybackMuted_Click(object sender, RoutedEventArgs e)
    {
        settings.AudioMuted = PlaybackMuted.IsChecked == true;
        NotifyVolumeChanged();
    }

    void NotifyVolumeChanged()
    {
        ApplyVolumeSettings();
        if (Application.Current is { } app)
            foreach (var viewer in app.Windows.OfType<AudioViewerWindow>())
                if (viewer != this && viewer.settings == settings)
                    viewer.ApplyVolumeSettings();
        volumeSaveTimer.Stop();
        volumeSaveTimer.Start();
    }

    void ApplyVolumeSettings()
    {
        applyingVolume = true;
        PlaybackVolume.Value = Math.Clamp(settings.AudioVolume, 0, 100);
        PlaybackMuted.IsChecked = settings.AudioMuted;
        player.Volume = PlaybackVolume.Value / 100;
        player.IsMuted = settings.AudioMuted;
        applyingVolume = false;
    }

    void SaveVolumeSettings()
    {
        volumeSaveTimer.Stop();
        settings.Save();
    }
}
