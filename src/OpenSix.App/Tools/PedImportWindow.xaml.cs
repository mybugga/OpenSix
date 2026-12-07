using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;

namespace OpenSix.App.Tools;

/// <summary>
/// Import GTA V Ped (GTA VI): reads a GTA V ped and a GTA VI ped, shows the plan (each source part and the entries it
/// replaces, each row with a check box), then imports in a worker thread with progress and cancel, writing in place into
/// copies under the mods folder (<see cref="Gta6PedImporter"/>), and can undo every import.
/// </summary>
public partial class PedImportWindow : Window
{
    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly ObservableCollection<PlanRow> rows = [];
    Gta6PedSource? source;
    Gta6PedTarget? target;
    CancellationTokenSource? running;

    /// <summary>A row of the plan as listed: a check box bound to the row's <see cref="Gta6ImportRow.Enabled"/>.</summary>
    public sealed class PlanRow(Gta6ImportRow row) : INotifyPropertyChanged
    {
        public Gta6ImportRow Row { get; } = row;
        public bool Enabled
        {
            get => Row.Enabled;
            set
            {
                Row.Enabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
            }
        }
        public string Kind => InterfaceLocalization.Text($"Ui.PedImport.Kind.{Row.Kind}");
        public string Source => Row.Source;
        public string Target => Row.Target;
        public string Note => Row.Note;
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public PedImportWindow(string gameFolder, Rpf9Keys keys)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.keys = keys;
        Plan.ItemsSource = rows;
        ModsBox.Text = Path.Combine(gameFolder, "mods");
        UninstallButton.IsEnabled = File.Exists(Path.Combine(ModsBox.Text, Gta6ImportManifest.FileName));
    }

    void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = InterfaceLocalization.Text("Ui.PedImport.ChooseSource") };
        if (dialog.ShowDialog(this) == true)
            SourceBox.Text = dialog.FolderName;
    }

    void BrowseSourceFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = InterfaceLocalization.Text("Ui.PedImport.ChooseSource"), Filter = "GTA V drawable dictionaries (*.ydd)|*.ydd" };
        if (dialog.ShowDialog(this) == true)
            SourceBox.Text = dialog.FileName;
    }

    void BrowseMods_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = InterfaceLocalization.Text("Ui.PedImport.Mods") };
        if (dialog.ShowDialog(this) == true)
        {
            ModsBox.Text = dialog.FolderName;
            UninstallButton.IsEnabled = File.Exists(Path.Combine(ModsBox.Text, Gta6ImportManifest.FileName));
        }
    }

    // A target typed as "jason" or "lucia" is the story player; anything else a ped model name.
    string TargetModel() => TargetBox.Text.Trim().ToLowerInvariant() switch
    {
        "" or "jason" => Gta6PedAssembly.JasonModel,
        "lucia" => Gta6PedAssembly.LuciaModel,
        var model => model,
    };

    async void Analyse_Click(object sender, RoutedEventArgs e)
    {
        string path = SourceBox.Text.Trim();
        if (path.Length == 0 || !File.Exists(path) && !Directory.Exists(path))
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.PedImport.NoSource"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string model = TargetModel();
        bool all = OutfitBox.SelectedIndex == 0;
        rows.Clear();
        ImportButton.IsEnabled = false;
        Log.Clear();
        await Run(InterfaceLocalization.Text("Ui.PedImport.Reading"), async (progress, cancellation) =>
        {
            var (readSource, readTarget, plan) = await Task.Run(() =>
            {
                var scanned = Gta6PedSource.Scan(path);
                var names = Rpf9Names.TryLoad(Rpf9Names.DefaultFile);
                var ped = Gta6PedImporter.ReadTarget(gameFolder, keys, names, model, all, progress);
                int? tone = Gta6PedImporter.SkinColour(scanned) is { } colour ? Gta6PedImporter.NearestSkinTone(colour) : null;
                return (scanned, ped, Gta6PedImportPlan.Build(scanned, ped, tone));
            }, cancellation);
            source = readSource;
            target = readTarget;
            foreach (var row in plan)
                rows.Add(new PlanRow(row));
            Log.Text = $"{readSource.Name}: {readSource.Components.Count} components; {model}: {readTarget.Parts.Count} garments, {readTarget.Grooms.Count} grooms.";
        });
        UpdateSummary();
    }

    void Row_Checked(object sender, RoutedEventArgs e) => UpdateSummary();

    void UpdateSummary()
    {
        int enabled = rows.Count(row => row.Enabled);
        Summary.Text = rows.Count == 0 ? "" : string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.PedImport.Planned"), enabled, rows.Count);
        ImportButton.IsEnabled = enabled > 0 && running == null;
    }

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (source == null || target == null)
            return;
        string mods = ModsBox.Text.Trim();
        var plan = rows.Select(row => row.Row).ToList();
        Gta6ImportResult? result = null;
        bool finished = await Run(InterfaceLocalization.Text("Ui.PedImport.Importing"), async (progress, cancellation) =>
        {
            var names = Rpf9Names.TryLoad(Rpf9Names.DefaultFile);
            result = await Task.Run(() => Gta6PedImporter.Import(source, target, plan, gameFolder, mods, keys, names, progress, cancellation), cancellation);
        });
        if (result == null)
        {
            if (!finished)
                Status.Text = InterfaceLocalization.Text("Ui.PedImport.Cancelled");
            return;
        }
        Log.Text = string.Join(Environment.NewLine, result.Log.Concat(result.Failures.Select(failure => "! " + failure)));
        string summary = string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.PedImport.Done"), result.Elapsed.TotalSeconds,
            result.EntriesWritten, result.TexturesWritten, result.Failures.Count);
        Status.Text = summary;
        UninstallButton.IsEnabled = true;
        AppMessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine +
            InterfaceLocalization.Text(result.Verified ? "Ui.PedImport.Verified" : "Ui.PedImport.NotVerified"), Title, MessageBoxButton.OK,
            result.Verified && result.Failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        string mods = ModsBox.Text.Trim();
        if (AppMessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.PedImport.ConfirmUninstall"), mods), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        Gta6ImportResult? result = null;
        await Run(InterfaceLocalization.Text("Ui.PedImport.Uninstalling"), async (progress, cancellation) =>
            result = await Task.Run(() => Gta6PedImporter.Uninstall(gameFolder, mods, progress, cancellation), cancellation));
        if (result == null)
            return;
        Log.Text = string.Join(Environment.NewLine, result.Log);
        Status.Text = string.Format(CultureInfo.CurrentCulture, InterfaceLocalization.Text("Ui.PedImport.Uninstalled"), result.Elapsed.TotalSeconds);
        UninstallButton.IsEnabled = File.Exists(Path.Combine(mods, Gta6ImportManifest.FileName));
    }

    // Runs a step with the progress bar and Cancel button; false when it was cancelled or failed (the error shown).
    async Task<bool> Run(string message, Func<IProgress<Gta6ImportProgress>, CancellationToken, Task> work)
    {
        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        SetBusy(true);
        Status.Text = message;
        Progress.Value = 0;
        var progress = new Progress<Gta6ImportProgress>(report =>
        {
            Status.Text = report.Message;
            Progress.Value = Math.Clamp(report.Fraction, 0, 1);
        });
        try
        {
            await work(progress, cancellation.Token);
            Progress.Value = 1;
            return true;
        }
        catch (OperationCanceledException)
        {
            Status.Text = InterfaceLocalization.Text("Ui.PedImport.Cancelled");
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            Status.Text = error.Message;
            AppMessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            running = null;
            SetBusy(false);
        }
    }

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        AnalyseButton.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy && rows.Any(row => row.Enabled);
        UninstallButton.IsEnabled = !busy && File.Exists(Path.Combine(ModsBox.Text.Trim(), Gta6ImportManifest.FileName));
        Plan.IsEnabled = !busy;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => running?.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e) => running?.Cancel();
}
