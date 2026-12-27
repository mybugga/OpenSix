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

        bool found = false;
        checkingForUpdates = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var release = await ReleaseUpdates.CheckAsync();
            if (!owner.IsVisible)
                return;
            if (release.Version > ReleaseUpdates.CurrentVersion)
            {
                if (!userInitiated && settings.DeclinedUpdate == release.Version.ToString(3) &&
                    !(settings.InstallUpdatesAutomatically && ReleaseUpdates.CanInstall))
                    return;
                found = true;
                await OfferUpdateAsync(owner, release, userInitiated);
            }
            else if (userInitiated)
            {
                AppMessageBox.Show(owner, $"OpenSix {ReleaseUpdates.CurrentVersion.ToString(3)} is up to date.",
                    "Check for updates", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or
            InvalidDataException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
        {
            if (userInitiated && owner.IsVisible)
                AppMessageBox.Show(owner, $"Unable to update OpenSix.\n\n{e.Message}", "Check for updates",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (found && owner.IsVisible) // a startup check without a connection is not worth a message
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
                StatusMessage = $"OpenSix {release.Version.ToString(3)} is available. Use Check for updates when your work is finished and other OpenSix windows are closed.";
                return;
            }
            bool automatic = !userInitiated && settings.InstallUpdatesAutomatically;
            if (automatic || AcceptsUpdate(owner, release, $"Install OpenSix {release.Version.ToString(3)}? OpenSix closes, updates and opens again."))
                await InstallUpdateAsync(window, release, automatic);
            return;
        }

        if (AcceptsUpdate(owner, release, $"OpenSix {release.Version.ToString(3)} is available. Open the release page?"))
            StartFromShell(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true }, owner, "OpenSix updates");
    }

    /// <summary>A version answered with No is offered again only by Check for updates.</summary>
    bool AcceptsUpdate(Window owner, ReleaseUpdates.Release release, string question)
    {
        bool accepted = AppMessageBox.Show(owner, question, "OpenSix update", MessageBoxButton.YesNo,
            MessageBoxImage.Information) == MessageBoxResult.Yes;
        settings.DeclinedUpdate = accepted ? null : release.Version.ToString(3);
        return accepted;
    }

    bool UpdateCanClose(Window owner) => !IsBusy && owner.IsVisible &&
        !Application.Current.Windows.OfType<Window>().Any(window => window != owner && window.IsVisible) && !OtherCopyIsOpen();

    /// <summary>The setup would close every OpenSix of this folder, and another one may be writing an archive.</summary>
    static bool OtherCopyIsOpen()
    {
        using var current = Process.GetCurrentProcess();
        bool open = false;
        foreach (var process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                try
                {
                    open |= process.Id != current.Id &&
                        string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                }
            }
        }
        return open;
    }

    async Task InstallUpdateAsync(MainWindow owner, ReleaseUpdates.Release release, bool automatic)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        EventHandler cancelDownload = (_, _) => cancellation.Cancel();
        owner.Closed += cancelDownload;
        string? package = null;
        bool started = false;
        try
        {
            StatusMessage = $"Downloading OpenSix {release.Version.ToString(3)}…";
            package = await ReleaseUpdates.PrepareInstallerAsync(release, cancellation.Token);
            if (!UpdateCanClose(owner) || (automatic && !settings.InstallUpdatesAutomatically))
            {
                if (owner.IsVisible)
                    StatusMessage = $"OpenSix {release.Version.ToString(3)} is available. Use Check for updates to install it.";
                return;
            }

            // installer/OpenSix.iss: shows only its progress, then opens OpenSix again.
            var installer = new ProcessStartInfo(package) { UseShellExecute = true };
            installer.ArgumentList.Add("/SILENT");
            installer.ArgumentList.Add("/NORESTART");
            installer.ArgumentList.Add("/RELAUNCH");
            started = owner.CloseForUpdate(() => StartFromShell(installer, owner, "OpenSix updates"));
            if (!started && owner.IsVisible)
                StatusMessage = $"OpenSix {release.Version.ToString(3)} is available.";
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
