using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenSix.Core.Formats.GtaIv;

namespace OpenSix.App.Viewers;

public partial class IvCutsceneWindow : Window
{
    sealed record SectionRow(string Label, IvCutsceneSection Section);

    readonly Func<string, WadFile> load;
    readonly Func<Window, IvCutsceneSection, IvCutsceneParticipant, WadFile, string> preview;
    readonly Func<Window, IvCutsceneSection, WadFile, string> previewSection;
    readonly Func<Window, Action<string>, CancellationToken, Task<string>> playCutscene;
    CancellationTokenSource? playbackPreparation;
    WadFile? dictionary;

    internal IvCutsceneWindow(string name, IReadOnlyList<IvCutsceneSection> sections, Func<string, WadFile> load,
        Func<Window, IvCutsceneSection, IvCutsceneParticipant, WadFile, string> preview,
        Func<Window, IvCutsceneSection, WadFile, string> previewSection,
        Func<Window, Action<string>, CancellationToken, Task<string>> playCutscene)
    {
        InitializeComponent();
        Title = $"Cutscene viewer · {name}";
        this.load = load;
        this.preview = preview;
        this.previewSection = previewSection;
        this.playCutscene = playCutscene;
        Closed += (_, _) => playbackPreparation?.Cancel();
        Sections.ItemsSource = sections.Select((section, i) => new SectionRow($"Section {i + 1} · {section.WadName}", section)).ToArray();
        Sections.SelectedIndex = 0;
    }

    void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is not SectionRow row)
            return;
        var section = row.Section;
        dictionary = null;
        Participants.ItemsSource = section.Participants;
        Status.Text = "";
        var details = new List<string>();
        try
        {
            dictionary = load(section.WadName);
            if (section.FindClip(dictionary, section.CameraClip) is { } clip)
                details.Add($"{section.CameraClip} · {clip.Duration:0.00} s camera clip");
        }
        catch (Exception error) when (IsPreviewError(error))
        {
            Status.Text = error.Message;
        }
        if (section.DeclaredDuration is float duration)
            details.Add($"Declared duration {duration:0.##}");
        if (section.AnimationRange is { } range)
            details.Add($"Animation range {range}");
        Timing.Text = string.Join(" · ", details);
        Participants.SelectedIndex = section.Participants.Count == 0 ? -1 : 0;
        Preview.IsEnabled = dictionary != null && Participants.SelectedItem is IvCutsceneParticipant;
        PreviewAll.IsEnabled = dictionary != null && section.Participants.Count != 0;
    }

    void Participant_Changed(object sender, SelectionChangedEventArgs e) =>
        Preview.IsEnabled = dictionary != null && Participants.SelectedItem is IvCutsceneParticipant;

    void Participant_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Participants, e.OriginalSource as DependencyObject) is ListViewItem)
            OpenPreview();
    }

    void Preview_Click(object sender, RoutedEventArgs e) => OpenPreview();

    void PreviewAll_Click(object sender, RoutedEventArgs e)
    {
        if (dictionary == null || Sections.SelectedItem is not SectionRow row)
            return;
        try
        {
            Status.Text = previewSection(this, row.Section, dictionary);
        }
        catch (Exception error) when (IsPreviewError(error))
        {
            Status.Text = error.Message;
        }
    }

    async void PlayCutscene_Click(object sender, RoutedEventArgs e)
    {
        if (playbackPreparation != null)
            return;
        using var cancel = new CancellationTokenSource();
        playbackPreparation = cancel;
        PlayCutscene.IsEnabled = false;
        Status.Text = "Preparing cutscene…";
        try
        {
            Status.Text = await playCutscene(this, status => Status.Text = status, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsPreviewError(error))
        {
            if (!cancel.IsCancellationRequested)
                Status.Text = error.Message;
        }
        finally
        {
            playbackPreparation = null;
            if (!cancel.IsCancellationRequested)
                PlayCutscene.IsEnabled = true;
        }
    }

    void OpenPreview()
    {
        if (dictionary == null || Sections.SelectedItem is not SectionRow row || Participants.SelectedItem is not IvCutsceneParticipant participant)
            return;
        try
        {
            Status.Text = preview(this, row.Section, participant, dictionary);
        }
        catch (Exception error) when (IsPreviewError(error))
        {
            Status.Text = error.Message;
        }
    }

    internal static bool IsPreviewError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or
        UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException;
}
