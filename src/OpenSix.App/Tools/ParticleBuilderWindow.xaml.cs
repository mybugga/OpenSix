using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// Makes a GTA VI particle effect of one's own (<see cref="Gta6ParticleProject"/>) from one of the game's: its colours,
/// sizes, speeds and directions are changed, for the whole effect or layer by layer, beside a rough preview, and the
/// result is installed or saved as a mod package.
/// </summary>
public partial class ParticleBuilderWindow : Window
{
    const int MostUndoSteps = 200;
    const string BuilderName = "Particle Builder";
    internal const string ProjectFilter = "Particle project (*" + Gta6ParticleProject.Extension + ")|*" + Gta6ParticleProject.Extension;
    internal const string PackageFilter = "OpenSix mod package (*" + Gta6ModPackage.Extension + ")|*" + Gta6ModPackage.Extension;

    // What the window opens with: small, once played, and nothing in it depends on the game.
    static readonly Gta6ParticleProject First = new() { Dictionary = "scr_css_fmm", Effect = "scr_css_fmm_fist_impact" };

    /// <param name="Name">The layer; null for the whole effect.</param>
    sealed record LayerRow(string? Name, string Label, string Tip, bool On);

    /// <summary>A setting with a slider and a number.</summary>
    /// <param name="Factor">It is times the original's: the slider goes by powers of ten.</param>
    sealed record Setting(string Label, string Tip, float Least, float Most, bool Factor, Func<Gta6ParticleAdjustment, float> Get,
        Func<Gta6ParticleAdjustment, float, Gta6ParticleAdjustment> Set)
    {
        public double ToSlider(float value) => Math.Clamp(Factor ? Math.Log10(value) : value, SliderLeast, SliderMost);
        public float FromSlider(double at) => (float)(Factor ? Math.Round(Math.Pow(10, at), 2) : Math.Round(at, 1));
        public double SliderLeast => Factor ? Math.Log10(Least) : Least;
        public double SliderMost => Factor ? Math.Log10(Most) : Most;
        public float Usual => Factor ? 1 : 0;
    }

    static readonly Setting[] Settings =
    [
        new("Size", "How large the particles are, times the original's", 0.1f, 10, true, made => made.Size, (made, value) => made with { Size = value }),
        new("Amount", "How many there are, times the original's", 0.1f, 10, true, made => made.Amount, (made, value) => made with { Amount = value }),
        new("Life", "How long each lasts, times the original's", 0.1f, 10, true, made => made.Life, (made, value) => made with { Life = value }),
        new("Speed", "How fast they start, times the original's", 0.1f, 10, true, made => made.Speed, (made, value) => made with { Speed = value }),
        new("Rise / fall", "What pulls them up (or down, when negative) more than before, in metres per second squared", -20, 20, false,
            made => made.Rise, (made, value) => made with { Rise = value }),
        new("Tilt forward", "Leans the way they go forward, in degrees: 90 turns up into forward", -180, 180, false, made => made.Tilt, (made, value) => made with { Tilt = value }),
        new("Turn right", "Turns the way they go to the right, in degrees", -180, 180, false, made => made.Turn, (made, value) => made with { Turn = value }),
    ];

    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly ToolJob job;
    readonly CancellationTokenSource closed = new();
    readonly Gta6ParticleLibrary library;
    readonly List<(Setting Setting, Slider Slider, TextBox Box)> rows = [];
    readonly LinkedList<Gta6ParticleProject> undo = [];
    readonly Stack<Gta6ParticleProject> redo = [];
    Gta6ParticleProject project = First;
    // It is a scene's effect that is changed here, and goes back there; that has not all of its changes yet.
    bool forScene, unused;
    Gta6ParticleEffectParts? parts;
    string? path, layer;
    bool changed, updating;
    // A slider is held, and its first change is remembered: one step of undo for the whole drag.
    bool sliding, slideRemembered;
    // Goes up with every change, by the user or from outside: who watches the effect sees that it changed.
    int revision;
    string? changedBy;

    public ParticleBuilderWindow(string gameFolder, Rpf9Keys keys) : this(gameFolder, keys, new Gta6ParticleLibrary(gameFolder, keys))
    {
    }

    ParticleBuilderWindow(string gameFolder, Rpf9Keys keys, Gta6ParticleLibrary library)
    {
        InitializeComponent();
        this.FitOnScreen();
        this.gameFolder = gameFolder;
        this.keys = keys;
        this.library = library;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        foreach (var setting in Settings)
            AddRow(setting);
    }

    /// <summary>Lets the user change an effect of a scene; null when they leave it as it is.</summary>
    internal static Gta6ParticleProject? Change(Window owner, string gameFolder, Rpf9Keys keys, Gta6ParticleLibrary library, Gta6ParticleProject effect)
    {
        var window = new ParticleBuilderWindow(gameFolder, keys, library) { Owner = owner, project = effect, forScene = true };
        window.UseButton.Visibility = Visibility.Visible;
        window.InstallButton.Visibility = Visibility.Collapsed;
        return window.ShowDialog() == true ? window.project : null;
    }

    void AddRow(Setting setting)
    {
        int row = SettingRows.RowDefinitions.Count;
        SettingRows.RowDefinitions.Add(new RowDefinition());
        var label = new TextBlock { Text = setting.Label, ToolTip = setting.Tip, Style = (Style)FindResource("FieldLabel") };
        var slider = new Slider
        {
            Minimum = setting.SliderLeast, Maximum = setting.SliderMost, IsMoveToPointEnabled = true, ToolTip = setting.Tip,
            // The dark theme's sliders are taller than the fields: the margin has them reach over the row's edges.
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, -5), SmallChange = (setting.SliderMost - setting.SliderLeast) / 100,
        };
        var box = new TextBox { Style = (Style)FindResource("Field"), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = setting.Tip };
        slider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => (sliding, slideRemembered) = (true, false)), true);
        slider.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => sliding = false), true);
        slider.LostMouseCapture += (_, _) => sliding = Mouse.LeftButton == MouseButtonState.Pressed && slider.IsMouseCaptureWithin;
        slider.ValueChanged += (_, e) =>
        {
            if (!updating)
                Set(setting, setting.FromSlider(e.NewValue));
        };
        slider.MouseDoubleClick += (_, _) => Set(setting, setting.Usual);
        box.LostKeyboardFocus += (_, _) => Box_Changed(setting, box);
        UIElement[] cells = [label, slider, box];
        for (int column = 0; column < cells.Length; column++)
        {
            Grid.SetRow(cells[column], row);
            Grid.SetColumn(cells[column], column);
            SettingRows.Children.Add(cells[column]);
        }
        rows.Add((setting, slider, box));
    }

    // ------------------------------------------------------------------ the game's effects

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        IReadOnlyCollection<Gta6ParticleEffects> read = [];
        if (!await job.Run("Reading the game's particle effects", async (_, cancellation) => read = await Task.Run(() => library.ReadAll(cancellation), cancellation)))
            return;
        var (drawModels, silent) = Effects.Fill(read, withModels: false);
        job.Write($"Left out of the list: {drawModels:N0} effects that draw models (a copy may not find them), and " +
            $"{silent:N0} that make nothing until the game sets one of their values, such as a pressure.");
        SetBusy(false);
        ShowProject();
        Status.Text = forScene ? "Change it on the right, then use it in the scene. Each change shows at once." : "Pick an effect on the left, then change it on the right. Each change shows at once.";
        Listen();
    }

    void Effects_Picked(string dictionary, string effect)
    {
        bool lost = project.Changes != First.Changes;
        layer = null;
        Edit(project with { Dictionary = dictionary, Effect = effect, Changes = First.Changes });
        Status.Text = $"Started from {effect}.{(lost ? " Undo brings back what you had." : "")}";
    }

    // ------------------------------------------------------------------ showing

    // Everything after a change of the project or the picked layer.
    void ShowProject()
    {
        parts = Gta6ParticleAddon.Parts(library.Read(project.Dictionary), project.Effect, project.Changes);
        var found = Gta6ParticleAddon.Layers(Gta6ParticleEdit.FindEffect(library.Read(project.Dictionary), project.Effect));
        if (layer != null && found.All(other => other.Name != layer))
            layer = null;
        Title = $"{(path == null ? project.Name : Path.GetFileNameWithoutExtension(path))}{(changed ? "*" : "")} - {BuilderName}";
        updating = true;
        Write(NameBox, project.Name);
        Write(LabelBox, project.Label ?? "");
        Write(AuthorBox, project.Author ?? "");
        ConsoleBox.Text = $"particle {(parts.Effect.Loops ? "loop " : "")}{project.Name} {project.Name}";
        int shared = SharedStart([.. found.Select(other => other.Name)]);
        LayerRow[] layers = [new(null, "Whole effect", "Settings for every layer", !project.Changes.Off),
            .. found.Select(other => new LayerRow(other.Name, other.Name[shared..], other.Name, !project.Adjustment(other.Name).Off))];
        Layers.ItemsSource = layers;
        Layers.SelectedItem = layers.First(row => row.Name == layer);
        LayerTitle.Text = layers.First(row => row.Name == layer).Label;
        updating = false;
        Effects.Select(project.Dictionary, project.Effect);
        ShowSettings();
        ShowNotes();
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        Stage.Show(parts, $"{project.Dictionary}/{project.Effect}");
    }

    void ShowSettings()
    {
        var made = project.Adjustment(layer);
        updating = true;
        foreach (var (setting, slider, box) in rows)
        {
            slider.Value = setting.ToSlider(setting.Get(made));
            Write(box, Shown(setting.Get(made)));
        }
        Write(ColourBox, made.Colour is { } colour ? Gta6ParticleProject.ColourText(colour) : "");
        ColourButton.Background = made.Colour is { } picked ? new SolidColorBrush(ToColor(picked)) : Brushes.Transparent;
        ColourButton.Content = made.Colour == null ? "Pick..." : null;
        OwnColourButton.IsEnabled = made.Colour != null;
        updating = false;
    }

    void ShowNotes()
    {
        string start = layer == null ? "" : layer + ": ";
        var names = Gta6ParticleAddon.Layers(parts!.Effect).Select(other => other.Name + ": ").ToList();
        LayerNotes.Text = string.Join(Environment.NewLine, parts.NoEffect.Where(note => layer == null ? !names.Any(note.StartsWith) : note.StartsWith(start, StringComparison.Ordinal))
            .Select(note => note[start.Length..]));
    }

    // How much of the start all the names share, up to a "_": the rest tells them apart.
    static int SharedStart(string[] names)
    {
        if (names.Length < 2)
            return 0;
        int same = 0;
        while (names.All(name => name.Length > same + 1 && char.ToLowerInvariant(name[same]) == char.ToLowerInvariant(names[0][same])))
            same++;
        return names[0].LastIndexOf('_', Math.Max(0, same - 1)) + 1;
    }

    static string Shown(float value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    static Color ToColor(System.Numerics.Vector3 colour) => Color.FromRgb((byte)(colour.X * 255 + 0.5f), (byte)(colour.Y * 255 + 0.5f), (byte)(colour.Z * 255 + 0.5f));

    // Something was typed into a field: it shows something else than was written there.
    static bool IsTyped(TextBox box) => box.IsKeyboardFocused && box.Text != box.Tag as string;

    // What is being typed into a field stays there when the effect is changed from outside.
    void Write(TextBox box, string text)
    {
        if (!fromOutside || !IsTyped(box))
            box.Tag = box.Text = text;
    }

    // ------------------------------------------------------------------ editing

    // One step of undo, or a part of the one a held slider makes.
    void Edit(Gta6ParticleProject edited, string by = "user")
    {
        if (!sliding || !slideRemembered)
        {
            undo.AddLast(project);
            if (undo.Count > MostUndoSteps)
                undo.RemoveFirst();
            redo.Clear();
            slideRemembered = sliding;
        }
        Show(edited, by);
    }

    void Show(Gta6ParticleProject shown, string by)
    {
        project = shown;
        changed = unused = true;
        changedBy = by;
        revision++;
        ShowProject();
    }

    // Changes the settings of the picked layer; a number that can't be used is told and changes nothing.
    void Adjust(Func<Gta6ParticleAdjustment, Gta6ParticleAdjustment> change)
    {
        if (change(project.Adjustment(layer)) == project.Adjustment(layer))
            return;
        var edited = project.Adjust(layer, change);
        try
        {
            Gta6ParticleAddon.Validate(edited.Changes);
        }
        catch (ArgumentException error)
        {
            Status.Text = error.Message;
            ShowSettings();
            return;
        }
        Edit(edited);
    }

    void Set(Setting setting, float value) => Adjust(made => setting.Set(made, value));

    void Box_Changed(Setting setting, TextBox box)
    {
        // Only what was typed: the field shows a rounded number.
        if (updating || box.Text == Shown(setting.Get(project.Adjustment(layer))))
            return;
        if (float.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out float value))
            Set(setting, value);
        else
        {
            Status.Text = $"{setting.Label} is a number.";
            ShowSettings();
        }
    }

    void Colour_Click(object sender, RoutedEventArgs e)
    {
        var now = project.Adjustment(layer).Colour;
        if (ColourDialog.Show(this, now is { } colour ? ToColor(colour) : Colors.White) is { } picked)
            Adjust(made => made with { Colour = new System.Numerics.Vector3(picked.R, picked.G, picked.B) / 255 });
    }

    void OwnColour_Click(object sender, RoutedEventArgs e) => Adjust(made => made with { Colour = null });

    void ColourBox_Changed(object sender, KeyboardFocusChangedEventArgs e)
    {
        var now = project.Adjustment(layer).Colour;
        string text = ColourBox.Text.Trim();
        if (updating || text == (now is { } colour ? Gta6ParticleProject.ColourText(colour) : ""))
            return;
        try
        {
            System.Numerics.Vector3? typed = text.Length == 0 ? null : Gta6ParticleProject.ParseColour(text);
            Adjust(made => made with { Colour = typed });
        }
        catch (ArgumentException error)
        {
            Status.Text = error.Message;
            ShowSettings();
        }
    }

    void Reset_Click(object sender, RoutedEventArgs e) =>
        Adjust(made => layer == null ? project.Changes with { Colour = null, Size = 1, Speed = 1, Amount = 1, Life = 1, Rise = 0, Tilt = 0, Turn = 0, Off = false } : new Gta6ParticleAdjustment());

    void Layers_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Layers.SelectedItem is not LayerRow row)
            return;
        CommitField();
        layer = row.Name;
        LayerTitle.Text = row.Label;
        ShowSettings();
        ShowNotes();
    }

    void LayerOn_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        if (box.DataContext is not LayerRow row)
            return;
        layer = row.Name;
        Edit(project.Adjust(layer, made => made with { Off = box.IsChecked != true }));
    }

    void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (updating)
            return;
        static string? Typed(TextBox box) => box.Text.Trim() is { Length: > 0 } text ? text : null;
        var edited = project with { Name = NameBox.Text.Trim(), Label = Typed(LabelBox), Author = Typed(AuthorBox) };
        if ((edited.Name, edited.Label, edited.Author) == (project.Name, project.Label, project.Author))
            return;
        try
        {
            Gta6ParticleAddon.ValidateName(edited.Name, "effect");
        }
        catch (ArgumentException error)
        {
            Status.Text = error.Message;
            ShowProject();
            return;
        }
        Edit(edited);
    }

    void Undo_Click(object sender, RoutedEventArgs e) => Undo("user");

    void Undo(string by)
    {
        if (undo.Last is not { } last)
            return;
        undo.RemoveLast();
        redo.Push(project);
        Show(last.Value, by);
    }

    void Redo_Click(object sender, RoutedEventArgs e) => Redo("user");

    void Redo(string by)
    {
        if (!redo.TryPop(out var next))
            return;
        undo.AddLast(project);
        Show(next, by);
    }

    // ------------------------------------------------------------------ project files

    // False when the user wants to go on with the project they have.
    bool LeaveProject()
    {
        CommitField();
        if (forScene)
            return !unused || DialogResult == true || AskToUse();
        if (!changed)
            return true;
        var answer = AppMessageBox.Show(this, $"Save the changes to {project.Name}?", BuilderName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveProject(path);
    }

    bool AskToUse()
    {
        var answer = AppMessageBox.Show(this, $"Use the changes to {project.Name} in the scene?", BuilderName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
            DialogResult = true;
        return answer != MessageBoxResult.Cancel;
    }

    void Use_Click(object sender, RoutedEventArgs e)
    {
        CommitField();
        DialogResult = true;
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        // The window is closed when the effect goes to the scene as it is.
        if (!LeaveProject() || DialogResult == true)
            return;
        var dialog = new OpenFileDialog { Title = "Open a particle project", Filter = ProjectFilter };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var opened = Gta6ParticleProject.Load(File.ReadAllText(dialog.FileName));
            // Fails for an effect or a layer this game doesn't have, before anything is replaced.
            Gta6ParticleAddon.Parts(library.Read(opened.Dictionary), opened.Effect, opened.Changes);
            undo.Clear();
            redo.Clear();
            path = dialog.FileName;
            layer = null;
            Show(opened, "user");
            changed = false;
            ShowProject();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppMessageBox.Show(this, error.Message, BuilderName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Save_Click(object sender, RoutedEventArgs e) => SaveProject(path);

    void SaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(null);

    bool SaveProject(string? file)
    {
        CommitField();
        if (file == null)
        {
            var dialog = new SaveFileDialog { Title = "Save the particle project", FileName = project.Name + Gta6ParticleProject.Extension, Filter = ProjectFilter };
            if (dialog.ShowDialog(this) != true)
                return false;
            file = dialog.FileName;
        }
        try
        {
            WriteProject(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(this, error.Message, BuilderName, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        return true;
    }

    void WriteProject(string file)
    {
        File.WriteAllText(file, project.Save());
        path = file;
        changed = false;
        ShowProject();
        Status.Text = $"Saved {Path.GetFileName(file)}.";
    }

    // ------------------------------------------------------------------ the finished effect

    async Task<Gta6BuiltParticles?> Build()
    {
        CommitField();
        var made = project;
        Gta6BuiltParticles? built = null;
        bool finished = await job.Load($"Building {made.Name}", async (_, cancellation) =>
        {
            built = await Task.Run(() => Gta6ParticleInstaller.Build(gameFolder, keys, made), cancellation);
            job.WriteAll(built.Log);
        });
        return finished ? built : null;
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is not { } built || !ParticleOutput.ConfirmCopy(this, gameFolder))
            return;
        string label = project.Label ?? project.Name;
        if (await job.Run($"Installing {built.Dictionary}", (progress, cancellation) => ParticleOutput.Install(job, gameFolder, keys, built, label, progress, cancellation)))
            Status.Text = $"Installed. Restart the game, then type in its console: {ConsoleBox.Text}";
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is not { } built)
            return;
        var dialog = new SaveFileDialog { Title = "Save the effect as a mod package", FileName = built.Dictionary + Gta6ModPackage.Extension, Filter = PackageFilter };
        if (dialog.ShowDialog(this) != true)
            return;
        var made = project;
        if (await job.Run($"Writing {Path.GetFileName(dialog.FileName)}", (_, cancellation) =>
            Task.Run(() => Gta6ParticleAddon.WritePackage(dialog.FileName, built, made.Label ?? made.Name, made.Author ?? "Unknown"), cancellation)))
            Status.Text = $"Saved {Path.GetFileName(dialog.FileName)}. Anyone can install it by opening it with OpenSix.";
    }

    void CopyConsole_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(ConsoleBox.Text);
        Status.Text = "Copied. It works once the effect is installed and the game is restarted.";
    }

    // ------------------------------------------------------------------ window

    // A field takes its text when it loses the keyboard.
    void CommitField()
    {
        if (Keyboard.FocusedElement is TextBox)
            Stage.TakeFocus();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // While a slider is held, undo would take away what it changes.
        if (job.IsRunning || sliding)
            return;
        bool typing = e.OriginalSource is TextBoxBase;
        if (typing && e.Key == Key.Enter)
        {
            CommitField();
            e.Handled = true;
            return;
        }
        RoutedEventHandler? command = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.S) => Save_Click,
            (ModifierKeys.Control, Key.O) => Open_Click,
            _ when typing => null,
            (ModifierKeys.Control, Key.Z) => Undo_Click,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => Redo_Click,
            (ModifierKeys.None, Key.Space) => (_, _) => Stage.TogglePause(),
            (ModifierKeys.None, Key.R) => (_, _) => Stage.PlayAgain(),
            _ => null,
        };
        if (command == null)
            return;
        command(this, e);
        e.Handled = true;
    }

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        Editor.IsEnabled = InstallButton.IsEnabled = UseButton.IsEnabled = ExportButton.IsEnabled = !busy && !Effects.IsEmpty;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e) => job.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!LeaveProject())
        {
            e.Cancel = true;
            return;
        }
        closed.Cancel();
        job.Cancel();
    }
}
