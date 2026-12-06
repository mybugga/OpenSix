using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class WadAnimationWindow : Window
{
    const double PlotWidth = 680;
    const double PlotHeight = 80;
    static readonly Brush[] ComponentColors = [Brushes.DodgerBlue, Brushes.DarkOrange, Brushes.MediumSeaGreen, Brushes.MediumPurple];
    static readonly string[] ComponentLabels = ["X", "Y", "Z", "W"];

    readonly WadFile dictionary;
    readonly Func<WadTrack, uint, string?>? resolveTrackValue;
    readonly AnimationRow[] entries;
    WadTrackSampler? sampler;
    WadUIntTrackSampler? uintSampler;
    Line? playhead;

    public WadAnimationWindow(string fileName, WadFile dictionary, Func<WadTrack, uint, string?>? resolveTrackValue = null)
    {
        this.dictionary = dictionary;
        this.resolveTrackValue = resolveTrackValue;
        entries = dictionary.Animations.Select(animation => new AnimationRow(animation)).ToArray();
        InitializeComponent();
        Title = $"{fileName} - Animation dictionary";
        Transport.PositionChanged += position => DisplayFrame(Transport.Timeline.FrameAt(position));
        UpdateFilter();
        if (Animations.SelectedItem == null)
            UpdatePreview();
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized)
            UpdateFilter();
    }

    void UpdateFilter()
    {
        string filter = Filter.Text.Trim();
        var shown = entries.Where(entry => entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            entry.Hash.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        var selected = Animations.SelectedItem as AnimationRow;
        Animations.ItemsSource = shown;
        Animations.SelectedItem = selected != null && shown.Contains(selected) ? selected : shown.FirstOrDefault();
        Counts.Content = $"{shown.Length:N0} of {entries.Length:N0} animations";
    }

    void Animations_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var animation = (Animations.SelectedItem as AnimationRow)?.Animation;
        UpdateClipExport();
        Tracks.ItemsSource = animation?.Tracks;
        Sequences.ItemsSource = animation?.Sequences;
        UpdateActorSelection(animation);
        Tracks.SelectedIndex = Tracks.Items.Count == 0 ? -1 : 0;
        if (Tracks.SelectedItem == null)
            UpdatePreview();
    }

    void Tracks_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    void UpdatePreview()
    {
        Transport.Pause();
        sampler = null;
        uintSampler = null;
        playhead = null;
        SamplePlot.Children.Clear();
        var animation = (Animations.SelectedItem as AnimationRow)?.Animation;
        var track = Tracks.SelectedItem as WadTrack;
        string message = "Select an animation track to preview its samples.";
        if (animation != null && track != null)
        {
            try
            {
                sampler = dictionary.CreateSampler(animation, track);
                if (sampler == null)
                    uintSampler = dictionary.CreateUIntSampler(animation, track);
                message = "Preview unavailable for this channel layout.";
            }
            catch (InvalidDataException error)
            {
                message = error.Message;
            }
        }
        int frameCount = SampleFrameCount;
        // The graph's samples span the clip from its first to its last frame.
        Transport.SetTimeline(track?.UsageName ?? animation?.Name ?? "",
            AnimationTimeline.FromKeyFrames(animation?.Duration ?? 0, Math.Max(1, frameCount)));
        Transport.IsEnabled = frameCount > 1 && animation is { Duration: > 0 };
        SampleValues.Text = message;
        SampleGraph.Visibility = sampler == null ? Visibility.Collapsed : Visibility.Visible;
        if (sampler != null)
            DrawSamples(sampler);
        if (frameCount > 0)
            DisplayFrame(0);
    }

    void DrawSamples(WadTrackSampler source)
    {
        // Bound plot work by the visible width. The playhead always reads the exact selected frame.
        int count = Math.Min(source.FrameCount, (int)PlotWidth);
        var samples = new Vector4[count];
        double min = 0, max = 0;
        for (int i = 0; i < count; i++)
        {
            int frame = count == 1 ? 0 : i * (source.FrameCount - 1) / (count - 1);
            samples[i] = source.ReadFrame(frame);
            for (int axis = 0; axis < source.ComponentCount; axis++)
                if (float.IsFinite(samples[i][axis]))
                {
                    min = Math.Min(min, samples[i][axis]);
                    max = Math.Max(max, samples[i][axis]);
                }
        }

        for (int axis = 0; axis < source.ComponentCount; axis++)
        {
            var points = new PointCollection(count + 1);
            for (int i = 0; i < count; i++)
            {
                double value = samples[i][axis];
                if (!double.IsFinite(value))
                    continue;
                double x = count == 1 ? 0 : i * PlotWidth / (count - 1);
                double y = max == min ? PlotHeight / 2 : 3 + (max - value) / (max - min) * (PlotHeight - 6);
                points.Add(new Point(x, y));
            }
            if (count == 1 && points.Count == 1)
                points.Add(new Point(PlotWidth, points[0].Y));
            SamplePlot.Children.Add(new Polyline { Points = points, Stroke = ComponentColors[axis], StrokeThickness = 1.5 });
        }

        playhead = new Line { Y2 = PlotHeight, Stroke = Foreground, StrokeThickness = 1, StrokeDashArray = [3, 2] };
        SamplePlot.Children.Add(playhead);
    }

    int SampleFrameCount => sampler?.FrameCount ?? uintSampler?.FrameCount ?? 0;

    void DisplayFrame(int frame)
    {
        int frameCount = SampleFrameCount;
        if (frameCount == 0)
            return;
        if (playhead != null)
            playhead.X1 = playhead.X2 = frame * PlotWidth / Math.Max(1, frameCount - 1);
        if (uintSampler is { } integer && Tracks.SelectedItem is WadTrack track)
        {
            uint sample = integer.ReadFrame(frame);
            if (track.HasEventHashes)
            {
                string hash = $"0x{sample:X8}";
                string? name = resolveTrackValue?.Invoke(track, sample);
                SampleValues.Text = name == null ? hash : $"{name} ({hash})";
            }
            else
                SampleValues.Text = sample.ToString(CultureInfo.CurrentCulture);
            return;
        }
        if (sampler == null)
            return;
        var value = sampler.ReadFrame(frame);
        SampleValues.Inlines.Clear();
        for (int axis = 0; axis < sampler.ComponentCount; axis++)
        {
            string label = sampler.ComponentCount == 1 ? "Value" : ComponentLabels[axis];
            SampleValues.Inlines.Add(new Run($"{label} {value[axis].ToString("G6", CultureInfo.CurrentCulture)}    ")
            {
                Foreground = ComponentColors[axis],
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Transport.Pause();
        base.OnClosed(e);
    }

    sealed record AnimationRow(WadAnimation Animation)
    {
        public string Name => Animation.Name;
        public string Hash => $"0x{Animation.Hash:X8}";
    }
}
