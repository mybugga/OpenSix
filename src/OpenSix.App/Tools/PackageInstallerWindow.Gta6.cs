using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Mods;

namespace OpenSix.App.Tools;

/// <summary>
/// The installer's GTA VI mode: a mod package (.o6mod) shown with its items in plain words and what
/// <see cref="Gta6PackageInstaller.Check"/> found, installed into the mods folder (there is no game-folder choice) through
/// <see cref="Gta6PackageInstaller.Install"/>, and uninstalled later from the Installed packages window.
/// </summary>
public partial class PackageInstallerWindow
{
    internal const string Gta6LockId = "GTA6";

    readonly TextBlock loaderText = InfoValue("");
    Gta6ModPackage? gta6Package;
    Gta6PackageCheck? gta6Check;
    CancellationTokenSource? cancelInstall;

    sealed class LineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    async Task LoadGta6Package()
    {
        if (!OpenLog())
            return;
        Gta6ModPackage loaded;
        List<string?> packNames;
        try
        {
            (loaded, packNames) = await Task.Run(() =>
            {
                var opened = Gta6ModPackage.Open(packagePath);
                try
                {
                    var names = opened.Manifest.Items.Select(item => Gta6PackageItemLabels.PackName(item, opened.ExtractIfThere)).ToList();
                    return (opened, names);
                }
                catch
                {
                    opened.Dispose();
                    throw;
                }
            });
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            if (!IsLoaded)
                return;
            Log("ERROR: " + e.Message);
            ShowError(InterfaceLocalization.Text("Ui.Package.LoadError"), e.Message);
            Close();
            return;
        }
        if (!IsLoaded)
        {
            loaded.Dispose();
            return;
        }
        gta6Package = loaded;
        var manifest = loaded.Manifest;
        Log($"Loaded \"{manifest.Name}\" {manifest.Version} by {manifest.Author} (GTA VI package {manifest.Id}, {manifest.Items.Count} item(s))");
        ShowGta6Package(loaded, packNames);
        await CheckGta6Package();
    }

    void ShowGta6Package(Gta6ModPackage p, IReadOnlyList<string?> packNames)
    {
        var manifest = p.Manifest;
        Title = $"{manifest.Name} - Package installer";
        PackageName.Text = manifest.Name;
        InstallButton.Content = InterfaceLocalization.Text("Ui.Package.Install");
        Footnote.Text = InterfaceLocalization.Text("Ui.Package.Uninstallable");
        string? authorLink = Uri.TryCreate(manifest.AuthorLink, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
        if (authorLink != null)
        {
            AuthorText.Visibility = Visibility.Collapsed;
            AuthorLink.Visibility = Visibility.Visible;
            AuthorLink.Content = manifest.Author;
            AuthorLink.Foreground = AuthorText.Foreground;
            AuthorLink.Tag = authorLink;
        }
        else
        {
            AuthorText.Text = manifest.Author;
        }
        IconImage.Source = Gta6PackageIcon(p.Icon);

        DescriptionText.Text = manifest.Description ?? "";
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(manifest.Description) ? Visibility.Collapsed : Visibility.Visible;
        Gta6Panel.Visibility = Visibility.Visible;
        for (int i = 0; i < manifest.Items.Count; i++)
            ItemRows.Children.Add(new TextBlock
            {
                Text = "•  " + Gta6PackageItemLabels.Label(manifest.Items[i], packNames[i]),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2),
            });
        AsiNote.Visibility = manifest.Items.OfType<Gta6PackageAsiItem>().Any() ? Visibility.Visible : Visibility.Collapsed;

        AddInfo(InterfaceLocalization.Text("Ui.Package.CreatedBy"), authorLink != null ? MakeLink(manifest.Author, authorLink) : InfoValue(manifest.Author));
        AddInfo(InterfaceLocalization.Text("Ui.Package.Version"), InfoValue(manifest.Version));
        AddInfo(InterfaceLocalization.Text("Ui.Package.Games"), InfoValue(InterfaceLocalization.Text("Ui.Package.Gta6")));
        if (manifest.GameBuild is { Length: > 0 } build)
            AddInfo(InterfaceLocalization.Text("Ui.Package.GameBuild"), InfoValue(build));
        AddInfo(InterfaceLocalization.Text("Ui.Package.ModLoader"), loaderText);
        if (p.Licence is { } licence)
        {
            var view = MakeLink(InterfaceLocalization.Text("Ui.Package.ViewLicence"), null);
            view.Click += (_, _) => ShowLicence(licence, null);
            AddInfo(InterfaceLocalization.Text("Ui.Package.Licence"), view);
        }

        LoadingPage.Visibility = Visibility.Collapsed;
        PackagePage.Visibility = Visibility.Visible;
    }

    /// <summary>A package's icon.png, or null when it has none or it can't be read.</summary>
    internal static BitmapImage? Gta6PackageIcon(byte[]? icon)
    {
        if (icon == null)
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(icon);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or FileFormatException)
        {
            return null;
        }
    }

    // What installing would meet: problems stop it (Install stays off), warnings are for reading first.
    async Task CheckGta6Package()
    {
        if (gta6Package is not { } p)
            return;
        gta6Check = null;
        InstallButton.IsEnabled = false;
        LoaderButton.Visibility = Visibility.Collapsed;
        CheckRows.Children.Clear();
        CheckPanel.Visibility = Visibility.Visible;
        CheckRows.Children.Add(new TextBlock { Text = InterfaceLocalization.Text("Ui.Package.Checking"), Style = (Style)FindResource("AppMutedTextStyle") });
        var keys = KeyStore.Rpf9;
        Gta6PackageCheck check;
        try
        {
            check = mods == null
                ? new Gta6PackageCheck([InterfaceLocalization.Text("Ui.Package.NoMods")], [], null)
                : await Task.Run(() => Gta6PackageInstaller.Check(p, mods, keys));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            check = new Gta6PackageCheck([e.Message], [], null);
        }
        if (!IsLoaded || installing)
            return;
        gta6Check = check;
        foreach (string problem in check.Problems)
            Log("Problem: " + problem);
        foreach (string warning in check.Warnings)
            Log("Warning: " + warning);
        CheckRows.Children.Clear();
        if (check.Installed is { } installed)
            CheckRows.Children.Add(CheckRow(InterfaceLocalization.Text("Ui.Package.Replaces", installed.Version, installed.Installed), "AppTextBrush"));
        foreach (string problem in check.Problems)
            CheckRows.Children.Add(CheckRow(problem, "AppErrorTextBrush"));
        // The ASI plugins have their own note under the items.
        foreach (string warning in check.Warnings.Where(w => !w.Contains("ASI plugin", StringComparison.Ordinal)))
            CheckRows.Children.Add(CheckRow(warning, "AppWarningTextBrush"));
        if (CheckRows.Children.Count == 0)
            CheckRows.Children.Add(CheckRow(InterfaceLocalization.Text("Ui.Package.Ready"), "AppMutedTextBrush"));
        loaderText.Text = check.NeededLoader is { } needed ? InterfaceLocalization.Text("Ui.Package.ModLoaderFrom", needed) : "-";
        LoaderButton.SetResourceReference(ContentProperty, check.NeedsNewerOpenSix ? "Ui.Package.UpdateOpenSix"
            : check.Loader is { Installed: null } ? "Ui.Package.InstallWithLoader" : "Ui.Package.UpdateAndInstall");
        LoaderButton.Visibility = check.NeedsNewerOpenSix || check.Loader != null ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.IsEnabled = check.CanInstall;
    }

    static TextBlock CheckRow(string text, string brush)
    {
        var row = new TextBlock { Text = "•  " + text, TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new Thickness(0, 2, 0, 2) };
        row.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return row;
    }

    // Puts the mod loader in place that the package needs, and then the package. One that needs a newer OpenSix waits for that.
    async void Loader_Click(object sender, RoutedEventArgs e)
    {
        bool newerOpenSix = gta6Check is { NeedsNewerOpenSix: true };
        gta6Check = null;
        if (newerOpenSix)
        {
            // (An update closes OpenSix, which it only does without other windows open.)
            Close();
            await main.CheckForUpdatesAsync(userInitiated: true);
            return;
        }
        bool there = await main.InstallGta6Loader(this, goingOn: true);
        await CheckGta6Package();
        if (there && gta6Check is { CanInstall: true })
            InstallGta6();
    }

    // Once the game that was in the way is closed, the package can go in.
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (!installing && gta6Check?.Problems.Contains(Gta6PackageInstaller.GameRunning) == true && ModsFolder.FindRunningRunner() == null)
            _ = CheckGta6Package();
    }

    async void InstallGta6()
    {
        if (gta6Package is not { } p || installing || mods == null)
            return;
        using var lockObject = LockInstaller(Gta6LockId);
        if (lockObject == null)
        {
            Log("Another installation is running for GTA VI.");
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Package.OtherInstall"), InterfaceLocalization.Text("Ui.Package.ErrorTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!main.TryBeginPackageInstallation())
        {
            AppMessageBox.Show(this, InterfaceLocalization.Text("Ui.Package.Busy"), InterfaceLocalization.Text("Ui.Package.ErrorTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        installing = true;
        InstallButton.IsEnabled = false;
        PackagePage.Visibility = LicencePage.Visibility = Visibility.Collapsed;
        ProgressPage.Visibility = Visibility.Visible;
        CancelInstallButton.Visibility = Visibility.Visible;
        CancelInstallButton.IsEnabled = true;
        using var cancellation = new CancellationTokenSource();
        cancelInstall = cancellation;
        var progress = new LineProgress(line =>
        {
            Log(line);
            Dispatcher.BeginInvoke(() => ProgressText.Text = line);
        });

        string heading, message;
        bool success = false;
        string root = mods.Root;
        var keys = KeyStore.Rpf9;
        try
        {
            main.ReleaseAllArchives();
            await Task.Run(() => Gta6PackageInstaller.Install(p, game.Folder, root, keys, progress, cancellation.Token));
            success = true;
            heading = InterfaceLocalization.Text("Ui.Package.Succeeded");
            message = InterfaceLocalization.Text("Ui.Package.SucceededText", root);
        }
        catch (OperationCanceledException)
        {
            Log("Cancelled.");
            heading = InterfaceLocalization.Text("Ui.Package.Cancelled");
            message = InterfaceLocalization.Text("Ui.Package.CancelledText");
        }
        catch (Exception ex) when (ex is Gta6PackageException or IOException or InvalidDataException or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException)
        {
            Log("ERROR: " + ex.Message);
            heading = InterfaceLocalization.Text("Ui.Package.Failed");
            message = ex.Message;
        }
        finally
        {
            cancelInstall = null;
            installing = false;
            main.EndPackageInstallation();
        }
        Log(success ? "Installation succeeded." : "Installation did not finish.");
        log?.Dispose();
        log = null;

        ProgressPage.Visibility = Visibility.Collapsed;
        CancelInstallButton.Visibility = Visibility.Collapsed;
        ResultPage.Visibility = Visibility.Visible;
        ResultHeading.Text = heading;
        ResultText.Text = message;
        InstalledPackagesButton.Visibility = Visibility.Visible;
        if (success && GameLaunch.GetStartInfo(game) != null)
        {
            RunGameButton.Visibility = Visibility.Visible;
            RunGameTitle.Text = "Run " + game.Title;
        }
    }

    void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        CancelInstallButton.IsEnabled = false;
        cancelInstall?.Cancel();
    }

    void InstalledPackages_Click(object sender, RoutedEventArgs e) => main.ShowInstalledPackages();
}
