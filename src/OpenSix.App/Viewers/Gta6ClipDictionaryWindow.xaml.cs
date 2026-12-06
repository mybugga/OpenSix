using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenSix.App.Services;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Viewers;

/// <summary>A model the clip dictionary window plays its clips on, with a note on why it was chosen and its bone names.</summary>
internal sealed record Gta6PreviewModel(AnimationModel Model, string? Note = null, Gta6BoneNames? BoneNames = null);

/// <summary>
/// A GTA VI clip dictionary in one window: its clips, the selected one playing live on a model (chosen automatically, or
/// the default man or woman, or any model), the shared transport, and the tracks of the animations the clip plays with
/// the selected track graphed over it.
/// </summary>
public partial class Gta6ClipDictionaryWindow : Window
{
    const double PlotWidth = 680;
    const double PlotHeight = 80;
    static readonly Brush[] ComponentColors = [Brushes.DodgerBlue, Brushes.DarkOrange, Brushes.MediumSeaGreen, Brushes.MediumPurple];
    static readonly string[] ComponentLabels = ["X", "Y", "Z", "W"];

    /// <summary>The models the Model list offers, in its order.</summary>
    internal enum PreviewModelChoice { Automatic, DefaultMan, DefaultWoman, Choose }

    readonly ClipRow[] entries;
    readonly Gta6BoneNames boneNames = new();
    Gta6ClipMotion? motion;
    Line? playhead;
    Func<PreviewModelChoice, Gta6Clip?, CancellationToken, Task<Gta6PreviewModel?>>? loadModel;
    Action<AnimationModel, Gta6Clip?>? openInViewer;
    Func<Gta6Clip, string?>? automaticModel;
    CancellationTokenSource? loading;
    int shownChoice;
    // The automatic model's key for the clip it was found for (a cutscene actor's model), or null.
    string? shownAutomaticModel;
    bool revertingChoice;

    public Gta6ClipDictionaryWindow(string fileName, Gta6ClipDictionary dictionary)
    {
        bool cutscene = Gta6Cutscene.IsCutscene(dictionary);
        entries = dictionary.Clips.OrderBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase)
            .Select(clip => new ClipRow(clip) { Actor = cutscene ? Gta6Cutscene.Actor(clip).Description : null }).ToArray();
        InitializeComponent();
        Title = $"{fileName} - Clip dictionary";
        ClipNameMenu.Attach(Clips, fileName, row => ((ClipRow)row).Name);
        // A cutscene's clips are its actors and camera cuts.
        if (cutscene && Clips.View is GridView view)
            view.Columns.Insert(1, new GridViewColumn { Header = "Actor", Width = 110, DisplayMemberBinding = new Binding(nameof(ClipRow.Actor)) });
        // Clips loop, so the one selected keeps playing.
        Transport.Repeat = true;
        Transport.FollowsDisplay = true;
        Transport.PositionChanged += time =>
        {
            Preview.ShowTime(time);
            DisplayTime(time);
        };
        Preview.PoseFailed += message =>
        {
            Transport.Pause();
            PreviewStatus.Content = message;
        };
        PreviewKeyDown += Window_PreviewKeyDown;
        Details.Expanded += (_, _) => DisplayTime(Transport.Position);
        UpdateFilter();
        if (Clips.SelectedItem == null)
            ShowClip(null);
    }

    /// <summary>
    /// Names the tracks' bones from these names too: a model's skeleton (the vehicle beside a <c>va_</c> dictionary, the
    /// creature or ped on display) or the table gathered from the game's skeletons.
    /// </summary>
    internal void AddBoneNames(Gta6BoneNames names)
    {
        int before = boneNames.Count;
        boneNames.Add(names);
        if (boneNames.Count == before || Tracks.ItemsSource is not TrackRow[] rows)
            return;
        int selected = Tracks.SelectedIndex;
        Tracks.SelectionChanged -= Tracks_SelectionChanged;
        Tracks.ItemsSource = rows.Select(row => row with { Name = boneNames.Find(row.Entry.Track.BoneId) }).ToArray();
        Tracks.SelectedIndex = selected;
        Tracks.SelectionChanged += Tracks_SelectionChanged;
        if (Tracks.SelectedItem is TrackRow row)
            CurveTitle.Text = row.Label;
    }

    /// <summary>
    /// Plays the selected clip live on a model: <paramref name="load"/> finds the model for a choice and the selected clip
    /// in the background (null when the user cancels choosing one), and <paramref name="open"/> opens it in the model
    /// viewer. When the automatic model depends on the clip (a cutscene take's actors: men, women, vehicles),
    /// <paramref name="modelForClip"/> names the model a clip needs, or null for any; selecting a clip that needs another
    /// one finds it again.
    /// </summary>
    internal void ConfigureModelPreview(AppSettings settings, Func<PreviewModelChoice, Gta6Clip?, CancellationToken, Task<Gta6PreviewModel?>> load,
        Action<AnimationModel, Gta6Clip?> open, Func<Gta6Clip, string?>? modelForClip = null)
    {
        loadModel = load;
        openInViewer = open;
        automaticModel = modelForClip;
        Preview.ApplySettings(settings);
        Preview.Visibility = Visibility.Visible;
        NoPreview.Visibility = Visibility.Collapsed;
        PreviewModel.Visibility = PreviewModelLabel.Visibility = OpenInViewer.Visibility = Visibility.Visible;
        if (IsLoaded)
            LoadPreviewModel();
        else
            Loaded += (_, _) => LoadPreviewModel();
    }

    async void LoadPreviewModel()
    {
        if (loadModel == null)
            return;
        loading?.Cancel();
        var cancel = new CancellationTokenSource();
        loading = cancel;
        var choice = (PreviewModelChoice)Math.Max(0, PreviewModel.SelectedIndex);
        var clip = (Clips.SelectedItem as ClipRow)?.Clip;
        string? automatic = choice == PreviewModelChoice.Automatic && clip != null ? automaticModel?.Invoke(clip) : null;
        Preview.ShowLoading(choice switch
        {
            PreviewModelChoice.DefaultMan => "Dressing Jason…",
            PreviewModelChoice.DefaultWoman => "Dressing Lucia…",
            PreviewModelChoice.Choose => "Loading the model…",
            _ when automaticModel != null => $"Finding a model for {clip?.Name}…",
            _ => "Finding a model for these clips…",
        });
        PreviewStatus.Content = "";
        Gta6PreviewModel? result;
        try
        {
            result = await loadModel(choice, clip, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
            NotSupportedException or OverflowException or ArgumentException)
        {
            if (!ReferenceEquals(loading, cancel))
                return;
            Preview.HideLoading();
            Preview.SetNote($"The model can't be shown. {error.Message}");
            RevertChoice();
            return;
        }
        if (!ReferenceEquals(loading, cancel) || !IsLoaded)
            return;
        Preview.HideLoading();
        if (result == null)
        {
            // Choosing a model was cancelled: the model on display stays.
            RevertChoice();
            return;
        }
        shownChoice = PreviewModel.SelectedIndex;
        shownAutomaticModel = automatic;
        if (result.BoneNames != null)
            AddBoneNames(result.BoneNames);
        Preview.ShowModel(result.Model);
        Preview.SetNote(result.Note);
        OpenInViewer.IsEnabled = true;
        BindClip(play: true);
    }

    void RevertChoice()
    {
        if (PreviewModel.SelectedIndex == shownChoice)
            return;
        revertingChoice = true;
        PreviewModel.SelectedIndex = shownChoice;
        revertingChoice = false;
    }

    void PreviewModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !revertingChoice && loadModel != null)
            LoadPreviewModel();
    }

    /// <summary>Poses the model with the selected clip, playing it from the start when asked.</summary>
    void BindClip(bool play)
    {
        var clip = (Clips.SelectedItem as ClipRow)?.Clip;
        var clipMotion = motion;
        if (Preview.Model is not { } model)
            return;
        if (clip == null || clipMotion == null)
        {
            Preview.SetMotion(null);
            Preview.SetFit(clip == null ? null : "This clip can't be decoded.");
            return;
        }
        if (automaticModel != null && Gta6Cutscene.Actor(clip).Kind == Gta6ActorKind.Camera)
        {
            // A cutscene's camera cut drives the camera's root track, which would carry the model off.
            Preview.SetMotion(null);
            Preview.SetFit($"{clip.Name} is a camera cut");
            PreviewStatus.Content = $"{clip.Name} moves the cutscene's camera, not a model. Its tracks are under Tracks and curves.";
            return;
        }
        var tracks = Gta6ClipMatch.Bind(clipMotion, model.Skeleton);
        var fit = Gta6ClipMatch.Fit(clip, model.Skeleton);
        float duration = clip.Duration;
        Preview.SetMotion(tracks.Count == 0 ? null
            : (elapsed, pose) => Gta6ClipMatch.Sample(clipMotion, tracks, Math.Clamp(elapsed, 0, duration), pose), duration);
        string summary = tracks.Count == 0
            ? $"{clip.Name} drives none of this model's bones"
            : $"{fit.MatchedBones:N0} of {fit.AnimatedBones:N0} animated bones matched";
        Preview.SetFit(summary);
        PreviewStatus.Content = tracks.Count == 0 ? $"{clip.Name} drives none of {model.Name}'s bones. Choose another model."
            : $"Playing {clip.Name} on {model.Name}: {summary}.";
        if (play && tracks.Count > 0)
            Transport.Play(1);
    }

    void OpenInViewer_Click(object sender, RoutedEventArgs e)
    {
        if (openInViewer == null || Preview.Model is not { } model)
            return;
        Transport.Pause();
        openInViewer(model, (Clips.SelectedItem as ClipRow)?.Clip);
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.OriginalSource is not DependencyObject source)
            return;
        // Space plays and pauses anywhere but in text; in the render, the arrows, Home and End move through the clip too.
        if (e.Key == Key.Space || source is Visual visual && Preview.IsAncestorOf(visual))
            Transport.HandleKey(e);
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
        var selected = Clips.SelectedItem as ClipRow;
        Clips.ItemsSource = shown;
        Clips.SelectedItem = selected != null && shown.Contains(selected) ? selected : shown.FirstOrDefault();
        Counts.Content = $"{shown.Length:N0} of {entries.Length:N0} clips";
    }

    void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowClip((Clips.SelectedItem as ClipRow)?.Clip);
    }

    /// <summary>Decodes the selected clip, lists its tracks and plays it live on the model.</summary>
    void ShowClip(Gta6Clip? clip)
    {
        motion = null;
        string? error = null;
        if (clip != null)
        {
            try
            {
                motion = clip.DecodeMotion();
            }
            catch (InvalidDataException exception)
            {
                error = exception.Message;
            }
        }
        Parts.ItemsSource = clip?.Parts.Select(part => new PartRow(part)).ToArray();
        Tracks.SelectionChanged -= Tracks_SelectionChanged;
        Tracks.ItemsSource = motion?.Tracks.Select(track => new TrackRow(track, clip!.Parts[track.Part], boneNames.Find(track.Track.BoneId))).ToArray();
        Tracks.SelectedIndex = Tracks.Items.Count == 0 ? -1 : 0;
        Tracks.SelectionChanged += Tracks_SelectionChanged;

        Transport.SetTimeline(clip?.Name ?? "", AnimationTimeline.FromKeyFrames(clip?.Duration ?? 0, Math.Max(1, clip?.FrameCount ?? 1)));
        Transport.IsEnabled = motion != null && clip is { Duration: > 0, FrameCount: > 1 };
        if (error != null)
            Transport.SetStatus(error);
        Preview.ShowTime(0);
        UpdateCurve(error);
        // A cutscene actor that needs another model than the one shown (a woman after a man, a vehicle) finds it first.
        if (clip != null && IsLoaded && loadModel != null && PreviewModel.SelectedIndex == (int)PreviewModelChoice.Automatic &&
            automaticModel?.Invoke(clip) is { } wanted && wanted != shownAutomaticModel)
            LoadPreviewModel();
        else
            BindClip(play: true);
        if (Preview.Model == null && Transport.IsEnabled)
            Transport.Play(1);
    }

    void Tracks_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCurve();

    /// <summary>Graphs the selected track over the clip, with the playhead at the transport's position.</summary>
    void UpdateCurve(string? error = null)
    {
        playhead = null;
        SamplePlot.Children.Clear();
        var clip = (Clips.SelectedItem as ClipRow)?.Clip;
        int track = Tracks.SelectedIndex;
        bool ready = motion != null && clip != null && track >= 0;
        CurveTitle.Text = (Tracks.SelectedItem as TrackRow)?.Label ?? "";
        SampleValues.Text = error ?? "Select a clip track to graph its samples.";
        SampleGraph.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready)
            return;
        try
        {
            DrawSamples(clip!, track);
            DisplayTime(Transport.Position);
        }
        catch (InvalidDataException exception)
        {
            SamplePlot.Children.Clear();
            SampleGraph.Visibility = Visibility.Collapsed;
            playhead = null;
            SampleValues.Text = exception.Message;
        }
    }

    void DrawSamples(Gta6Clip clip, int track)
    {
        // Bound plot work by the visible width. The playhead always reads the exact time.
        int count = Math.Min(clip.FrameCount, (int)PlotWidth);
        int components = motion!.Tracks[track].Track.ComponentCount;
        var samples = new Vector4[count];
        double min = 0, max = 0;
        for (int i = 0; i < count; i++)
        {
            samples[i] = motion.Sample(track, count == 1 ? 0 : i * clip.Duration / (count - 1));
            for (int axis = 0; axis < components; axis++)
            {
                min = Math.Min(min, samples[i][axis]);
                max = Math.Max(max, samples[i][axis]);
            }
        }

        for (int axis = 0; axis < components; axis++)
        {
            var points = new PointCollection(count + 1);
            for (int i = 0; i < count; i++)
            {
                double x = count == 1 ? 0 : i * PlotWidth / (count - 1);
                double y = max == min ? PlotHeight / 2 : 3 + (max - samples[i][axis]) / (max - min) * (PlotHeight - 6);
                points.Add(new Point(x, y));
            }
            if (count == 1)
                points.Add(new Point(PlotWidth, points[0].Y));
            SamplePlot.Children.Add(new Polyline { Points = points, Stroke = ComponentColors[axis], StrokeThickness = 1.5 });
        }

        playhead = new Line { Y2 = PlotHeight, Stroke = Foreground, StrokeThickness = 1, StrokeDashArray = [3, 2] };
        SamplePlot.Children.Add(playhead);
    }

    void DisplayTime(double time)
    {
        if (motion == null || (Clips.SelectedItem as ClipRow)?.Clip is not { } clip || Tracks.SelectedIndex is not (>= 0 and var track) ||
            !Details.IsExpanded)
            return;
        if (playhead != null)
            playhead.X1 = playhead.X2 = clip.Duration > 0 ? Math.Clamp(time / clip.Duration, 0, 1) * PlotWidth : 0;
        Vector4 value;
        try
        {
            value = motion.Sample(track, (float)time);
        }
        catch (InvalidDataException exception)
        {
            SampleValues.Text = exception.Message;
            return;
        }
        int components = motion.Tracks[track].Track.ComponentCount;
        SampleValues.Inlines.Clear();
        for (int axis = 0; axis < components; axis++)
        {
            string label = components == 1 ? "Value" : ComponentLabels[axis];
            SampleValues.Inlines.Add(new Run($"{label} {value[axis].ToString("G6", CultureInfo.CurrentCulture)}    ")
            {
                Foreground = ComponentColors[axis],
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        loading?.Cancel();
        Transport.Pause();
        base.OnClosed(e);
    }

    sealed record ClipRow(Gta6Clip Clip)
    {
        /// <summary>What a cutscene take's clip animates; null outside cutscenes.</summary>
        public string? Actor { get; init; }
        public string Name => Clip.Name;
        public string Hash => $"0x{Clip.Key:X16}";
    }

    sealed record PartRow(Gta6ClipPart Part)
    {
        public string Name => Part.Animation?.Name ?? $"0x{Part.AnimationKey:X8} (not in this dictionary)";
    }

    /// <param name="Name">The bone's name from a skeleton, when one has it.</param>
    sealed record TrackRow(Gta6ClipTrack Entry, Gta6ClipPart Part, string? Name)
    {
        public string BoneName => Name ?? Entry.Track.BoneName ?? "";
        // A 16-bit id is a GTA V bone tag, as clips kept from its era use.
        public string BoneId => Entry.Track.BoneId is > 0 and <= ushort.MaxValue ? $"0x{Entry.Track.BoneId:X4} (tag)" : $"0x{Entry.Track.BoneId:X8}";
        public string Type => Entry.Track.TypeName;
        public string ValueType => Entry.Track.FormatName;
        public string Animation => Part.Animation?.Name ?? "";
        public float FramesPerSecond => Part.Animation?.FramesPerSecond ?? 0;
        public string Label => BoneName.Length > 0 ? $"{BoneName} {Type}" : $"{BoneId} {Type}";
    }
}
