using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenSix.App.Services;
using OpenSix.Core.Animation;

namespace OpenSix.App.Viewers;

/// <summary>
/// The time controller shared by every animation preview. It owns the playback clock and position; hosts apply the pose
/// for each position it reports and can veto starting, follow an external clock, or continue at the end.
/// </summary>
public partial class AnimationTransportBar : UserControl
{
    public static readonly DependencyProperty ToolsProperty =
        DependencyProperty.Register(nameof(Tools), typeof(object), typeof(AnimationTransportBar));

    sealed record SpeedChoiceRow(double Rate)
    {
        public string Label => AnimationTimeline.FormatSpeed(Rate);
        public override string ToString() => Label;
    }

    // A display at 120 Hz or more poses every other frame; at 60 Hz, every frame.
    const double MinimumDisplayInterval = 12;

    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch clock = new();
    bool followingDisplay, caughtUp = true;
    TimeSpan? lastDisplayFrame;
    AnimationTimeline timeline = AnimationTimeline.FromFrameRate(0);
    bool updating, settingClips, syncingToggles;
    int direction, resumeAfterScrub;
    string? status;

    public AnimationTransportBar()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Advance();
        SpeedChoice.ItemsSource = AnimationTimeline.PlaybackSpeeds.Select(rate => new SpeedChoiceRow(rate)).ToArray();
        SpeedChoice.SelectedIndex = AnimationTimeline.PlaybackSpeeds.ToList().IndexOf(1);
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled)
                Pause();
        };
        UpdatePlayState();
        UpdateReadOut();
    }

    /// <summary>Format-specific controls shown at the right of the clip row.</summary>
    public object? Tools
    {
        get => GetValue(ToolsProperty);
        set => SetValue(ToolsProperty, value);
    }

    public AnimationTimeline Timeline => timeline;
    public double Position => timeline.Clamp(Scrubber.Value);
    public bool IsPlaying => timer.IsEnabled || followingDisplay;

    /// <summary>
    /// Advances playback with the display's frames (at most one every 12 ms, and once the interface has caught up with the
    /// last) instead of a 33 ms timer, which the system timer's resolution makes uneven: smoother motion for the 3D
    /// previews, whose poses take a few milliseconds.
    /// </summary>
    public bool FollowsDisplay { get; set; }
    public int Direction => IsPlaying ? direction : 0;
    public double Speed { get; private set; } = 1;
    public object? SelectedClip => Clips.SelectedItem;
    public string ClipLabel => ClipName.Text;
    public IList? ClipItems => Clips.ItemsSource as IList;

    public bool Repeat
    {
        get => RepeatButton.IsChecked == true;
        set
        {
            syncingToggles = true;
            RepeatButton.IsChecked = value;
            syncingToggles = false;
        }
    }

    /// <summary>Every change of position: playback, scrubbing, stepping and seeking.</summary>
    public event Action<double>? PositionChanged;

    /// <summary>Playback started (true) or stopped (false).</summary>
    public event Action<bool>? PlayingChanged;

    /// <summary>The position jumped instead of advancing with the clock, so an external clock must follow.</summary>
    public event Action? Seeked;

    public event Action<bool>? RepeatChanged;
    public event Action<double>? SpeedChanged;
    public event Action<object>? ClipChanged;

    /// <summary>Asked before playback starts; false keeps the transport paused.</summary>
    public Func<bool>? CanPlay { get; set; }

    /// <summary>Lets a host replace the clock-advanced position, for example with a soundtrack's position.</summary>
    public Func<double, double>? SyncPosition { get; set; }

    /// <summary>Called when forward playback reaches the end; true when the host continued with new content.</summary>
    public Func<bool>? Ended { get; set; }

    /// <summary>Shows a clip and its timeline. Playback keeps running when it was; nothing is reported.</summary>
    public void SetTimeline(string name, AnimationTimeline value, double position = 0)
    {
        timeline = value;
        ClipName.Text = name;
        updating = true;
        Scrubber.Maximum = Math.Max(timeline.Duration, 1e-6);
        Scrubber.SmallChange = timeline.FrameInterval;
        Scrubber.LargeChange = Math.Max(timeline.FrameInterval, timeline.Duration / 10);
        Scrubber.Value = timeline.Clamp(position);
        updating = false;
        clock.Restart();
        status = null;
        UpdateReadOut();
    }

    /// <summary>Lists the clips a viewer can switch between; the list shows when there is more than one.</summary>
    public void SetClips(IList? clips, object? selected)
    {
        settingClips = true;
        Clips.ItemsSource = clips;
        Clips.SelectedItem = selected;
        settingClips = false;
        bool choose = clips is { Count: > 1 };
        Clips.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
        ClipName.Visibility = choose ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Selects a listed clip without raising <see cref="ClipChanged"/>.</summary>
    public void ShowClip(object? clip)
    {
        settingClips = true;
        Clips.SelectedItem = clip;
        settingClips = false;
    }

    public void SetSpeed(double rate)
    {
        var rows = (SpeedChoiceRow[])SpeedChoice.ItemsSource;
        SpeedChoice.SelectedItem = rows.MinBy(row => Math.Abs(row.Rate - rate));
    }

    /// <summary>Text shown in place of the time read-out until the position next changes, such as an error.</summary>
    public void SetStatus(string? text)
    {
        status = text;
        UpdateReadOut();
    }

    /// <summary>Moves to a time, reporting it, and keeps playing from there when playing.</summary>
    public void Seek(double time)
    {
        SetPosition(time);
        clock.Restart();
        Report();
        Seeked?.Invoke();
    }

    /// <summary>Moves to a time without reporting it, for hosts that rebuild the pose themselves.</summary>
    public void SetPosition(double time)
    {
        updating = true;
        Scrubber.Value = timeline.Clamp(time);
        updating = false;
        status = null;
        UpdateReadOut();
    }

    public void Play(int playDirection = 1)
    {
        if (!IsEnabled || timeline.Duration <= 0 || CanPlay?.Invoke() == false)
            return;
        playDirection = playDirection < 0 ? -1 : 1;
        bool wasPlaying = IsPlaying;
        if (playDirection > 0 && Position >= timeline.Duration)
            SetPosition(0);
        else if (playDirection < 0 && Position <= 0)
            SetPosition(timeline.Duration);
        direction = playDirection;
        clock.Restart();
        if (FollowsDisplay)
            FollowDisplay(true);
        else
            timer.Start();
        UpdatePlayState();
        if (!wasPlaying)
            PlayingChanged?.Invoke(true);
        Report();
        if (IsPlaying)
            Seeked?.Invoke();
    }

    public void Pause()
    {
        if (!IsPlaying)
            return;
        timer.Stop();
        FollowDisplay(false);
        clock.Stop();
        UpdatePlayState();
        PlayingChanged?.Invoke(false);
    }

    public void TogglePlay()
    {
        if (IsPlaying)
            Pause();
        else
            Play(1);
    }

    /// <summary>Stops playback and returns to the first frame.</summary>
    public void Stop()
    {
        Pause();
        Seek(0);
    }

    public void StepFrames(int frames)
    {
        Pause();
        Seek(timeline.Step(Position, frames));
    }

    public void GoToStart() => Seek(0);
    public void GoToEnd() => Seek(timeline.Duration);

    /// <summary>The viewer shortcuts: Space plays or pauses, Left and Right step a frame, Home and End jump to the ends.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (Visibility != Visibility.Visible || !IsEnabled || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is DependencyObject source && (IsInside<TextBoxBase>(source) || IsInside<ComboBox>(source)))
            return false;
        switch (e.Key)
        {
            case Key.Space when !e.IsRepeat:
                TogglePlay();
                break;
            case Key.Left:
                StepFrames(-1);
                break;
            case Key.Right:
                StepFrames(1);
                break;
            case Key.Home when !e.IsRepeat:
                Pause();
                GoToStart();
                break;
            case Key.End when !e.IsRepeat:
                Pause();
                GoToEnd();
                break;
            case Key.Space or Key.Home or Key.End:
                break;
            default:
                return false;
        }
        e.Handled = true;
        return true;
    }

    static bool IsInside<T>(DependencyObject element) where T : DependencyObject
    {
        for (DependencyObject? current = element; current != null;
             current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is T)
                return true;
        return false;
    }

    void Advance()
    {
        var elapsed = clock.Elapsed.TotalSeconds;
        clock.Restart();
        var step = timeline.Advance(Position, elapsed, direction, Speed, repeat: false);
        double next = step.Time;
        if (!step.Finished && SyncPosition != null && direction > 0)
            next = Math.Min(timeline.Clamp(SyncPosition(next)), timeline.Duration);
        bool atEnd = step.Finished || direction > 0 && next >= timeline.Duration;
        SetPosition(next);
        Report();
        if (!atEnd || !IsPlaying)
            return;
        if (direction > 0 && Ended?.Invoke() == true)
            return;
        if (Repeat && timeline.Duration > 0)
        {
            SetPosition(direction > 0 ? 0 : timeline.Duration);
            clock.Restart();
            Report();
            Seeked?.Invoke();
        }
        else
            Pause();
    }

    void FollowDisplay(bool follow)
    {
        if (follow == followingDisplay)
            return;
        followingDisplay = follow;
        lastDisplayFrame = null;
        caughtUp = true;
        if (follow)
            CompositionTarget.Rendering += DisplayFrame;
        else
            CompositionTarget.Rendering -= DisplayFrame;
    }

    void DisplayFrame(object? sender, EventArgs e)
    {
        // Rendering can be raised more than once for a frame, and a fast display shows more frames than playback needs.
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (!caughtUp || lastDisplayFrame is { } last && (time - last).TotalMilliseconds < MinimumDisplayInterval)
            return;
        lastDisplayFrame = time;
        Advance();
        // Drawing a pose outranks input, and handing a ped's posed meshes to WPF's renderer takes most of a frame: the next
        // pose waits until the input and other work that arrived meanwhile has been handled, so that the mouse keeps
        // turning the camera while a heavy model plays.
        caughtUp = false;
        Dispatcher.InvokeAsync(() => caughtUp = true, DispatcherPriority.Background);
    }

    void Report() => PositionChanged?.Invoke(Position);

    void UpdatePlayState()
    {
        bool playing = IsPlaying;
        PlayPause.Content = playing ? "" : "";
        string label = InterfaceLocalization.Text(playing ? "Ui.Animation.Pause" : "Ui.Animation.Play");
        System.Windows.Automation.AutomationProperties.SetName(PlayPause, label);
        PlayPause.ToolTip = $"{label} (Space)";
        syncingToggles = true;
        Reverse.IsChecked = playing && direction < 0;
        syncingToggles = false;
    }

    void UpdateReadOut()
    {
        if (status != null)
        {
            TimeText.Text = status;
            FrameText.Text = "";
            return;
        }
        double position = Position;
        TimeText.Text = $"{AnimationTimeline.FormatTime(position)} / {AnimationTimeline.FormatTime(timeline.Duration)}";
        FrameText.Text = string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.Animation.Frame"),
            (timeline.FrameAt(position) + 1).ToString("N0", CultureInfo.CurrentCulture), timeline.FrameCount.ToString("N0", CultureInfo.CurrentCulture));
    }

    void FirstFrame_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        GoToStart();
    }

    void LastFrame_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        GoToEnd();
    }

    void PreviousFrame_Click(object sender, RoutedEventArgs e) => StepFrames(-1);
    void NextFrame_Click(object sender, RoutedEventArgs e) => StepFrames(1);
    void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();
    void Stop_Click(object sender, RoutedEventArgs e) => Stop();

    // Toggled by a click or by UI Automation, which changes the state without a click.
    void Reverse_Toggled(object sender, RoutedEventArgs e)
    {
        if (syncingToggles)
            return;
        if (IsPlaying && direction < 0)
            Pause();
        else
            Play(-1);
        UpdatePlayState();
    }

    void Repeat_Toggled(object sender, RoutedEventArgs e)
    {
        if (!syncingToggles)
            RepeatChanged?.Invoke(Repeat);
    }

    void Speed_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedChoice.SelectedItem is not SpeedChoiceRow row)
            return;
        if (IsPlaying)
            Advance();
        Speed = row.Rate;
        SpeedChanged?.Invoke(Speed);
    }

    void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!settingClips && Clips.SelectedItem is { } clip)
            ClipChanged?.Invoke(clip);
    }

    void Scrubber_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating)
            return;
        status = null;
        UpdateReadOut();
        clock.Restart();
        Report();
        Seeked?.Invoke();
    }

    void Scrubber_DragStarted(object sender, DragStartedEventArgs e)
    {
        resumeAfterScrub = IsPlaying ? direction : 0;
        Pause();
    }

    void Scrubber_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        int resume = resumeAfterScrub;
        resumeAfterScrub = 0;
        if (resume != 0)
            Play(resume);
    }
}
