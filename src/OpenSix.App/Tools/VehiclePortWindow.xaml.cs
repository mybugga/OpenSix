using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.App.Viewers;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Crypto;
using OpenSix.Core.Formats.Gta6;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Formats.Gtav;
using OpenSix.Core.Mods;
using OpenSix.Core.Tools;

namespace OpenSix.App.Tools;

/// <summary>
/// Ports a GTA V vehicle to GTA VI as an addon on the donor that fits it best (<see cref="Gta6VehiclePort"/>, the same as
/// <c>opensix gta6 vehicle-port</c>), shows its steps as it goes and the built body, and installs or uninstalls vehicle packs in the mods folder
/// (<see cref="Gta6VehicleInstaller"/>).
/// </summary>
public partial class VehiclePortWindow : Window
{
    readonly string gameFolder, mods;
    readonly Rpf9Keys keys;
    readonly AppSettings settings;
    readonly ToolJob job;
    readonly Action<string>? addToPackage;
    string? pack;
    string? suggestedName;
    Gta6TextureDatabase? textureDatabase;
    int previewRequest;

    /// <param name="addToPackage">Puts a built pack in the GTA VI package builder (Add to package).</param>
    public VehiclePortWindow(string gameFolder, Rpf9Keys keys, AppSettings settings, Action<string>? addToPackage = null)
    {
        InitializeComponent();
        this.gameFolder = gameFolder;
        this.keys = keys;
        this.settings = settings;
        this.addToPackage = addToPackage;
        AddToPackageButton.Visibility = addToPackage == null ? Visibility.Collapsed : Visibility.Visible;
        mods = Path.Combine(gameFolder, ModsFolder.FolderName);
        job = new ToolJob(this, Status, Progress, Log, LogToggle, SetBusy);
        Preview.ApplySettings(settings);
        StepsPreview.ApplySettings(settings, alphaShows: true);
        StepsPreview.Say = Say;
        StepsPreview.Started += () =>
        {
            Views.Visibility = Visibility.Visible;
            StepsView.IsChecked = true;
        };
        foreach (string found in BlenderRunner.Find())
            BlenderBox.Items.Add(found);
        BlenderBox.Text = BlenderRunner.Resolve(settings.BlenderPath) ?? BlenderRunner.Find().FirstOrDefault() ?? "";
        RefreshInstalled();
    }

    // ------------------------------------------------------------------ source

    void SetSource(string path)
    {
        SourceBox.Text = path;
        Status.Text = "Port and preview builds the vehicle pack; nothing is installed until you choose Install to mods.";
    }

    // The name follows the model's own (<model>_hi.yft gives <model>, also inside a dlc.rpf, .zip, .rar or .7z) until the user types another.
    void Source_TextChanged(object sender, TextChangedEventArgs e)
    {
        string? name = null;
        try
        {
            if (SourceBox.Text.Trim() is { Length: > 0 } source && (File.Exists(source) || Directory.Exists(source)))
                name = Gta6VehicleSource.ModelName(source, GtavKeys());
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or NotSupportedException)
        {
            Status.Text = error.Message;
        }
        if (name != null && (NameBox.Text.Length == 0 || NameBox.Text == suggestedName))
            NameBox.Text = name;
        suggestedName = name;
    }

    void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose the GTA V vehicle", Filter = "GTA V vehicle (*.yft, dlc.rpf, *.zip, *.rar, *.7z)|*.yft;*.rpf;*.zip;*.rar;*.7z;*.oiv|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) == true)
            SetSource(dialog.FileName);
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the GTA V vehicle mod's folder" };
        if (dialog.ShowDialog(this) == true)
            SetSource(dialog.FolderName);
    }

    void BrowseBlender_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose blender.exe", Filter = "Blender (blender.exe)|blender.exe" };
        if (dialog.ShowDialog(this) == true)
            BlenderBox.Text = dialog.FileName;
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !job.IsRunning ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && !job.IsRunning)
            SetSource(paths[0]);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ port and preview

    async void Port_Click(object sender, RoutedEventArgs e)
    {
        string source = SourceBox.Text.Trim(), name = NameBox.Text.Trim().ToLowerInvariant();
        if (source.Length == 0 || name.Length == 0)
        {
            AppMessageBox.Show(this, "Choose the GTA V vehicle and give it a name.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (BlenderRunner.Resolve(BlenderBox.Text.Trim()) is not { } blender)
        {
            AppMessageBox.Show(this, "The vehicle porter needs Blender with the Sollumz add-on. Choose blender.exe.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string? donor = DonorBox.Text.Trim() is { Length: > 0 } d ? d : null;
        string? displayName = DisplayNameBox.Text.Trim() is { Length: > 0 } shown ? shown : null, make = MakeBox.Text.Trim() is { Length: > 0 } m ? m : null;
        string work = Path.Combine(Core.AppDataFolder.Path, "port", "vehicles", name);
        string? result = null;
        BodyView.IsChecked = true;
        Views.Visibility = Visibility.Collapsed;
        var tell = StepsPreview.Begin();
        var gtavKeys = GtavKeys();
        // (With an earlier export the port waits for nothing before it builds: not on the interface thread, which shows its steps.)
        await job.Run($"Porting {name}", async (_, cancellation) =>
            result = await Task.Run(() => Gta6VehiclePort.PortAsync(source, name, gameFolder, keys, blender, work, donor, job.Write, cancellation,
                displayName: displayName, makeName: make, gtavKeys: gtavKeys, takenDonors: Gta6VehicleInstaller.TakenDonors(mods, name), watch: stage =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    tell(stage);
                }), cancellation));
        if (result == null)
            return;
        if (settings.BlenderPath != blender)
        {
            settings.BlenderPath = blender;
            settings.Save();
        }
        pack = result;
        InstallButton.IsEnabled = SavePackButton.IsEnabled = AddToPackageButton.IsEnabled = true;
        ShowPack(result);
        Status.Text = $"{name} is built ({Path.GetFileName(result)}). Check it in the preview, then Install to mods.";
    }

    // A text of the steps: the vehicles' own, or the one all ports share.
    static string Say(string key, object[] values) =>
        string.Format((Application.Current.TryFindResource($"Ui.Port.Vehicle.{key}") ?? Application.Current.TryFindResource($"Ui.Port.{key}")) as string ?? key, values);

    void View_Changed(object sender, RoutedEventArgs e)
    {
        bool steps = StepsView.IsChecked == true;
        StepsPreview.Visibility = steps ? Visibility.Visible : Visibility.Collapsed;
        BodyPreview.Visibility = steps ? Visibility.Collapsed : Visibility.Visible;
    }

    // The pack's high-detail body as it stands, in the textures the game's texture database holds for it. Nothing bends a
    // parked vehicle, so it shows unskinned, where its own bounds say it is.
    async void ShowPack(string file)
    {
        int shown = ++previewRequest;
        PreviewStatus.Text = $"Reading {Path.GetFileName(file)}...";
        try
        {
            var (model, text) = await Task.Run<(AnimationModel? Model, string Text)>(() =>
            {
                var (manifest, files) = Gta6VehiclePackManifest.Read(file);
                var entry = manifest.Entries.FirstOrDefault(e => e.Entry.EndsWith("_hi", StringComparison.OrdinalIgnoreCase)) ?? manifest.Entries.FirstOrDefault();
                if (entry == null || !files.TryGetValue(entry.File, out var data))
                    return (null, $"{Path.GetFileName(file)} holds no body to show.");
                var drawables = Gta6DrawableFile.Load(data, entry.Flags, entry.Kind).Drawables;
                textureDatabase ??= new Gta6TextureDatabase(gameFolder, withMods: true);
                var textures = MainViewModel.Gta6ModelTextures(manifest.Name, drawables, textureDatabase);
                return (new AnimationModel(manifest.Name, drawables.Select(drawable => drawable.Model).ToArray(), textures, new Skeleton()),
                    $"{manifest.Name} on {manifest.Donor}'s frame ({manifest.Class}): {entry.Entry}, the body the game draws up close.");
            });
            if (shown != previewRequest)
                return;
            PreviewStatus.Text = text;
            if (model == null)
                return;
            Preview.ShowModel(model);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or KeyNotFoundException or UnauthorizedAccessException)
        {
            if (shown == previewRequest)
                PreviewStatus.Text = $"{Path.GetFileName(file)} can't be shown: {error.Message}";
        }
    }

    // ------------------------------------------------------------------ install

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (pack != null)
            await InstallPack(pack);
    }

    async void InstallPack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Install a vehicle pack", Filter = $"Vehicle pack (*{Gta6VehiclePackManifest.Extension})|*{Gta6VehiclePackManifest.Extension}" };
        if (dialog.ShowDialog(this) == true)
            await InstallPack(dialog.FileName);
    }

    async Task InstallPack(string file)
    {
        if (ModsFolder.FindRunningRunner() != null)
        {
            AppMessageBox.Show(this, "Close the game first: the vehicle installer changes archives it has open.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await job.Run($"Installing {Path.GetFileNameWithoutExtension(file)}", async (_, cancellation) =>
        {
            job.WriteAll(await Task.Run(() => Gta6VehicleInstaller.Install(file, gameFolder, mods, keys), cancellation));
            job.Write("Start the game to spawn it by its name.");
        });
        RefreshInstalled();
    }

    async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Installed.SelectedItem is not Gta6InstalledVehicle vehicle)
            return;
        if (ModsFolder.FindRunningRunner() != null)
        {
            AppMessageBox.Show(this, "Close the game first: the vehicle installer changes archives it has open.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (AppMessageBox.Show(this, $"Take {vehicle.Name} out of the mods folder?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await job.Run($"Uninstalling {vehicle.Name}", async (_, cancellation) =>
            job.WriteAll(await Task.Run(() => Gta6VehicleInstaller.Uninstall(vehicle.Name, gameFolder, mods, keys), cancellation)));
        RefreshInstalled();
    }

    void RefreshInstalled()
    {
        try
        {
            Installed.ItemsSource = Directory.Exists(mods) ? Gta6VehicleInstaller.Load(mods).Vehicles : [];
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            Status.Text = error.Message;
        }
    }

    void Installed_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UninstallButton.IsEnabled = Installed.SelectedItem != null && !job.IsRunning;
        if (Installed.SelectedItem is Gta6InstalledVehicle vehicle && Path.Combine(mods, vehicle.File) is var file && File.Exists(file))
        {
            BodyView.IsChecked = true;
            ShowPack(file);
        }
    }

    void SavePack_Click(object sender, RoutedEventArgs e)
    {
        if (pack == null)
            return;
        var dialog = new SaveFileDialog { Title = "Save the vehicle pack", FileName = Path.GetFileName(pack),
            Filter = $"Vehicle pack (*{Gta6VehiclePackManifest.Extension})|*{Gta6VehiclePackManifest.Extension}" };
        if (dialog.ShowDialog(this) != true)
            return;
        File.Copy(pack, dialog.FileName, overwrite: true);
        Status.Text = $"Saved {Path.GetFileName(dialog.FileName)}: share it, or install it with Install a pack.";
    }

    // A copy of its own, so the porter's next port doesn't change what the package holds.
    void AddToPackage_Click(object sender, RoutedEventArgs e)
    {
        if (pack == null || addToPackage == null)
            return;
        string folder = Path.Combine(Path.GetTempPath(), "OpenSix", "PackageBuilder", "packs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string copy = Path.Combine(folder, Path.GetFileName(pack));
        File.Copy(pack, copy, overwrite: true);
        addToPackage(copy);
    }

    // An encrypted dlc.rpf needs the GTA V keys: those open in the app, else the ones saved for GTA V.
    static GtaVKeys? GtavKeys() =>
        KeyStore.Current ?? (GtaVKeys.TryLoadFromDirectory(GtaVKeys.DefaultDirectory, out var saved) ? saved : null);

    // ------------------------------------------------------------------ window

    void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = busy;
        PortButton.IsEnabled = Form.IsEnabled = InstalledActions.IsEnabled = Installed.IsEnabled = !busy;
        InstallButton.IsEnabled = SavePackButton.IsEnabled = AddToPackageButton.IsEnabled = !busy && pack != null;
        UninstallButton.IsEnabled = !busy && Installed.SelectedItem != null;
    }

    void LogToggle_Changed(object sender, RoutedEventArgs e) => job.ShowLog();

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        job.Cancel();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e) => job.Cancel();
}
