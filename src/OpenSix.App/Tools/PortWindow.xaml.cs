using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// Ports GTA V clothes, weapons or props to GTA VI: shows what a mod holds, ports it on trial, and installs it into the mods
/// folder only when told to. What differs between them is their <see cref="Gta6PortKind"/>, which calls the porters as the
/// command line does; its options and texts (<c>Ui.Port.*</c>) go by the command line's names.
/// </summary>
public partial class PortWindow : Window
{
    // One install at a time over all these windows: they change the same archives.
    static PortWindow? changing;
    bool cancellable;

    readonly Gta6PortKind kind;
    readonly Gta6PortPlace place;
    readonly ToolJob job;
    readonly Action<string> addToPackage;
    readonly List<Func<(string Option, string Value)?>> chosen = [];
    readonly TextBox? nameBox;
    List<FoundRow> found = [];
    string? lookedAt, suggestedName;
    (Gta6PortSetup Setup, string Files, Gta6PortResult Result)? ported;

    /// <summary>A thing in the mod, ticked when it is to be ported. A tick the user sets or takes away is told to <paramref name="picked"/>.</summary>
    sealed class FoundRow(Gta6PortItem item, Action<FoundRow> picked) : INotifyPropertyChanged
    {
        bool isChosen = true;

        public event PropertyChangedEventHandler? PropertyChanged;

        public Gta6PortItem Item => item;

        // What screen readers call the row.
        public override string ToString() => item.Name;

        public bool Chosen
        {
            get => isChosen;
            set
            {
                Tick(value);
                picked(this);
            }
        }

        public void Tick(bool on)
        {
            isChosen = on;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Chosen)));
        }
    }

    /// <summary>An option's value and what it is called.</summary>
    sealed record Named(string Value, string Text)
    {
        public override string ToString() => Text;
    }

    /// <param name="addToPackage">Puts a finished pack into the package builder.</param>
    public PortWindow(string gameFolder, Rpf9Keys keys, AppSettings settings, Gta6PortKind kind, Action<string> addToPackage)
    {
        InitializeComponent();
        this.addToPackage = addToPackage;
        this.kind = kind;
        // The GTA V keys open in the app, else the ones saved for GTA V.
        var gtavKeys = KeyStore.Current ?? (GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var saved) ? saved : null);
        place = new(gameFolder, Path.Combine(gameFolder, ModsFolder.FolderName), keys, gtavKeys);
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy) { NoLongerCancellable = () => CancelButton.IsEnabled = false };
        Preview.Say = Text;
        Preview.ApplySettings(settings, kind.AlphaShows);
        Preview.Started += ShowPreview;
        Title = Text("Title");
        Notice.Text = Text("Notice");
        Status.Text = Text("Start");
        InstalledTitle.Text = Text("Installed");
        FieldHint.SetText(SourceBox, Text("SourceHint"));
        FieldHint.SetText(Installed, Text("NoneInstalled"));
        FieldHint.SetText(Found, Text("Start"));
        foreach (var field in kind.Fields)
            if (AddField(field) is TextBox box && field.Option == "name")
                nameBox = box;
        RefreshInstalled();
    }

    // ------------------------------------------------------------------ texts

    // A text of this kind, or the one all kinds share; null when there is neither.
    string? Find(string key) => (Application.Current.TryFindResource($"Ui.Port.{kind.Id}.{key}") ?? Application.Current.TryFindResource($"Ui.Port.{key}")) as string;

    string Text(string key, params object[] values) => string.Format(Find(key) ?? key, values);

    string Plain(string line) => Gta6PortKind.Plain(line, Find);

    // ------------------------------------------------------------------ options

    Control AddField(Gta6PortField field)
    {
        var form = field.More ? MoreOptions : Options;
        if (field.More)
            MoreExpander.Visibility = Visibility.Visible;
        int row = form.RowDefinitions.Count;
        form.RowDefinitions.Add(new RowDefinition());
        var control = Editor(field);
        control.ToolTip = Find(field.Option + ".Tip");
        ToolTipService.SetShowDuration(control, 60000);
        Grid.SetRow(control, row);
        form.Children.Add(control);
        if (field.Input == Gta6PortInput.Flag)
        {
            Grid.SetColumnSpan(control, 3);
            return control;
        }
        var label = new TextBlock { Text = Text(field.Option), Style = (Style)FindResource("FieldLabel") };
        Grid.SetRow(label, row);
        form.Children.Add(label);
        Grid.SetColumn(control, 1);
        if (field.Input is not (Gta6PortInput.Folder or Gta6PortInput.File))
        {
            Grid.SetColumnSpan(control, 2);
            return control;
        }
        var browse = new Button { Content = Text(field.Input == Gta6PortInput.File ? "File" : "Folder"), Height = 22, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(4, 6, 0, 0) };
        browse.Click += (_, _) => BrowseInto((TextBox)control, field);
        Grid.SetRow(browse, row);
        Grid.SetColumn(browse, 2);
        form.Children.Add(browse);
        return control;
    }

    // The control of an option, which gives its choice to `chosen`.
    Control Editor(Gta6PortField field)
    {
        switch (field.Input)
        {
            case Gta6PortInput.Flag:
                var flag = new CheckBox { Content = Text(field.Option), Style = (Style)FindResource("Option") };
                flag.Checked += (_, _) => Changed();
                flag.Unchecked += (_, _) => Changed();
                chosen.Add(() => flag.IsChecked == true ? (field.Option, "") : null);
                return flag;
            case Gta6PortInput.Choice or Gta6PortInput.OneFlag:
                var choice = new ComboBox { Style = (Style)FindResource("FieldCombo") };
                choice.Items.Add(new Named("", Text(field.Option + ".Auto")));
                foreach (string value in field.Values)
                    choice.Items.Add(new Named(value, Find($"{field.Option}.{value}") ?? value));
                choice.SelectedIndex = 0;
                choice.SelectionChanged += (_, _) => Changed();
                chosen.Add(() => choice.SelectedItem is not Named { Value.Length: > 0 } value ? null
                    : field.Input == Gta6PortInput.OneFlag ? (value.Value, "") : (field.Option, value.Value));
                return choice;
            case Gta6PortInput.Suggestion:
                var suggestions = new ComboBox { Style = (Style)FindResource("FieldEditCombo"), IsEditable = true, ItemsSource = field.Values };
                suggestions.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Changed()));
                FieldHint.SetText(suggestions, Text(field.Option + ".Hint"));
                chosen.Add(() => Typed(field.Option, suggestions.Text));
                return suggestions;
            default:
                var box = new TextBox { Style = (Style)FindResource("Field"), VerticalContentAlignment = VerticalAlignment.Center };
                if (field.Input == Gta6PortInput.Folder && place.GtavKeys != null)
                    box.Text = GtavAudioFolder.FindInstalled() ?? "";
                box.TextChanged += (_, _) => Changed();
                FieldHint.SetText(box, Text(field.Option + ".Hint"));
                chosen.Add(() => Typed(field.Option, box.Text));
                return box;
        }
    }

    static (string, string)? Typed(string option, string text) => text.Trim() is { Length: > 0 } value ? (option, value) : null;

    Gta6PortSetup Setup()
    {
        var options = chosen.Select(option => option()).OfType<(string Option, string Value)>().ToDictionary(option => option.Option, option => option.Value);
        if (found.Any(row => !row.Chosen))
            options[kind.Pick.Option] = string.Join(',', found.Where(row => row.Chosen).Select(row => row.Item.Name));
        return new(SourceBox.Text.Trim(), options);
    }

    // ------------------------------------------------------------------ source

    async void SetSource(string path)
    {
        SourceBox.Text = path;
        await Look();
    }

    void Source_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SourceBox.Text.Trim() != lookedAt)
            ShowFound([]);
        Changed();
    }

    /// <summary>Lists what the mod holds, all of it ticked.</summary>
    async Task<bool> Look()
    {
        var setup = Setup();
        lookedAt = null;
        ShowFound([]);
        IReadOnlyList<Gta6PortItem> items = [];
        var notes = new List<string>();
        if (!await job.Run(Text("Looking", Path.GetFileName(Path.TrimEndingDirectorySeparator(setup.Source))), async (_, _) =>
            items = await Task.Run(() => InPlainWords(() => kind.Find(setup, place, notes)))))
            return false;
        Result.Text = Paragraphs(notes);
        if (items.Count == 0)
        {
            Status.Text = Text("NothingFound");
            return false;
        }
        lookedAt = setup.Source;
        ShowFound([.. items.Select(item => new FoundRow(item, Picked))]);
        SuggestName(setup.Source);
        Status.Text = Text("Ready");
        Changed();
        return true;
    }

    // The name follows the mod's until the user types another.
    void SuggestName(string source)
    {
        if (nameBox == null || kind.SuggestedName(source) is not { } name)
            return;
        if (nameBox.Text.Length == 0 || nameBox.Text == suggestedName)
            nameBox.Text = name;
        suggestedName = name;
    }

    void ShowFound(List<FoundRow> rows)
    {
        Found.ItemsSource = found = rows;
        AllButton.IsEnabled = rows.Count > 1;
        PickHint.Text = rows.Count > 1 ? Text(kind.Pick.Several ? "PickSeveral" : "PickOne") : "";
    }

    // Ports that can't take some of a mod take all of it, or the one clicked.
    void Picked(FoundRow picked)
    {
        if (!kind.Pick.Several)
            foreach (var row in found)
                row.Tick(row == picked);
        Changed();
    }

    void All_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in found)
            row.Tick(true);
        Changed();
    }

    void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        string files = string.Join(';', kind.Extensions.Select(extension => "*" + extension));
        var dialog = new OpenFileDialog { Title = Text("ChooseMod"), Filter = $"{Text("ModFiles")} ({files})|{files}|{Text("AllFiles")} (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            SetSource(dialog.FileName);
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("ChooseMod") };
        if (dialog.ShowDialog(this) == true)
            SetSource(dialog.FolderName);
    }

    void BrowseInto(TextBox box, Gta6PortField field)
    {
        if (field.Input == Gta6PortInput.File)
        {
            string files = string.Join(";", field.Values.Select(extension => "*" + extension));
            var chooser = new OpenFileDialog { Title = Text(field.Option), Filter = $"{files}|{files}" };
            if (chooser.ShowDialog(this) == true)
                box.Text = chooser.FileName;
            return;
        }
        var dialog = new OpenFolderDialog { Title = Text("ChooseFolder"), InitialDirectory = Directory.Exists(box.Text) ? box.Text : "" };
        if (dialog.ShowDialog(this) == true)
            box.Text = dialog.FolderName;
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !job.IsRunning ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths || job.IsRunning)
            return;
        if (paths.Length > 1)
            Tell(Text("OneAtATime"));
        else
            SetSource(paths[0]);
    }

    // ------------------------------------------------------------------ port

    async void Port_Click(object sender, RoutedEventArgs e)
    {
        if (SourceBox.Text.Trim().Length == 0)
        {
            Tell(Text("Start"));
            return;
        }
        if (lookedAt != SourceBox.Text.Trim() && !await Look())
            return;
        if (!found.Any(row => row.Chosen))
        {
            Tell(Text("NothingChosen"));
            return;
        }
        var setup = Setup();
        Forget();
        Result.Text = "";
        string files = "";
        Gta6PortResult? result = null;
        var tell = Preview.Begin();
        cancellable = true;
        bool done = await job.Run(Text("Porting", Path.GetFileName(Path.TrimEndingDirectorySeparator(setup.Source))), async (_, cancellation) =>
        {
            (files, result) = await Task.Run(() => InPlainWords(() => (setup.Files(), kind.Port(setup, place, stage =>
            {
                cancellation.ThrowIfCancellationRequested();
                tell(stage);
            }))));
            cancellation.ThrowIfCancellationRequested();
        });
        cancellable = false;
        if (!done || result == null)
            return;
        job.WriteAll(result.Problem == null ? result.Lines : [.. result.Lines, result.Problem]);
        Result.Text = Report(result);
        ported = (setup, files, result);
        InstallButton.IsEnabled = AddToPackageButton.IsEnabled = true;
        Status.Text = Text("Ported");
        CheckCurrent();
    }

    void ShowPreview()
    {
        if (PreviewBox.Visibility == Visibility.Visible)
            return;
        PreviewBox.Visibility = Visibility.Visible;
        PreviewRow.Height = new GridLength(6, GridUnitType.Star);
        PreviewRow.MinHeight = 160;
        PreviewSplitter.Height = new GridLength(6);
    }

    // What has to be decided or known comes first, the measurements after it.
    string Report(Gta6PortResult result)
    {
        var lines = result.Lines.ToLookup(kind.Matters);
        var telling = result.Problem == null ? lines[true] : lines[true].Prepend(result.Problem);
        return Paragraphs([Text("ToKnow"), .. telling.DefaultIfEmpty(Text("NothingToKnow")), Text("Details"), .. lines[false]]);
    }

    string Paragraphs(IEnumerable<string> lines) => string.Join(Environment.NewLine + Environment.NewLine, lines.Select(Plain));

    // What a porter refuses is said with this window's names of the options.
    T InPlainWords<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception error) when (error is (InvalidDataException or InvalidOperationException or NotSupportedException) and not Gta6LoaderException && Dispatcher.Invoke(() => Plain(error.Message)) is { } plain && plain != error.Message)
        {
            throw new InvalidOperationException(plain, error);
        }
    }

    // What was ported is no longer what is chosen: it has to be ported again before it can be installed.
    void Changed()
    {
        if (ported is { } last && last.Setup.Choices != Setup().Choices)
            Forget(Text("Stale"));
    }

    // The same for the mod's files, which can only be changed outside.
    void CheckCurrent()
    {
        if (ported is not { } last)
            return;
        string? files = null;
        try
        {
            files = last.Setup.Files();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        if (files != last.Files || (last.Result.Pack is { } pack && !File.Exists(pack)))
            Forget(Text("Stale"));
        else
            Changed();
    }

    void Forget(string? why = null)
    {
        ported = null;
        InstallButton.IsEnabled = AddToPackageButton.IsEnabled = false;
        if (why != null)
            Status.Text = why;
    }

    void Window_Activated(object? sender, EventArgs e)
    {
        GameOpen.Visibility = ModsFolder.FindRunningRunner() == null ? Visibility.Collapsed : Visibility.Visible;
        if (!job.IsRunning)
            CheckCurrent();
    }

    // ------------------------------------------------------------------ package

    // In a folder of its own, so the next port doesn't change what the package holds.
    async void AddToPackage_Click(object sender, RoutedEventArgs e)
    {
        CheckCurrent();
        if (ported is not { } last)
            return;
        string folder = Path.Combine(Path.GetTempPath(), "OpenSix", "PackageBuilder", "packs", Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, (last.Setup["name"] is { } name ? Gta6PortSource.ModelName(name) : Gta6ClothingPort.PackName(last.Setup.Source)) + kind.PackExtension);
        cancellable = true;
        bool done = await job.Run(Text("MakingPack"), async (_, cancellation) =>
        {
            var lines = await Task.Run(() => InPlainWords(() =>
            {
                Directory.CreateDirectory(folder);
                return kind.MakePack(last.Setup, last.Result, place, file, _ => cancellation.ThrowIfCancellationRequested());
            }));
            cancellation.ThrowIfCancellationRequested();
            job.WriteAll(lines);
            if (lines.Where(kind.Matters).ToList() is { Count: > 0 } telling)
                Result.Text = Paragraphs([Text("InPack"), .. telling]);
        });
        cancellable = false;
        if (!done)
            return;
        Status.Text = Text("PackAdded");
        addToPackage(file);
    }

    // ------------------------------------------------------------------ install

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        CheckCurrent();
        if (ported == null || !MayChange() || !Ask(Text("ConfirmInstall")))
            return;
        // The question may have stood there for a while.
        CheckCurrent();
        if (ported is not { } last || !MayChange())
            return;
        if (await Change(Text("Installing"), (progress, cancellation) => kind.Install(last.Setup, last.Result, place, progress, cancellation),
            () => InstalledNow(kind.InstalledFrom(last.Setup, place.Mods))))
            Status.Text = Text("Done");
    }

    async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Installed.SelectedItem is Gta6PortedItem item && MayChange() && Ask(Text("ConfirmUninstall", item.Name)) && MayChange() &&
            await Change(Text("Uninstalling", item.Name), (progress, cancellation) => kind.Uninstall(item.Name, place, progress, cancellation),
                () => Text("Uninstalled", item.Name)))
            Status.Text = Text("Uninstalled", item.Name);
    }

    bool MayChange()
    {
        if (ModsFolder.FindRunningRunner() == null && changing == null)
            return true;
        Tell(Text(changing == null ? "GameRuns" : "OtherInstall"));
        return false;
    }

    // What was installed and how it is used in the game.
    string InstalledNow(IReadOnlyList<Gta6PortedItem> items)
    {
        const int shown = 8;
        List<string> lines = [Text("InstalledNow"), .. items.Take(shown).Select(item => $"{item.Name}: {item.What}")];
        if (items.Count > shown)
            lines.Add(Text("AndMore", items.Count - shown));
        if (items.FirstOrDefault(item => item.Uses.Count > 0) is { } first)
            lines.AddRange([Text("HowTo"), Text("Use", first.Uses[0]), Text("UseMore")]);
        if (items.Any(item => item.Uses.Count == 0))
            lines.Add(Text("InPlace"));
        return Paragraphs([.. lines, Text("InLog")]);
    }

    async Task<bool> Change(string message, Func<IProgress<Gta6ImportProgress>, CancellationToken, IReadOnlyList<string>> work, Func<string> report)
    {
        changing = this;
        try
        {
            cancellable = Cancellable();
            return await job.Run(message, async (progress, cancellation) =>
            {
                var lines = await Task.Run(() => InPlainWords(() => work(progress, cancellation)));
                job.WriteAll(lines);
                Result.Text = report();
            });
        }
        finally
        {
            changing = null;
            cancellable = false;
            RefreshInstalled();
        }
    }

    // Damaged lists are reported by the change itself.
    bool Cancellable()
    {
        try
        {
            return kind.Cancellable(place.Mods);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void RefreshInstalled()
    {
        try
        {
            Installed.ItemsSource = Directory.Exists(place.Mods) ? kind.Installed(place.Mods) : [];
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Status.Text = error.Message;
        }
    }

    void Installed_SelectionChanged(object sender, SelectionChangedEventArgs e) => UninstallButton.IsEnabled = Installed.SelectedItem != null && !job.IsRunning;

    // ------------------------------------------------------------------ window

    void Tell(string message) => AppMessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    bool Ask(string question) => AppMessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy && cancellable;
        PortButton.IsEnabled = Form.IsEnabled = Found.IsEnabled = Installed.IsEnabled = !busy;
        AllButton.IsEnabled = !busy && found.Count > 1;
        InstallButton.IsEnabled = AddToPackageButton.IsEnabled = !busy && ported != null;
        UninstallButton.IsEnabled = !busy && Installed.SelectedItem != null;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        job.Cancel();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    // An install that is cut off leaves the mods folder half changed.
    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (changing != this)
            return;
        e.Cancel = true;
        Tell(Text("StillChanging"));
    }
}
