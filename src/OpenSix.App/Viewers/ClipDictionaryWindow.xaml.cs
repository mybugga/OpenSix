using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gtav;

namespace OpenSix.App.Viewers;

public partial class ClipDictionaryWindow : Window
{
    sealed record ClipRow(YcdClip Clip)
    {
        public string Name => Clip.Name;
        public string Hash => HashText(Clip.Hash);
        public string Duration => Seconds(Clip.Duration);
        public string Type => Clip.Type switch { 1 => "Animation", 2 => "Animation list", _ => $"Type {Clip.Type}" };
    }

    sealed record AnimationRow(YcdAnimation Animation)
    {
        public string Hash => HashText(Animation.Hash);
        public string Duration => Seconds(Animation.Duration);
        public int Frames => Animation.FrameCount;
        public int Tracks => Animation.Tracks.Count;
        public int Sequences => Animation.SequenceCount;
    }

    sealed record PartRow(YcdClipPart Part)
    {
        public string Hash => HashText(Part.Animation.Hash);
        public string Start => Seconds(Part.StartTime);
        public string End => Seconds(Part.EndTime);
        public string Rate => $"{Part.Rate:G4}×";
        public int Frames => Part.Animation.FrameCount;
        public int Tracks => Part.Animation.Tracks.Count;
        public float Duration => Part.Rate > 0 ? (Part.EndTime - Part.StartTime) / Part.Rate : 0;
    }

    ICollectionView? clipView;
    ICollectionView? animationView;
    Func<YcdClipPart, string, float, string?>? previewModel;

    public ClipDictionaryWindow(string name, YcdFile dictionary)
    {
        InitializeComponent();
        Title = $"{name} - Clip dictionary";
        ClipNameMenu.Attach(Clips, name, row => ((ClipRow)row).Name);
        clipView = CollectionViewSource.GetDefaultView(dictionary.Clips.OrderBy(clip => clip.Name, StringComparer.OrdinalIgnoreCase)
            .Select(clip => new ClipRow(clip)).ToArray());
        animationView = CollectionViewSource.GetDefaultView(dictionary.Animations.OrderBy(animation => animation.Hash)
            .Select(animation => new AnimationRow(animation)).ToArray());
        clipView.Filter = item => item is ClipRow row && (Matches(row.Name) || Matches(row.Hash));
        animationView.Filter = item => item is AnimationRow row && Matches(row.Hash);
        Clips.ItemsSource = clipView;
        Animations.ItemsSource = animationView;
        Clips.SelectedIndex = 0;
        UpdateCounts();
    }

    bool Matches(string value) => value.Contains(Filter.Text.Trim(), StringComparison.OrdinalIgnoreCase);

    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (clipView == null || animationView == null)
            return;
        clipView.Refresh();
        animationView.Refresh();
        if (Clips.SelectedIndex < 0 && Clips.Items.Count > 0)
            Clips.SelectedIndex = 0;
        UpdateCounts();
    }

    internal void ConfigureModelPreview(Func<YcdClipPart, string, float, string?> preview)
    {
        previewModel = preview;
        UpdatePreview();
    }

    /// <summary>Plays the selected segment in the animation player that opened this list.</summary>
    internal void ConfigurePlayback(Func<YcdClipPart, string?> play)
    {
        previewModel = (part, _, _) => play(part);
        PreviewModel.Content = InterfaceLocalization.Text("Ui.Animation.PlayInViewer");
        Clips.MouseDoubleClick += (_, e) => PlayOnDoubleClick(Clips, e);
        Parts.MouseDoubleClick += (_, e) => PlayOnDoubleClick(Parts, e);
        UpdatePreview();
    }

    void PlayOnDoubleClick(ListView list, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListViewItem)
            PreviewModel_Click(list, e);
    }

    void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Parts.ItemsSource = (Clips.SelectedItem as ClipRow)?.Clip.Parts.Select(part => new PartRow(part));
        Parts.SelectedIndex = Parts.Items.Count > 0 ? 0 : -1;
        UpdatePreview();
    }

    void Parts_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    void UpdatePreview()
    {
        PreviewModel.IsEnabled = previewModel != null && Parts.SelectedItem is PartRow { Duration: > 0 and < float.PositiveInfinity };
        PreviewStatus.Text = "";
    }

    void PreviewModel_Click(object sender, RoutedEventArgs e)
    {
        if (!PreviewModel.IsEnabled || Clips.SelectedItem is not ClipRow row || Parts.SelectedItem is not PartRow part)
            return;
        string name = row.Clip.Parts.Count == 1 ? row.Name : $"{row.Name} · segment {Parts.SelectedIndex + 1}";
        try
        {
            if (previewModel?.Invoke(part.Part, name, part.Duration) is { } status)
                PreviewStatus.Text = status;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
        {
            PreviewStatus.Text = error.Message;
        }
    }

    void UpdateCounts() => Counts.Content = $"{Clips.Items.Count:N0} clips · {Animations.Items.Count:N0} animations";

    static string HashText(uint hash) => FormattableString.Invariant($"0x{hash:X8}");
    static string Seconds(float value) => $"{value:0.###} s";
}
