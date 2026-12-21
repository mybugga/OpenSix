using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSix.App.Browsing;
using OpenSix.App.Infrastructure;
using OpenSix.App.Services;
using OpenSix.Core.Formats.Gta6.Packages;
using OpenSix.Core.Mods;
using OpenSix.Core.Packages;

namespace OpenSix.App.Tools;

/// <summary>
/// Shows a package, collects its installation choices and logs the installation: an OpenIV package (.oiv), or a GTA VI
/// mod package (.o6mod, see PackageInstallerWindow.Gta6.cs).
/// </summary>
public partial class PackageInstallerWindow : Window
{
    readonly MainViewModel main;
    readonly AppSettings settings;
    readonly string packagePath;
    readonly GameInstallation game;
    readonly string gameId;
    readonly ModsFolder? mods;
    readonly LegacyArchiveSession? legacyArchives;
    readonly string logPath;
    readonly bool gta6;
    StreamWriter? log;
    OivPackage? package;
    bool installing;

    /// <summary>The package this window shows (one window per package).</summary>
    public string PackagePath => packagePath;
    public string GameFolder => game.Folder;

    internal bool IsForGame(GameInstallation installation) => game.Kind == installation.Kind &&
        string.Equals(game.Folder, installation.Folder, StringComparison.OrdinalIgnoreCase);

    public PackageInstallerWindow(MainViewModel main, AppSettings settings, string packagePath, GameInstallation game, ModsFolder? mods)
    {
        InitializeComponent();
        this.main = main;
        this.settings = settings;
        this.packagePath = packagePath;
        this.game = game;
        if (settings.GetPackageInstallerSize(game) is { } size)
            WindowDimensions.Apply(this, size.Width, size.Height);
        var initialDimensions = new PackageInstallerDimensions(Width, Height);
        var windowedDimensions = initialDimensions;
        gameId = GameInstallations.PackageGameId(game.Kind);
        gta6 = packagePath.EndsWith(Gta6ModPackage.Extension, StringComparison.OrdinalIgnoreCase);
        this.mods = mods;
        legacyArchives = main.LegacyArchives;
        var folder = Path.Combine(Path.GetTempPath(), "OpenSix");
        logPath = Path.Combine(folder, $"PackageInstaller-{DateTime.Now:dd-MM-yyyy-HH-mm-ss-fff}.log");
        Loaded += async (_, _) => await (gta6 ? LoadGta6Package() : LoadPackage());
        SizeChanged += (_, change) =>
        {
            if (WindowState == WindowState.Normal)
                windowedDimensions = new(change.NewSize.Width, change.NewSize.Height);
        };
        Closed += (_, _) =>
        {
            package?.Dispose();
            gta6Package?.Dispose();
            log?.Dispose();
            if (windowedDimensions != initialDimensions)
                settings.RememberPackageInstallerSize(game, windowedDimensions);
        };
    }

    void Log(string line)
    {
        lock (this)
        {
            log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
            log?.Flush();
        }
    }

    /// <summary>Starts the log file; false (after saying so and closing the window) when it can't be made.</summary>
    bool OpenLog()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            log = new StreamWriter(logPath, append: false) { AutoFlush = false };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError("Fatal error", "The Package Installer can't create its log file. Restart your PC and try again; if that doesn't help, check your antivirus software.");
            Close();
            return false;
        }
        Log($"Game: {gameId} ({game.Title}), platform: pc, path: {game.Folder}");
        Log($"Package: {packagePath}");
        return true;
    }

    async Task LoadPackage()
    {
        if (!OpenLog())
            return;
        try
        {
            var loaded = await Task.Run(() => OivPackage.Load(packagePath));
            if (!IsLoaded)
            {
                loaded.Dispose();
                return;
            }
            package = loaded;
        }
        catch (OivLoadException e)
        {
            if (!IsLoaded)
                return;
            Log($"ERROR: {e.TitleKey}: {e.MessageKey} {e.Message}");
            ShowError(Text(e.TitleKey), Text(e.MessageKey) + (e.MessageKey == OivInstaller.ErrorUnknown ? "" : " " + Text("CHECK_LOG_FILE")));
            Close();
            return;
        }
        Log($"Loaded \"{package.Name}\" (format {package.FormatVersion}, targets {string.Join(", ", package.Targets)})");
        ShowPackage(package);
    }

    void ShowError(string title, string message) => AppMessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    static Brush Argb(uint color) =>
        new SolidColorBrush(Color.FromArgb((byte)(color >> 24), (byte)(color >> 16), (byte)(color >> 8), (byte)color));

    void ShowPackage(OivPackage p)
    {
        Title = $"{p.Name} - Package installer";
        Header.Background = Argb(p.HeaderBackground);
        IconBox.Background = Argb(p.IconBackground);
        var textBrush = p.UseBlackTextColor ? Brushes.Black : Brushes.White;
        PackageName.Foreground = AuthorText.Foreground = Footnote.Foreground = textBrush;
        PackageName.Text = p.Name;
        if (p.AuthorLink != null)
        {
            AuthorText.Visibility = Visibility.Collapsed;
            AuthorLink.Visibility = Visibility.Visible;
            AuthorLink.Content = p.Author;
            AuthorLink.Foreground = textBrush;
            AuthorLink.Tag = p.AuthorLink;
        }
        else
        {
            AuthorText.Text = p.Author;
        }
        if (p.Icon is { } icon)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(icon);
                image.EndInit();
                IconImage.Source = image;
            }
            catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException)
            {
            }
        }

        DescriptionText.Text = p.Description.Text;
        SetLink(DescriptionLink, p.Description.Footer);
        if (p.LargeDescription is { } large)
        {
            LargeDescriptionPanel.Visibility = Visibility.Visible;
            LargeDescriptionHeading.Text = large.Heading ?? "Description";
            LargeDescriptionText.Text = large.Text;
            SetLink(LargeDescriptionLink, large.Footer);
        }

        AddInfo("Created by", p.AuthorLink != null ? MakeLink(p.Author, p.AuthorLink) : InfoValue(p.Author));
        AddInfo("Supported games", InfoValue(string.Join(", ", p.Targets.Select(GameName))));
        if (p.IsVersion2 && p.VersionText != null)
            AddInfo("Version", InfoValue(p.VersionText));
        if (p.Licence is { } licence)
        {
            var view = MakeLink("View license", null);
            view.Click += (_, _) => ShowLicence(licence.Text, licence.Footer);
            AddInfo("License", view);
        }
        // OpenIV lists the author's pages in their own column under "Learn more".
        foreach (var (label, url) in new[] { ("Homepage", p.Web), ("Facebook", p.Facebook), ("Twitter", p.Twitter), ("YouTube", p.YouTube) })
            if (url != null)
                LearnMoreLinks.Children.Add(MakeLink(label, url, new Thickness(0, 4, 0, 4)));
        LearnMorePanel.Visibility = LearnMoreLinks.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        LoadingPage.Visibility = Visibility.Collapsed;
        PackagePage.Visibility = Visibility.Visible;
        InstallButton.IsEnabled = true;
    }

    // OpenIV's short game names.
    static string GameName(string id) => id switch
    {
        "Five" => "GTA V",
        "IV" => "GTA IV",
        "EFLC" => "EFLC",
        "TLAD" => "TLAD",
        "TBOGT" => "TBOGT",
        "Payne" => "Max Payne 3",
        _ => id,
    };

    static TextBlock InfoValue(string text)
    {
        var value = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        value.SetResourceReference(TextBlock.ForegroundProperty, "InfoValueBrush");
        return value;
    }

    /// <summary>An OpenIV information row: the caption, then its value on the same line.</summary>
    void AddInfo(string label, UIElement value)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 9) };
        row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(value);
        InfoRows.Children.Add(row);
    }

    Button MakeLink(string text, string? url, Thickness margin = default)
    {
        var link = new Button { Content = text, Style = (Style)FindResource("Link"), Tag = url, HorizontalAlignment = HorizontalAlignment.Left, Margin = margin };
        if (url != null)
            link.Click += Link_Click;
        return link;
    }

    static void SetLink(Button button, OivLink? link)
    {
        if (link == null)
            return;
        button.Visibility = Visibility.Visible;
        button.Content = link.Title ?? link.Url;
        button.Tag = link.Url;
    }

    void Link_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    void AuthorLink_Click(object sender, RoutedEventArgs e) => Link_Click(sender, e);

    void ShowLicence(string text, OivLink? footer)
    {
        LicenceText.Text = text;
        SetLink(LicenceLink, footer);
        PackagePage.Visibility = Visibility.Collapsed;
        LicencePage.Visibility = Visibility.Visible;
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        LicencePage.Visibility = Visibility.Collapsed;
        PackagePage.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ installing

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (gta6)
        {
            InstallGta6();
            return;
        }
        if (package is not { } selectedPackage || installing)
            return;
        if (!selectedPackage.SupportsGame(gameId) || selectedPackage.IsVersion2 != game.IsGtaV)
        {
            ShowWrongGame();
            return;
        }

        OivContentSection? section = null;
        if (!selectedPackage.IsVersion2)
        {
            var sections = selectedPackage.ContentSections.Where(content => content.GameId == gameId).ToArray();
            if (sections.Length == 0 || legacyArchives == null)
            {
                ShowWrongGame();
                return;
            }
            section = sections.Length == 1 ? sections[0] : SelectPackageContentDialog.Ask(this, sections);
            if (section == null)
                return;
        }

        bool useMods = false;
        if (selectedPackage.IsVersion2 && mods != null)
        {
            var choice = InstallLocationDialog.Ask(this, selectedPackage, mods, settings);
            if (choice == null)
                return;
            useMods = choice.Value;
        }
        if (settings.PackageInstallerShowConfirmDialog)
        {
            var (confirmed, alwaysShow) = ConfirmInstallDialog.Ask(this, selectedPackage.Name, useMods, game.Folder);
            if (!confirmed)
                return;
            settings.PackageInstallerShowConfirmDialog = alwaysShow;
            settings.Save();
        }

        using var lockObject = LockInstaller(gameId);
        if (lockObject == null)
        {
            Log($"Installation is already running for {gameId}.");
            AppMessageBox.Show(this, "Another package is being installed. Wait for it to finish, then try again.",
                "Package installation error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!main.TryBeginPackageInstallation())
        {
            AppMessageBox.Show(this, "OpenSix is busy. Wait for the current operation to finish, then try again.",
                "Package installation error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        installing = true;
        InstallButton.IsEnabled = false;
        PackagePage.Visibility = LicencePage.Visibility = Visibility.Collapsed;
        ProgressPage.Visibility = Visibility.Visible;

        void Report(string line)
        {
            Log(line);
            Dispatcher.BeginInvoke(() => ProgressText.Text = line);
        }

        OivInstallResult result;
        try
        {
            main.ReleaseAllArchives();
            Func<OivInstallResult> install;
            if (section == null)
            {
                var options = new OivArchiveOptions(KeyStore.Current, main.TocMode);
                var temp = Path.Combine(Path.GetTempPath(), "OpenSix", "PackageInstaller");
                install = new OivInstaller(selectedPackage, game.Folder, useMods, options, Report, temp).Install;
            }
            else
            {
                Log($"Selected content: {section.Name}");
                install = () => legacyArchives!.InstallPackage(selectedPackage, gameId, section, Report);
            }
            result = await Task.Run(install);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log("ERROR: " + ex.Message);
            result = new OivInstallResult(false, OivInstaller.ErrorInstallation);
        }
        finally
        {
            installing = false;
            main.EndPackageInstallation();
        }
        Log(result.Success ? "Installation succeeded." : $"Installation failed ({result.ErrorCode}).");
        log?.Dispose();
        log = null;
        ShowResult(result);
    }

    /// <summary>
    /// One installation at a time per game, also against a running OpenIV (it uses the same lock name): the lock while it
    /// is held (dispose it to let go), or null when another installation holds it.
    /// </summary>
    internal static Semaphore? LockInstaller(string gameId)
    {
        var lockObject = new Semaphore(1, 1, $"OPENIV_APP_PACKAGE_INSTALLER_{gameId.ToUpperInvariant()}.LOCK", out bool createdNew);
        if (createdNew)
            return lockObject;
        lockObject.Dispose();
        return null;
    }

    void ShowWrongGame()
    {
        Log($"The package has no installable content for {gameId}.");
        AppMessageBox.Show(this, $"This package can't be installed into {game.Title}. The supported games are listed under Additional information.",
            "Package installation error", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void ShowResult(OivInstallResult result)
    {
        ProgressPage.Visibility = Visibility.Collapsed;
        ResultPage.Visibility = Visibility.Visible;
        ResultHeading.Text = result.Success ? "Installation succeeded" : "The installation failed";
        ResultText.Text = result.Success ? "" : Text(result.ErrorCode);
        if (result.Success && GameLaunch.GetStartInfo(game) != null)
        {
            RunGameButton.Visibility = Visibility.Visible;
            RunGameTitle.Text = "Run " + game.Title;
        }
    }

    void RunGame_Click(object sender, RoutedEventArgs e)
    {
        if (main.LaunchGame(game, this))
            Close();
    }

    void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(logPath))
            Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (installing)
            e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>The English text for an OpenIV message key (same meaning as OpenIV's wording).</summary>
    public static string Text(string key) => key switch
    {
        "LOADING_ERROR_TITLE" => "Error loading package",
        "READING_ERROR_TITLE" => "Error reading package file",
        "LOADING_ERROR_FILE_NOT_EXISTS" => "The package file doesn't exist.",
        "LOADING_ERROR_FILE_NO_ACCESS" => "The package file can't be read. Make sure no other program is using it.",
        "LOADING_ERROR_FILE_UNKNOWN_EXTENSION" => "Unknown file extension: a package must be an .oiv or .zip file.",
        "LOADING_ERROR_NOT_VALID_ZIP_FILE" => "The package file is not a valid ZIP file.",
        "LOADING_ERROR_UNABLE_TO_OPEN_FILE" => "Unable to open the package file.",
        "LOADING_ERROR_NOT_SUPPORTED_ZIP_COMPRESSION_METHOD" => "The package uses a ZIP compression method that isn't supported.",
        "READING_ERROR_ASSEMBLY_NOT_EXISTS" => "The package has no \"assembly.xml\". It may not be an OIV package, or it is damaged.",
        "READING_ERROR_BAD_ASSEMBLY_XML" => "\"assembly.xml\" can't be read; the file may be damaged.",
        "READING_ERROR_UNKNOWN_ASSEMBLY_XML" => "\"assembly.xml\" has an unknown format; the file may be damaged.",
        "READING_ERROR_UNSUPPORTED_VERSION" => "This package needs a newer version of the package format than this version supports.",
        "READING_ERROR_ASSEMBLY_METADATA_NOT_FOUND" => "\"assembly.xml\" has no metadata section; the file may be damaged.",
        "READING_ERROR_ASSEMBLY_METADATA_CORRUPTED" => "The metadata in \"assembly.xml\" is missing or damaged.",
        "READING_ERROR_ASSEMBLY_XML_CORRUPTED" => "\"assembly.xml\" is not valid or is damaged.",
        "READING_ERROR_ASSEMBLY_BAD_PACKAGE_ID" => "The package id in \"assembly.xml\" can't be read.",
        "READING_ERROR_ASSEMBLY_COLORS_NOT_FOUND" => "\"assembly.xml\" has no colors section; the file may be damaged.",
        "READING_ERROR_ASSEMBLY_COLORS_CORRUPTED" => "The colors in \"assembly.xml\" are missing or damaged.",
        "READING_ERROR_ASSEMBLY_CONTENT_CORRUPTED" => "The content description in \"assembly.xml\" is missing or damaged.",
        "READING_ERROR_ASSEMBLY_CONTENT_NOT_FOUND" => "\"assembly.xml\" has no content section; the file may be damaged.",
        "READING_ERROR_PACKAGE_CONTENT_NOT_FOUND" => "The package has no \"content\" folder. It may not be an OIV package, or it is damaged.",
        "CHECK_LOG_FILE" => "The log file has the details.",
        OivInstaller.ErrorUnknown => "Something went wrong. The log file has the details.",
        OivInstaller.ErrorInstallation => "An error stopped the installation. The log file has the details.",
        OivInstaller.ErrorMissingFiles => "Some files are missing from the package. Please contact the package author.",
        OivInstaller.ErrorIncorrectPath => "Some files have an incorrect game path. Please contact the package author.",
        OivInstaller.ErrorNotSupported => "This package needs something OpenSix can't do yet (see the log file). Nothing was changed.",
        OivLegacyInstaller.ErrorWrongGame => "This package has no installable content for the selected game.",
        _ => key,
    };
}

/// <summary>"Select location to install": the "mods" folder or the game folder, with OpenIV's enabling rules (§6.4).</summary>
static class InstallLocationDialog
{
    /// <summary>True for the mods folder, false for the game folder, null if cancelled.</summary>
    public static bool? Ask(Window owner, OivPackage package, ModsFolder mods, AppSettings settings)
    {
        string? modsNote = !package.TouchesRpf ? "This package can't go into the \"mods\" folder: it doesn't change any RPF archives."
            : !mods.IsPluginInstalled ? "This package can't go into the \"mods\" folder: no \"mods\" folder plugin (OpenSix.asi or OpenIV.asi) is installed."
            : null;
        string? gameNote = package.TouchesRpf && mods.IsPluginInstalled
                           && settings.EditingOutOfModsFolderNotification && settings.AllowEditModeOnlyInModsFolder
            ? "Installing into the game folder is turned off in the \"mods\" folder settings."
            : null;

        bool? choice = null;
        var window = new Window
        {
            Title = "Select location to install",
            Owner = owner,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        Button Option(string title, string text, string? note, bool value)
        {
            var content = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
            content.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("AppMutedTextStyle"), TextWrapping = TextWrapping.Wrap });
            if (note != null)
                content.Children.Add(new TextBlock { Text = note, Style = (Style)Application.Current.FindResource("AppErrorTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8), IsEnabled = note == null };
            button.Click += (_, _) =>
            {
                choice = value;
                window.Close();
            };
            return button;
        }
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
        cancel.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Select location to install", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) },
                Option("\"mods\" folder", "Install this mod into the \"mods\" folder", modsNote, true),
                Option("Game folder", "Install this mod directly into the game folder", gameNote, false),
                cancel,
            },
        };
        window.SetResourceReference(Window.BackgroundProperty, "AppWindowBrush");
        window.ShowDialog();
        return choice;
    }
}

/// <summary>"Confirm installation" with the package, location and game path (§6.5).</summary>
static class ConfirmInstallDialog
{
    public static (bool Confirmed, bool AlwaysShow) Ask(Window owner, string packageName, bool useMods, string gameFolder)
    {
        bool confirmed = false;
        var always = new CheckBox { Content = "Always show this dialog", IsChecked = true, Margin = new Thickness(0, 12, 0, 12) };
        var confirm = new Button { Content = "Confirm installation*", MinWidth = 160, Padding = new Thickness(10, 6, 10, 6), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(10, 6, 10, 6), IsCancel = true };
        var window = new Window
        {
            Title = "Confirm installation",
            Owner = owner,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        confirm.Click += (_, _) =>
        {
            confirmed = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (label, value) in new[] { ("Package:", packageName), ("Install location:", useMods ? "\"mods\" folder" : "Game folder"), ("Game path:", gameFolder) })
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("AppMutedTextStyle"), Margin = new Thickness(0, 2, 14, 2) };
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(l, grid.RowDefinitions.Count - 1);
            Grid.SetRow(v, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
        }
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Confirm installation", FontSize = 17, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Please check the details below and confirm the installation.", Margin = new Thickness(0, 4, 0, 0) },
                grid,
                always,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { confirm, cancel } },
                new TextBlock { Text = "* This package can't be uninstalled automatically.", Style = (Style)Application.Current.FindResource("AppMutedTextStyle"), FontSize = 11, Margin = new Thickness(0, 10, 0, 0) },
            },
        };
        window.SetResourceReference(Window.BackgroundProperty, "AppWindowBrush");
        window.ShowDialog();
        return (confirmed, always.IsChecked == true);
    }
}
