using System.ComponentModel;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Animation;
using OpenSix.Core.Formats.Gta6;
using Quaternion = System.Numerics.Quaternion;

namespace OpenSix.App.Tools;

/// <summary>
/// Finds one of the vehicles, props or weapons in the game by words of its name, shows it before Jason and says what of it moves by itself:
/// a part that is picked turns to and fro about one of its axes after the other. A weapon is shown in his hands.
/// </summary>
public partial class ModelPickerWindow : Window
{
    const float SwingAngle = 30;
    const int SwingFrames = 40;

    static readonly (Vector3 Axis, string Name)[] Axes = [(Vector3.UnitX, "X axis (the red ring)"), (Vector3.UnitY, "Y axis (the green ring)"), (Vector3.UnitZ, "Z axis (the blue ring)")];

    sealed record PartRow(string Bone, string Label);

    readonly Gta6SceneModels models;
    readonly Gta6ObjectKind kind;
    readonly Gta6SceneAssets assets;
    readonly ScenePreview scene;
    readonly PickerLoad load;
    // What the preview shows.
    Gta6AnimationProject shown = new();
    // How far the search is that goes on now: reports of one before it, or that came to its end, still come in.
    object? searching;

    ModelPickerWindow(Gta6SceneModels models, Gta6ObjectKind kind, Gta6SceneAssets assets, IReadOnlyDictionary<bool, AnimationModel> looks, AppSettings settings, string words)
    {
        InitializeComponent();
        this.FitOnScreen();
        (this.models, this.kind, this.assets) = (models, kind, assets);
        load = new PickerLoad(Status, TakeButton);
        scene = new ScenePreview(Preview, () => new Gta6Scene(shown, assets), assets, looks);
        Title = $"{kind}s in the game";
        MovingBox.Visibility = kind == Gta6ObjectKind.Prop ? Visibility.Visible : Visibility.Collapsed;
        WordsBox.Text = words;
        Preview.ApplySettings(settings);
        Preview.PoseFailed += message => Status.Text = message;
        Transport.Repeat = Transport.FollowsDisplay = true;
        Transport.PositionChanged += ShowTime;
        scene.Show();
    }

    string? Picked => (Models.SelectedItem as Gta6ModelName)?.Name;

    /// <summary>Lets the user pick a model by its name; null when they don't.</summary>
    /// <param name="words">What to look for at first.</param>
    internal static string? Pick(Window owner, Gta6SceneModels models, Gta6ObjectKind kind, Gta6SceneAssets assets, IReadOnlyDictionary<bool, AnimationModel> looks, AppSettings settings, string words)
    {
        var window = new ModelPickerWindow(models, kind, assets, looks, settings, words) { Owner = owner };
        return window.ShowDialog() == true ? window.Picked : null;
    }

    // ------------------------------------------------------------------ models

    void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ListModels();
        WordsBox.Focus();
        WordsBox.SelectAll();
    }

    void Words_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            ListModels();
    }

    void Moving_Click(object sender, RoutedEventArgs e) => ListModels();

    async void ListModels()
    {
        bool moving = MovingBox.IsChecked == true;
        string words = WordsBox.Text;
        var progress = new Progress<float>();
        progress.ProgressChanged += (sender, share) =>
        {
            if (sender == searching)
                FoundText.Text = $"Looking which of them have parts that move: {share:P0}";
        };
        searching = progress;
        if (await load.Run<IReadOnlyList<Gta6ModelName>>("Reading the names of the game's models...", cancellation =>
            {
                var named = models.Find(kind, words);
                return moving ? [.. models.WithParts(named, progress, cancellation).Select(found => found.Prop)] : named;
            }) is not { } listed)
            return;
        searching = null;
        Models.ItemsSource = listed;
        int ported = listed.Count(model => model.Class == Gta6SceneModels.Ported);
        FoundText.Text = $"{listed.Count:N0} found{(ported == 0 ? "" : $", {ported:N0} of them ported by you: these come first")}";
        Status.Text = $"Type words of its name or kind, such as {(kind == Gta6ObjectKind.Weapon ? "duke or shotgun" : "chest or roadside")}, and pick one to see it.";
        // The one that was asked for by its whole name is shown at once.
        Models.SelectedItem = listed.FirstOrDefault(model => model.Name.Equals(words.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    async void Models_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Models.SelectedItem is not Gta6ModelName { Name: var name } named)
            return;
        var made = new Gta6AnimationProject { LastFrame = Axes.Length * SwingFrames };
        if (await load.Run($"Loading {name}...", _ => Add(made, name)) is not { } model)
            return;
        shown = made;
        scene.Show();
        var parts = model.Parts.All;
        Parts.ItemsSource = parts.Select(part => new PartRow(part.Bone, $"{PoseOverlay.BoneLabel(part.Bone)}{(part.On == null ? "" : $", on {PoseOverlay.BoneLabel(part.On)}")} ({part.Size:0.##} m)")).ToArray();
        PartsTitle.Text = parts.Count == 0 ? "It is in one piece: only the whole of it can be moved and turned." : $"{parts.Count} of its parts can be moved by themselves. Pick one to see which it is:";
        var size = model.High - model.Low;
        Status.Text = model.Weapon == null ? $"{name}: {size.X:0.##} m wide, {size.Y:0.##} m deep, {size.Z:0.##} m high."
            : $"{named.Title ?? name}: {Math.Max(size.X, Math.Max(size.Y, size.Z)):0.##} m long{(model.Weapon is { Shoots: true, ShotInterval: > 0 and var interval } ? $", up to {1 / interval:0.#} shots a second" : "")}.";
        if (model.Weapon != null)
            LookFromTheRight(size.Length() / 2);
        TakeButton.IsEnabled = true;
    }

    // Puts what is picked before Jason, or a weapon into his hands as the game's people have such a one.
    Gta6SceneModel Add(Gta6AnimationProject made, string name)
    {
        var edit = new Gta6AnimationEdit { Op = Gta6EditKind.Add, Model = name, What = Enum.Parse<Gta6SceneThing>(kind.ToString()) };
        string jason = made.Peds[0].Name;
        (kind == Gta6ObjectKind.Weapon ? edit with { On = jason } : edit).Apply(made, assets);
        var model = assets.Model(made.Objects[0]);
        if (model.Weapon is { } weapon)
        {
            if (weapon.Shoots)
                new Gta6AnimationEdit { Op = Gta6EditKind.Pose, Who = jason, Pose = weapon.TwoHanded ? "hold-rifle" : "hold-pistol", Frame = 0 }.Apply(made, assets);
            new Gta6Scene(made, assets).ReadWeapons();
        }
        return model;
    }

    // From straight ahead a gun shows little of itself.
    void LookFromTheRight(double radius)
    {
        const double Around = 1.2;
        var middle = new Gta6Scene(shown, assets).Middle(shown.Objects[0], null, 0);
        Preview.GoCloser(new Point3D(middle.X, middle.Y, middle.Z), radius * Around, new Vector3D(1, 0.6, -0.25));
    }

    void Models_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TakeButton.IsEnabled && e.OriginalSource is FrameworkElement { DataContext: Gta6ModelName })
            DialogResult = true;
    }

    // ------------------------------------------------------------------ parts

    void Parts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Transport.Pause();
        AxisText.Text = "";
        var thing = shown.Objects.FirstOrDefault();
        thing?.RemoveKeys([.. thing.Keys.SelectMany(track => track.Value.Keys.Select(frame => new Gta6KeyPlace(track.Key, frame)))]);
        if (thing == null || Parts.SelectedItem is not PartRow { Bone: var part })
        {
            Preview.ShowTime(0);
            return;
        }
        for (int i = 0; i < Axes.Length; i++)
            for (int step = 0; step < 4; step++)
                thing.SetKey(new Gta6KeyPlace(part, i * SwingFrames + step * SwingFrames / 4),
                    Gta6PoseKey.Rest with { Rotation = Quaternion.CreateFromAxisAngle(Axes[i].Axis, MathF.Sin(step * MathF.PI / 2) * SwingAngle * MathF.PI / 180) });
        thing.SetKey(new Gta6KeyPlace(part, shown.LastFrame), Gta6PoseKey.Rest);
        scene.Show();
        Transport.SetTimeline(part, AnimationTimeline.FromKeyFrames(shown.Duration, shown.LastFrame + 1));
        Transport.Play(1);
    }

    void ShowTime(double time)
    {
        Preview.ShowTime(time);
        int axis = Math.Min(Axes.Length - 1, (int)(time * shown.FramesPerSecond / SwingFrames));
        AxisText.Text = $"It turns about its {Axes[axis].Name}.";
    }

    // ------------------------------------------------------------------ window

    void Take_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        load.Stop();
        Transport.Pause();
    }
}
