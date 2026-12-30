using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenSix.App.Services;
using OpenSix.Core.Archives;
using OpenSix.Core.Formats.Gtav;
using Microsoft.Win32;

namespace OpenSix.App.Viewers;

public partial class AudioViewerWindow : Window
{
    sealed record AudioChoice(string Label, int? TrackIndex, string Name, string SortName, double Duration, bool Playable,
        AwcMidiTrack? Midi = null)
    {
        public bool CanExport => Playable || Midi != null;

        /// <summary>The list row as OpenIV draws it: the name, then " - rate Hz" in grey; codec and length on the right.</summary>
        public string Title { get; init; } = "";
        public string Details { get; init; } = "";
        public string Codec { get; init; } = "";
        public string Time { get; init; } = "";
    }

    // OpenIV's FillTrackList sorts with JCL's natural compare.
    static readonly IComparer<string> TrackNameComparer = Infrastructure.NaturalNameComparer.Instance;

    /// <summary>OpenIV's codec captions.</summary>
    static string CodecName(AwcCodec codec) => codec switch
    {
        AwcCodec.Pcm16 => "PCM (16-bit, Little Endian)",
        AwcCodec.Pcm16BigEndian => "PCM (16-bit, Big Endian)",
        AwcCodec.ImaAdpcm => "IMA ADPCM",
        AwcCodec.Xma => "XMA2",
        AwcCodec.MpegLayer3 => "MPEG Layer-3",
        AwcCodec.Vorbis => "Vorbis",
        AwcCodec.Opus => "Opus",
        _ => "Unknown",
    };

    static string FormatLength(double seconds) => TimeSpan.FromSeconds(Math.Floor(seconds)).ToString(@"m\:ss", CultureInfo.InvariantCulture);

    readonly AppSettings settings;
    AwcContainer audio;
    readonly Action<string>? exportOpenFormats;
    readonly MediaPlayer player = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly string fileName;
    readonly Dictionary<uint, string> searchNames = [];
    string? playbackFile;
    AudioChoice? playbackChoice;
    int playbackVersion;
    bool preparing;
    bool exporting;
    bool closed;
    bool ready;
    readonly bool waitsToPlay;
    bool refreshingTracks;
    bool updatingPosition;

    public AudioViewerWindow(string fileName, AwcContainer audio, AppSettings settings, IReadOnlyList<AudioSearchTrack>? matches = null,
        Action<string>? exportOpenFormats = null, Func<uint, string, Task<AwcContainer?>>? replaceSound = null)
    {
        InitializeComponent();
        this.settings = settings;
        this.audio = audio;
        this.fileName = fileName;
        this.exportOpenFormats = exportOpenFormats;
        this.replaceSound = replaceSound;
        ReplaceSoundButton.Visibility = ReplaceSoundItem.Visibility = ReplaceSoundSeparator.Visibility =
            replaceSound == null ? Visibility.Collapsed : Visibility.Visible;
        ExportOpenFormatsButton.Visibility = exportOpenFormats == null ? Visibility.Collapsed : Visibility.Visible;
        ExportOpenFormatsSeparator.Visibility = ExportOpenFormatsButton.Visibility;
        if (matches != null)
            foreach (var match in matches)
                if (!match.Name.Equals($"0x{match.Id:X8}", StringComparison.OrdinalIgnoreCase))
                    searchNames.TryAdd(match.Id, match.Name);
        Title = $"{fileName} - OpenSix Audio Player";
        PlayWhenOpen.IsChecked = settings.AudioPlayWhenOpen;
        waitsToPlay = ViewerPair.OpensOriginal;
        AutoPlayNext.IsChecked = settings.AudioAutoPlayNext;
        ShowTrackHash.IsChecked = settings.AudioShowTrackHash;
        ShowSortChecks();

        player.MediaOpened += (_, _) =>
        {
            if (closed || playbackFile == null || playbackChoice is not { } choice)
                return;
            StartPlayback(choice);
        };
        player.MediaEnded += PlaybackEnded;
        player.MediaFailed += (_, e) =>
        {
            if (closed || playbackFile == null)
                return;
            StopPlayback();
            Status.Text = e.ErrorException.Message;
        };
        timer.Tick += (_, _) => UpdateTime();
        volumeSaveTimer.Tick += (_, _) => SaveVolumeSettings();
        ReloadTracks(initialTrackId: matches is { Count: > 0 } ? matches[0].Id : null);
        ApplyVolumeSettings();
        ready = true;
        Loaded += PlayOnFirstLoad;
    }

    void ReloadTracks(bool preserveSelection = true, uint? initialTrackId = null)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        var prior = preserveSelection ? Tracks.SelectedItem as AudioChoice : null;
        var tracks = new List<AudioChoice>(audio.Tracks.Count + audio.MidiTracks.Count);
        for (int index = 0; index < audio.Tracks.Count; index++)
        {
            var track = audio.Tracks[index];
            string hash = $"0x{track.Id:X8}";
            string? knownName = audio.TrackName(fileName, index) ?? searchNames.GetValueOrDefault(track.Id);
            string name = knownName ?? hash;
            string label = knownName != null && ShowTrackHash.IsChecked == true ? $"{name} ({hash})" : name;
            double seconds = (double)track.SampleCount / track.SampleRate;
            tracks.Add(new AudioChoice($"{label} · {track.SampleRate:N0} Hz · {track.SampleCount:N0} samples", index,
                $"{stem}-{track.Id:X8}", name, seconds, track.CanDecode)
            {
                Title = label,
                Details = $" - {track.SampleRate:N0} Hz",
                Codec = CodecName(track.Codec),
                Time = FormatLength(seconds),
            });
        }
        for (int index = 0; index < audio.MidiTracks.Count; index++)
        {
            var midi = audio.MidiTracks[index];
            string hash = $"0x{midi.Id:X8}";
            string? knownName = audio.MidiTrackName(fileName, index) ?? searchNames.GetValueOrDefault(midi.Id);
            string name = knownName ?? hash;
            string label = knownName != null && ShowTrackHash.IsChecked == true ? $"{name} ({hash})" : name;
            string trackSummary = midi.TrackCount == 1 ? "1 track" : $"{midi.TrackCount:N0} tracks";
            tracks.Add(new AudioChoice($"{label} · MIDI · {trackSummary}", null,
                $"{stem}-{midi.Id:X8}", name, 0, Playable: false, Midi: midi)
            {
                Title = label,
                Details = $" - {trackSummary}",
                Codec = "MIDI",
            });
        }
        var choices = settings.AudioSortByName
            ? tracks.OrderBy(choice => choice.SortName, TrackNameComparer).ToList()
            : tracks.OrderBy(choice => choice.Duration).ToList();
        if (!settings.AudioSortAscending)
            choices.Reverse();
        double total = tracks.Sum(choice => choice.Duration);
        TrackCount.Text = total >= 60 ? $"{tracks.Count} items, {(int)(total / 60)} min." : $"{tracks.Count} items, {(int)total} sec.";
        if (audio.IsStream && audio.Tracks.Count > 1)
        {
            double longest = tracks.Max(choice => choice.Duration);
            choices.Insert(0, new AudioChoice($"Combined stream · {audio.Tracks.Count} channels", null, stem, stem,
                longest, audio.CanPlayCombined)
            {
                Title = "Combined stream",
                Details = $" - {audio.Tracks.Count} channels",
                Time = FormatLength(longest),
            });
        }
        var selection = prior == null ? null :
            choices.FirstOrDefault(choice => choice.TrackIndex == prior.TrackIndex && choice.Midi == prior.Midi);
        if (initialTrackId != null)
            selection = choices.FirstOrDefault(choice => choice.Midi?.Id == initialTrackId ||
                choice.TrackIndex is int index && audio.Tracks[index].Id == initialTrackId);
        refreshingTracks = true;
        try
        {
            Tracks.ItemsSource = choices;
            Tracks.SelectedItem = selection ?? choices.FirstOrDefault(choice => choice.Playable) ?? choices.FirstOrDefault();
        }
        finally
        {
            refreshingTracks = false;
        }
        if (selection == null)
            StopPlayback();
        else
        {
            if (initialTrackId != null)
                Tracks.ScrollIntoView(selection);
            UpdateControls();
        }
    }

    void AudioPreference_Click(object sender, RoutedEventArgs e)
    {
        if (!ready)
            return;
        if (ReferenceEquals(sender, PlayWhenOpen))
            settings.AudioPlayWhenOpen = PlayWhenOpen.IsChecked == true;
        else if (ReferenceEquals(sender, AutoPlayNext))
            settings.AudioAutoPlayNext = AutoPlayNext.IsChecked == true;
        else if (ReferenceEquals(sender, ShowTrackHash))
        {
            settings.AudioShowTrackHash = ShowTrackHash.IsChecked == true;
            ReloadTracks();
        }
        settings.Save();
    }

    void ShowSortChecks()
    {
        SortByName.IsChecked = settings.AudioSortByName;
        SortByDuration.IsChecked = !settings.AudioSortByName;
        SortAscending.IsChecked = settings.AudioSortAscending;
        SortDescending.IsChecked = !settings.AudioSortAscending;
    }

    void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, SortByName) || ReferenceEquals(sender, SortByDuration))
            settings.AudioSortByName = ReferenceEquals(sender, SortByName);
        else
            settings.AudioSortAscending = ReferenceEquals(sender, SortAscending);
        ShowSortChecks();
        settings.Save();
        ReloadTracks();
    }

    /// <summary>Opens a command-bar button's menu under it, like OpenIV's drop-down tool buttons.</summary>
    void DropDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button)
            return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void CopyName_Click(object sender, RoutedEventArgs e)
    {
        if (Tracks.SelectedItem is AudioChoice choice)
            Infrastructure.SafeClipboard.SetText(choice.SortName);
    }

    async void PlayOnFirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= PlayOnFirstLoad;
        if (PlayWhenOpen.IsChecked == true && !waitsToPlay)
            await PlayAsync();
    }

    async void PlaybackEnded(object? sender, EventArgs e)
    {
        if (closed || playbackFile == null || playbackChoice is not { } current)
            return;

        // Combined playback represents the whole stream. Its exposed channels are for individual inspection.
        if (AutoPlayNext.IsChecked == true && current.TrackIndex != null && FindAdjacentTrack(1) is { } next)
        {
            await SelectAndPlayTrackAsync(next);
            return;
        }
        player.Stop();
        playbackFinished = true;
        PauseButton.IsEnabled = false;
        Status.Text = "Playback finished";
        timer.Stop();
        UpdateTime();
        UpdateControls();
    }

    AwcPlaybackMode PlaybackMode => Enum.IsDefined(settings.AudioPlaybackMode)
        ? settings.AudioPlaybackMode : AwcPlaybackMode.Stereo;

    internal void ApplyPlaybackOptions()
    {
        if (playbackChoice is AudioChoice { TrackIndex: null })
            StopPlayback();
        else if (playbackChoice == null)
            DescribeSelection();
    }

    void Track_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingTracks)
            return;
        if (playbackChoice == null)
            DescribeSelection();
        UpdateControls();
    }

    async void Tracks_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Tracks, source) is ListBoxItem)
            await PlayAsync();
    }

    async void Play_Click(object sender, RoutedEventArgs e) => await PlayAsync();

    Task PlayAsync() => Tracks.SelectedItem is AudioChoice choice ? PlayTrackAsync(choice) : Task.CompletedTask;

    async Task PlayTrackAsync(AudioChoice choice)
    {
        if (closed || preparing || !choice.Playable)
            return;
        if (playbackFile != null && playbackChoice is { } previous && previous.TrackIndex == choice.TrackIndex)
        {
            StartPlayback(choice);
            return;
        }

        StopPlayback();
        string path = Path.Combine(Path.GetTempPath(), $"OpenSix-audio-{Guid.NewGuid():N}.wav");
        int version = ++playbackVersion;
        var mode = PlaybackMode;
        playbackChoice = choice;
        preparing = true;
        Status.Text = "Preparing audio…";
        UpdateControls();
        try
        {
            await Task.Run(() => WriteWaveFile(path, choice.TrackIndex, mode));
            if (!closed && version == playbackVersion)
            {
                playbackFile = path;
                player.Open(new Uri(path, UriKind.Absolute));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            if (!closed && version == playbackVersion)
            {
                StopPlayback();
                Status.Text = e.Message;
            }
        }
        finally
        {
            if (playbackFile != path)
                DeleteTemporaryFile(path);
            preparing = false;
            UpdateControls();
        }
    }

    void StartPlayback(AudioChoice choice)
    {
        playbackFinished = false;
        ApplyVolumeSettings();
        player.Play();
        PauseButton.IsEnabled = true;
        Status.Text = $"Playing · {choice.SortName}";
        timer.Start();
        UpdateTime();
    }

    void Pause_Click(object sender, RoutedEventArgs e)
    {
        player.Pause();
        timer.Stop();
        UpdateTime();
        Status.Text = "Paused";
        PauseButton.IsEnabled = false;
    }

    void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();

    void StopPlayback()
    {
        playbackVersion++;
        playbackChoice = null;
        playbackFinished = false;
        timer.Stop();
        player.Close();
        if (playbackFile is { } path)
        {
            playbackFile = null;
            DeleteTemporaryFile(path);
        }
        PauseButton.IsEnabled = false;
        PlaybackPosition.IsEnabled = false;
        PlaybackPosition.Value = 0;
        PlaybackTime.Text = "0:00 / 0:00";
        DescribeSelection();
        UpdateControls();
    }

    void DescribeSelection()
    {
        Status.Text = Tracks.SelectedItem switch
        {
            AudioChoice { Midi: not null } => "MIDI sequence available for export.",
            AudioChoice { Playable: false, TrackIndex: null } => "Combined playback is unavailable for this stream. Select an individual channel.",
            AudioChoice { Playable: false, TrackIndex: int index } => $"Unsupported codec {audio.Tracks[index].Codec}.",
            AudioChoice { TrackIndex: null } => $"Combined stream · {PlaybackMode}",
            _ => "",
        };
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (preparing || exporting || Tracks.SelectedItem is not AudioChoice { CanExport: true } choice)
            return;
        bool midi = choice.Midi != null;
        var dialog = new SaveFileDialog
        {
            Title = midi ? "Export MIDI sequence" : "Export audio as WAV",
            FileName = choice.Name + (midi ? ".mid" : ".wav"),
            Filter = midi ? "Standard MIDI file (*.mid)|*.mid" : "Wave audio (*.wav)|*.wav",
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string destination = dialog.FileName;
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        var mode = PlaybackMode;
        exporting = true;
        UpdateControls();
        try
        {
            await Task.Run(() =>
            {
                WriteExportFile(pending, choice, mode);
                File.Move(pending, destination, overwrite: true);
            });
            Status.Text = $"Exported {destination}.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or InvalidOperationException or OverflowException)
        {
            Status.Text = error.Message;
        }
        finally
        {
            DeleteTemporaryFile(pending);
            exporting = false;
            UpdateControls();
        }
    }

    async void ExportOpenFormats_Click(object sender, RoutedEventArgs e)
    {
        if (exportOpenFormats is not { } export || closed || preparing || exporting)
            return;
        var dialog = new SaveFileDialog
        {
            Title = "Export audio container to openFormats",
            FileName = Path.ChangeExtension(fileName, ".oac"),
            Filter = "OpenFormats audio container (*.oac)|*.oac",
            DefaultExt = ".oac",
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string destination = dialog.FileName;
        exporting = true;
        UpdateControls();
        try
        {
            await Task.Run(() => export(destination));
            Status.Text = $"Exported {destination}.";
        }
        catch (Exception error) when (MainViewModel.IsOpenFormatsFileError(error))
        {
            Status.Text = error.Message;
        }
        finally
        {
            exporting = false;
            UpdateControls();
        }
    }

    void WriteExportFile(string path, AudioChoice choice, AwcPlaybackMode mode)
    {
        if (choice.Midi is { } midi)
        {
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(midi.Data.Span);
        }
        else
            WriteWaveFile(path, choice.TrackIndex, mode);
    }

    void WriteWaveFile(string path, int? track, AwcPlaybackMode mode)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        audio.WriteWave(output, fileName, mode, track);
    }

    static void DeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    void UpdateTime()
    {
        if (playbackFile == null || !player.NaturalDuration.HasTimeSpan)
            return;
        var duration = player.NaturalDuration.TimeSpan;
        if (!PlaybackPosition.IsMouseCaptureWithin)
        {
            updatingPosition = true;
            PlaybackPosition.Maximum = duration.TotalSeconds;
            PlaybackPosition.Value = player.Position.TotalSeconds;
            PlaybackPosition.IsEnabled = duration > TimeSpan.Zero;
            updatingPosition = false;
        }
        PlaybackTime.Text = $"{player.Position:m\\:ss} / {duration:m\\:ss}";
    }

    void PlaybackPosition_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingPosition || playbackFile == null || !PlaybackPosition.IsEnabled || !player.NaturalDuration.HasTimeSpan)
            return;
        player.Position = TimeSpan.FromSeconds(e.NewValue);
        PlaybackTime.Text = $"{player.Position:m\\:ss} / {player.NaturalDuration.TimeSpan:m\\:ss}";
    }

    void UpdateControls()
    {
        bool available = !closed && !preparing && !exporting;
        var choice = Tracks.SelectedItem as AudioChoice;
        PreviousTrackButton.IsEnabled = available && FindAdjacentTrack(-1) != null;
        NextTrackButton.IsEnabled = available && FindAdjacentTrack(1) != null;
        PlayButton.IsEnabled = available && choice is { Playable: true };
        ExportButton.IsEnabled = available && choice is { CanExport: true };
        ExportButton.Header = choice?.Midi == null ? "Export" : "Export MIDI";
        ExportAllMenu.IsEnabled = available && (audio.Tracks.Any(track => track.CanDecode) || audio.MidiTracks.Count != 0);
        ExportAllArrow.IsEnabled = ExportAllMenu.IsEnabled || ExportOpenFormatsButton.Visibility == Visibility.Visible;
        ExportAllChannels.IsEnabled = ExportChannels.IsEnabled = available && audio.IsStream && audio.Tracks.Count > 1;
        ExportAllStereo.IsEnabled = ExportAllMono.IsEnabled = available && audio.CanPlayCombined;
        ExportStereo.IsEnabled = ExportMono.IsEnabled = ExportAllStereo.IsEnabled;
        ExportOpenFormatsButton.IsEnabled = available && exportOpenFormats != null;
        ReplaceSoundButton.IsEnabled = ReplaceSoundItem.IsEnabled = available && replaceSound != null && choice is { TrackIndex: int, Midi: null };
        StopButton.IsEnabled = !closed && (preparing || playbackFile != null);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        if (volumeSaveTimer.IsEnabled)
            SaveVolumeSettings();
        StopPlayback();
        base.OnClosed(e);
    }
}
