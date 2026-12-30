using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Formats.Gta6.Port;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// The GTA VI mod packages (.o6mod) installed in the mods folder (<see cref="Gta6PackageState"/>): each with its icon and
/// items from the copy kept of it, uninstalled (<see cref="Gta6PackageInstaller.Uninstall"/>), installed again from that
/// copy in the Package Installer, or shown in Explorer.
/// </summary>
public partial class InstalledPackagesWindow : Window
{
    readonly MainViewModel main;
    readonly GameInstallation game;
    readonly ModsFolder mods;
    bool busy, loading;

    sealed record Row(string Id, string Name, string Version, string Details, string Items, string? Warning, ImageSource? Icon, string StoredCopy)
    {
        public Visibility WarningVisibility => Warning == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // What a package's stored copy gives the list, read off the interface thread.
    sealed record Stored(byte[]? Icon, IReadOnlyList<Gta6ModPackageItem>? Items);

    public InstalledPackagesWindow(MainViewModel main, GameInstallation game, ModsFolder mods)
    {
        InitializeComponent();
        this.main = main;
        this.game = game;
        this.mods = mods;
        Intro.Text = InterfaceLocalization.Text("Ui.InstalledPackages.Intro", mods.Root);
        Activated += async (_, _) => await Reload();
    }

    internal bool IsFor(ModsFolder folder) => string.Equals(folder.Root, mods.Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the list again (the installer and other windows change it), keeping the selection.</summary>
    async Task Reload()
    {
        if (busy || loading)
            return;
        loading = true;
        string? selected = (Packages.SelectedItem as Row)?.Id;
        try
        {
            string root = mods.Root;
            var (packages, stored, left) = await Task.Run(() =>
            {
                var list = Gta6PackageState.Load(root).Packages;
                return (list, list.Select(package => ReadStored(Path.Combine(root, package.File))).ToList(), Gta6GameUpdate.ModsOut(mods.GameRoot, root, KeyStore.Rpf9).Packages);
            });
            var rows = packages.Select((package, i) => MakeRow(package, stored[i], left.Contains(package.Id))).ToList();
            Packages.ItemsSource = rows;
            Packages.SelectedItem = rows.FirstOrDefault(row => row.Id == selected);
            Status.Text = rows.Count == 0 ? "" : InterfaceLocalization.Text("Ui.InstalledPackages.Count", rows.Count);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Packages.ItemsSource = null;
            Status.Text = e.Message;
        }
        finally
        {
            loading = false;
            UpdateButtons();
        }
    }

    static Stored ReadStored(string path)
    {
        try
        {
            using var package = Gta6ModPackage.Open(path);
            return new Stored(package.Icon, package.Manifest.Items);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            return new Stored(null, null);
        }
    }

    // (left: out of the game since its files changed.)
    Row MakeRow(Gta6InstalledPackage package, Stored stored, bool left)
    {
        string storedCopy = Path.Combine(mods.Root, package.File);
        var items = stored.Items?.Select(item => Gta6PackageItemLabels.Label(item, null)) ?? package.Items;
        string? warning = !package.Complete ? InterfaceLocalization.Text("Ui.InstalledPackages.Incomplete")
            : stored.Items == null ? InterfaceLocalization.Text("Ui.InstalledPackages.NoCopy")
            : left ? InterfaceLocalization.Text("Ui.InstalledPackages.Left")
            : null;
        return new Row(package.Id, package.Name, package.Version,
            InterfaceLocalization.Text("Ui.InstalledPackages.Details", package.Author, package.Installed),
            string.Join(Environment.NewLine, items.Select(item => "•  " + item)), warning,
            PackageInstallerWindow.Gta6PackageIcon(stored.Icon), storedCopy);
    }

    void UpdateButtons()
    {
        var row = Packages.SelectedItem as Row;
        UninstallButton.IsEnabled = row != null && !busy;
        ReinstallButton.IsEnabled = ShowFilesButton.IsEnabled = row != null && !busy && File.Exists(row.StoredCopy);
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    void Packages_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateButtons();

    void Packages_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ShowFilesButton.IsEnabled)
            ShowFiles_Click(sender, e);
    }

    async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Packages.SelectedItem is not Row row || busy)
            return;
        if (AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.InstalledPackages.Confirm", row.Name, row.Version), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        using var lockObject = PackageInstallerWindow.LockInstaller(PackageInstallerWindow.Gta6LockId);
        if (lockObject == null || !main.TryBeginPackageInstallation())
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text(lockObject == null ? "Ui.Package.OtherInstall" : "Ui.Package.Busy"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        busy = true;
        UpdateButtons();
        var keys = KeyStore.Rpf9;
        string root = mods.Root;
        var progress = new Progress<string>(line => Status.Text = line);
        string result;
        try
        {
            main.ReleaseAllArchives();
            await Task.Run(() => Gta6PackageInstaller.Uninstall(row.Id, game.Folder, root, keys, progress));
            result = InterfaceLocalization.Text("Ui.InstalledPackages.Uninstalled", row.Name, row.Version);
        }
        catch (Exception ex) when (ex is Gta6PackageException or IOException or InvalidDataException or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException)
        {
            result = ex.Message;
            AppMessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            busy = false;
            main.EndPackageInstallation();
        }
        await Reload();
        Status.Text = result;
    }

    void Reinstall_Click(object sender, RoutedEventArgs e)
    {
        if (Packages.SelectedItem is Row row && File.Exists(row.StoredCopy))
            main.OpenPackage(row.StoredCopy);
    }

    void ShowFiles_Click(object sender, RoutedEventArgs e)
    {
        if (Packages.SelectedItem is Row row && File.Exists(row.StoredCopy))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.StoredCopy}\"") { UseShellExecute = true });
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_Closing(object? sender, CancelEventArgs e) => e.Cancel = busy;
}
