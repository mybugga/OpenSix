using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;

namespace OpenSix.App;

public sealed partial class MainViewModel
{
    bool checkingForUpdates;

    public ICommand CheckForUpdatesCommand { get; private set; } = null!;
    public string AppVersionText => $"v{ReleaseUpdates.CurrentVersion.ToString(3)}";
    /// <summary>The status bar's product field, written like OpenIV's "OpenIV 4.1".</summary>
    public string StatusVersionText => $"OpenSix {ReleaseUpdates.CurrentVersion.ToString(2)}";

    void InitializeUpdates() =>
        CheckForUpdatesCommand = new RelayCommand(() => _ = CheckForUpdatesAsync(userInitiated: true), () => !checkingForUpdates);

    internal async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (checkingForUpdates || Application.Current.MainWindow is not { } owner)
            return;
        if (ReleaseUpdates.FeedAddress == null)
        {
            if (userInitiated)
                AppMessageBox.Show(owner, $"OpenSix {ReleaseUpdates.CurrentVersion}. This build has no release feed.",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        checkingForUpdates = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var release = await ReleaseUpdates.CheckAsync();
            if (!owner.IsVisible)
                return;
            if (release.Version > ReleaseUpdates.CurrentVersion)
                await OfferUpdateAsync(owner, release, userInitiated);
            else if (userInitiated)
            {
                AppMessageBox.Show(owner, $"OpenSix {ReleaseUpdates.CurrentVersion} is up to date.",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or
            InvalidDataException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
        {
            if (userInitiated && owner.IsVisible)
                AppMessageBox.Show(owner, $"Unable to update OpenSix.\n\n{e.Message}", "Check for updates",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (owner.IsVisible)
                StatusMessage = $"OpenSix update failed. {e.Message}";
        }
        finally
        {
            checkingForUpdates = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    async Task OfferUpdateAsync(Window owner, ReleaseUpdates.Release release, bool userInitiated)
    {
        if (owner is MainWindow window && ReleaseUpdates.CanInstall && release.Installer != null)
        {
            if (!UpdateCanClose(owner))
            {
                StatusMessage = $"OpenSix {release.Version} is available. Use Check for updates when your current work is finished.";
                return;
            }
            bool automatic = !userInitiated && settings.InstallUpdatesAutomatically;
            if (automatic ||
                AppMessageBox.Show(owner, $"Install OpenSix {release.Version}? OpenSix will close to let the installer run.",
                    "OpenSix update", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                await InstallUpdateAsync(window, release, automatic);
            return;
        }

        if (AppMessageBox.Show(owner, $"OpenSix {release.Version} is available. Open the release page?",
            "OpenSix update", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            StartFromShell(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true }, owner, "OpenSix updates");
    }

    bool UpdateCanClose(Window owner) => !IsBusy && owner.IsVisible &&
        !Application.Current.Windows.OfType<Window>().Any(window => window != owner && window.IsVisible);

    async Task InstallUpdateAsync(MainWindow owner, ReleaseUpdates.Release release, bool automatic)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        EventHandler cancelDownload = (_, _) => cancellation.Cancel();
        owner.Closed += cancelDownload;
        string? package = null;
        bool started = false;
        try
        {
            StatusMessage = $"Downloading OpenSix {release.Version}…";
            package = await ReleaseUpdates.PrepareInstallerAsync(release, cancellation.Token);
            if (!UpdateCanClose(owner) || (automatic && !settings.InstallUpdatesAutomatically))
            {
                if (owner.IsVisible)
                    StatusMessage = $"OpenSix {release.Version} is available. Use Check for updates to install it.";
                return;
            }

            var installer = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = true };
            installer.ArgumentList.Add("/i");
            installer.ArgumentList.Add(package);
            installer.ArgumentList.Add("/passive");
            installer.ArgumentList.Add("/norestart");
            started = owner.CloseForUpdate(() => StartFromShell(installer, owner, "OpenSix updates"));
            if (!started && owner.IsVisible)
                StatusMessage = $"OpenSix {release.Version} is available.";
        }
        finally
        {
            owner.Closed -= cancelDownload;
            if (!started && package != null)
            {
                try
                {
                    File.Delete(package);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
