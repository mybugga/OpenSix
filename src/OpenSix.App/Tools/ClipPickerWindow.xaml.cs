using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// Finds a movement among the game's clips, by words of its name or by what people do in it, or in an animation file, shows it
/// on Jason or Lucia, and gives the edit that takes it into an animation (<see cref="Gta6EditKind.Take"/>).
/// </summary>
public partial class ClipPickerWindow : Window
{
    sealed record DictionaryRow(string Name)
    {
        // A long name goes on in the next line after one of its @ signs.
        public string Label => Name.Replace("@", "@\u200B");
    }

    sealed record ClipRow(Gta6Clip Clip)
    {
        public string Label => $"{Clip.Name}  ({Clip.Duration:0.0} s)";
    }

    sealed record PartRow(string Label, string[]? Bones);
    sealed record PartnerRow(string? Clip, string Label);
    sealed record KeysRow(float? Accuracy, string Label);

    static readonly PartRow[] BodyParts =
    [
        new("whole body", null), new("upper body", ["Spine0"]), new("both arms", ["L_Clavicle", "R_Clavicle"]), new("right arm", ["R_Clavicle"]), new("left arm", ["L_Clavicle"]),
        new("right hand's fingers", ["R_Hand"]), new("left hand's fingers", ["L_Hand"]), new("head", ["Neck1"]), new("legs", ["Pelvis"]),
    ];

    static readonly KeysRow[] Accuracies = [new(null, "Near to the clip"), new(0.3f, "As exact as can be: many keys"), new(4, "Few keys, easier to change")];

    readonly Gta6ClipLibrary library;
    readonly Gta6SceneAssets assets;
    readonly ScenePreview scene;
    readonly PickerLoad load;
    readonly bool female;
    // The dictionary's name, or the file's, whose clips are listed.
    string? source;
    // What the preview shows: the clip put on a ped, as the animation gets it.
    Gta6AnimationProject taken = new();
    bool updating;
    // The names of the game's dictionaries, which take some seconds; a file can be picked meanwhile.
    PickerLoad? names;
    bool named;

    ClipPickerWindow(Gta6ClipLibrary library, Gta6SceneAssets assets, IReadOnlyDictionary<bool, AnimationModel> looks, AppSettings settings, bool female)
    {
        InitializeComponent();
        this.library = library;
        this.assets = assets;
        this.female = female;
        taken.Peds[0].Female = female;
        scene = new ScenePreview(Preview, () => new Gta6Scene(taken, assets), assets, looks);
        load = new PickerLoad(Status, TakeButton);
        updating = true;
        TopicBox.ItemsSource = new[] { "Everything" }.Concat(Gta6ClipLibrary.Topics.Select(topic => topic.Title)).ToArray();
        PartBox.ItemsSource = BodyParts;
        KeysBox.ItemsSource = Accuracies;
        TopicBox.SelectedIndex = PartBox.SelectedIndex = KeysBox.SelectedIndex = LengthBox.SelectedIndex = 0;
        updating = false;
        Preview.ApplySettings(settings);
        Preview.PoseFailed += message => Status.Text = message;
        Transport.Repeat = true;
        Transport.FollowsDisplay = true;
        Transport.PositionChanged += time => Preview.ShowTime(time);
        scene.Show();
    }

    /// <summary>Lets the user pick a movement for a ped; null when they don't.</summary>
    internal static Gta6AnimationEdit? Pick(Window owner, Gta6ClipLibrary library, Gta6SceneAssets assets, IReadOnlyDictionary<bool, AnimationModel> looks, AppSettings settings, bool female)
    {
        var window = new ClipPickerWindow(library, assets, looks, settings, female) { Owner = owner };
        return window.ShowDialog() == true ? window.Wanted(shownTime: true) : null;
    }

    // ------------------------------------------------------------------ dictionaries

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        WordsBox.Focus();
        names = new PickerLoad(FoundText, TakeButton);
        named = await names.Run("Reading the names of the game's clips...", _ => library.Names) != null;
        if (Status.Text.Length == 0)
            Status.Text = named ? "Pick what it is for or type words of its name, then a dictionary and one of its clips." : FoundText.Text;
        ListDictionaries();
    }

    void ListDictionaries()
    {
        if (!named)
            return;
        string topic = TopicBox.SelectedIndex > 0 ? Gta6ClipLibrary.Topics[TopicBox.SelectedIndex - 1].Words : "";
        DictionaryRow[] found = [.. library.Find($"{topic} {WordsBox.Text}").Select(name => new DictionaryRow(name))];
        Dictionaries.ItemsSource = found;
        FoundText.Text = $"{found.Length:N0} of {library.Names.Count:N0}";
    }

    void Topic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating)
            ListDictionaries();
    }

    void Words_Changed(object sender, TextChangedEventArgs e) => ListDictionaries();

    void Dictionaries_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Dictionaries.SelectedItem is DictionaryRow row)
            ListClips(row.Name);
    }

    void File_Click(object sender, RoutedEventArgs e)
    {
        var extensions = string.Join(";", Gta6ClipLibrary.Extensions.Select(extension => "*" + extension));
        var dialog = new OpenFileDialog { Title = "Take a movement from an animation file", Filter = $"Animations ({extensions})|{extensions}|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true)
            return;
        Dictionaries.SelectedItem = null;
        ListClips(dialog.FileName);
    }

    async void ListClips(string from)
    {
        source = null;
        Clips.ItemsSource = null;
        if (await load.Run($"Reading {Path.GetFileName(from)}...", _ => assets.Clips!(from, female)) is not { } read)
            return;
        source = from;
        Clips.ItemsSource = read.Clips.Select(clip => new ClipRow(clip)).ToArray();
        Clips.SelectedIndex = 0;
    }

    // ------------------------------------------------------------------ clip

    void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Clips.SelectedItem is not ClipRow { Clip: var clip })
            return;
        var others = Clips.Items.OfType<ClipRow>().Select(row => row.Clip).Where(other => other != clip).ToArray();
        var partners = Gta6ClipLibrary.Partners(clip, others);
        updating = true;
        PartnerBox.ItemsSource = new[] { new PartnerRow(null, "nobody") }.Concat(partners.Select(other => new PartnerRow(other.Name, $"{other.Name} (goes with it)")))
            .Concat(others.Except(partners).Select(other => new PartnerRow(other.Name, other.Name))).ToArray();
        PartnerBox.SelectedIndex = 0;
        updating = false;
        ShowClip();
    }

    // The options that change what the preview shows; how much of the clip is taken doesn't, as its time is what that is picked by.
    void Options_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && sender != LengthBox)
            ShowClip();
    }

    Gta6AnimationEdit? Wanted(bool shownTime)
    {
        if (source == null || Clips.SelectedItem is not ClipRow { Clip: var clip })
            return null;
        var edit = new Gta6AnimationEdit
        {
            Op = Gta6EditKind.Take, Clips = source, Clip = clip.Name, Bones = (PartBox.SelectedItem as PartRow)?.Bones, Accuracy = (KeysBox.SelectedItem as KeysRow)?.Accuracy,
            With = (PartnerBox.SelectedItem as PartnerRow)?.Clip is { } partner ? [partner] : null,
        };
        // By the clip's own frames.
        int frame = Math.Min((int)Math.Round(Transport.Position * clip.FramesPerSecond), clip.FrameCount - 1);
        return !shownTime ? edit : LengthBox.SelectedIndex switch
        {
            1 => edit with { From = frame },
            2 => edit with { To = frame },
            3 => edit with { From = frame, To = frame },
            _ => edit,
        };
    }

    async void ShowClip()
    {
        if (Wanted(shownTime: false) is not { } edit)
            return;
        var shown = new Gta6AnimationProject();
        shown.Peds[0].Female = female;
        if (await load.Run($"Reading {edit.Clip}...", _ => edit.Apply(shown, assets)) is not { } result)
            return;
        taken = shown;
        scene.Show();
        Transport.IsEnabled = TakeButton.IsEnabled = true;
        Transport.SetTimeline(edit.Clip!, AnimationTimeline.FromKeyFrames(shown.Duration, shown.LastFrame + 1));
        Transport.Play(1);
        Status.Text = $"{char.ToUpperInvariant(result.Text[0])}{result.Text[1..]}.";
    }

    // ------------------------------------------------------------------ window

    void Take_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBoxBase)
            Transport.HandleKey(e);
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        load.Stop();
        names?.Stop();
        Transport.Pause();
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        this.FitOnScreen();
    }
}
