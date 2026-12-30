using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gltf;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Tools;

namespace OpenSix.App.Tools;

/// <summary>
/// Port Model to GTA VI: turns a GTA V ped (or an FBX/OBJ/glTF model with GTA V bone names) into a GTA VI addon ped
/// (<see cref="Gta6ModelPort"/>), and manages the model packs of the mods folder (<see cref="Gta6AddonInstaller"/>): one
/// <c>.o6ped</c> per model, installed and uninstalled like a dlc.rpf. Two modes: Quick Port (drop it, everything is set up)
/// and Advanced Port (every setting on one page). Beside both, a live preview shows the parts as they are built for the
/// game, on GTA VI's skeleton: Blender fits the model once, and each change of a setting only rebuilds the parts.
/// Blender (with Sollumz and PyMateria) does the import and the fit; Advanced Port checks it.
/// </summary>
public partial class ModelPorterWindow : Window
{
    readonly string gameFolder;
    readonly Rpf9Keys keys;
    readonly AppSettings settings;
    readonly ObservableCollection<PartRow> parts = [];
    CancellationTokenSource? running;
    BlenderStatus? blender;
    // A single-file ped's .ydd in the source folder (null for a ped with a file per part, or a model file).
    string? sourceDictionary;
    // Marker places for a new skeleton, kept from loaded settings (set in the settings file; the window has no editor for them).
    Dictionary<string, float[]>? markers;
    IReadOnlyList<Gta6FoundPed> foundPeds = [];
    bool choosingPed;
    bool settingDonor;
    // Live preview: one at a time; a change that needs no new fit waits for the running one instead of stopping it.
    readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    CancellationTokenSource? previewing;
    Task? previewTask;
    string? previewFitKey;
    bool previewAgain, applying, porting;
    readonly Dictionary<bool, Gta6Skeleton> bodies = [];
    Gta6BoneNames? boneNames;

    static readonly Dictionary<string, string> Kinds = new()
    {
        ["head"] = "Head", ["hair"] = "Hair", ["uppr"] = "Upper body", ["lowr"] = "Legs", ["feet"] = "Feet", ["hand"] = "Hands",
        ["teef"] = "Teeth", ["berd"] = "Beard", ["accs"] = "Accessory", ["task"] = "Gear", ["decl"] = "Decals", ["jbib"] = "Overshirt",
    };

    /// <summary>A part of the source as listed: its variant, kept layers and donor parts, edited in place.</summary>
    public sealed class PartRow : INotifyPropertyChanged
    {
        bool enabled;
        string variant = "a", layers = "", targets = "";
        public string Drawable { get; init; } = "";
        public IReadOnlyList<string> Variants { get; init; } = ["a"];
        public bool Enabled { get => enabled; set => Set(ref enabled, value, nameof(Enabled)); }
        public string Variant { get => variant; set => Set(ref variant, value, nameof(Variant)); }
        /// <summary>The part as the quick view lists it: "Head (head_000_r)".</summary>
        public string Label => Kinds.GetValueOrDefault(Drawable.Split('_')[0].ToLowerInvariant()) is { } kind ? $"{kind} ({Drawable})" : Drawable;
        /// <summary>Kept material layers, e.g. "3" or "0,1"; empty keeps all.</summary>
        public string Layers { get => layers; set => Set(ref layers, value, nameof(Layers)); }
        /// <summary>Donor parts, comma separated.</summary>
        public string Targets { get => targets; set => Set(ref targets, value, nameof(Targets)); }
        public event PropertyChangedEventHandler? PropertyChanged;

        void Set<T>(ref T field, T value, string name)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public Gta6PortPart ToPart() => new()
        {
            Drawable = Drawable,
            Variant = Variant,
            Enabled = Enabled,
            Layers = Layers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => int.Parse(l, CultureInfo.InvariantCulture)).ToArray() is { Length: > 0 } kept ? kept : null,
            Targets = [.. Targets.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        };

        public static PartRow From(Gta6PortPart part, IReadOnlyList<string>? variants = null) => new()
        {
            Drawable = part.Drawable,
            Variants = variants is { Count: > 0 } ? variants : [part.Variant],
            Enabled = part.Enabled,
            Variant = part.Variant,
            Layers = part.Layers is { Length: > 0 } kept ? string.Join(",", kept) : "",
            Targets = string.Join(", ", part.Targets),
        };
    }

    public ModelPorterWindow(string gameFolder, Rpf9Keys keys, AppSettings settings)
    {
        InitializeComponent();
        DonorBox.ItemsSource = Gta6PortSource.DonorChoices;
        this.gameFolder = gameFolder;
        this.keys = keys;
        this.settings = settings;
        PartsList.ItemsSource = parts;
        QuickPartsList.ItemsSource = parts;
        parts.CollectionChanged += (_, e) =>
        {
            foreach (PartRow row in e.NewItems ?? Array.Empty<PartRow>())
                row.PropertyChanged += (_, _) => SchedulePreview();
        };
        previewTimer.Tick += async (_, _) => await UpdatePreview();
        PreviewViewport.ApplySettings(settings);
        ModsBox.Text = Path.Combine(gameFolder, "mods");
        foreach (string found in BlenderRunner.Find())
            BlenderBox.Items.Add(found);
        BlenderBox.Text = settings.BlenderPath is { Length: > 0 } saved ? saved : BlenderBox.Items.Count > 0 ? (string)BlenderBox.Items[0] : "";
        RefreshPacks();
        ShowMode();
        ContentRendered += async (_, _) => await CheckBlender();
    }

    string Text(string key) => InterfaceLocalization.Text(key);

    string WorkFolder(string name) => Path.Combine(AppDataFolder.Path, "port", "work", name.Length > 0 ? name : "unnamed");

    // Where a source is imported and fitted (all its parts): one folder per source, whatever the model is named, so the
    // preview's fit serves the port too.
    static string FitFolder(Gta6PortOptions options) => Path.Combine(AppDataFolder.Path, "port", "fit",
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(
            Path.GetFullPath(options.Source).ToLowerInvariant() + "|" + options.SourceDictionary)))[..16]);

    void Write(string line) => Dispatcher.BeginInvoke(() =>
    {
        Log.AppendText(line + Environment.NewLine);
        Log.ScrollToEnd();
    });

    // ------------------------------------------------------------------ Blender

    async Task CheckBlender()
    {
        string path = BlenderBox.Text.Trim();
        BlenderStatusText.Text = Text("Ui.ModelPorter.Checking");
        SollumzStatus.Text = PyMateriaStatus.Text = "";
        try
        {
            blender = path.Length == 0 ? null : await Task.Run(() => BlenderRunner.ProbeAsync(path));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            blender = new BlenderStatus(path, null, null, false, error.Message);
        }
        PyMateriaHelp.Visibility = blender is { PyMateria: true } ? Visibility.Collapsed : Visibility.Visible;
        QuickBlenderBar.Visibility = blender is { Ready: true } ? Visibility.Collapsed : Visibility.Visible;
        BlenderSummary.Text = Text(blender is { Ready: true } ? "Ui.ModelPorter.BlenderReady" : "Ui.ModelPorter.BlenderNotReady");
        BlenderExpander.IsExpanded = blender is not { Ready: true };
        if (blender is { Ready: true })
            SchedulePreview();
        if (blender == null)
        {
            BlenderStatusText.Text = Text("Ui.ModelPorter.BlenderMissing");
            return;
        }
        BlenderStatusText.Text = blender.Version == null ? $"✗ {blender.Problem}"
            : blender.VersionOk ? $"✓ {blender.Version}" : $"✗ {blender.Version} ({string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.BlenderTooOld"), BlenderStatus.Minimum)})";
        SollumzStatus.Text = blender.Sollumz != null ? $"✓ {blender.Sollumz}" : $"✗ {Text("Ui.ModelPorter.SollumzMissing")}";
        PyMateriaStatus.Text = blender.PyMateria ? "✓" : $"✗ {Text("Ui.ModelPorter.PyMateriaMissing")}";
        if (blender.Version != null && settings.BlenderPath != path)
        {
            settings.BlenderPath = path;
            settings.Save();
        }
    }

    async void CheckBlender_Click(object sender, RoutedEventArgs e) => await CheckBlender();

    async void BrowseBlender_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Ui.ModelPorter.Blender"), Filter = "Blender (blender.exe)|blender.exe|*.exe|*.exe" };
        if (dialog.ShowDialog(this) != true)
            return;
        BlenderBox.Text = dialog.FileName;
        await CheckBlender();
    }

    async void InstallSollumz_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Ui.ModelPorter.InstallSollumz"), Filter = "Sollumz (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true)
            return;
        string path = BlenderBox.Text.Trim();
        await Run(Text("Ui.ModelPorter.InstallSollumz"), async (_, cancellation) =>
        {
            foreach (string line in await BlenderRunner.InstallSollumzAsync(path, dialog.FileName, cancellation))
                Write(line);
        });
        await CheckBlender();
    }

    void SollumzReleases_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(BlenderRunner.SollumzReleases) { UseShellExecute = true });

    bool BlenderReady()
    {
        if (blender is { Ready: true })
            return true;
        GoSetup_Click(this, new RoutedEventArgs());
        AppMessageBox.Show(this, Text("Ui.ModelPorter.SetupFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    // ------------------------------------------------------------------ options

    Gta6PortOptions Gather() => new()
    {
        Name = NameBox.Text.Trim(),
        Source = SourceBox.Text.Trim(),
        SourceDictionary = sourceDictionary,
        Body = BodyBox.SelectedIndex == 1 ? "female" : "male",
        Donor = DonorBox.Text.Trim(),
        FitTo = FitToBox.Text.Trim(),
        Scale = float.TryParse(ScaleBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) && scale > 0 ? scale : 1,
        Parts = [.. parts.Select(p => p.ToPart())],
        Fit = new Gta6PortFitOptions { PoseLimbs = PoseLimbsBox.IsChecked == true, Retarget = RetargetBox.IsChecked == true },
        Rig = new Gta6PortRigOptions { Mode = (Gta6PortRigMode)RigBox.SelectedIndex, Stiff = StiffBox.IsChecked == true, Markers = markers },
        Mesh = new Gta6PortMeshOptions
        {
            CutOut = CutOutBox.IsChecked == true,
            CutOutThreshold = float.TryParse(ThresholdBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float threshold) ? threshold : 0.5f,
            UniformTemplateElements = UniformBox.IsChecked == true,
            KeepToTemplateRegion = RegionBox.IsChecked == true,
            FitOverTemplate = FitOverBox.IsChecked == true,
            TransferWeights = WeightsBox.IsChecked == true,
            Simplify = SimplifyBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray() is { Length: > 0 } cells ? cells : null,
        },
        Textures = new Gta6PortTextureOptions
        {
            MaxSize = int.Parse(((ComboBoxItem)MaxSizeBox.SelectedItem).Content.ToString()!, CultureInfo.InvariantCulture),
            NormalMaps = (Gta6PortNormalMaps)NormalsBox.SelectedIndex,
            Material = (Gta6PortMaterial)MaterialBox.SelectedIndex,
        },
    };

    void Apply(Gta6PortOptions options)
    {
        NameBox.Text = QuickNameBox.Text = options.Name;
        SourceBox.Text = options.Source;
        sourceDictionary = options.SourceDictionary;
        BodyBox.SelectedIndex = options.Body == "female" ? 1 : 0;
        DonorBox.Text = options.Donor;
        FitToBox.Text = options.FitTo;
        ScaleBox.Text = options.Scale.ToString("0.##", CultureInfo.InvariantCulture);
        var variants = Gta6ModelPort.IsGtavPedFolder(options.Source)
            ? Gta6ModelPort.ScanSource(options.Source, options.SourceDictionary).ToDictionary(d => d.Drawable, d => d.Variants) : [];
        parts.Clear();
        foreach (var part in options.Parts)
            parts.Add(PartRow.From(part, variants.GetValueOrDefault(part.Drawable)));
        PoseLimbsBox.IsChecked = options.Fit.PoseLimbs;
        RetargetBox.IsChecked = options.Fit.Retarget;
        RigBox.SelectedIndex = (int)options.Rig.Mode;
        StiffBox.IsChecked = options.Rig.Stiff;
        markers = options.Rig.Markers;
        CutOutBox.IsChecked = options.Mesh.CutOut;
        ThresholdBox.Text = options.Mesh.CutOutThreshold.ToString(CultureInfo.InvariantCulture);
        UniformBox.IsChecked = options.Mesh.UniformTemplateElements;
        RegionBox.IsChecked = options.Mesh.KeepToTemplateRegion;
        FitOverBox.IsChecked = options.Mesh.FitOverTemplate;
        WeightsBox.IsChecked = options.Mesh.TransferWeights;
        SimplifyBox.Text = options.Mesh.Simplify is { } cells ? string.Join(",", cells.Select(c => c.ToString(CultureInfo.InvariantCulture))) : "";
        MaxSizeBox.SelectedIndex = options.Textures.MaxSize switch { >= 4096 => 0, >= 2048 => 1, >= 1024 => 2, _ => 3 };
        NormalsBox.SelectedIndex = (int)options.Textures.NormalMaps;
        MaterialBox.SelectedIndex = (int)options.Textures.Material;
    }

    void LoadOptions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Ui.ModelPorter.LoadOptions"), Filter = "Port options (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            Apply(Gta6PortOptions.Load(dialog.FileName));
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            AppMessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void SaveOptions_Click(object sender, RoutedEventArgs e)
    {
        var options = Gather();
        var dialog = new SaveFileDialog { Title = Text("Ui.ModelPorter.SaveOptions"), Filter = "Port options (*.json)|*.json", FileName = options.Name + ".json" };
        if (dialog.ShowDialog(this) == true)
            options.Save(dialog.FileName);
    }

    // ------------------------------------------------------------------ quick port (drop anything)

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = running == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (running != null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            return;
        e.Handled = true;
        ShowMode();
        await Detect(paths);
    }

    static readonly string ModelPatterns = string.Join(";", Gta6PortSource.ModelExtensions.Select(e => "*" + e));

    async void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Text("Ui.ModelPorter.ChooseFiles"),
            Multiselect = true,
            Filter = $"Models and peds|*.ydd;*.ytd;*.yft;*.ymt;*.rpf;{ModelPatterns};*{Gta6ModelPack.Extension}|*.*|*.*",
        };
        if (dialog.ShowDialog(this) == true)
            await Detect(dialog.FileNames);
    }

    async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("Ui.ModelPorter.ChooseFolder") };
        if (dialog.ShowDialog(this) == true)
            await Detect([dialog.FolderName]);
    }

    // Works out what was given and sets the port up for it: packs are installed, a ped gets its suggested settings, a
    // model file is imported to list its parts. False when nothing usable was found.
    async Task<bool> Detect(IReadOnlyList<string> paths)
    {
        Gta6PreparedSource? prepared = null;
        await Run(Text("Ui.ModelPorter.Detecting"), async (_, cancellation) =>
        {
            var gtavKeys = KeyStore.Current;
            prepared = await Task.Run(() => Gta6PortSource.Prepare(paths, WorkFolder("_dropped"), gtavKeys), cancellation);
            foreach (string note in prepared.Notes)
                Write(note);
        });
        switch (prepared?.Kind)
        {
            case Gta6PortSourceKind.Packs:
                await InstallPacks(prepared.Files);
                return true;
            case Gta6PortSourceKind.Model:
                SourceBox.Text = prepared.Files[0];
                NameBox.Text = QuickNameBox.Text = Gta6PortSource.ModelName(Path.GetFileNameWithoutExtension(prepared.Files[0]));
                Scan_Click(this, new RoutedEventArgs());
                AppMessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickModelFile"), Path.GetFileName(prepared.Files[0])),
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return true;
            case Gta6PortSourceKind.Peds:
                foundPeds = prepared.Peds;
                choosingPed = true;
                QuickPedBox.ItemsSource = foundPeds.Select(p => p.Name).ToList();
                QuickPedBox.SelectedIndex = 0;
                choosingPed = false;
                QuickPedLabel.Visibility = QuickPedBox.Visibility = foundPeds.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                return await Choose(foundPeds[0]);
            case null:
                return false;
            default:
                QuickResult.Visibility = Visibility.Collapsed;
                AppMessageBox.Show(this, Text("Ui.ModelPorter.NothingFound") + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, prepared.Notes),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
        }
    }

    async void QuickPed_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!choosingPed && QuickPedBox.SelectedIndex >= 0 && QuickPedBox.SelectedIndex < foundPeds.Count)
            await Choose(foundPeds[QuickPedBox.SelectedIndex]);
    }

    // The suggested settings for a found ped: its name, parts, scalp layer, a free donor, the parts mapped onto it.
    async Task<bool> Choose(Gta6FoundPed ped)
    {
        Gta6PortOptions? suggested = null;
        string mods = ModsBox.Text.Trim();
        await Run(Text("Ui.ModelPorter.Suggesting"), async (_, cancellation) =>
        {
            IReadOnlyList<Gta6InstalledPack> installed = Directory.Exists(mods) ? Gta6AddonInstaller.Load(mods).Packs : [];
            suggested = await Task.Run(() => Gta6PortSource.Suggest(ped, gameFolder, keys, installed), cancellation);
        });
        if (suggested == null)
            return false;
        Apply(suggested);
        QuickFound.Text = ped.Dictionary != null
            ? string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickSingleFile"), ped.Name, ped.Dictionary)
            : string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickComponents"), ped.Name);
        // The donors for the model's body to choose from (the suggested one chosen); any other can be typed in.
        settingDonor = true;
        QuickDonorBox.ItemsSource = Gta6PortSource.DonorChoices.Where(d => d.Body == suggested.Body).ToList();
        QuickDonorBox.Text = suggested.Donor;
        settingDonor = false;
        QuickDonorText.Text = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickDonor"), suggested.Donor);
        QuickResult.Visibility = Visibility.Visible;
        Write($"{ped.Name}: model {suggested.Name}, {suggested.Body}, based on {suggested.Donor}; parts " +
            string.Join(", ", suggested.Parts.Where(p => p.Enabled).Select(p => p.Drawable)) + ".");
        await UpdatePreview();
        return true;
    }

    async void QuickDonor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!settingDonor && QuickDonorBox.SelectedItem is Gta6DonorChoice choice)
            await ChangeDonor(choice.Model);
    }

    async void QuickDonor_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!settingDonor)
            await ChangeDonor(QuickDonorBox.Text.Trim());
    }

    // Another donor for the model: the parts mapped onto its own, the preview made again.
    async Task ChangeDonor(string donor)
    {
        if (donor.Length == 0 || string.Equals(donor, DonorBox.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            return;
        DonorBox.Text = donor;
        QuickDonorText.Text = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickDonor"), donor);
        if (await Remap())
        {
            Write($"Based on {donor} now.");
            SchedulePreview();
        }
    }

    async Task InstallPacks(IReadOnlyList<string> files)
    {
        string mods = ModsBox.Text.Trim();
        bool done = await Run(Text("Ui.ModelPorter.InstallPack"), async (progress, cancellation) =>
        {
            foreach (string file in files)
                foreach (string line in await Task.Run(() => Gta6AddonInstaller.Install(file, gameFolder, mods, keys, progress, cancellation), cancellation))
                    Write(line);
        });
        RefreshPacks();
        if (done)
            AppMessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.QuickPacksInstalled"), files.Count),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void QuickName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (NameBox.Text != QuickNameBox.Text)
            NameBox.Text = QuickNameBox.Text;
    }

    void Name_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (QuickNameBox != null && QuickNameBox.Text != NameBox.Text)
            QuickNameBox.Text = NameBox.Text;
    }

    // ------------------------------------------------------------------ modes

    void Mode_Checked(object sender, RoutedEventArgs e) => ShowMode();

    // The page of the chosen mode, and the buttons it uses: Advanced Port also loads, saves and builds packs.
    void ShowMode()
    {
        if (Tabs == null)
            return;
        bool advanced = AdvancedMode.IsChecked == true;
        Tabs.SelectedItem = advanced ? AdvancedTab : QuickTab;
        foreach (var button in new[] { LoadButton, SaveButton, BuildButton })
            button.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        PortButton.Visibility = Visibility.Visible;
    }

    void Installed_Click(object sender, RoutedEventArgs e)
    {
        RefreshPacks();
        Tabs.SelectedItem = PacksTab;
        foreach (var button in new[] { LoadButton, SaveButton, BuildButton, PortButton })
            button.Visibility = Visibility.Collapsed;
    }

    void Back_Click(object sender, RoutedEventArgs e) => ShowMode();

    void GoSetup_Click(object sender, RoutedEventArgs e)
    {
        AdvancedMode.IsChecked = true;
        ShowMode();
        BlenderExpander.IsExpanded = true;
        Dispatcher.BeginInvoke(() => BlenderExpander.BringIntoView(), DispatcherPriority.Loaded);
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => Log.Visibility = LogToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    void Option_Changed(object sender, RoutedEventArgs e) => SchedulePreview();

    void Option_LostFocus(object sender, RoutedEventArgs e) => SchedulePreview();

    // ------------------------------------------------------------------ live preview

    void SchedulePreview()
    {
        if (applying || previewTimer == null)
            return;
        previewTimer.Stop();
        previewTimer.Start();
    }

    async void RefreshPreview_Click(object sender, RoutedEventArgs e) => await UpdatePreview();

    // Fits the source once (every part, in Blender) and builds the chosen parts as the game gets them, then shows them on
    // GTA VI's skeleton. A change that keeps the fit only rebuilds the parts (seconds).
    async Task UpdatePreview()
    {
        previewTimer.Stop();
        var options = Gather();
        if (porting || running != null || blender is not { Ready: true } || !(Directory.Exists(options.Source) || File.Exists(options.Source)) ||
            options.Parts.Count == 0)
            return;
        string key = Gta6ModelPort.FitKey(options);
        if (previewTask != null)
        {
            // Done again once the running one ends; stopped first when it fits differently.
            if (previewFitKey != key)
                previewing?.Cancel();
            previewAgain = true;
            return;
        }
        // Quick Port maps newly ticked parts onto the template by itself.
        if (QuickMode.IsChecked == true && parts.Any(p => p.Enabled && p.Targets.Length == 0) && !await RemapQuietly(options))
            return;
        var chosen = options.Parts.Where(p => p.Enabled && p.Targets.Count > 0).ToList();
        if (chosen.Count == 0)
        {
            PreviewStatus.Text = Text("Ui.ModelPorter.PreviewNoParts");
            return;
        }
        using var cancellation = new CancellationTokenSource();
        previewing = cancellation;
        previewFitKey = key;
        previewTask = ShowPreview(options, cancellation.Token);
        try
        {
            await previewTask;
        }
        finally
        {
            previewTask = null;
            previewing = null;
            previewFitKey = null;
        }
        if (previewAgain)
        {
            previewAgain = false;
            await UpdatePreview();
        }
    }

    async Task ShowPreview(Gta6PortOptions options, CancellationToken cancellation)
    {
        var started = DateTime.Now;
        string work = FitFolder(options);
        bool female = options.Body == "female";
        var progress = new Progress<Gta6ImportProgress>(report =>
        {
            PreviewViewport.ShowLoading(Text("Ui.ModelPorter.PreviewFittingShort"));
            PreviewStatus.Text = Text("Ui.ModelPorter.PreviewFitting");
        });
        try
        {
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            PreviewViewport.ShowLoading(Text("Ui.ModelPorter.PreviewBuildingShort"));
            PreviewStatus.Text = Text("Ui.ModelPorter.PreviewBuilding");
            if (await Gta6ModelPort.FitAllAsync(options, gameFolder, keys, work, blender!.ExecutablePath, Write, progress, cancellation))
                Write("Fitted for the preview.");
            PreviewViewport.ShowLoading(Text("Ui.ModelPorter.PreviewBuildingShort"));
            PreviewStatus.Text = Text("Ui.ModelPorter.PreviewBuilding");
            var model = await Task.Run(() =>
            {
                var files = Gta6ModelPort.BuildPreview(options, gameFolder, keys, work, cancellation);
                boneNames ??= Gta6BoneNames.TryLoad(Gta6BoneNames.DefaultFile);
                if (!bodies.TryGetValue(female, out var body))
                    bodies[female] = body = Gta6PedAssembly.LoadBodySkeleton(gameFolder, keys, female ? Gta6ClipMatch.DefaultFemaleBody : Gta6ClipMatch.DefaultMaleBody);
                return PreviewModel(options.Name, body, files.SelectMany(f => f.Drawables), boneNames);
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
            PreviewViewport.ShowModel(model);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            var missing = options.Parts.Where(p => p.Enabled && p.Targets.Count == 0).Select(p => p.Drawable).ToList();
            PreviewStatus.Text = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.PreviewReady"), (DateTime.Now - started).TotalSeconds) +
                (missing.Count > 0 ? " " + string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.PreviewUnmapped"), string.Join(", ", missing)) : "");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or Win32Exception or FormatException or KeyNotFoundException)
        {
            PreviewStatus.Text = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.PreviewFailed"), error.Message);
            Write("Preview: " + error.Message);
        }
        finally
        {
            PreviewViewport.HideLoading();
        }
    }

    // The built parts bound to the body's skeleton, with the colour maps they embed (as the game reads them), shown as they
    // stand: the parts are built in the rest pose, and the viewport's skinning of converted parts gathers their vertices
    // out of sight, so the preview gives it no skeleton to pose.
    static AnimationModel PreviewModel(string name, Gta6Skeleton body, IEnumerable<Gta6Drawable> drawables, Gta6BoneNames? names)
    {
        var ped = Gta6PedAssembly.Assemble(name, body, drawables, names);
        var textures = new TextureLookup([]);
        foreach (var drawable in ped.Drawables)
        {
            if (drawable.EmbeddedTextures != null)
                textures.Add(drawable.EmbeddedTextures);
            foreach (var shader in drawable.Shaders)
                if (shader.DiffuseTexture is { } texture)
                    textures.FindComponent(texture, drawable, drawable);
        }
        return new AnimationModel(name.Length > 0 ? name : "model", ped.Drawables, textures, new OpenSix.Core.Formats.Gtav.Skeleton());
    }

    // The chosen parts onto the template's, without the busy state of a port.
    async Task<bool> RemapQuietly(Gta6PortOptions options)
    {
        try
        {
            var info = await Task.Run(() => Gta6ModelPort.DonorInfo(gameFolder, keys, options.Donor, options.Body == "female"));
            Gta6ModelPort.AutoMap(options, info.Parts);
            var byName = options.Parts.ToDictionary(p => p.Drawable);
            applying = true;
            foreach (var row in parts)
                row.Targets = string.Join(", ", byName[row.Drawable].Targets);
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            PreviewStatus.Text = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.PreviewFailed"), error.Message);
            return false;
        }
        finally
        {
            applying = false;
        }
    }

    // ------------------------------------------------------------------ model and parts

    void BrowseSourceFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("Ui.ModelPorter.Source") };
        if (dialog.ShowDialog(this) == true)
        {
            SourceBox.Text = dialog.FolderName;
            Scan_Click(sender, e);
        }
    }

    void BrowseSourceFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Ui.ModelPorter.Source"), Filter = $"Models ({ModelPatterns})|{ModelPatterns}" };
        if (dialog.ShowDialog(this) == true)
        {
            SourceBox.Text = dialog.FileName;
            Scan_Click(sender, e);
        }
    }

    // Lists the source's parts: a GTA V ped's drawables (the first of each kind chosen), or a model file's meshes (imported
    // in Blender to find them).
    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        string source = SourceBox.Text.Trim();
        if (Directory.Exists(source))
        {
            // Either layout, or a folder of peds: detected and set up as a drop is.
            await Detect([source]);
        }
        else if (File.Exists(source))
        {
            if (!BlenderReady())
                return;
            sourceDictionary = null;
            if (NameBox.Text.Trim().Length == 0)
                NameBox.Text = QuickNameBox.Text = Gta6PortSource.ModelName(Path.GetFileNameWithoutExtension(source));
            var options = Gather();
            await Run(Text("Ui.ModelPorter.Importing"), async (_, cancellation) =>
            {
                string work = WorkFolder(options.Name);
                await Gta6ModelPort.ImportAsync(options, work, blender!.ExecutablePath, Write, cancellation);
                var meshes = await Task.Run(() => GltfSkinnedReader.Read(Gta6ModelPort.SourceStem(work) + ".glb"), cancellation);
                parts.Clear();
                foreach (var mesh in meshes)
                    parts.Add(new PartRow { Drawable = mesh.Name, Enabled = true });
            });
            AdvancedMode.IsChecked = true;
        }
        else
            AppMessageBox.Show(this, Text("Ui.ModelPorter.NoSource"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // A part to import on its own (the import takes the chosen parts that have a donor part).
    static Gta6PortPart ForImport(Gta6PortPart part)
    {
        part.Enabled = true;
        if (part.Targets.Count == 0)
            part.Targets.Add("-");
        return part;
    }

    async void CheckDonor_Click(object sender, RoutedEventArgs e)
    {
        string donor = DonorBox.Text.Trim();
        bool female = BodyBox.SelectedIndex == 1;
        await Run(Text("Ui.ModelPorter.CheckDonor"), async (_, cancellation) =>
        {
            var info = await Task.Run(() => Gta6ModelPort.DonorInfo(gameFolder, keys, donor, female), cancellation);
            Write($"{info.Model}: {info.Outfits} outfit(s){(info.Outfits == 1 ? "" : " (one is best: the model wears one outfit)")}; its parts:");
            foreach (string part in info.Parts)
                Write("  " + part);
        });
    }

    async void AutoMap_Click(object sender, RoutedEventArgs e) => await Remap();

    // The chosen parts onto the donor's (by kind), the donor's other parts hidden.
    Task<bool> Remap()
    {
        var options = Gather();
        bool female = options.Body == "female";
        return Run(Text("Ui.ModelPorter.AutoMap"), async (_, cancellation) =>
        {
            var info = await Task.Run(() => Gta6ModelPort.DonorInfo(gameFolder, keys, options.Donor, female), cancellation);
            Gta6ModelPort.AutoMap(options, info.Parts);
            var byName = options.Parts.ToDictionary(p => p.Drawable);
            foreach (var row in parts)
                row.Targets = string.Join(", ", byName[row.Drawable].Targets);
            Write($"Mapped to {info.Model}'s {info.Parts.Count} parts (a template part may take more than one drawable's place).");
        });
    }

    async void Lineup_Click(object sender, RoutedEventArgs e)
    {
        var options = Gather();
        if (!BlenderReady() || !Gta6ModelPort.IsGtavPedFolder(options.Source))
            return;
        var chosen = options.Parts.Where(p => p.Enabled).ToList();
        if (chosen.Count == 0)
            chosen = options.Parts;
        await Run(Text("Ui.ModelPorter.Lineup"), async (_, cancellation) =>
            ShowPicture(await Gta6ModelPort.RenderLineupAsync(options.Source, chosen, WorkFolder(options.Name), blender!.ExecutablePath, Write, cancellation,
                options.SourceDictionary)));
    }

    // The selected drawable's material layers, each alone on the head (to choose the layers to keep).
    async void Layers_Click(object sender, RoutedEventArgs e)
    {
        if (PartsList.SelectedItem is not PartRow row || !BlenderReady())
            return;
        var options = Gather();
        var single = new Gta6PortOptions { Name = options.Name, Source = options.Source, SourceDictionary = options.SourceDictionary, Parts = [ForImport(row.ToPart())] };
        var head = parts.FirstOrDefault(p => p.Drawable.StartsWith("head_", StringComparison.OrdinalIgnoreCase));
        if (head != null && head != row)
            single.Parts.Add(ForImport(head.ToPart()));
        await Run(Text("Ui.ModelPorter.Layers"), async (_, cancellation) =>
        {
            string work = Path.Combine(WorkFolder(options.Name), "layers");
            await Gta6ModelPort.ImportAsync(single, work, blender!.ExecutablePath, Write, cancellation);
            ShowPicture(await Gta6ModelPort.RenderLayersAsync(work, row.Drawable, blender.ExecutablePath, Write, cancellation));
        });
    }

    void ShowPicture(string path) => Dispatcher.Invoke(() =>
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        new Window
        {
            Owner = this,
            Title = Path.GetFileName(path),
            Width = 1100,
            Height = 600,
            Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Image { Source = image, Stretch = System.Windows.Media.Stretch.Uniform } },
        }.Show();
    });

    // ------------------------------------------------------------------ porting

    bool Ready(Gta6PortOptions options)
    {
        string? problem = options.Name.Length == 0 ? Text("Ui.ModelPorter.NeedName")
            : !(Directory.Exists(options.Source) || File.Exists(options.Source)) ? Text("Ui.ModelPorter.NoSource")
            : !options.Parts.Any(p => p.Enabled && p.Targets.Count > 0) ? Text("Ui.ModelPorter.NeedParts")
            : null;
        if (problem != null)
            AppMessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return problem == null && BlenderReady();
    }

    async void BuildPack_Click(object sender, RoutedEventArgs e)
    {
        var options = Gather();
        if (!Ready(options))
            return;
        var dialog = new SaveFileDialog { Title = Text("Ui.ModelPorter.BuildPack"), Filter = $"Model pack (*{Gta6ModelPack.Extension})|*{Gta6ModelPack.Extension}", FileName = options.Name + Gta6ModelPack.Extension };
        if (dialog.ShowDialog(this) != true)
            return;
        await Port(options, dialog.FileName, install: false);
    }

    async void PortInstall_Click(object sender, RoutedEventArgs e)
    {
        // Quick Port: parts ticked or unticked since the mapping are mapped again, so each chosen part has its template part.
        if (QuickMode.IsChecked == true && parts.Any(p => p.Enabled == (p.Targets.Length == 0)) && !await Remap())
            return;
        var options = Gather();
        if (!Ready(options))
            return;
        await Port(options, Path.Combine(WorkFolder(options.Name), options.Name + Gta6ModelPack.Extension), install: true);
    }

    async Task Port(Gta6PortOptions options, string packPath, bool install)
    {
        string mods = ModsBox.Text.Trim();
        // A preview on the same fit is left to finish (the port then needs no Blender); any other one is stopped.
        previewTimer.Stop();
        porting = true;
        previewAgain = false;
        if (previewTask != null)
        {
            if (previewFitKey != Gta6ModelPort.FitKey(options))
                previewing?.Cancel();
            await previewTask;
        }
        if (Path.GetDirectoryName(packPath) is { } packFolder)
            Directory.CreateDirectory(packFolder);
        bool done;
        try
        {
            done = await Run(Text("Ui.ModelPorter.Porting"), async (progress, cancellation) =>
            {
                var lines = await Gta6ModelPort.PortAsync(options, gameFolder, keys, FitFolder(options), blender!.ExecutablePath, packPath,
                    install ? mods : null, Write, progress, cancellation);
                foreach (string line in lines)
                    Write(line);
            });
        }
        finally
        {
            porting = false;
        }
        RefreshPacks();
        if (done)
            AppMessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, Text(install ? "Ui.ModelPorter.Installed" : "Ui.ModelPorter.Packed"), options.Name, packPath),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ------------------------------------------------------------------ packs

    void RefreshPacks()
    {
        IReadOnlyList<Gta6InstalledPack> packs = [];
        try
        {
            if (Directory.Exists(ModsBox.Text.Trim()))
                packs = Gta6AddonInstaller.Load(ModsBox.Text.Trim()).Packs;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Status.Text = error.Message;
        }
        PacksList.ItemsSource = packs;
        InstalledButton.Content = string.Format(CultureInfo.CurrentCulture, Text("Ui.ModelPorter.InstalledButton"), packs.Count);
    }

    void BrowseMods_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("Ui.ModelPorter.Mods") };
        if (dialog.ShowDialog(this) == true)
        {
            ModsBox.Text = dialog.FolderName;
            RefreshPacks();
        }
    }

    async void InstallPack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Ui.ModelPorter.InstallPack"), Filter = $"Model pack (*{Gta6ModelPack.Extension})|*{Gta6ModelPack.Extension}" };
        if (dialog.ShowDialog(this) != true)
            return;
        string mods = ModsBox.Text.Trim();
        await Run(Text("Ui.ModelPorter.InstallPack"), async (progress, cancellation) =>
        {
            foreach (string line in await Task.Run(() => Gta6AddonInstaller.Install(dialog.FileName, gameFolder, mods, keys, progress, cancellation), cancellation))
                Write(line);
        });
        RefreshPacks();
    }

    async void UninstallPack_Click(object sender, RoutedEventArgs e)
    {
        if (PacksList.SelectedItem is not Gta6InstalledPack pack)
            return;
        string mods = ModsBox.Text.Trim();
        await Run(Text("Ui.ModelPorter.UninstallPack"), async (progress, cancellation) =>
        {
            foreach (string line in await Task.Run(() => Gta6AddonInstaller.Uninstall(pack.Name, gameFolder, mods, keys, progress, cancellation), cancellation))
                Write(line);
        });
        RefreshPacks();
    }

    void ExportPack_Click(object sender, RoutedEventArgs e)
    {
        if (PacksList.SelectedItem is not Gta6InstalledPack pack)
            return;
        var dialog = new SaveFileDialog { Title = Text("Ui.ModelPorter.ExportPack"), Filter = $"Model pack (*{Gta6ModelPack.Extension})|*{Gta6ModelPack.Extension}", FileName = pack.Name + Gta6ModelPack.Extension };
        if (dialog.ShowDialog(this) == true)
            File.Copy(Path.Combine(ModsBox.Text.Trim(), pack.File), dialog.FileName, overwrite: true);
    }

    async void RebuildPacks_Click(object sender, RoutedEventArgs e)
    {
        string mods = ModsBox.Text.Trim();
        await Run(Text("Ui.ModelPorter.RebuildPacks"), async (progress, cancellation) =>
        {
            foreach (string line in await Task.Run(() => Gta6AddonInstaller.Rebuild(gameFolder, mods, keys, progress, cancellation), cancellation))
                Write(line);
        });
        RefreshPacks();
    }

    // ------------------------------------------------------------------ running

    async Task<bool> Run(string message, Func<IProgress<Gta6ImportProgress>, CancellationToken, Task> work)
    {
        using var cancellation = new CancellationTokenSource();
        running = cancellation;
        SetBusy(true);
        Status.Text = message;
        Progress.Value = 0;
        Write($"== {message}");
        var progress = new Progress<Gta6ImportProgress>(report =>
        {
            Status.Text = report.Message;
            Progress.Value = Math.Clamp(report.Fraction, 0, 1);
        });
        try
        {
            await ToolJob.WithLoader(this, () => work(progress, cancellation.Token));
            Progress.Value = 1;
            Status.Text = Text("Ui.ModelPorter.Done");
            return true;
        }
        catch (OperationCanceledException)
        {
            Status.Text = Text("Ui.ModelPorter.Cancelled");
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or TimeoutException or Win32Exception or FormatException or KeyNotFoundException)
        {
            Status.Text = error.Message;
            Write("Error: " + error.Message);
            LogToggle.IsChecked = true;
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
        foreach (var button in new[] { PortButton, BuildButton, LoadButton, SaveButton, InstalledButton })
            button.IsEnabled = !busy;
        Tabs.IsEnabled = QuickMode.IsEnabled = AdvancedMode.IsEnabled = !busy;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => running?.Cancel();

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        previewTimer.Stop();
        previewing?.Cancel();
        running?.Cancel();
    }
}
