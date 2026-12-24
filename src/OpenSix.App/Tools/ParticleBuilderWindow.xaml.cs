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
    const string Archive = "data.rpf", BuilderName = "Particle Builder";
    const string ProjectFilter = "Particle project (*" + Gta6ParticleProject.Extension + ")|*" + Gta6ParticleProject.Extension;
    const string PackageFilter = "OpenSix mod package (*" + Gta6ModPackage.Extension + ")|*" + Gta6ModPackage.Extension;

    // What the window opens with: small, once played, and nothing in it depends on the game.
    static readonly Gta6ParticleProject First = new() { Dictionary = "scr_css_fmm", Effect = "scr_css_fmm_fist_impact" };

    sealed record EffectRow(string Dictionary, string Effect);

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
    readonly Dictionary<string, Gta6ParticleEffects> dictionaries = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(Setting Setting, Slider Slider, TextBox Box)> rows = [];
    readonly LinkedList<Gta6ParticleProject> undo = [];
    readonly Stack<Gta6ParticleProject> redo = [];
    IReadOnlyList<EffectRow> effects = [];
    Gta6ParticleProject project = First;
    Gta6ParticleEffectParts? parts;
    string? path, layer;
    bool changed, updating;
    // A slider is held, and its first change is remembered: one step of undo for the whole drag.
    bool sliding, slideRemembered;
    // Goes up with every change, by the user or from outside: who watches the effect sees that it changed.
    int revision;
    string? changedBy;

    public ParticleBuilderWindow(string gameFolder, Rpf9Keys keys)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.keys = keys;
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        foreach (var setting in Settings)
            AddRow(setting);
        Picture.Source = bitmap;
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
        var read = new List<Gta6ParticleEffects>();
        if (!await job.Run("Reading the game's particle effects", (_, cancellation) => Task.Run(() =>
            {
                foreach (var dictionary in Gta6ParticleInstaller.ReadAll(gameFolder, keys))
                {
                    cancellation.ThrowIfCancellationRequested();
                    read.Add(dictionary);
                }
            }, cancellation)))
            return;
        foreach (var dictionary in read)
            dictionaries[dictionary.Name] = dictionary;
        var all = read.SelectMany(dictionary => dictionary.EffectRules.Select(effect => (Row: new EffectRow(dictionary.Name, effect.Name),
            Models: DrawsModels(dictionary, effect), Shows: Gta6ParticlePreview.ShowsAnything(dictionary, effect)))).ToList();
        effects = [.. all.Where(effect => effect.Shows && !effect.Models).Select(effect => effect.Row).OrderBy(row => row.Effect, StringComparer.OrdinalIgnoreCase)];
        job.Write($"Left out of the list: {all.Count(effect => effect.Models):N0} effects that draw models (a copy may not find them), and " +
            $"{all.Count(effect => !effect.Models && !effect.Shows):N0} that make nothing until the game sets one of their values, such as a pressure.");
        ListEffects();
        SetBusy(false);
        ShowProject();
        Status.Text = "Pick an effect on the left, then change it on the right. Each change shows at once.";
        RunPreview();
        Listen();
    }

    static bool DrawsModels(Gta6ParticleEffects dictionary, Gta6ParticleEffectRule effect) => dictionary.ParticleRules.Any(particle =>
        particle.Models.Count > 0 && effect.Emitters.Any(emitter => emitter.ParticleRule.Equals(particle.Name, StringComparison.OrdinalIgnoreCase)));

    Gta6ParticleEffects DictionaryOf(string name) => dictionaries.GetValueOrDefault(name) ?? throw new ArgumentException($"The game has no particle dictionary {name}.");

    void ListEffects()
    {
        string[] words = EffectFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = effects.Where(row => words.All(word => row.Effect.Contains(word, StringComparison.OrdinalIgnoreCase) || row.Dictionary.Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        updating = true;
        Effects.ItemsSource = shown;
        updating = false;
        EffectCount.Text = $"{shown.Count:N0} of {effects.Count:N0} effects";
        ShowPicked();
    }

    void ShowPicked()
    {
        updating = true;
        var picked = Effects.Items.OfType<EffectRow>().FirstOrDefault(IsShown);
        if (picked != Effects.SelectedItem as EffectRow)
        {
            Effects.SelectedItem = picked;
            if (picked != null)
                Effects.ScrollIntoView(picked);
        }
        updating = false;
    }

    bool IsShown(EffectRow row) =>
        row.Effect.Equals(project.Effect, StringComparison.OrdinalIgnoreCase) && row.Dictionary.Equals(project.Dictionary, StringComparison.OrdinalIgnoreCase);

    void EffectFilter_Changed(object sender, TextChangedEventArgs e) => ListEffects();

    void Effects_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Effects.SelectedItem is not EffectRow row || IsShown(row))
            return;
        bool lost = project.Changes != First.Changes;
        layer = null;
        Edit(project with { Dictionary = row.Dictionary, Effect = row.Effect, Changes = First.Changes });
        Status.Text = $"Started from {row.Effect}.{(lost ? " Undo brings back what you had." : "")}";
    }

    // ------------------------------------------------------------------ showing

    // Everything after a change of the project or the picked layer.
    void ShowProject()
    {
        parts = Gta6ParticleAddon.Parts(DictionaryOf(project.Dictionary), project.Effect, project.Changes);
        var found = Gta6ParticleAddon.Layers(Gta6ParticleEdit.FindEffect(DictionaryOf(project.Dictionary), project.Effect));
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
        ShowPicked();
        ShowSettings();
        ShowNotes();
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        RefreshPreview();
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
        var notes = new List<string>();
        if (Gta6ParticlePreview.NotShown(parts) is { Count: > 0 } missing)
            notes.Add($"Not in the preview: {string.Join(", ", missing)}.");
        if (parts.Effect.SetByTheGame is { Count: > 0 } values)
            notes.Add($"The game itself sets {string.Join(", ", values)} while it plays, so from the console it may look different.");
        PreviewNotes.Text = string.Join(" ", notes);
        PreviewNotes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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

    // A field being typed in keeps its text when the effect is changed from outside.
    void Write(TextBox box, string text)
    {
        if (!fromOutside || !box.IsKeyboardFocused)
            box.Text = text;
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
        changed = true;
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
        if (!changed)
            return true;
        var answer = AppMessageBox.Show(this, $"Save the changes to {project.Name}?", BuilderName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveProject(path);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!LeaveProject())
            return;
        var dialog = new OpenFileDialog { Title = "Open a particle project", Filter = ProjectFilter };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var opened = Gta6ParticleProject.Load(File.ReadAllText(dialog.FileName));
            // Fails for an effect or a layer this game doesn't have, before anything is replaced.
            Gta6ParticleAddon.Parts(DictionaryOf(opened.Dictionary), opened.Effect, opened.Changes);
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
        await job.Run($"Building {made.Name}", async (_, cancellation) =>
        {
            built = await Task.Run(() =>
            {
                Gta6ParticleInstaller.RequireNewName(gameFolder, keys, made.Name);
                var (data, flags) = Gta6ParticleInstaller.Extract(gameFolder, keys, made.Dictionary);
                return made.Build(data, flags);
            }, cancellation);
            job.WriteAll(built.Log);
        });
        return built;
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (await Build() is not { } built || !ClipDictionaryOutput.ConfirmCopy(this, gameFolder, Archive))
            return;
        string label = project.Label ?? project.Name;
        if (await job.Run($"Installing {built.Dictionary}", async (progress, cancellation) =>
            {
                await ClipDictionaryOutput.CopyArchive(gameFolder, Archive, progress, cancellation);
                progress.Report(new($"Adding {built.Dictionary} to {Archive}", 0.9));
                string mods = Path.Combine(gameFolder, ModsFolder.FolderName);
                job.WriteAll(await Task.Run(() => Gta6ParticleInstaller.Install(mods, keys, built, label), cancellation));
            }))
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
            PauseButton.Focus();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (job.IsRunning)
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
            (ModifierKeys.None, Key.Space) => Pause_Click,
            (ModifierKeys.None, Key.R) => PlayAgain_Click,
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
        Editor.IsEnabled = InstallButton.IsEnabled = ExportButton.IsEnabled = !busy && effects.Count > 0;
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
