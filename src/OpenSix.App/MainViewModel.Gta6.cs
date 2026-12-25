using System.Globalization;
using System.IO;
using System.Windows;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Archives.Rpf9;
using OpenSix.Core.Formats.Gta6;
using Microsoft.Win32;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    CancellationTokenSource? gta6KeyScan;

    /// <summary>Tools > Import GTA V Ped: puts a GTA V ped on a GTA VI ped, in place in copies under the game's mods folder.</summary>
    void ShowPedImport()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.PedImportWindow(game.Folder, keys) { Owner = Application.Current.MainWindow }.Show();
    }

    void ShowModelPorter()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.ModelPorterWindow(game.Folder, keys, settings) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Import Animations: outside animations onto Jason or Lucia as a clip dictionary, previewed, then installed.</summary>
    void ShowAnimationImport()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.AnimationImportWindow(game.Folder, keys, settings) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Scene Builder: an animation of peds, vehicles and objects posed by hand, then installed.</summary>
    void ShowAnimationBuilder()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.AnimationBuilderWindow(game.Folder, keys, settings) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Particle Builder: a particle effect made from one of the game's, then installed.</summary>
    void ShowParticleBuilder()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.ParticleBuilderWindow(game.Folder, keys) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Port Vehicle: a GTA V vehicle as a GTA VI addon, previewed, then installed.</summary>
    void ShowVehiclePorter()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.VehiclePortWindow(game.Folder, keys, settings, pack => ShowPackageBuilder(pack)) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Port Outfit, Port Weapon and Port Prop: a GTA V mod of that kind, ported on trial, then installed.</summary>
    void ShowModPorter(object? kind)
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is not { } keys)
            return;
        new Tools.PortWindow(game.Folder, keys, settings, (Core.Formats.Gta6.Port.Gta6PortKind)kind!, pack => ShowPackageBuilder(pack)) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Tools > Addon Sounds: new wave banks registered and the Sounds REL naming them made playable.</summary>
    void ShowAddonSounds()
    {
        if (Game is not { Kind: GameKind.GtaVi } game)
            return;
        new Tools.AddonSoundsWindow(game.Folder, settings) { Owner = Application.Current.MainWindow }.Show();
    }

    /// <summary>Loads the verified GTA VI keys OpenSix saved before. Like GTA V's, they are used for every archive.</summary>
    void InitializeGta6Keys()
    {
        gta6KeyScan?.Cancel();
        gta6KeyScan = null;
        StopGta6Names();
        KeyStore.Rpf9 = Rpf9Keys.TryLoad(Rpf9Keys.DefaultFile, out var keys) ? keys : null;
        EnsureGta6Names();
    }

    /// <summary>
    /// Looks for the keys in the selected GTA VI folder's game_scarlett_master.exe, as GTA V's AES key is found in
    /// GTA5.exe, and saves them once they match the fingerprints. Keys saved or imported without the payload cipher's
    /// material are completed the same way.
    /// </summary>
    async void DiscoverGta6Keys()
    {
        if (Game is not { Kind: GameKind.GtaVi } game || KeyStore.Rpf9 is { HasPayloadKeys: true } || !File.Exists(game.ExecutablePath))
            return;
        using var scan = new CancellationTokenSource();
        gta6KeyScan = scan;
        UpdateNotifications();
        try
        {
            var keys = await Task.Run(() =>
            {
                var found = Rpf9Keys.FindInExecutable(game.ExecutablePath, scan.Token);
                found?.Save(Rpf9Keys.DefaultFile);
                return found;
            }, scan.Token);
            if (!ReferenceEquals(Game, game))
                return;
            if (keys == null)
            {
                StatusMessage = InterfaceLocalization.Text("Ui.Gta6.KeysNotFound");
                return;
            }
            KeyStore.Rpf9 = keys;
            if (!IsBusy)
                RefreshAfterExternalChange();
            StatusMessage = InterfaceLocalization.Text("Ui.Gta6.KeysFound");
            EnsureGta6Names();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(Game, game))
                StatusMessage = string.Format(CultureInfo.CurrentUICulture, InterfaceLocalization.Text("Ui.Gta6.KeysScanFailed"), e.Message);
        }
        finally
        {
            if (ReferenceEquals(scan, gta6KeyScan))
            {
                gta6KeyScan = null;
                UpdateNotifications();
            }
        }
    }

    Notification? Gta6KeysNotification() => Game?.Kind != GameKind.GtaVi || KeyStore.Rpf9 != null ? null :
        new Notification(InterfaceLocalization.Text("Ui.Gta6.KeysTitle"),
            InterfaceLocalization.Text(gta6KeyScan != null ? "Ui.Gta6.KeysSearching" : "Ui.Gta6.KeysNeeded"),
            WarnOrange, new NotificationAction(InterfaceLocalization.Text("Ui.Gta6.ImportKeys"), ImportGta6Keys));

    /// <summary>Imports the user's tables.bin and keys.bin, or finds the keys in a game_scarlett_master.exe they choose.</summary>
    async void ImportGta6Keys()
    {
        if (IsBusy || Application.Current.MainWindow is not { } owner)
            return;
        string title = InterfaceLocalization.Text("Ui.Gta6.ImportTitle");
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = InterfaceLocalization.Text("Ui.Gta6.ImportFilter"),
            Multiselect = true,
        };
        if (dialog.ShowDialog(owner) != true)
            return;

        IsBusy = true;
        StatusMessage = InterfaceLocalization.Text("Ui.Gta6.Importing");
        try
        {
            string[] files = dialog.FileNames;
            var keys = await Task.Run(() =>
            {
                var imported = ReadGta6Keys(files);
                imported.Save(Rpf9Keys.DefaultFile);
                return imported;
            });
            gta6KeyScan?.Cancel();
            KeyStore.Rpf9 = keys;
            RefreshAfterExternalChange();
            StatusMessage = InterfaceLocalization.Text("Ui.Gta6.Imported");
            EnsureGta6Names();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusMessage = InterfaceLocalization.Text("Ui.Gta6.ImportFailed");
            MessageBox.Show(owner, e.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            UpdateNotifications();
        }
    }

    /// <summary>
    /// Reads the keys from the chosen files: an executable is scanned; otherwise tables.bin and keys.bin are told apart
    /// by size, and one chosen alone is paired with the other from its folder.
    /// </summary>
    static Rpf9Keys ReadGta6Keys(IReadOnlyList<string> files)
    {
        if (files.FirstOrDefault(file => Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase)) is { } executable)
            return Rpf9Keys.FindInExecutable(executable)
                ?? throw new InvalidDataException(InterfaceLocalization.Text("Ui.Gta6.KeysNotInExecutable"));
        var candidates = files.ToList();
        if (files.Count == 1 && Path.GetDirectoryName(files[0]) is { } folder)
            candidates.AddRange(new[] { "tables.bin", "keys.bin" }.Select(name => Path.Combine(folder, name)).Where(File.Exists));
        string? Find(long length) => candidates.FirstOrDefault(file => new FileInfo(file).Length == length);
        string tables = Find(Rpf9Keys.TablesLength) ?? throw new InvalidDataException(InterfaceLocalization.Text("Ui.Gta6.TablesMissing"));
        string keys = Find(Rpf9Keys.SchedulesLength) ?? throw new InvalidDataException(InterfaceLocalization.Text("Ui.Gta6.SchedulesMissing"));
        return Rpf9Keys.Import(tables, keys);
    }
}
